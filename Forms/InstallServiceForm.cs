using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using ServiceManager.Models;
using ServiceManager.Services;
using ServiceManager.Utils;
using Octokit;
using WinFormsLabel = System.Windows.Forms.Label;
using OctokitBranch = Octokit.Branch;
using OctokitRepository = Octokit.Repository;

namespace ServiceManager.Forms
{
    public partial class InstallServiceForm : Form
    {
        [DllImport("user32.dll")]
        private static extern bool ShowScrollBar(IntPtr hWnd, int wBar, bool bShow);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr SetCursor(IntPtr hCursor);

        [DllImport("user32.dll")]
        private static extern int ShowCursor(bool bShow);

        private const int SB_BOTH = 3;
        private const int WM_MOUSEWHEEL = 0x020A;

        private KeyboardNavigationManager? _keyboardNav;

        private sealed class MouseWheelRedirectFilter : IMessageFilter
        {
            private readonly Control _target;

            public MouseWheelRedirectFilter(Control target)
            {
                _target = target;
            }

            public bool PreFilterMessage(ref Message m)
            {
                if (m.Msg != WM_MOUSEWHEEL)
                {
                    return false;
                }

                try
                {
                    if (_target.IsDisposed || !_target.Visible || !_target.IsHandleCreated)
                    {
                        return false;
                    }

                    // Only redirect if the cursor is over the target control.
                    var screenRect = _target.RectangleToScreen(_target.ClientRectangle);
                    var mouseScreen = TryGetMouseScreenFromLParam(m.LParam) ?? Control.MousePosition;
                    if (!screenRect.Contains(mouseScreen))
                    {
                        return false;
                    }

                    var delta = GetWheelDelta(m.WParam);
                    if (_target is RepoCardListControl repoList)
                    {
                        repoList.HandleMouseWheel(delta, mouseScreen);
                        return true;
                    }

                    _target.Focus();
                    SendMessage(_target.Handle, m.Msg, m.WParam, m.LParam);
                    return true;
                }
                catch
                {
                    return false;
                }
            }

            private static int GetWheelDelta(IntPtr wParam)
            {
                // HIWORD of wParam is the wheel delta.
                // Cast to short to preserve sign.
                try
                {
                    long value = wParam.ToInt64();
                    return (short)((value >> 16) & 0xFFFF);
                }
                catch
                {
                    return 0;
                }
            }

            private static Point? TryGetMouseScreenFromLParam(IntPtr lParam)
            {
                try
                {
                    long value = lParam.ToInt64();
                    var x = (short)(value & 0xFFFF);
                    var y = (short)((value >> 16) & 0xFFFF);
                    return new Point(x, y);
                }
                catch
                {
                    return null;
                }
            }
        }

        private sealed class HiddenScrollPanel : Panel
        {
            protected override void WndProc(ref Message m)
            {
                // WinForms commonly routes mouse wheel to the focused control.
                // When this panel is AutoScroll=true, it can end up intercepting wheel
                // messages and the ListView won't scroll. If the cursor is over a child,
                // forward the wheel message to that child.
                if (m.Msg == WM_MOUSEWHEEL)
                {
                    try
                    {
                        var clientPoint = PointToClient(Cursor.Position);
                        var child = GetChildAtPoint(clientPoint);
                        if (child != null)
                        {
                            // If nested, walk down one level based on cursor position.
                            var nestedPoint = child.PointToClient(Cursor.Position);
                            var nested = child.GetChildAtPoint(nestedPoint);
                            if (nested != null)
                            {
                                child = nested;
                            }

                            if (child is RepoCardListControl repoList)
                            {
                                var delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
                                repoList.HandleMouseWheel(delta, Cursor.Position);
                                return;
                            }

                            if (child is ListView)
                            {
                                child.Focus();
                                SendMessage(child.Handle, m.Msg, m.WParam, m.LParam);
                                return;
                            }
                        }
                    }
                    catch
                    {
                        // ignore
                    }
                }

                base.WndProc(ref m);
                if (AutoScroll)
                {
                    ShowScrollBar(Handle, SB_BOTH, false);
                }
            }
        }

        private sealed class RepoCardListControl : Control
        {
            private sealed class RepoCard
            {
                public RepoCard(OctokitRepository repo, string title, string sub1, string sub2)
                {
                    Repo = repo;
                    Title = title;
                    Sub1 = sub1;
                    Sub2 = sub2;
                }

                public OctokitRepository Repo { get; }
                public string Title { get; }
                public string Sub1 { get; }
                public string Sub2 { get; }
            }

            private readonly System.Collections.Generic.List<RepoCard> _items = new();
            private int _selectedIndex = -1;
            private int _hoverIndex = -1;
            private int _lastHoverIndex = -1;
            private double _scrollOffset;
            private bool _keyboardNavActive;
            private bool _cursorHidden;

            private const int WM_SETCURSOR = 0x0020;

            public event EventHandler? SelectedRepoChanged;

            public OctokitRepository? SelectedRepo => _selectedIndex >= 0 && _selectedIndex < _items.Count
                ? _items[_selectedIndex].Repo
                : null;

            public RepoCardListControl()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                TabStop = true;
            }

            public void SetRepositories(System.Collections.Generic.IEnumerable<OctokitRepository> repos)
            {
                if (_cursorHidden)
                {
                    try
                    {
                        while (ShowCursor(true) < 0) { }
                    }
                    catch
                    {
                        try { Cursor.Show(); } catch { }
                    }
                    _cursorHidden = false;
                }

                _items.Clear();

                foreach (var repo in repos)
                {
                    var language = string.IsNullOrWhiteSpace(repo.Language) ? "" : $" • {repo.Language}";
                    var sub1 = $"★ {repo.StargazersCount}{language}";
                    var sub2 = $"Updated {repo.UpdatedAt.ToLocalTime():yyyy-MM-dd}";
                    _items.Add(new RepoCard(repo, repo.FullName, sub1, sub2));
                }

                _selectedIndex = -1;
                _hoverIndex = -1;
                _lastHoverIndex = -1;
                _scrollOffset = 0;
                _keyboardNavActive = false;
                Cursor = Cursors.Default;
                Invalidate();
            }

            protected override void OnLostFocus(EventArgs e)
            {
                base.OnLostFocus(e);

                if (_keyboardNavActive)
                {
                    _keyboardNavActive = false;
                    if (_cursorHidden)
                    {
                        try
                        {
                            while (ShowCursor(true) < 0) { }
                        }
                        catch
                        {
                            try { Cursor.Show(); } catch { }
                        }
                        _cursorHidden = false;
                    }

                    Cursor = Cursors.Default;
                    try { SetCursor(Cursors.Default.Handle); } catch { }
                    Invalidate();
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (_cursorHidden)
                {
                    try
                    {
                        while (ShowCursor(true) < 0) { }
                    }
                    catch
                    {
                        try { Cursor.Show(); } catch { }
                    }
                    _cursorHidden = false;
                }

                base.Dispose(disposing);
            }

            public void SelectIndex(int index)
            {
                SelectIndex(index, ensureFullyVisible: true);
            }

            public bool HandleNavigationKey(Keys keyCode)
            {
                if (keyCode != Keys.Up && keyCode != Keys.Down && keyCode != Keys.PageUp && keyCode != Keys.PageDown)
                {
                    return false;
                }

                if (_items.Count == 0)
                {
                    return true;
                }

                var hadSelection = _selectedIndex >= 0;
                EnterKeyboardNavFromLastHover();

                // First key press establishes selection + cursor state.
                if (!hadSelection && _selectedIndex >= 0)
                {
                    return true;
                }

                if (keyCode == Keys.Up)
                {
                    SelectIndex(Math.Max(0, _selectedIndex - 1));
                }
                else if (keyCode == Keys.Down)
                {
                    SelectIndex(Math.Min(_items.Count - 1, _selectedIndex + 1));
                }
                else if (keyCode == Keys.PageUp)
                {
                    SelectIndex(Math.Max(0, _selectedIndex - Math.Max(1, VisibleItemCount())));
                }
                else if (keyCode == Keys.PageDown)
                {
                    SelectIndex(Math.Min(_items.Count - 1, _selectedIndex + Math.Max(1, VisibleItemCount())));
                }

                return true;
            }

            public void SelectIndex(int index, bool ensureFullyVisible)
            {
                if (_items.Count == 0)
                {
                    _selectedIndex = -1;
                    _hoverIndex = -1;
                    _lastHoverIndex = -1;
                    Invalidate();
                    SelectedRepoChanged?.Invoke(this, EventArgs.Empty);
                    return;
                }

                index = Math.Max(0, Math.Min(_items.Count - 1, index));
                if (_selectedIndex == index)
                {
                    return;
                }

                _selectedIndex = index;
                EnsureIndexVisible(_selectedIndex, ensureFullyVisible);
                Invalidate();
                SelectedRepoChanged?.Invoke(this, EventArgs.Empty);
            }

            public void HandleMouseWheel(int wheelDelta, Point mouseScreen)
            {
                if (!Enabled)
                {
                    return;
                }

                var client = PointToClient(mouseScreen);
                if (!_keyboardNavActive)
                {
                    UpdateHover(client);
                }
                ScrollByWheelDelta(wheelDelta);
                if (!_keyboardNavActive)
                {
                    UpdateHover(client);
                }
            }

            protected override void OnMouseEnter(EventArgs e)
            {
                base.OnMouseEnter(e);
                Focus();
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);

                if (_keyboardNavActive)
                {
                    ExitKeyboardNavAndSyncToMouse(e.Location);
                    return;
                }

                UpdateHover(e.Location);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                if (_hoverIndex != -1)
                {
                    _hoverIndex = -1;
                    Invalidate();
                }
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                Focus();

                if (_keyboardNavActive)
                {
                    ExitKeyboardNavAndSyncToMouse(e.Location);
                }

                var index = HitTestIndex(e.Location);
                if (index >= 0)
                {
                    // Mouse selection should not snap scroll to card boundaries.
                    SelectIndex(index, ensureFullyVisible: false);
                }
            }

            protected override void OnMouseWheel(MouseEventArgs e)
            {
                base.OnMouseWheel(e);
                HandleMouseWheel(e.Delta, PointToScreen(e.Location));
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_SETCURSOR && _keyboardNavActive)
                {
                    try
                    {
                        SetCursor(IntPtr.Zero);
                        m.Result = (IntPtr)1;
                        return;
                    }
                    catch
                    {
                        // fall back to default handling
                    }
                }

                base.WndProc(ref m);
            }

            protected override bool IsInputKey(Keys keyData)
            {
                // Allow arrow key navigation if focused.
                if (keyData == Keys.Up || keyData == Keys.Down || keyData == Keys.PageUp || keyData == Keys.PageDown)
                {
                    return true;
                }

                return base.IsInputKey(keyData);
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                base.OnKeyDown(e);

                if (_items.Count == 0)
                {
                    return;
                }

                var isNavKey = e.KeyCode == Keys.Up || e.KeyCode == Keys.Down || e.KeyCode == Keys.PageUp || e.KeyCode == Keys.PageDown;
                var hadSelection = _selectedIndex >= 0;

                if (isNavKey)
                {
                    EnterKeyboardNavFromLastHover();

                    // First key press establishes selection + cursor state.
                    if (!hadSelection && _selectedIndex >= 0)
                    {
                        e.Handled = true;
                        return;
                    }
                }

                if (e.KeyCode == Keys.Up)
                {
                    SelectIndex(Math.Max(0, _selectedIndex - 1));
                    e.Handled = true;
                }
                else if (e.KeyCode == Keys.Down)
                {
                    SelectIndex(Math.Min(_items.Count - 1, _selectedIndex + 1));
                    e.Handled = true;
                }
                else if (e.KeyCode == Keys.PageUp)
                {
                    SelectIndex(Math.Max(0, _selectedIndex - Math.Max(1, VisibleItemCount())));
                    e.Handled = true;
                }
                else if (e.KeyCode == Keys.PageDown)
                {
                    SelectIndex(Math.Min(_items.Count - 1, _selectedIndex + Math.Max(1, VisibleItemCount())));
                    e.Handled = true;
                }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);

                e.Graphics.Clear(ThemeManager.GetSurfaceColor());

                if (_items.Count == 0)
                {
                    return;
                }

                // Compute hover based on the current mouse position so hover never
                // gets stuck (e.g. due to focus/wheel redirection).
                int hoverIndexNow = -1;
                try
                {
                    if (!_keyboardNavActive)
                    {
                        var mouse = PointToClient(Control.MousePosition);
                        if (ClientRectangle.Contains(mouse))
                        {
                            hoverIndexNow = HitTestIndex(mouse);
                        }
                    }
                }
                catch
                {
                    hoverIndexNow = -1;
                }

                var cardHeight = 72;
                var spacing = 6;
                var stride = cardHeight + spacing;

                var first = Math.Max(0, (int)Math.Floor(_scrollOffset / stride));
                var yStart = (int)(-( _scrollOffset - first * stride));

                for (int i = first; i < _items.Count; i++)
                {
                    var y = yStart + (i - first) * stride;
                    if (y > ClientSize.Height)
                    {
                        break;
                    }

                    var bounds = new Rectangle(0, y, ClientSize.Width - 1, cardHeight);
                    if (bounds.Bottom < 0)
                    {
                        continue;
                    }

                    DrawCard(e.Graphics, _items[i], bounds, i == _selectedIndex, i == hoverIndexNow);
                }
            }

            private void DrawCard(Graphics g, RepoCard card, Rectangle bounds, bool isSelected, bool isHover)
            {
                // Hover and selected should look identical.
                var highlighted = isHover || isSelected;
                var back = highlighted ? ThemeManager.GetHoverBackground() : ThemeManager.GetBackgroundColor();
                var border = ThemeManager.GetBorderColor();
                var borderWidth = 1;

                using (var backBrush = new SolidBrush(back))
                {
                    g.FillRectangle(backBrush, bounds);
                }

                using (var pen = new Pen(border, borderWidth))
                {
                    // Inset by half the pen width to keep the border inside bounds.
                    var inset = Math.Max(0, borderWidth / 2);
                    var rect = new Rectangle(bounds.X + inset, bounds.Y + inset, bounds.Width - inset * 2, bounds.Height - inset * 2);
                    g.DrawRectangle(pen, rect);
                }

                var content = Rectangle.Inflate(bounds, -12, -10);
                var iconRect = new Rectangle(content.X, content.Y + 6, 36, 36);
                DrawRepoGlyph(g, iconRect);

                var x = iconRect.Right + 12;
                var titleRect = new Rectangle(x, content.Y + 2, content.Right - x, 18);
                var line1Rect = new Rectangle(x, content.Y + 22, content.Right - x, 16);
                var line2Rect = new Rectangle(x, content.Y + 38, content.Right - x, 16);

                var titleColor = ThemeManager.GetPrimaryTextColor();
                var secondaryColor = ThemeManager.GetSecondaryTextColor();

                TextRenderer.DrawText(g, card.Title, new Font("Segoe UI", 9.5F, FontStyle.Bold), titleRect, titleColor,
                    TextFormatFlags.EndEllipsis | TextFormatFlags.Left);
                TextRenderer.DrawText(g, card.Sub1, Font, line1Rect, secondaryColor,
                    TextFormatFlags.EndEllipsis | TextFormatFlags.Left);
                TextRenderer.DrawText(g, card.Sub2, Font, line2Rect, secondaryColor,
                    TextFormatFlags.EndEllipsis | TextFormatFlags.Left);
            }

            private void DrawRepoGlyph(Graphics g, Rectangle bounds)
            {
                var fill = ThemeManager.GetAccentBlue();
                using var brush = new SolidBrush(fill);
                g.FillRectangle(brush, bounds);

                TextRenderer.DrawText(g, "GH", new Font("Segoe UI", 9F, FontStyle.Bold), bounds, Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            }

            private int VisibleItemCount()
            {
                var stride = 72 + 6;
                return Math.Max(1, ClientSize.Height / stride);
            }

            private void UpdateHover(Point clientPoint)
            {
                var index = HitTestIndex(clientPoint);
                if (_hoverIndex != index)
                {
                    _hoverIndex = index;
                    if (index >= 0)
                    {
                        _lastHoverIndex = index;
                    }
                    Invalidate();
                }
            }

            private void EnterKeyboardNavFromLastHover()
            {
                _keyboardNavActive = true;

                if (!_cursorHidden)
                {
                    try
                    {
                        // Cursor.Hide() can be deferred until the next WM_SETCURSOR.
                        // Force the Windows cursor display count negative immediately.
                        while (ShowCursor(false) >= 0) { }
                        _cursorHidden = true;
                    }
                    catch
                    {
                        try { Cursor.Hide(); _cursorHidden = true; } catch { }
                    }
                }

                try { SetCursor(IntPtr.Zero); } catch { }

                // Start selection from the last hovered item.
                if (_selectedIndex < 0)
                {
                    if (_lastHoverIndex >= 0)
                    {
                        _selectedIndex = _lastHoverIndex;
                    }
                    else
                    {
                        _selectedIndex = 0;
                    }

                    EnsureSelectedVisible();
                    Invalidate();
                    SelectedRepoChanged?.Invoke(this, EventArgs.Empty);
                }
            }

            private void ExitKeyboardNavAndSyncToMouse(Point mouseClient)
            {
                _keyboardNavActive = false;
                if (_cursorHidden)
                {
                    try
                    {
                        while (ShowCursor(true) < 0) { }
                    }
                    catch
                    {
                        try { Cursor.Show(); } catch { }
                    }
                    _cursorHidden = false;
                }

                Cursor = Cursors.Default;
                try { SetCursor(Cursors.Default.Handle); } catch { }

                // Clear any keyboard-driven selection, then sync to the item under the mouse (if any).
                _selectedIndex = -1;
                _hoverIndex = -1;

                var hit = HitTestIndex(mouseClient);
                if (hit >= 0)
                {
                    // Returning to mouse should not re-align scroll (no "quantized" snap).
                    SelectIndex(hit, ensureFullyVisible: false);
                }
                else
                {
                    Invalidate();
                    SelectedRepoChanged?.Invoke(this, EventArgs.Empty);
                }

                UpdateHover(mouseClient);
            }

            private int HitTestIndex(Point clientPoint)
            {
                if (_items.Count == 0)
                {
                    return -1;
                }

                var cardHeight = 72;
                var spacing = 6;
                var stride = cardHeight + spacing;

                var y = clientPoint.Y + _scrollOffset;
                if (y < 0)
                {
                    return -1;
                }

                var index = (int)(y / stride);
                if (index < 0 || index >= _items.Count)
                {
                    return -1;
                }

                var within = (int)(y % stride);
                if (within >= cardHeight)
                {
                    return -1;
                }

                return index;
            }

            private void ScrollByWheelDelta(int wheelDelta)
            {
                if (_items.Count == 0)
                {
                    return;
                }

                var lines = SystemInformation.MouseWheelScrollLines;
                if (lines == 0)
                {
                    return;
                }

                // Smaller step = smoother, less "snappy" scrolling.
                var linePixels = 6;

                int effectiveLines;
                if (lines == -1)
                {
                    effectiveLines = Math.Max(1, ClientSize.Height / linePixels);
                }
                else
                {
                    effectiveLines = lines;
                }

                _scrollOffset += -(wheelDelta / 120.0) * effectiveLines * linePixels;
                ClampScroll();
                Invalidate();
            }

            private void EnsureSelectedVisible()
            {
                EnsureIndexVisible(_selectedIndex, ensureFullyVisible: true);
            }

            private void EnsureIndexVisible(int index, bool ensureFullyVisible)
            {
                if (index < 0)
                {
                    return;
                }

                var cardHeight = 72;
                var spacing = 6;
                var stride = cardHeight + spacing;
                var top = index * stride;
                var bottom = top + cardHeight;

                // Mouse-driven selection shouldn't "snap" the list to card boundaries.
                // Only scroll if the card is completely out of view.
                if (!ensureFullyVisible)
                {
                    var viewTop = _scrollOffset;
                    var viewBottom = _scrollOffset + ClientSize.Height;

                    if (bottom <= viewTop)
                    {
                        _scrollOffset = Math.Max(0, bottom - ClientSize.Height + 1);
                    }
                    else if (top >= viewBottom)
                    {
                        _scrollOffset = top;
                    }

                    ClampScroll();
                    return;
                }

                if (top < _scrollOffset)
                {
                    _scrollOffset = top;
                }
                else if (bottom > _scrollOffset + ClientSize.Height)
                {
                    _scrollOffset = Math.Max(0, bottom - ClientSize.Height);
                }

                ClampScroll();
            }

            private void ClampScroll()
            {
                var cardHeight = 72;
                var spacing = 6;
                var stride = cardHeight + spacing;

                var contentHeight = _items.Count * stride - spacing;
                var max = Math.Max(0, contentHeight - ClientSize.Height);
                if (_scrollOffset < 0)
                {
                    _scrollOffset = 0;
                }
                else if (_scrollOffset > max)
                {
                    _scrollOffset = max;
                }
            }
        }

        private readonly GitHubAuthService _githubAuth;
        private readonly UserSettings _userSettings;
        private Panel _tabHeader = null!;
        private Button _btnTabGitHub = null!;
        private Button _btnTabFile = null!;
        private Panel _tabUnderline = null!;
        private Panel _contentHost = null!;
        private Panel _githubPanel = null!;
        private Panel _filePanel = null!;

        private MouseWheelRedirectFilter? _repoWheelFilter;
        
        // GitHub Tab Controls
        private Button _btnAuthGitHub = null!;
        private RepoCardListControl _lstRepositories = null!;
        private ComboBox _cboBranch = null!;
        private TextBox _txtServiceName = null!;

        private TextBox _txtGitLocalPath = null!;
        private Button _btnBrowseGitLocalPath = null!;

        // Startup "tab" controls (Command vs File)
        private Panel _startupHeader = null!;
        private Button _btnStartupCommandTab = null!;
        private Button _btnStartupFileTab = null!;
        private Panel _startupUnderline = null!;
        private Panel _startupCommandPanel = null!;
        private Panel _startupFilePanel = null!;

        private TextBox _txtStartupCommand = null!;
        private TextBox _txtRunFrom = null!;
        private Button _btnBrowseRunFrom = null!;

        private TextBox _txtStartupFile = null!;
        private Button _btnBrowseStartupFile = null!;

        private OctokitRepository? _selectedRepo;
        private string? _lastAutoServiceName;
        private bool _updatingServiceName;
        private bool _serviceNameEdited;
        
        // File Tab Controls
        private TextBox _txtExePath = null!;
        private Button _btnBrowseExe = null!;
        private TextBox _txtWorkingDir = null!;
        private Button _btnBrowseWorkingDir = null!;
        private TextBox _txtFileServiceName = null!;
        private TextBox _txtDescription = null!;
        private TextBox _txtArguments = null!;
        
        // Shared controls
        private Button _btnInstall = null!;
        private Button _btnCancel = null!;

        public ServiceConfiguration? Result { get; private set; }

        public InstallServiceForm()
        {
            _githubAuth = new GitHubAuthService();
            _userSettings = new UserSettings();
            
            // Restore saved GitHub token
            string? token = _userSettings.GetGitHubToken();
            if (!string.IsNullOrEmpty(token))
            {
                _githubAuth.RestoreToken(token);
            }
            
            InitializeComponent();
            InitializeUI();

            // Ensure the visual tab header always matches the visible content on first show
            Shown += (_, __) => BeginInvoke(new Action(() => SwitchTab(showGitHub: true)));
            
            // If already authenticated, load repositories
            if (_githubAuth.IsAuthenticated)
            {
                _ = LoadRepositoriesAfterRestore();
            }
        }
        
        private async Task LoadRepositoriesAfterRestore()
        {
            try
            {
                _btnAuthGitHub.Text = "✓ Authenticated";
                _btnAuthGitHub.BackColor = ThemeManager.GetSuccessGreen();
                _btnAuthGitHub.Enabled = false;
                await LoadRepositories();
            }
            catch
            {
                // If token is invalid, clear it
                _userSettings.ClearGitHubToken();
                _btnAuthGitHub.Text = "Sign in with GitHub";
                _btnAuthGitHub.Enabled = true;
            }
        }

        private void InitializeComponent()
        {
            Text = "Install New Service";
            Size = new Size(600, 500);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            Font = new Font("Segoe UI", 9F);
            BackColor = ThemeManager.GetBackgroundColor();
        }

        private void InitializeUI()
        {
            SuspendLayout();

            // Custom tab header (avoid native TabControl borders/background)
            _tabHeader = new Panel
            {
                Location = new Point(12, 12),
                Size = new Size(560, 44),
                BackColor = ThemeManager.GetBackgroundColor()
            };

            _btnTabGitHub = new Button
            {
                Text = "From GitHub",
                Location = new Point(0, 0),
                Size = new Size(140, 42),
                FlatStyle = FlatStyle.Flat,
                BackColor = ThemeManager.GetBackgroundColor(),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 10F, FontStyle.Regular)
            };
            _btnTabGitHub.FlatAppearance.BorderSize = 0;
            _btnTabGitHub.FlatAppearance.MouseOverBackColor = ThemeManager.GetBackgroundColor();
            _btnTabGitHub.FlatAppearance.MouseDownBackColor = ThemeManager.GetBackgroundColor();
            _btnTabGitHub.Click += (s, e) => SwitchTab(true);

            _btnTabFile = new Button
            {
                Text = "From File",
                Location = new Point(140, 0),
                Size = new Size(120, 42),
                FlatStyle = FlatStyle.Flat,
                BackColor = ThemeManager.GetBackgroundColor(),
                ForeColor = ThemeManager.GetSecondaryTextColor(),
                Font = new Font("Segoe UI", 10F, FontStyle.Regular)
            };
            _btnTabFile.FlatAppearance.BorderSize = 0;
            _btnTabFile.FlatAppearance.MouseOverBackColor = ThemeManager.GetBackgroundColor();
            _btnTabFile.FlatAppearance.MouseDownBackColor = ThemeManager.GetBackgroundColor();
            _btnTabFile.Click += (s, e) => SwitchTab(false);

            _tabUnderline = new Panel
            {
                Location = new Point(_btnTabGitHub.Left, _tabHeader.Height - 2),
                Size = new Size(_btnTabGitHub.Width, 2),
                BackColor = Color.White
            };

            _tabHeader.Controls.Add(_btnTabGitHub);
            _tabHeader.Controls.Add(_btnTabFile);
            _tabHeader.Controls.Add(_tabUnderline);
            Controls.Add(_tabHeader);

            _contentHost = new Panel
            {
                Location = new Point(12, 60),
                Size = new Size(560, 342),
                BackColor = ThemeManager.GetBackgroundColor()
            };

            _githubPanel = new HiddenScrollPanel
            {
                Dock = DockStyle.Fill,
                BackColor = ThemeManager.GetBackgroundColor(),
                Padding = new Padding(15),
                AutoScroll = true
            };

            _filePanel = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = ThemeManager.GetBackgroundColor(),
                Padding = new Padding(15),
                Visible = false
            };

            InitializeGitHubTab(_githubPanel);
            InitializeFileTab(_filePanel);

            _contentHost.Controls.Add(_githubPanel);
            _contentHost.Controls.Add(_filePanel);
            Controls.Add(_contentHost);

            // Bottom buttons
            _btnInstall = new Button
            {
                Text = "Install",
                Location = new Point(390, 415),
                Size = new Size(90, 32),
                DialogResult = DialogResult.None,
                Enabled = false,
                BackColor = ThemeManager.GetAccentBlue(),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat
            };
            _btnInstall.FlatAppearance.BorderSize = 0;
            _btnInstall.Click += BtnInstall_Click;

            _btnCancel = new Button
            {
                Text = "Cancel",
                Location = new Point(485, 415),
                Size = new Size(90, 32),
                DialogResult = DialogResult.Cancel,
                BackColor = ThemeManager.GetSurfaceColor(),
                ForeColor = ThemeManager.GetPrimaryTextColor(),
                FlatStyle = FlatStyle.Flat
            };
            _btnCancel.FlatAppearance.BorderColor = ThemeManager.GetBorderColor();
            _btnCancel.FlatAppearance.BorderSize = 1;

            Controls.Add(_btnInstall);
            Controls.Add(_btnCancel);
            AcceptButton = _btnInstall;
            CancelButton = _btnCancel;

            // Apply theme to all controls
            ThemeManager.ApplyTheme(this);
            ApplyInstallFormStyling();

            // Ensure we start on the GitHub tab with matching header styling
            SwitchTab(showGitHub: true);

            SetupKeyboardNavigation();
            
            ResumeLayout();
        }

        private void SetupKeyboardNavigation()
        {
            _keyboardNav?.Dispose();
            _keyboardNav = new KeyboardNavigationManager(this);

            bool isGitHubTab() => _githubPanel != null && _githubPanel.Visible;
            bool isFileTab() => _filePanel != null && _filePanel.Visible;

            _keyboardNav.Register(
                getFocusControl: () => isGitHubTab() ? _btnTabGitHub : _btnTabFile,
                hoverAnchors: new Control[] { _btnTabGitHub, _btnTabFile, _tabHeader },
                handleArrow: key =>
                {
                    if (key != Keys.Left && key != Keys.Right)
                    {
                        return false;
                    }

                    SwitchTab(showGitHub: key == Keys.Left);
                    try { (key == Keys.Left ? _btnTabGitHub : _btnTabFile).Focus(); } catch { }
                    return true;
                },
                handleEnter: () =>
                {
                    if (_btnTabGitHub.Focused)
                    {
                        SwitchTab(showGitHub: true);
                        return true;
                    }

                    if (_btnTabFile.Focused)
                    {
                        SwitchTab(showGitHub: false);
                        return true;
                    }

                    // If focus is on the header background, re-affirm the current tab.
                    SwitchTab(showGitHub: isGitHubTab());
                    return true;
                });

            _keyboardNav.Register(
                _btnAuthGitHub,
                isActive: () => isGitHubTab(),
                hoverAnchors: _btnAuthGitHub);

            _keyboardNav.Register(
                _lstRepositories,
                isActive: () => isGitHubTab(),
                handleArrow: key =>
                {
                    _lstRepositories.Focus();
                    return _lstRepositories.HandleNavigationKey(key);
                },
                lockOnFocus: true,
                unlockOnEnter: true,
                hoverAnchors: _lstRepositories);

            _keyboardNav.Register(
                _cboBranch,
                isActive: () => isGitHubTab(),
                lockOnFocus: true,
                hoverAnchors: _cboBranch);

            _keyboardNav.Register(
                _txtGitLocalPath,
                isActive: () => isGitHubTab(),
                lockOnFocus: true,
                hoverAnchors: _txtGitLocalPath);

            _keyboardNav.Register(
                _btnBrowseGitLocalPath,
                isActive: () => isGitHubTab(),
                hoverAnchors: _btnBrowseGitLocalPath);

            _keyboardNav.Register(
                getFocusControl: () => (_startupCommandPanel != null && _startupCommandPanel.Visible)
                    ? _btnStartupCommandTab
                    : _btnStartupFileTab,
                hoverAnchors: new Control[] { _startupHeader, _btnStartupCommandTab, _btnStartupFileTab },
                isActive: () => isGitHubTab(),
                handleArrow: key =>
                {
                    if (key != Keys.Left && key != Keys.Right)
                    {
                        return false;
                    }

                    SwitchStartupMode(showCommand: key == Keys.Left);
                    try { (key == Keys.Left ? _btnStartupCommandTab : _btnStartupFileTab).Focus(); } catch { }
                    return true;
                },
                handleEnter: () =>
                {
                    if (_btnStartupCommandTab.Focused)
                    {
                        SwitchStartupMode(showCommand: true);
                        _btnStartupCommandTab.Focus();
                        return true;
                    }

                    if (_btnStartupFileTab.Focused)
                    {
                        SwitchStartupMode(showCommand: false);
                        _btnStartupFileTab.Focus();
                        return true;
                    }

                    // If focus is on the header background, re-affirm the current mode.
                    SwitchStartupMode(showCommand: _startupCommandPanel != null && _startupCommandPanel.Visible);
                    return true;
                });

            _keyboardNav.Register(
                getFocusControl: () =>
                {
                    if (_startupCommandPanel != null && _startupCommandPanel.Visible)
                    {
                        return _txtStartupCommand;
                    }

                    return _btnBrowseStartupFile;
                },
                hoverAnchors: new Control[] { _startupCommandPanel, _startupFilePanel, _txtStartupCommand, _txtRunFrom, _btnBrowseRunFrom, _txtStartupFile, _btnBrowseStartupFile },
                isActive: () => isGitHubTab(),
                lockOnFocus: true,
                unlockOnEnter: true);

            _keyboardNav.Register(
                _txtServiceName,
                isActive: () => isGitHubTab(),
                lockOnFocus: true,
                hoverAnchors: _txtServiceName);

            _keyboardNav.Register(
                _txtExePath,
                isActive: () => isFileTab(),
                lockOnFocus: true,
                hoverAnchors: _txtExePath);
            _keyboardNav.Register(
                _btnBrowseExe,
                isActive: () => isFileTab(),
                hoverAnchors: _btnBrowseExe);
            _keyboardNav.Register(
                _txtWorkingDir,
                isActive: () => isFileTab(),
                lockOnFocus: true,
                hoverAnchors: _txtWorkingDir);
            _keyboardNav.Register(
                _btnBrowseWorkingDir,
                isActive: () => isFileTab(),
                hoverAnchors: _btnBrowseWorkingDir);
            _keyboardNav.Register(
                _txtArguments,
                isActive: () => isFileTab(),
                lockOnFocus: true,
                hoverAnchors: _txtArguments);
            _keyboardNav.Register(
                _txtFileServiceName,
                isActive: () => isFileTab(),
                lockOnFocus: true,
                hoverAnchors: _txtFileServiceName);
            _keyboardNav.Register(
                _txtDescription,
                isActive: () => isFileTab(),
                lockOnFocus: true,
                hoverAnchors: _txtDescription);

            _keyboardNav.Register(
                getFocusControl: () => (_btnInstall != null && _btnInstall.Enabled) ? _btnInstall : _btnCancel,
                hoverAnchors: new Control[] { _btnInstall, _btnCancel },
                handleArrow: key =>
                {
                    if (key != Keys.Left && key != Keys.Right)
                    {
                        return false;
                    }

                    if (_btnInstall.Focused)
                    {
                        _btnCancel.Focus();
                    }
                    else
                    {
                        (_btnInstall.Enabled ? _btnInstall : _btnCancel).Focus();
                    }
                    return true;
                });
        }

        private void ApplyInstallFormStyling()
        {
            // Keep the custom tabs and content area fully background-matched (no borders)
            _tabHeader.BackColor = ThemeManager.GetBackgroundColor();
            _contentHost.BackColor = ThemeManager.GetBackgroundColor();
            _githubPanel.BackColor = ThemeManager.GetBackgroundColor();
            _filePanel.BackColor = ThemeManager.GetBackgroundColor();

            // Default to GitHub tab visible
            _githubPanel.Visible = true;
            _filePanel.Visible = false;

            _btnTabGitHub.BackColor = ThemeManager.GetBackgroundColor();
            _btnTabFile.BackColor = ThemeManager.GetBackgroundColor();
            _btnTabGitHub.FlatAppearance.MouseOverBackColor = ThemeManager.GetBackgroundColor();
            _btnTabGitHub.FlatAppearance.MouseDownBackColor = ThemeManager.GetBackgroundColor();
            _btnTabFile.FlatAppearance.MouseOverBackColor = ThemeManager.GetBackgroundColor();
            _btnTabFile.FlatAppearance.MouseDownBackColor = ThemeManager.GetBackgroundColor();

            _tabUnderline.BackColor = ThemeManager.CurrentTheme == AppTheme.Dark ? Color.White : Color.Black;
            UpdateTabHeaderStyles();

            // Make secondary buttons borderless and consistent
            foreach (var button in Controls.OfType<Control>().SelectMany(GetAllControls).OfType<Button>())
            {
                button.FlatStyle = FlatStyle.Flat;
                button.FlatAppearance.BorderSize = 0;

                var hoverColor = ThemeManager.GetHoverBackground();
                if (button == _btnInstall || button == _btnAuthGitHub)
                {
                    // Keep primary buttons consistent on hover/press
                    hoverColor = button.BackColor;
                }

                button.FlatAppearance.MouseOverBackColor = hoverColor;
                button.FlatAppearance.MouseDownBackColor = hoverColor;
            }

            // Keep primary call-to-action buttons readable
            _btnInstall.BackColor = ThemeManager.GetAccentBlue();
            _btnInstall.ForeColor = Color.White;
            _btnAuthGitHub.BackColor = _btnAuthGitHub.Enabled ? ThemeManager.GetAccentBlue() : _btnAuthGitHub.BackColor;
            _btnAuthGitHub.ForeColor = Color.White;

            // Secondary action blends with background
            _btnCancel.BackColor = ThemeManager.GetBackgroundColor();
            _btnCancel.ForeColor = ThemeManager.GetPrimaryTextColor();
        }

        private static System.Collections.Generic.IEnumerable<Control> GetAllControls(Control root)
        {
            foreach (Control child in root.Controls)
            {
                yield return child;
                foreach (var grandChild in GetAllControls(child))
                {
                    yield return grandChild;
                }
            }
        }

        private void SwitchTab(bool showGitHub)
        {
            _githubPanel.Visible = showGitHub;
            _filePanel.Visible = !showGitHub;
            UpdateTabHeaderStyles();

            if (showGitHub)
            {
                ValidateGitHubForm();
            }
            else
            {
                ValidateFileForm();
            }
        }

        private void UpdateTabHeaderStyles()
        {
            // Be defensive: if something toggles visibility out-of-order during initialization,
            // prefer GitHub as the default selected state.
            var isGitHub = _githubPanel.Visible && !_filePanel.Visible;
            if (_githubPanel.Visible == _filePanel.Visible)
            {
                isGitHub = true;
            }

            var selectedTextColor = ThemeManager.CurrentTheme == AppTheme.Dark ? Color.White : Color.Black;

            // Requested: selected tab white text + white bottom line, nothing else.
            _btnTabGitHub.ForeColor = isGitHub ? selectedTextColor : ThemeManager.GetSecondaryTextColor();
            _btnTabFile.ForeColor = !isGitHub ? selectedTextColor : ThemeManager.GetSecondaryTextColor();

            var selectedButton = isGitHub ? _btnTabGitHub : _btnTabFile;
            _tabUnderline.Location = new Point(selectedButton.Left, _tabHeader.Height - 2);
            _tabUnderline.Width = selectedButton.Width;
        }

        private void InitializeGitHubTab(Control tab)
        {
            tab.Padding = new Padding(15);
            
            int y = 20;

            // GitHub Auth Button
            var lblGitHub = new WinFormsLabel
            {
                Text = "1. Authenticate with GitHub",
                Location = new Point(20, y),
                Size = new Size(500, 20),
                Font = new Font("Segoe UI", 10F, FontStyle.Bold),
                ForeColor = ThemeManager.GetPrimaryTextColor()
            };
            tab.Controls.Add(lblGitHub);
            y += 30;

            _btnAuthGitHub = new Button
            {
                Text = "Sign in with GitHub",
                Location = new Point(20, y),
                Size = new Size(200, 35),
                BackColor = ThemeManager.GetAccentBlue(),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat
            };
            _btnAuthGitHub.FlatAppearance.BorderSize = 0;
            _btnAuthGitHub.Click += async (s, e) => await AuthenticateGitHub();
            tab.Controls.Add(_btnAuthGitHub);
            y += 55;

            // Repositories (scroll + click)
            var lblRepo = new WinFormsLabel
            {
                Text = "Repositories",
                Location = new Point(20, y),
                Size = new Size(500, 20),
                Font = new Font("Segoe UI", 10F, FontStyle.Bold),
                ForeColor = ThemeManager.GetPrimaryTextColor()
            };
            tab.Controls.Add(lblRepo);
            y += 30;

            _lstRepositories = new RepoCardListControl
            {
                Location = new Point(20, y),
                Size = new Size(500, 140),
                Enabled = false,
                BackColor = ThemeManager.GetSurfaceColor(),
                ForeColor = ThemeManager.GetPrimaryTextColor()
            };

            _lstRepositories.SelectedRepoChanged += RepoList_SelectedRepoChanged;
            tab.Controls.Add(_lstRepositories);

            // Bulletproof mousewheel scrolling: redirect wheel messages to the repo list
            // whenever the cursor is over it.
            _repoWheelFilter ??= new MouseWheelRedirectFilter(_lstRepositories);
            System.Windows.Forms.Application.AddMessageFilter(_repoWheelFilter);
            y += 155;

            // Branch
            var lblBranch = new WinFormsLabel
            {
                Text = "Branch",
                Location = new Point(20, y),
                Size = new Size(500, 20),
                Font = new Font("Segoe UI", 10F, FontStyle.Bold),
                ForeColor = ThemeManager.GetPrimaryTextColor()
            };
            tab.Controls.Add(lblBranch);
            y += 30;

            _cboBranch = new ComboBox
            {
                Location = new Point(20, y),
                Size = new Size(250, 25),
                DropDownStyle = ComboBoxStyle.DropDownList,
                Enabled = false,
                BackColor = ThemeManager.GetSurfaceColor(),
                ForeColor = ThemeManager.GetPrimaryTextColor(),
                FlatStyle = FlatStyle.Flat
            };
            _cboBranch.SelectedIndexChanged += (s, e) => ValidateGitHubForm();
            tab.Controls.Add(_cboBranch);
            y += 40;

            // Destination Folder
            var lblLocal = new WinFormsLabel
            {
                Text = "Destination Folder",
                Location = new Point(20, y),
                Size = new Size(500, 20),
                Font = new Font("Segoe UI", 10F, FontStyle.Bold),
                ForeColor = ThemeManager.GetPrimaryTextColor()
            };
            tab.Controls.Add(lblLocal);
            y += 30;

            _txtGitLocalPath = new TextBox
            {
                Location = new Point(20, y),
                Size = new Size(400, 25),
                BackColor = ThemeManager.GetSurfaceColor(),
                ForeColor = ThemeManager.GetPrimaryTextColor(),
                BorderStyle = BorderStyle.FixedSingle
            };
            _txtGitLocalPath.TextChanged += (s, e) => ValidateGitHubForm();
            tab.Controls.Add(_txtGitLocalPath);

            _btnBrowseGitLocalPath = new Button
            {
                Text = "Browse...",
                Location = new Point(430, y - 2),
                Size = new Size(90, 29),
                BackColor = ThemeManager.GetSurfaceColor(),
                ForeColor = ThemeManager.GetPrimaryTextColor(),
                FlatStyle = FlatStyle.Flat
            };
            _btnBrowseGitLocalPath.FlatAppearance.BorderColor = ThemeManager.GetBorderColor();
            _btnBrowseGitLocalPath.FlatAppearance.BorderSize = 1;
            _btnBrowseGitLocalPath.Click += BtnBrowseGitLocalPath_Click;
            tab.Controls.Add(_btnBrowseGitLocalPath);
            y += 40;

            // Startup
            var lblStartup = new WinFormsLabel
            {
                Text = "Startup",
                Location = new Point(20, y),
                Size = new Size(500, 20),
                Font = new Font("Segoe UI", 10F, FontStyle.Bold),
                ForeColor = ThemeManager.GetPrimaryTextColor()
            };
            tab.Controls.Add(lblStartup);
            y += 28;

            // Startup tabs (Command vs File)
            _startupHeader = new Panel
            {
                Location = new Point(20, y),
                Size = new Size(500, 32),
                BackColor = ThemeManager.GetBackgroundColor()
            };

            _btnStartupCommandTab = new Button
            {
                Text = "Command",
                Location = new Point(0, 0),
                Size = new Size(140, 30),
                FlatStyle = FlatStyle.Flat,
                BackColor = ThemeManager.GetBackgroundColor(),
                ForeColor = ThemeManager.CurrentTheme == AppTheme.Dark ? Color.White : Color.Black,
                Font = new Font("Segoe UI", 10F, FontStyle.Regular)
            };
            _btnStartupCommandTab.FlatAppearance.BorderSize = 0;
            _btnStartupCommandTab.FlatAppearance.MouseOverBackColor = ThemeManager.GetBackgroundColor();
            _btnStartupCommandTab.FlatAppearance.MouseDownBackColor = ThemeManager.GetBackgroundColor();
            _btnStartupCommandTab.Click += (_, __) => SwitchStartupMode(showCommand: true);

            _btnStartupFileTab = new Button
            {
                Text = "File",
                Location = new Point(140, 0),
                Size = new Size(120, 30),
                FlatStyle = FlatStyle.Flat,
                BackColor = ThemeManager.GetBackgroundColor(),
                ForeColor = ThemeManager.GetSecondaryTextColor(),
                Font = new Font("Segoe UI", 10F, FontStyle.Regular)
            };
            _btnStartupFileTab.FlatAppearance.BorderSize = 0;
            _btnStartupFileTab.FlatAppearance.MouseOverBackColor = ThemeManager.GetBackgroundColor();
            _btnStartupFileTab.FlatAppearance.MouseDownBackColor = ThemeManager.GetBackgroundColor();
            _btnStartupFileTab.Click += (_, __) => SwitchStartupMode(showCommand: false);

            _startupUnderline = new Panel
            {
                Location = new Point(_btnStartupCommandTab.Left, _startupHeader.Height - 2),
                Size = new Size(_btnStartupCommandTab.Width, 2),
                BackColor = ThemeManager.CurrentTheme == AppTheme.Dark ? Color.White : Color.Black
            };

            _startupHeader.Controls.Add(_btnStartupCommandTab);
            _startupHeader.Controls.Add(_btnStartupFileTab);
            _startupHeader.Controls.Add(_startupUnderline);
            tab.Controls.Add(_startupHeader);
            y += 36;

            _startupCommandPanel = new Panel
            {
                Location = new Point(20, y),
                Size = new Size(500, 120),
                BackColor = ThemeManager.GetBackgroundColor()
            };

            var lblCmd = new WinFormsLabel
            {
                Text = "Command to run",
                Location = new Point(0, 0),
                Size = new Size(200, 18),
                ForeColor = ThemeManager.GetSecondaryTextColor()
            };
            _startupCommandPanel.Controls.Add(lblCmd);

            _txtStartupCommand = new TextBox
            {
                Location = new Point(0, 20),
                Size = new Size(500, 25),
                BackColor = ThemeManager.GetSurfaceColor(),
                ForeColor = ThemeManager.GetPrimaryTextColor(),
                BorderStyle = BorderStyle.FixedSingle
            };
            _txtStartupCommand.TextChanged += (s, e) => ValidateGitHubForm();
            _startupCommandPanel.Controls.Add(_txtStartupCommand);

            var lblRunFrom = new WinFormsLabel
            {
                Text = "Run from (inside repo)",
                Location = new Point(0, 55),
                Size = new Size(200, 18),
                ForeColor = ThemeManager.GetSecondaryTextColor()
            };
            _startupCommandPanel.Controls.Add(lblRunFrom);

            _txtRunFrom = new TextBox
            {
                Location = new Point(0, 75),
                Size = new Size(400, 25),
                BackColor = ThemeManager.GetSurfaceColor(),
                ForeColor = ThemeManager.GetPrimaryTextColor(),
                BorderStyle = BorderStyle.FixedSingle
            };
            _txtRunFrom.TextChanged += (s, e) => ValidateGitHubForm();
            _startupCommandPanel.Controls.Add(_txtRunFrom);

            _btnBrowseRunFrom = new Button
            {
                Text = "Browse...",
                Location = new Point(410, 73),
                Size = new Size(90, 29),
                BackColor = ThemeManager.GetSurfaceColor(),
                ForeColor = ThemeManager.GetPrimaryTextColor(),
                FlatStyle = FlatStyle.Flat
            };
            _btnBrowseRunFrom.FlatAppearance.BorderColor = ThemeManager.GetBorderColor();
            _btnBrowseRunFrom.FlatAppearance.BorderSize = 1;
            _btnBrowseRunFrom.Click += async (s, e) => await BrowseRunFromAsync();
            _startupCommandPanel.Controls.Add(_btnBrowseRunFrom);

            tab.Controls.Add(_startupCommandPanel);

            _startupFilePanel = new Panel
            {
                Location = new Point(20, y),
                Size = new Size(500, 80),
                BackColor = ThemeManager.GetBackgroundColor(),
                Visible = false
            };

            var lblFile = new WinFormsLabel
            {
                Text = "Startup file (pick any file in repo)",
                Location = new Point(0, 0),
                Size = new Size(260, 18),
                ForeColor = ThemeManager.GetSecondaryTextColor()
            };
            _startupFilePanel.Controls.Add(lblFile);

            _txtStartupFile = new TextBox
            {
                Location = new Point(0, 20),
                Size = new Size(400, 25),
                BackColor = ThemeManager.GetSurfaceColor(),
                ForeColor = ThemeManager.GetPrimaryTextColor(),
                BorderStyle = BorderStyle.FixedSingle,
                ReadOnly = true
            };
            _txtStartupFile.TextChanged += (s, e) => ValidateGitHubForm();
            _startupFilePanel.Controls.Add(_txtStartupFile);

            _btnBrowseStartupFile = new Button
            {
                Text = "Pick...",
                Location = new Point(410, 18),
                Size = new Size(90, 29),
                BackColor = ThemeManager.GetSurfaceColor(),
                ForeColor = ThemeManager.GetPrimaryTextColor(),
                FlatStyle = FlatStyle.Flat
            };
            _btnBrowseStartupFile.FlatAppearance.BorderColor = ThemeManager.GetBorderColor();
            _btnBrowseStartupFile.FlatAppearance.BorderSize = 1;
            _btnBrowseStartupFile.Click += async (s, e) => await PickStartupFileAsync();
            _startupFilePanel.Controls.Add(_btnBrowseStartupFile);

            tab.Controls.Add(_startupFilePanel);

            // Keep layout spacing for the larger of the two panels
            y += 130;

            // Service Name
            var lblServiceName = new WinFormsLabel
            {
                Text = "Service Name",
                Location = new Point(20, y),
                Size = new Size(500, 20),
                Font = new Font("Segoe UI", 10F, FontStyle.Bold),
                ForeColor = ThemeManager.GetPrimaryTextColor()
            };
            tab.Controls.Add(lblServiceName);
            y += 30;

            _txtServiceName = new TextBox
            {
                Location = new Point(20, y),
                Size = new Size(300, 25),
                BackColor = ThemeManager.GetSurfaceColor(),
                ForeColor = ThemeManager.GetPrimaryTextColor(),
                BorderStyle = BorderStyle.FixedSingle
            };
            _txtServiceName.TextChanged += (s, e) =>
            {
                if (!_updatingServiceName)
                {
                    _serviceNameEdited = true;
                }
                ValidateGitHubForm();
            };
            tab.Controls.Add(_txtServiceName);

            // Default to Command startup mode (File entry point is available via the File tab).
            SwitchStartupMode(showCommand: true);
        }

        private void InitializeFileTab(Control tab)
        {
            tab.Padding = new Padding(15);
            
            int y = 20;

            // Executable Path
            var lblExe = new WinFormsLabel
            {
                Text = "Executable Path:",
                Location = new Point(20, y),
                Size = new Size(150, 20),
                Font = new Font("Segoe UI", 9.5F, FontStyle.Bold),
                ForeColor = ThemeManager.GetPrimaryTextColor()
            };
            tab.Controls.Add(lblExe);
            y += 25;

            _txtExePath = new TextBox
            {
                Location = new Point(20, y),
                Size = new Size(400, 25),
                BackColor = ThemeManager.GetSurfaceColor(),
                ForeColor = ThemeManager.GetPrimaryTextColor(),
                BorderStyle = BorderStyle.FixedSingle
            };
            _txtExePath.TextChanged += (s, e) => ValidateFileForm();
            tab.Controls.Add(_txtExePath);

            _btnBrowseExe = new Button
            {
                Text = "Browse...",
                Location = new Point(430, y - 2),
                Size = new Size(90, 29),
                BackColor = ThemeManager.GetSurfaceColor(),
                ForeColor = ThemeManager.GetPrimaryTextColor(),
                FlatStyle = FlatStyle.Flat
            };
            _btnBrowseExe.FlatAppearance.BorderColor = ThemeManager.GetBorderColor();
            _btnBrowseExe.FlatAppearance.BorderSize = 1;
            _btnBrowseExe.Click += BtnBrowseExe_Click;
            tab.Controls.Add(_btnBrowseExe);
            y += 40;

            // Working Directory
            var lblWorkDir = new WinFormsLabel
            {
                Text = "Working Directory:",
                Location = new Point(20, y),
                Size = new Size(150, 20),
                Font = new Font("Segoe UI", 9.5F, FontStyle.Bold),
                ForeColor = ThemeManager.GetPrimaryTextColor()
            };
            tab.Controls.Add(lblWorkDir);
            y += 25;

            _txtWorkingDir = new TextBox
            {
                Location = new Point(20, y),
                Size = new Size(400, 25),
                BackColor = ThemeManager.GetSurfaceColor(),
                ForeColor = ThemeManager.GetPrimaryTextColor(),
                BorderStyle = BorderStyle.FixedSingle
            };
            tab.Controls.Add(_txtWorkingDir);

            _btnBrowseWorkingDir = new Button
            {
                Text = "Browse...",
                Location = new Point(430, y - 2),
                Size = new Size(90, 29),
                BackColor = ThemeManager.GetSurfaceColor(),
                ForeColor = ThemeManager.GetPrimaryTextColor(),
                FlatStyle = FlatStyle.Flat
            };
            _btnBrowseWorkingDir.FlatAppearance.BorderColor = ThemeManager.GetBorderColor();
            _btnBrowseWorkingDir.FlatAppearance.BorderSize = 1;
            _btnBrowseWorkingDir.Click += BtnBrowseWorkingDir_Click;
            tab.Controls.Add(_btnBrowseWorkingDir);
            y += 40;

            // Arguments
            var lblArgs = new WinFormsLabel
            {
                Text = "Arguments (optional):",
                Location = new Point(20, y),
                Size = new Size(150, 20),
                Font = new Font("Segoe UI", 9.5F, FontStyle.Bold),
                ForeColor = ThemeManager.GetPrimaryTextColor()
            };
            tab.Controls.Add(lblArgs);
            y += 25;

            _txtArguments = new TextBox
            {
                Location = new Point(20, y),
                Size = new Size(500, 25),
                BackColor = ThemeManager.GetSurfaceColor(),
                ForeColor = ThemeManager.GetPrimaryTextColor(),
                BorderStyle = BorderStyle.FixedSingle
            };
            tab.Controls.Add(_txtArguments);
            y += 40;

            // Service Name
            var lblServiceName = new WinFormsLabel
            {
                Text = "Service Name:",
                Location = new Point(20, y),
                Size = new Size(150, 20),
                Font = new Font("Segoe UI", 9.5F, FontStyle.Bold),
                ForeColor = ThemeManager.GetPrimaryTextColor()
            };
            tab.Controls.Add(lblServiceName);
            y += 25;

            _txtFileServiceName = new TextBox
            {
                Location = new Point(20, y),
                Size = new Size(300, 25),
                BackColor = ThemeManager.GetSurfaceColor(),
                ForeColor = ThemeManager.GetPrimaryTextColor(),
                BorderStyle = BorderStyle.FixedSingle
            };
            _txtFileServiceName.TextChanged += (s, e) => ValidateFileForm();
            tab.Controls.Add(_txtFileServiceName);
            y += 40;

            // Description
            var lblDesc = new WinFormsLabel
            {
                Text = "Description (optional):",
                Location = new Point(20, y),
                Size = new Size(150, 20),
                Font = new Font("Segoe UI", 9.5F, FontStyle.Bold),
                ForeColor = ThemeManager.GetPrimaryTextColor()
            };
            tab.Controls.Add(lblDesc);
            y += 25;

            _txtDescription = new TextBox
            {
                Location = new Point(20, y),
                Size = new Size(500, 25),
                BackColor = ThemeManager.GetSurfaceColor(),
                ForeColor = ThemeManager.GetPrimaryTextColor(),
                BorderStyle = BorderStyle.FixedSingle
            };
            tab.Controls.Add(_txtDescription);
        }

        private async Task AuthenticateGitHub()
        {
            _btnAuthGitHub.Enabled = false;
            _btnAuthGitHub.Text = "Authenticating...";
            
            try
            {
                if (await _githubAuth.AuthenticateAsync())
                {
                    // Save the token
                    _userSettings.SetGitHubToken(_githubAuth.AccessToken);
                    
                    _btnAuthGitHub.Text = "✓ Authenticated";
                    _btnAuthGitHub.BackColor = ThemeManager.GetSuccessGreen();
                    await LoadRepositories();
                }
                else
                {
                    _btnAuthGitHub.Text = "Sign in with GitHub";
                    _btnAuthGitHub.Enabled = true;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Authentication failed: {ex.Message}", "Error", 
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                _btnAuthGitHub.Text = "Sign in with GitHub";
                _btnAuthGitHub.Enabled = true;
            }
        }

        private async Task LoadRepositories()
        {
            try
            {
                var repos = await _githubAuth.Client!.Repository.GetAllForCurrent();
                var sortedRepos = repos.OrderByDescending(r => r.UpdatedAt).ToList();

                _selectedRepo = null;
                _lastAutoServiceName = null;

                _lstRepositories.SetRepositories(sortedRepos);
                _lstRepositories.Enabled = true;

                // Do not auto-select the first item; selection should come from
                // user interaction (mouse/keyboard).
                _cboBranch.Enabled = false;
                _cboBranch.Items.Clear();
                ValidateGitHubForm();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to load repositories: {ex.Message}", "Error", 
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private async void RepoList_SelectedRepoChanged(object? sender, EventArgs e)
        {
            var repo = _lstRepositories.SelectedRepo;
            if (repo == null)
            {
                _selectedRepo = null;
                _cboBranch.Enabled = false;
                _cboBranch.Items.Clear();
                ValidateGitHubForm();
                return;
            }

            _selectedRepo = repo;
            await LoadBranches(repo);

            // Default service name should be the repo name (unless user manually edited)
            var currentName = _txtServiceName.Text?.Trim() ?? string.Empty;
            var shouldAutoSet = !_serviceNameEdited || string.IsNullOrWhiteSpace(currentName) ||
                                (!string.IsNullOrWhiteSpace(_lastAutoServiceName) &&
                                 string.Equals(currentName, _lastAutoServiceName, StringComparison.OrdinalIgnoreCase));

            if (shouldAutoSet)
            {
                _updatingServiceName = true;
                _txtServiceName.Text = repo.Name;
                _updatingServiceName = false;
                _lastAutoServiceName = repo.Name;
                _serviceNameEdited = false;
            }

            if (string.IsNullOrWhiteSpace(_txtGitLocalPath.Text))
            {
                var suggestedPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "source",
                    "repos",
                    repo.Name
                );
                _txtGitLocalPath.Text = suggestedPath;
            }

            if (string.IsNullOrWhiteSpace(_txtRunFrom.Text))
            {
                _txtRunFrom.Text = _txtGitLocalPath.Text.Trim();
            }

            ValidateGitHubForm();
        }

        private async Task LoadBranches(OctokitRepository repo)
        {
            try
            {
                _cboBranch.Items.Clear();
                _cboBranch.Items.Add("Loading...");
                _cboBranch.SelectedIndex = 0;
                _cboBranch.Enabled = false;

                var branches = await _githubAuth.Client!.Repository.Branch.GetAll(repo.Id);

                _cboBranch.Items.Clear();
                foreach (var branch in branches)
                {
                    _cboBranch.Items.Add(branch);
                }

                _cboBranch.DisplayMember = "Name";
                _cboBranch.Enabled = true;

                // Select default branch
                var defaultBranch = branches.FirstOrDefault(b => b.Name == repo.DefaultBranch);
                if (defaultBranch != null)
                {
                    _cboBranch.SelectedItem = defaultBranch;
                }
                else if (_cboBranch.Items.Count > 0)
                {
                    _cboBranch.SelectedIndex = 0;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to load branches: {ex.Message}", "Error", 
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }



        private void UpdateStartupModeUI()
        {
            UpdateStartupHeaderStyles();
            ValidateGitHubForm();
        }

        private void SwitchStartupMode(bool showCommand)
        {
            if (_startupCommandPanel == null || _startupFilePanel == null)
            {
                return;
            }

            // Keep both modes in the same visual slot.
            try
            {
                _startupFilePanel.Location = _startupCommandPanel.Location;
                _startupFilePanel.Width = _startupCommandPanel.Width;
            }
            catch
            {
                // ignore
            }

            _startupCommandPanel.Visible = showCommand;
            _startupFilePanel.Visible = !showCommand;

            // Ensure the newly selected panel is not hidden behind other controls.
            try
            {
                if (showCommand)
                {
                    _startupCommandPanel.BringToFront();
                }
                else
                {
                    _startupFilePanel.BringToFront();
                }

                _startupHeader?.BringToFront();
            }
            catch
            {
                // ignore
            }

            UpdateStartupModeUI();
        }

        private void UpdateStartupHeaderStyles()
        {
            if (_btnStartupCommandTab == null || _btnStartupFileTab == null || _startupUnderline == null)
            {
                return;
            }

            var isCommand = _startupCommandPanel != null && _startupCommandPanel.Visible;
            var selectedTextColor = ThemeManager.CurrentTheme == AppTheme.Dark ? Color.White : Color.Black;
            _btnStartupCommandTab.ForeColor = isCommand ? selectedTextColor : ThemeManager.GetSecondaryTextColor();
            _btnStartupFileTab.ForeColor = !isCommand ? selectedTextColor : ThemeManager.GetSecondaryTextColor();

            var selectedButton = isCommand ? _btnStartupCommandTab : _btnStartupFileTab;
            _startupUnderline.Location = new Point(selectedButton.Left, _startupHeader.Height - 2);
            _startupUnderline.Width = selectedButton.Width;
        }

        private void BtnBrowseExe_Click(object? sender, EventArgs e)
        {
            using var dialog = new OpenFileDialog
            {
                Filter = "Executable Files (*.exe)|*.exe|All Files (*.*)|*.*",
                Title = "Select Executable"
            };

            if (dialog.ShowDialog() == DialogResult.OK)
            {
                _txtExePath.Text = dialog.FileName;
                
                // Auto-fill working directory
                if (string.IsNullOrWhiteSpace(_txtWorkingDir.Text))
                {
                    _txtWorkingDir.Text = Path.GetDirectoryName(dialog.FileName);
                }
                
                // Auto-fill service name
                if (string.IsNullOrWhiteSpace(_txtFileServiceName.Text))
                {
                    _txtFileServiceName.Text = Path.GetFileNameWithoutExtension(dialog.FileName);
                }
            }
        }

        private void BtnBrowseWorkingDir_Click(object? sender, EventArgs e)
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = "Select Working Directory",
                ShowNewFolderButton = true
            };

            if (dialog.ShowDialog() == DialogResult.OK)
            {
                _txtWorkingDir.Text = dialog.SelectedPath;
            }
        }

        private void BtnBrowseGitLocalPath_Click(object? sender, EventArgs e)
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = "Select where to clone/pull the repository",
                ShowNewFolderButton = true
            };

            if (!string.IsNullOrWhiteSpace(_txtGitLocalPath.Text))
            {
                dialog.SelectedPath = _txtGitLocalPath.Text;
            }

            if (dialog.ShowDialog() != DialogResult.OK)
            {
                return;
            }

            var selectedPath = dialog.SelectedPath;
            if (_selectedRepo != null)
            {
                var lastSegment = new DirectoryInfo(selectedPath).Name;
                if (!string.Equals(lastSegment, _selectedRepo.Name, StringComparison.OrdinalIgnoreCase))
                {
                    selectedPath = Path.Combine(selectedPath, _selectedRepo.Name);
                }
            }

            _txtGitLocalPath.Text = selectedPath;
            if (string.IsNullOrWhiteSpace(_txtRunFrom.Text))
            {
                _txtRunFrom.Text = selectedPath;
            }
        }

        private async Task EnsureRepoClonedAsync(OctokitRepository repo, string branchName, string localPath)
        {
            var gitDir = Path.Combine(localPath, ".git");
            if (Directory.Exists(localPath) && Directory.Exists(gitDir))
            {
                _btnInstall.Text = "Updating...";
                await ExecuteGitAsync("fetch origin", localPath);
                await ExecuteGitAsync($"checkout {branchName}", localPath);
                await ExecuteGitAsync($"pull origin {branchName}", localPath);
                return;
            }

            if (Directory.Exists(localPath) && Directory.EnumerateFileSystemEntries(localPath).Any())
            {
                throw new InvalidOperationException(
                    $"Destination folder is not empty: {localPath}\n\nChoose an empty folder, or a folder that already contains a cloned repository.");
            }

            var parentDir = Path.GetDirectoryName(localPath);
            if (!string.IsNullOrWhiteSpace(parentDir) && !Directory.Exists(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            _btnInstall.Text = "Cloning...";
            await ExecuteGitAsync($"clone --branch {branchName} {repo.CloneUrl} \"{localPath}\"", Directory.GetCurrentDirectory());
        }

        private async Task PickStartupFileAsync()
        {
            if (!await EnsureRepoReadyForPreviewAsync())
            {
                return;
            }

            var localPath = _txtGitLocalPath.Text.Trim();
            using var dialog = new OpenFileDialog
            {
                Title = "Select startup file",
                InitialDirectory = localPath,
                Filter = "All Files (*.*)|*.*"
            };

            if (dialog.ShowDialog() == DialogResult.OK)
            {
                SwitchStartupMode(showCommand: false);
                _txtStartupFile.Text = dialog.FileName;
            }
        }

        private static (string ExecutablePath, string Arguments) BuildServiceCommandFromStartupFile(string startupFilePath)
        {
            var ext = Path.GetExtension(startupFilePath).ToLowerInvariant();
            switch (ext)
            {
                case ".exe":
                    return (startupFilePath, string.Empty);
                case ".dll":
                    return ("dotnet", $"\"{startupFilePath}\"");
                case ".ps1":
                    return ("powershell", $"-NoProfile -ExecutionPolicy Bypass -File \"{startupFilePath}\"");
                case ".bat":
                case ".cmd":
                    return ("cmd.exe", $"/c \"{startupFilePath}\"");
                case ".py":
                    return ("python", $"\"{startupFilePath}\"");
                case ".js":
                    return ("node", $"\"{startupFilePath}\"");
                case ".jar":
                    return ("java", $"-jar \"{startupFilePath}\"");
                default:
                    // Allow arbitrary files by deferring to cmd (useful for scripts with file associations)
                    return ("cmd.exe", $"/c \"{startupFilePath}\"");
            }
        }

        private async Task<bool> EnsureRepoReadyForPreviewAsync()
        {
            var branch = _cboBranch.SelectedItem as OctokitBranch;
            if (_selectedRepo == null || branch == null)
            {
                MessageBox.Show("Select a repository and branch first.", "Missing information",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }

            var localPath = _txtGitLocalPath.Text.Trim();
            if (string.IsNullOrWhiteSpace(localPath))
            {
                MessageBox.Show("Choose a destination folder first.", "Missing information",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }

            try
            {
                await EnsureRepoClonedAsync(_selectedRepo, branch.Name, localPath);
                if (string.IsNullOrWhiteSpace(_txtRunFrom.Text))
                {
                    _txtRunFrom.Text = localPath;
                }

                // If the user is in "command" mode and hasn't entered anything yet,
                // try to suggest a sensible default based on the repo contents.
                var commandMode = _startupCommandPanel != null && _startupCommandPanel.Visible;
                if (commandMode && string.IsNullOrWhiteSpace(_txtStartupCommand.Text))
                {
                    var suggested = SuggestStartupCommand(localPath);
                    if (!string.IsNullOrWhiteSpace(suggested))
                    {
                        _txtStartupCommand.Text = suggested;
                    }
                }
                return Directory.Exists(localPath);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to prepare repository: {ex.Message}", "Error",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        private static string? SuggestStartupCommand(string repoRoot)
        {
            try
            {
                if (!Directory.Exists(repoRoot))
                {
                    return null;
                }

                // .NET projects
                if (Directory.EnumerateFiles(repoRoot, "*.csproj", SearchOption.AllDirectories).Any() ||
                    Directory.EnumerateFiles(repoRoot, "*.fsproj", SearchOption.AllDirectories).Any() ||
                    Directory.EnumerateFiles(repoRoot, "*.vbproj", SearchOption.AllDirectories).Any())
                {
                    return "dotnet run -c Release";
                }

                // Node projects
                if (File.Exists(Path.Combine(repoRoot, "package.json")))
                {
                    return "npm start";
                }

                // Common bootstrap scripts
                var startBat = Path.Combine(repoRoot, "start.bat");
                if (File.Exists(startBat))
                {
                    return "start.bat";
                }

                var startCmd = Path.Combine(repoRoot, "start.cmd");
                if (File.Exists(startCmd))
                {
                    return "start.cmd";
                }
            }
            catch
            {
                // Ignore heuristic failures
            }

            return null;
        }

        private static string? SuggestPostPullCommand(string repoRoot)
        {
            try
            {
                if (!Directory.Exists(repoRoot))
                {
                    return null;
                }

                // Rust
                if (File.Exists(Path.Combine(repoRoot, "Cargo.toml")))
                {
                    return "cargo build --release";
                }

                // C/C++
                if (File.Exists(Path.Combine(repoRoot, "CMakeLists.txt")))
                {
                    return "cmake -S . -B build && cmake --build build --config Release";
                }

                // Java
                if (File.Exists(Path.Combine(repoRoot, "pom.xml")))
                {
                    return "mvn -DskipTests package";
                }

                if (File.Exists(Path.Combine(repoRoot, "gradlew.bat")) ||
                    File.Exists(Path.Combine(repoRoot, "gradlew")) ||
                    File.Exists(Path.Combine(repoRoot, "build.gradle")) ||
                    File.Exists(Path.Combine(repoRoot, "build.gradle.kts")))
                {
                    return File.Exists(Path.Combine(repoRoot, "gradlew.bat"))
                        ? "gradlew.bat build -x test"
                        : "gradle build -x test";
                }

                // .NET
                if (Directory.EnumerateFiles(repoRoot, "*.csproj", SearchOption.AllDirectories).Any() ||
                    Directory.EnumerateFiles(repoRoot, "*.fsproj", SearchOption.AllDirectories).Any() ||
                    Directory.EnumerateFiles(repoRoot, "*.vbproj", SearchOption.AllDirectories).Any())
                {
                    return "dotnet restore && dotnet build -c Release";
                }

                // Node
                if (File.Exists(Path.Combine(repoRoot, "package.json")))
                {
                    return File.Exists(Path.Combine(repoRoot, "package-lock.json"))
                        ? "npm ci"
                        : "npm install";
                }

                // Python
                if (File.Exists(Path.Combine(repoRoot, "requirements.txt")))
                {
                    return "python -m venv .venv && .venv\\Scripts\\python -m pip install -r requirements.txt";
                }
            }
            catch
            {
                // ignore
            }

            return null;
        }

        private async Task BrowseRunFromAsync()
        {
            if (!await EnsureRepoReadyForPreviewAsync())
            {
                return;
            }

            var repoRoot = _txtGitLocalPath.Text.Trim();
            using var dialog = new FolderBrowserDialog
            {
                Description = "Select a folder inside the repository",
                ShowNewFolderButton = false
            };

            if (Directory.Exists(repoRoot))
            {
                dialog.SelectedPath = repoRoot;
            }

            if (dialog.ShowDialog() != DialogResult.OK)
            {
                return;
            }

            if (!IsSubPathOf(dialog.SelectedPath, repoRoot))
            {
                MessageBox.Show("Selected folder must be inside the destination repository.", "Validation Error",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _txtRunFrom.Text = dialog.SelectedPath;
        }

        private static bool IsSubPathOf(string candidatePath, string basePath)
        {
            try
            {
                var candidateFull = Path.GetFullPath(candidatePath)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    + Path.DirectorySeparatorChar;
                var baseFull = Path.GetFullPath(basePath)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    + Path.DirectorySeparatorChar;
                return candidateFull.StartsWith(baseFull, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private Task ExecuteGitAsync(string arguments, string workingDirectory)
        {
            return Task.Run(() =>
            {
                using var process = new System.Diagnostics.Process
                {
                    StartInfo = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "git",
                        Arguments = arguments,
                        WorkingDirectory = workingDirectory,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    }
                };

                process.Start();
                var output = process.StandardOutput.ReadToEnd();
                var error = process.StandardError.ReadToEnd();
                process.WaitForExit();

                if (process.ExitCode != 0)
                {
                    throw new Exception(string.IsNullOrWhiteSpace(error) ? output : error);
                }
            });
        }

        private void ValidateGitHubForm()
        {
            // During InitializeUI we build the GitHub tab before the bottom buttons.
            // Be defensive to avoid NullReference in early initialization.
            if (_btnInstall == null)
            {
                return;
            }

            if (!_githubPanel.Visible)
            {
                return;
            }

            var basicsOk = _githubAuth.IsAuthenticated &&
                           _selectedRepo != null &&
                           _cboBranch.SelectedItem is OctokitBranch &&
                           !string.IsNullOrWhiteSpace(_txtServiceName.Text) &&
                           !string.IsNullOrWhiteSpace(_txtGitLocalPath.Text);

            if (!basicsOk)
            {
                _btnInstall.Enabled = false;
                return;
            }

            var commandMode = _startupCommandPanel != null && _startupCommandPanel.Visible;
            _btnInstall.Enabled = commandMode
                ? !string.IsNullOrWhiteSpace(_txtStartupCommand.Text)
                : !string.IsNullOrWhiteSpace(_txtStartupFile.Text);
        }

        private void ValidateFileForm()
        {
            if (_btnInstall == null)
            {
                return;
            }

            if (!_filePanel.Visible)
            {
                return;
            }

            _btnInstall.Enabled = !string.IsNullOrWhiteSpace(_txtExePath.Text) &&
                                  File.Exists(_txtExePath.Text) &&
                                  !string.IsNullOrWhiteSpace(_txtFileServiceName.Text);
        }

        private async void BtnInstall_Click(object? sender, EventArgs e)
        {
            if (_githubPanel.Visible) // GitHub
            {
                var branch = _cboBranch.SelectedItem as OctokitBranch;

                if (_selectedRepo != null && branch != null)
                {
                    var originalInstallText = _btnInstall.Text;
                    try
                    {
                        _btnInstall.Enabled = false;
                        _btnCancel.Enabled = false;
                        _btnInstall.Text = "Preparing...";

                        var localPath = _txtGitLocalPath.Text.Trim();
                        if (string.IsNullOrWhiteSpace(localPath))
                        {
                            MessageBox.Show("Please choose a destination folder.", "Validation Error",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            _btnInstall.Text = originalInstallText;
                            _btnCancel.Enabled = true;
                            ValidateGitHubForm();
                            return;
                        }

                        await EnsureRepoClonedAsync(_selectedRepo, branch.Name, localPath);

                        string exePath;
                        string args;
                        string workingDir;

                        var commandMode = _startupCommandPanel != null && _startupCommandPanel.Visible;
                        if (commandMode)
                        {
                            if (string.IsNullOrWhiteSpace(_txtStartupCommand.Text))
                            {
                                MessageBox.Show("Please enter a startup command.", "Validation Error",
                                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                                _btnInstall.Text = originalInstallText;
                                _btnCancel.Enabled = true;
                                ValidateGitHubForm();
                                return;
                            }

                            workingDir = string.IsNullOrWhiteSpace(_txtRunFrom.Text)
                                ? localPath
                                : _txtRunFrom.Text.Trim();

                            if (!IsSubPathOf(workingDir, localPath))
                            {
                                MessageBox.Show("Run from folder must be inside the destination repository.", "Validation Error",
                                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                                _btnInstall.Text = originalInstallText;
                                _btnCancel.Enabled = true;
                                ValidateGitHubForm();
                                return;
                            }

                            exePath = "cmd.exe";
                            args = $"/c {_txtStartupCommand.Text.Trim()}";
                        }
                        else
                        {
                            if (string.IsNullOrWhiteSpace(_txtStartupFile.Text) || !File.Exists(_txtStartupFile.Text))
                            {
                                await PickStartupFileAsync();
                            }

                            if (string.IsNullOrWhiteSpace(_txtStartupFile.Text) || !File.Exists(_txtStartupFile.Text))
                            {
                                MessageBox.Show("Please pick a startup file inside the cloned repository.", "Validation Error",
                                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                                _btnInstall.Text = originalInstallText;
                                _btnCancel.Enabled = true;
                                ValidateGitHubForm();
                                return;
                            }

                            (exePath, args) = BuildServiceCommandFromStartupFile(_txtStartupFile.Text);
                            workingDir = Path.GetDirectoryName(_txtStartupFile.Text) ?? localPath;
                        }

                        Result = new ServiceConfiguration
                        {
                            ServiceName = _txtServiceName.Text.Trim(),
                            DisplayName = _txtServiceName.Text.Trim(),
                            Description = $"Service for {_selectedRepo.FullName} ({branch.Name})",
                            ExecutablePath = exePath,
                            Arguments = args,
                            WorkingDirectory = workingDir,
                            GitMonitor = new GitMonitorConfig
                            {
                                Enabled = true,
                                RepositoryUrl = _selectedRepo.CloneUrl,
                                Branch = branch.Name,
                                LocalPath = localPath,
                                AutoUpdate = true,
                                CheckIntervalSeconds = 60,
                                PostPullCommand = SuggestPostPullCommand(localPath) ?? string.Empty
                            }
                        };

                        DialogResult = DialogResult.OK;
                        Close();
                        return;
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"GitHub install failed: {ex.Message}", "Error",
                            MessageBoxButtons.OK, MessageBoxIcon.Error);
                        _btnInstall.Text = originalInstallText;
                        _btnCancel.Enabled = true;
                        ValidateGitHubForm();
                        return;
                    }
                }

                return;
            }
            else // File
            {
                Result = new ServiceConfiguration
                {
                    ServiceName = _txtFileServiceName.Text.Trim(),
                    DisplayName = _txtFileServiceName.Text.Trim(),
                    Description = string.IsNullOrWhiteSpace(_txtDescription.Text) 
                        ? $"Service for {Path.GetFileName(_txtExePath.Text)}"
                        : _txtDescription.Text.Trim(),
                    ExecutablePath = _txtExePath.Text.Trim(),
                    WorkingDirectory = string.IsNullOrWhiteSpace(_txtWorkingDir.Text) 
                        ? Path.GetDirectoryName(_txtExePath.Text)
                        : _txtWorkingDir.Text.Trim(),
                    Arguments = _txtArguments.Text.Trim()
                };

                DialogResult = DialogResult.OK;
                Close();
                return;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _keyboardNav != null)
            {
                try
                {
                    _keyboardNav.Dispose();
                }
                catch
                {
                    // ignore
                }
                _keyboardNav = null;
            }

            if (disposing && _repoWheelFilter != null)
            {
                try
                {
                    System.Windows.Forms.Application.RemoveMessageFilter(_repoWheelFilter);
                }
                catch
                {
                    // ignore
                }
                _repoWheelFilter = null;
            }
            base.Dispose(disposing);
        }
    }
}
