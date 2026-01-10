using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Net.Http;
using System.Net;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml.Linq;
using ServiceManager.Services;
using System.Runtime.InteropServices;

namespace ServiceManager.Forms
{
    internal sealed class InstallRuntimeDialog : Form
    {
        private sealed class PopupComboBox : ComboBox
        {
            public event EventHandler? PopupRequested;

            private bool _suppressNativeDropDown;

            private const int WM_LBUTTONDOWN = 0x0201;
            private const int WM_LBUTTONDBLCLK = 0x0203;
            private const int WM_KEYDOWN = 0x0100;
            private const int VK_F4 = 0x73;
            private const int VK_DOWN = 0x28;
            private const int MK_ALT = 0x20;

            // Prevent the native dropdown from opening (it becomes laggy with many items).
            protected override void WndProc(ref Message m)
            {
                // Intercept user interaction before Windows shows the native dropdown.
                if ((m.Msg == WM_LBUTTONDOWN || m.Msg == WM_LBUTTONDBLCLK) && !_suppressNativeDropDown)
                {
                    // Treat any click as a request to open the virtual popup.
                    // This avoids the native dropdown animation entirely.
                    try { Focus(); } catch { }
                    PopupRequested?.Invoke(this, EventArgs.Empty);
                    m.Result = IntPtr.Zero;
                    return;
                }

                if (m.Msg == WM_KEYDOWN && !_suppressNativeDropDown)
                {
                    var vk = (int)m.WParam;
                    var altDown = (ModifierKeys & Keys.Alt) == Keys.Alt;
                    if (vk == VK_F4 || (vk == VK_DOWN && altDown))
                    {
                        PopupRequested?.Invoke(this, EventArgs.Empty);
                        m.Result = IntPtr.Zero;
                        return;
                    }
                }

                if (m.Msg == CB_SHOWDROPDOWN && m.WParam != IntPtr.Zero)
                {
                    PopupRequested?.Invoke(this, EventArgs.Empty);
                    m.Result = IntPtr.Zero;
                    return;
                }

                base.WndProc(ref m);
            }

            protected override void OnDropDown(EventArgs e)
            {
                // This is the reliable path when the user clicks the arrow.
                if (_suppressNativeDropDown)
                {
                    base.OnDropDown(e);
                    return;
                }

                try
                {
                    _suppressNativeDropDown = true;
                    PopupRequested?.Invoke(this, EventArgs.Empty);
                }
                finally
                {
                    // Ensure the native dropdown doesn't remain open.
                    try { DroppedDown = false; } catch { }
                    _suppressNativeDropDown = false;
                }
            }

            private bool IsInDropDownButton(Point clientPoint)
            {
                // Best-effort: treat the right-side area as the dropdown button.
                var buttonWidth = Math.Max(18, SystemInformation.VerticalScrollBarWidth);
                var buttonRect = new Rectangle(Width - buttonWidth, 0, buttonWidth, Height);
                return buttonRect.Contains(clientPoint);
            }

            private const int CB_SHOWDROPDOWN = 0x014F;
        }

        private sealed record RuntimeOption(string DisplayName, string Key)
        {
            public override string ToString() => DisplayName;
        }

        private sealed record VersionOption(string Display, string? Version)
        {
            public override string ToString() => Display;
        }

        private sealed record VersionRecord(string Display, string Value, DateOnly? ReleaseDate, bool IsPrerelease);

        private sealed record PopupItem(string Text, string? Value, bool Selectable);

        private readonly ComboBox _cmbRuntime;
        private readonly ComboBox _cmbVersion;
        private readonly CheckBox _chkShowPrerelease;
        private readonly ComboBox _cmbSort;
        private readonly TextBox _txtDateFormat;
        private readonly CheckBox _chkZeroPadDates;
        private readonly CheckBox _chkFourDigitYear;
        private readonly Label _lblDateFormat;
        private readonly FlowLayoutPanel _pnlDateFormatRow;
        private readonly Button _btnInstall;
        private readonly Button _btnClose;
        private readonly ProgressBar _progress;
        private readonly Label _lblStatus;
        private readonly Control _focusSink;

        private readonly UserSettings _userSettings;
        private bool _loadingPrefs;
        private bool _suppressSelectionFix;
        private bool _updatingDateUi;
        private bool _suppressDateFormatLeaveCommit;
        private string _lastCustomDateFormatText = string.Empty;

        private const string DateFormatCustomPlaceholder = "Date format (e.g. mm/dd/yy)";

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        private const int EM_SETCUEBANNER = 0x1501;

        public bool InstallAttempted { get; private set; }

        private int _versionLoadToken;

        private readonly List<VersionRecord> _allVersions = new();
        private readonly List<VersionRecord> _visibleVersions = new();
        private readonly List<PopupItem> _popupItems = new();
        // Maps version Value -> popup index (1-based because 0 is the "Latest" row).
        private readonly Dictionary<string, int> _versionIndex = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, ListViewItem> _virtualItemCache = new();

        private string _defaultVersionLabel = "Latest";
        private bool _preferUnifiedInstaller;

        private ToolStripDropDown? _versionPopup;
        private ToolStripControlHost? _versionPopupHost;
        private ListView? _versionListView;

        private static readonly HttpClient _http = CreateHttp();

        private static HttpClient CreateHttp()
        {
            var client = new HttpClient();
            client.Timeout = TimeSpan.FromSeconds(10);
            // GitHub API requires a User-Agent.
            client.DefaultRequestHeaders.UserAgent.ParseAdd("ServiceManager/1.0");
            return client;
        }

        public InstallRuntimeDialog()
        {
            Text = "Install Runtime";
            StartPosition = FormStartPosition.CenterParent;
            MinimumSize = new Size(520, 340);
            Size = new Size(560, 380);

            _userSettings = new UserSettings();
            _focusSink = new TextBox { Width = 1, Height = 1, Multiline = false, TabStop = false };
            _focusSink.Location = new Point(-100, -100);

            var table = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 7,
                Padding = new Padding(14),
                AutoSize = true
            };

            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));

            _cmbRuntime = new ComboBox
            {
                Dock = DockStyle.Fill,
                DropDownStyle = ComboBoxStyle.DropDownList
            };

            _cmbVersion = new PopupComboBox
            {
                Dock = DockStyle.Fill,
                DropDownStyle = ComboBoxStyle.DropDownList,
                Enabled = false,
                MaxDropDownItems = 20,
                IntegralHeight = false
            };

            _chkShowPrerelease = new CheckBox
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                Text = "Show preview/beta versions",
                Checked = false
            };

            _cmbSort = new ComboBox
            {
                Dock = DockStyle.Fill,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            _cmbSort.Items.AddRange(new object[] { "Release date", "Version number" });

            _txtDateFormat = new TextBox
            {
                Width = 180
            };
            _txtDateFormat.HandleCreated += (_, __) =>
            {
                try { SendMessage(_txtDateFormat.Handle, EM_SETCUEBANNER, (IntPtr)1, DateFormatCustomPlaceholder); } catch { }
            };

            _chkZeroPadDates = new CheckBox
            {
                AutoSize = true,
                Text = "Zero-pad month/day"
            };

            _chkFourDigitYear = new CheckBox
            {
                AutoSize = true,
                Text = "4-digit year"
            };

            _pnlDateFormatRow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                AutoSize = true,
                WrapContents = false
            };
            _pnlDateFormatRow.Controls.Add(_txtDateFormat);
            _pnlDateFormatRow.Controls.Add(_chkZeroPadDates);
            _pnlDateFormatRow.Controls.Add(_chkFourDigitYear);

            // We won't show the native dropdown, but keep the visual height consistent.
            _cmbVersion.DropDownHeight = Math.Max(120, (_cmbVersion.ItemHeight * 20) + 2);

            _progress = new ProgressBar
            {
                Dock = DockStyle.Fill,
                Style = ProgressBarStyle.Marquee,
                Visible = false
            };

            _lblStatus = new Label
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                Text = ""
            };

            _btnInstall = new Button { Text = "Install", Width = 120, Enabled = false };
            _btnClose = new Button { Text = "Close", Width = 120 };

            _btnClose.Click += (_, __) => { DialogResult = DialogResult.Cancel; Close(); };
            _btnInstall.Click += async (_, __) => await InstallSelectedAsync();

            if (_cmbVersion is PopupComboBox pcb)
            {
                pcb.PopupRequested += (_, __) => ShowVersionPopup();
            }

            _cmbRuntime.SelectedIndexChanged += async (_, __) => await LoadVersionsForSelectedRuntimeAsync();

            _chkShowPrerelease.CheckedChanged += async (_, __) =>
            {
                if (_loadingPrefs) return;
                _userSettings.SetInstallRuntimeShowPrerelease(_chkShowPrerelease.Checked);
                await OnShowPrereleaseChangedAsync();
            };

            _cmbSort.SelectedIndexChanged += (_, __) =>
            {
                if (_loadingPrefs) return;
                _userSettings.SetInstallRuntimeSortMode(GetSortMode());
                ApplySortUiState();
                RebuildVisibleVersions(clearInvalidSelection: false);
            };

            _txtDateFormat.TextChanged += (_, __) =>
            {
                if (_loadingPrefs || _updatingDateUi) return;
                if (!string.Equals(GetSortMode(), "date", StringComparison.OrdinalIgnoreCase)) return;

                var text = (_txtDateFormat.Text ?? string.Empty).Trim();
                _lastCustomDateFormatText = text;

                // Live checkbox reflection based on what the user has typed so far.
                var parsed = ParseCustomDatePatternFlags(text);
                try
                {
                    _updatingDateUi = true;
                    if (_chkZeroPadDates.Checked != parsed.ZeroPad) _chkZeroPadDates.Checked = parsed.ZeroPad;
                    if (_chkFourDigitYear.Checked != parsed.FourDigitYear) _chkFourDigitYear.Checked = parsed.FourDigitYear;
                }
                finally
                {
                    _updatingDateUi = false;
                }
            };

            _txtDateFormat.KeyDown += (_, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                if (_loadingPrefs) return;
                e.Handled = true;
                e.SuppressKeyPress = true;
                CommitDateFormatFromTextBox();
                try
                {
                    _suppressDateFormatLeaveCommit = true;
                    _focusSink.Focus();
                }
                catch { }
                finally { _suppressDateFormatLeaveCommit = false; }
            };

            _txtDateFormat.Leave += (_, __) =>
            {
                if (_loadingPrefs) return;
                if (_suppressDateFormatLeaveCommit) return;
                CommitDateFormatFromTextBox();
            };

            _chkZeroPadDates.CheckedChanged += (_, __) =>
            {
                if (_loadingPrefs || _updatingDateUi) return;
                _userSettings.SetInstallRuntimeZeroPadMonthDay(_chkZeroPadDates.Checked);
                ApplyCheckboxesToCustomText();
                RebuildVisibleVersions(clearInvalidSelection: false);
            };

            _chkFourDigitYear.CheckedChanged += (_, __) =>
            {
                if (_loadingPrefs || _updatingDateUi) return;
                _userSettings.SetInstallRuntimeFourDigitYear(_chkFourDigitYear.Checked);
                ApplyCheckboxesToCustomText();
                RebuildVisibleVersions(clearInvalidSelection: false);
            };

            _cmbVersion.SelectedIndexChanged += (_, __) =>
            {
                if (_cmbVersion.SelectedItem is VersionOption vo)
                {
                    _cmbVersion.Tag = vo;
                }
            };

            // Native dropdown is suppressed; popup is handled by PopupRequested.

            table.Controls.Add(new Label { Text = "Runtime", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, 0);
            table.Controls.Add(_cmbRuntime, 1, 0);

            table.Controls.Add(new Label { Text = "", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, 1);
            table.Controls.Add(_chkShowPrerelease, 1, 1);

            table.Controls.Add(new Label { Text = "Sort", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, 2);
            table.Controls.Add(_cmbSort, 1, 2);

            _lblDateFormat = new Label { Text = "Date format", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill };
            table.Controls.Add(_lblDateFormat, 0, 3);
            table.Controls.Add(_pnlDateFormatRow, 1, 3);

            table.Controls.Add(new Label { Text = "Version", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, 4);
            table.Controls.Add(_cmbVersion, 1, 4);

            table.Controls.Add(_progress, 0, 5);
            table.SetColumnSpan(_progress, 2);

            table.Controls.Add(_lblStatus, 0, 6);
            table.SetColumnSpan(_lblStatus, 2);

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(14),
                Height = 56
            };

            buttons.Controls.Add(_btnClose);
            buttons.Controls.Add(_btnInstall);

            Controls.Add(table);
            Controls.Add(buttons);
            Controls.Add(_focusSink);

            // Clicking empty dialog space should remove focus from the custom input.
            MouseDown += (_, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                CommitAndBlurDateFormat();
            };

            // Clicking on labels/panels/layouts doesn't change focus by default; wire those to blur.
            WireBlurOnNonFocusableControls(this);

            LoadInstallRuntimePreferences();
            ApplySortUiState();

            foreach (var opt in GetRuntimeOptions())
            {
                _cmbRuntime.Items.Add(opt);
            }

            if (_cmbRuntime.Items.Count > 0) _cmbRuntime.SelectedIndex = 0;
        }

        private void LoadInstallRuntimePreferences()
        {
            _loadingPrefs = true;
            try
            {
                _chkShowPrerelease.Checked = _userSettings.GetInstallRuntimeShowPrerelease();

                var sort = _userSettings.GetInstallRuntimeSortMode();
                _cmbSort.SelectedIndex = string.Equals(sort, "version", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

                _chkZeroPadDates.Checked = _userSettings.GetInstallRuntimeZeroPadMonthDay();
                _chkFourDigitYear.Checked = _userSettings.GetInstallRuntimeFourDigitYear();

                var stored = _userSettings.GetInstallRuntimeCustomDatePattern();
                _txtDateFormat.Text = string.IsNullOrWhiteSpace(stored) ? string.Empty : stored;
                _lastCustomDateFormatText = _txtDateFormat.Text;

                // Treat date format as custom-only now.
                _userSettings.SetInstallRuntimeDateFormatMode("custom");
            }
            finally
            {
                _loadingPrefs = false;
            }
        }

        private string GetSortMode()
        {
            return _cmbSort.SelectedIndex == 1 ? "version" : "date";
        }

        private void ApplySortUiState()
        {
            var sort = GetSortMode();
            var dateEnabled = string.Equals(sort, "date", StringComparison.OrdinalIgnoreCase);

            _lblDateFormat.Visible = dateEnabled;
            _pnlDateFormatRow.Visible = dateEnabled;

            if (!dateEnabled) return;

            _txtDateFormat.Enabled = true;
            _chkZeroPadDates.Enabled = true;
            _chkFourDigitYear.Enabled = true;
            // Date format is a plain text input.
        }

        private void ApplyCheckboxesToCustomText()
        {
            if (_loadingPrefs || _updatingDateUi) return;
            if (!string.Equals(GetSortMode(), "date", StringComparison.OrdinalIgnoreCase)) return;

            var current = (_txtDateFormat.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(current)) current = _lastCustomDateFormatText;
            if (string.IsNullOrWhiteSpace(current)) current = _userSettings.GetInstallRuntimeCustomDatePattern();

            var normalized = NormalizeDatePatternWithAutocompletePreservingOrder(
                current,
                _chkZeroPadDates.Checked,
                _chkFourDigitYear.Checked);

            try
            {
                _updatingDateUi = true;
                _userSettings.SetInstallRuntimeCustomDatePattern(normalized);
                _lastCustomDateFormatText = normalized;
                SetDateFormatText(normalized);
                try
                {
                    _txtDateFormat.SelectionStart = (_txtDateFormat.Text ?? string.Empty).Length;
                    _txtDateFormat.SelectionLength = 0;
                }
                catch { }
            }
            finally
            {
                _updatingDateUi = false;
            }
        }

        private void CommitDateFormatFromTextBox()
        {
            if (_updatingDateUi) return;
            if (!string.Equals(GetSortMode(), "date", StringComparison.OrdinalIgnoreCase)) return;

            var text = (_txtDateFormat.Text ?? string.Empty).Trim();
            var normalized = NormalizeDatePatternWithAutocompletePreservingOrder(
                text,
                _chkZeroPadDates.Checked,
                _chkFourDigitYear.Checked);

            try
            {
                _updatingDateUi = true;
                _userSettings.SetInstallRuntimeDateFormatMode("custom");
                _userSettings.SetInstallRuntimeCustomDatePattern(normalized);
                _userSettings.SetInstallRuntimeZeroPadMonthDay(_chkZeroPadDates.Checked);
                _userSettings.SetInstallRuntimeFourDigitYear(_chkFourDigitYear.Checked);

                SetDateFormatText(normalized);
                _lastCustomDateFormatText = normalized;
                _txtDateFormat.SelectionStart = (_txtDateFormat.Text ?? string.Empty).Length;
                _txtDateFormat.SelectionLength = 0;
            }
            finally
            {
                _updatingDateUi = false;
            }

            RebuildVisibleVersions(clearInvalidSelection: false);
        }

        private void SetDateFormatText(string text)
        {
            var wasUpdating = _updatingDateUi;
            try
            {
                _updatingDateUi = true;
                _txtDateFormat.Text = text ?? string.Empty;
            }
            finally
            {
                _updatingDateUi = wasUpdating;
            }
        }

        private static string NormalizeDatePatternWithAutocompletePreservingOrder(string input, bool zeroPad, bool fourDigitYear)
        {
            var s = (input ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(s)) s = string.Empty;

            var tokens = Regex.Matches(s, @"(?i)(m{1,2}|d{1,2}|y{1,4})");

            // Preserve whatever the user already typed (token order), but ensure all 3 parts exist.
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seq = new List<string>(capacity: 3);
            foreach (Match t in tokens)
            {
                var v = t.Value.ToLowerInvariant();
                var kind = v.StartsWith("m") ? "m" : v.StartsWith("d") ? "d" : "y";
                if (seen.Add(kind)) seq.Add(kind);
                if (seq.Count == 3) break;
            }

            // Fill missing tokens in the selected fill order: d/m/y.
            var fillOrder = new[] { "d", "m", "y" };
            foreach (var kind in fillOrder)
            {
                if (seq.Count == 3) break;
                if (!seen.Contains(kind))
                {
                    seen.Add(kind);
                    seq.Add(kind);
                }
            }

            if (seq.Count < 3)
            {
                // Shouldn't happen, but keep a safe fallback.
                seq = new List<string> { "d", "m", "y" };
            }

            string Emit(string kind)
            {
                return kind switch
                {
                    "m" => zeroPad ? "mm" : "m",
                    "d" => zeroPad ? "dd" : "d",
                    "y" => fourDigitYear ? "yyyy" : "yy",
                    _ => kind
                };
            }

            return $"{Emit(seq[0])}/{Emit(seq[1])}/{Emit(seq[2])}";
        }

        private void WireBlurOnNonFocusableControls(Control root)
        {
            foreach (Control c in root.Controls)
            {
                // Recurse first.
                if (c.HasChildren) WireBlurOnNonFocusableControls(c);

                if (ReferenceEquals(c, _txtDateFormat)) continue;
                if (ReferenceEquals(c, _focusSink)) continue;

                var shouldWire =
                    c is Label ||
                    c is Panel ||
                    c is TableLayoutPanel ||
                    c is FlowLayoutPanel ||
                    c is GroupBox;

                if (!shouldWire) continue;

                c.MouseDown += (_, e) =>
                {
                    if (e.Button != MouseButtons.Left) return;
                    if (!ReferenceEquals(ActiveControl, _txtDateFormat)) return;
                    CommitAndBlurDateFormat();
                };
            }
        }

        private void CommitAndBlurDateFormat()
        {
            try
            {
                // If we're in custom mode, clicking away should commit/normalize just like Enter.
                if (!string.Equals(GetSortMode(), "date", StringComparison.OrdinalIgnoreCase))
                {
                    _focusSink.Focus();
                    return;
                }

                if (ReferenceEquals(ActiveControl, _txtDateFormat))
                {
                    CommitDateFormatFromTextBox();
                }

                _suppressDateFormatLeaveCommit = true;
                _focusSink.Focus();
            }
            catch { }
            finally
            {
                _suppressDateFormatLeaveCommit = false;
            }
        }

        private (bool ZeroPad, bool FourDigitYear) ParseCustomDatePatternFlags(string input)
        {
            // Use current checkbox values as defaults when the input is incomplete.
            var zeroPad = _chkZeroPadDates.Checked;
            var fourYear = _chkFourDigitYear.Checked;

            var s = (input ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(s)) return (zeroPad, fourYear);

            var tokens = Regex.Matches(s, @"(?i)(m{1,2}|d{1,2}|y{1,4})");
            if (tokens.Count == 0) return (zeroPad, fourYear);

            // Determine padding from the first encountered date token (m/d). If only one exists, use it.
            Match? firstDateTok = null;
            Match? yTok = null;
            foreach (Match t in tokens)
            {
                var v = t.Value.ToLowerInvariant();
                if (firstDateTok == null && (v.StartsWith("m") || v.StartsWith("d"))) firstDateTok = t;
                if (yTok == null && v.StartsWith("y")) yTok = t;
            }

            if (firstDateTok != null)
            {
                zeroPad = firstDateTok.Value.Length == 2;
            }

            if (yTok != null)
            {
                // Y => yy, yy => yy, yyy/yyY => yyyy, yyyy => yyyy
                fourYear = yTok.Value.Length >= 3;
            }

            return (zeroPad, fourYear);
        }

        private static (string NormalizedPattern, bool ZeroPad, bool FourDigitYear) NormalizeCustomDatePatternFromInput(string input)
        {
            var s = (input ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(s)) s = "m/d/yy";

            // Accept tokens (case-insensitive): m{1,2}, d{1,2}, y{1,4}
            var tokens = Regex.Matches(s, @"(?i)(m{1,2}|d{1,2}|y{1,4})");

            // Defaults
            var sep1 = "/";
            var sep2 = "/";
            var order = new List<string> { "m", "d", "y" };
            var zeroPad = false;
            var fourYear = false;

            Match? mTok = null;
            Match? dTok = null;
            Match? yTok = null;
            foreach (Match t in tokens)
            {
                var v = t.Value.ToLowerInvariant();
                if (mTok == null && v.StartsWith("m")) mTok = t;
                else if (dTok == null && v.StartsWith("d")) dTok = t;
                else if (yTok == null && v.StartsWith("y")) yTok = t;
            }

            if (mTok != null && dTok != null && yTok != null)
            {
                var ordered = new[] { mTok, dTok, yTok }.OrderBy(t => t!.Index).ToList();
                order = ordered.Select(t =>
                {
                    var v = t!.Value.ToLowerInvariant();
                    if (v.StartsWith("m")) return "m";
                    if (v.StartsWith("d")) return "d";
                    return "y";
                }).ToList();

                try
                {
                    var a = ordered[0]!;
                    var b = ordered[1]!;
                    var c = ordered[2]!;
                    var between1 = s.Substring(a.Index + a.Length, Math.Max(0, b.Index - (a.Index + a.Length)));
                    var between2 = s.Substring(b.Index + b.Length, Math.Max(0, c.Index - (b.Index + b.Length)));
                    if (!string.IsNullOrEmpty(between1)) sep1 = between1;
                    if (!string.IsNullOrEmpty(between2)) sep2 = between2;
                }
                catch { }

                // Padding rule: default to the first date token's padding (month/day) and apply it to both.
                // Examples:
                // - mm/d/yy => mm/dd/yy (padded)
                // - d/mm/yy => d/m/yy (not padded)
                Match? firstDateTok = null;
                foreach (var t in ordered)
                {
                    var v = t!.Value.ToLowerInvariant();
                    if (v.StartsWith("m") || v.StartsWith("d")) { firstDateTok = t; break; }
                }
                if (firstDateTok != null)
                {
                    zeroPad = firstDateTok.Value.Length == 2;
                }
                else
                {
                    zeroPad = false;
                }

                // Year mapping:
                // Y => yy
                // yy => yy
                // yyY/yyy => yyyy
                // yyyy => yyyy
                var yLen = yTok.Value.Length;
                fourYear = yLen >= 3;
            }

            var mOut = zeroPad ? "mm" : "m";
            var dOut = zeroPad ? "dd" : "d";
            var yOut = fourYear ? "yyyy" : "yy";

            string Emit(string kind)
            {
                return kind switch
                {
                    "m" => mOut,
                    "d" => dOut,
                    "y" => yOut,
                    _ => kind
                };
            }

            var p = Emit(order[0]) + sep1 + Emit(order[1]) + sep2 + Emit(order[2]);
            return (p, zeroPad, fourYear);
        }

        private static string NormalizeCustomDatePatternFromCheckboxes(string storedPattern, bool zeroPad, bool fourYear)
        {
            // Keep order and separators from the stored pattern, but force token widths to match checkbox states.
            var s = (storedPattern ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(s)) s = "mm/dd/yy";

            var tokens = Regex.Matches(s, @"(?i)(m{1,2}|d{1,2}|y{1,4})");
            if (tokens.Count == 0)
            {
                return (zeroPad ? "mm" : "m") + "/" + (zeroPad ? "dd" : "d") + "/" + (fourYear ? "yyyy" : "yy");
            }

            Match? mTok = null;
            Match? dTok = null;
            Match? yTok = null;
            foreach (Match t in tokens)
            {
                var v = t.Value.ToLowerInvariant();
                if (mTok == null && v.StartsWith("m")) mTok = t;
                else if (dTok == null && v.StartsWith("d")) dTok = t;
                else if (yTok == null && v.StartsWith("y")) yTok = t;
            }

            if (mTok == null || dTok == null || yTok == null)
            {
                return (zeroPad ? "mm" : "m") + "/" + (zeroPad ? "dd" : "d") + "/" + (fourYear ? "yyyy" : "yy");
            }

            var ordered = new[] { mTok, dTok, yTok }.OrderBy(t => t!.Index).ToList();
            var order = ordered.Select(t =>
            {
                var v = t!.Value.ToLowerInvariant();
                if (v.StartsWith("m")) return "m";
                if (v.StartsWith("d")) return "d";
                return "y";
            }).ToList();

            var sep1 = "/";
            var sep2 = "/";
            try
            {
                var a = ordered[0]!;
                var b = ordered[1]!;
                var c = ordered[2]!;
                var between1 = s.Substring(a.Index + a.Length, Math.Max(0, b.Index - (a.Index + a.Length)));
                var between2 = s.Substring(b.Index + b.Length, Math.Max(0, c.Index - (b.Index + b.Length)));
                if (!string.IsNullOrEmpty(between1)) sep1 = between1;
                if (!string.IsNullOrEmpty(between2)) sep2 = between2;
            }
            catch { }

            var mOut = zeroPad ? "mm" : "m";
            var dOut = zeroPad ? "dd" : "d";
            var yOut = fourYear ? "yyyy" : "yy";

            string Emit(string kind)
            {
                return kind switch
                {
                    "m" => mOut,
                    "d" => dOut,
                    "y" => yOut,
                    _ => kind
                };
            }

            return Emit(order[0]) + sep1 + Emit(order[1]) + sep2 + Emit(order[2]);
        }

        private async Task OnShowPrereleaseChangedAsync()
        {
            // If turning OFF, just re-filter what we already have.
            if (!_chkShowPrerelease.Checked)
            {
                RebuildVisibleVersions(clearInvalidSelection: true);
                return;
            }

            // If turning ON, some runtimes require fetching additional prerelease data.
            await LoadVersionsForSelectedRuntimeAsync();
        }

        private static IEnumerable<RuntimeOption> GetRuntimeOptions()
        {
            // Curated list of runtimes.
            yield return new RuntimeOption("Python", "python");
            yield return new RuntimeOption("Node.js", "node");
            yield return new RuntimeOption("Git", "git");
            yield return new RuntimeOption(".NET SDK (C#)", "dotnet");
            yield return new RuntimeOption("Java (OpenJDK)", "java");
            yield return new RuntimeOption("Go", "go");
            yield return new RuntimeOption("Rust (rustup)", "rustup");
            yield return new RuntimeOption("Ruby (RubyInstaller)", "ruby");
            yield return new RuntimeOption("CMake", "cmake");
        }

        private async Task LoadVersionsForSelectedRuntimeAsync()
        {
            try
            {
                _cmbVersion.Items.Clear();
                _cmbVersion.Enabled = false;
                _btnInstall.Enabled = false;
                _allVersions.Clear();
                _visibleVersions.Clear();
                _versionIndex.Clear();
                _virtualItemCache.Clear();

                _defaultVersionLabel = "Latest";
                _preferUnifiedInstaller = false;

                if (_cmbRuntime.SelectedItem is not RuntimeOption runtime) return;

                _preferUnifiedInstaller = runtime.Key == "rustup";
                _defaultVersionLabel = _preferUnifiedInstaller ? "Unified / single installer" : "Latest version";

                var token = ++_versionLoadToken;

                // Show something immediately.
                _cmbVersion.Items.Clear();
                _cmbVersion.Items.Add(new VersionOption(_defaultVersionLabel, null));
                _cmbVersion.SelectedIndex = 0;
                _cmbVersion.Enabled = true;
                _btnInstall.Enabled = true;

                SetBusy(true, "Fetching versions...", lockUi: false);

                var versions = await FetchVersionRecordsAsync(runtime.Key, includePrerelease: _chkShowPrerelease.Checked);
                if (token != _versionLoadToken) return;

                _allVersions.Clear();
                _allVersions.AddRange(BuildVersionRecords(runtime.Key, versions));

                RebuildVisibleVersions(clearInvalidSelection: true);

                // If there's no meaningful choice, make the default label clearer.
                // Only do this for truly unified installs (rustup / version managers), or when we actually have exactly 1 explicit version.
                if (_preferUnifiedInstaller || _allVersions.Count == 1)
                {
                    _defaultVersionLabel = "Unified / single installer";
                }

                // _versionIndex is built by RebuildVisibleVersions (and may be filtered).

                // Keep the ComboBox lightweight: only show Latest + current selection.
                _cmbVersion.BeginUpdate();
                try
                {
                    _cmbVersion.Items.Clear();
                    _cmbVersion.Items.Add(new VersionOption(_defaultVersionLabel, null));
                    _cmbVersion.SelectedIndex = 0;
                }
                finally
                {
                    _cmbVersion.EndUpdate();
                }

                // If dropdown is open, auto-paging can extend as user scrolls.

                SetBusy(false, "", lockUi: false);
            }
            catch (Exception ex)
            {
                SetBusy(false, "", lockUi: false);
                MessageBox.Show($"Failed to load versions: {ex.Message}", "Install runtime", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void RebuildVisibleVersions(bool clearInvalidSelection)
        {
            string? selectedVersion = null;
            if (_cmbVersion.SelectedItem is VersionOption vo && !string.IsNullOrWhiteSpace(vo.Version))
            {
                selectedVersion = vo.Version;
            }

            _visibleVersions.Clear();

            if (_chkShowPrerelease.Checked)
            {
                _visibleVersions.AddRange(_allVersions);
            }
            else
            {
                _visibleVersions.AddRange(_allVersions.Where(v => !v.IsPrerelease));
            }

            RebuildPopupItems();

            _virtualItemCache.Clear();
            if (_versionListView != null)
            {
                _versionListView.VirtualListSize = _popupItems.Count + 1;
                _versionListView.Invalidate();
            }

            if (!clearInvalidSelection) return;
            if (string.IsNullOrWhiteSpace(selectedVersion)) return;

            if (!_versionIndex.TryGetValue(selectedVersion, out var idx))
            {
                // Selected version is hidden by filter; reset to Latest.
                _cmbVersion.BeginUpdate();
                try
                {
                    _cmbVersion.Items.Clear();
                    _cmbVersion.Items.Add(new VersionOption(_defaultVersionLabel, null));
                    _cmbVersion.SelectedIndex = 0;
                }
                finally
                {
                    _cmbVersion.EndUpdate();
                }
                return;
            }

            // Selected version is still valid; ensure the displayed label matches the current entry.
            var display = selectedVersion;
            var found = _visibleVersions.FirstOrDefault(v => string.Equals(v.Value, selectedVersion, StringComparison.OrdinalIgnoreCase));
            if (found != null) display = found.Display;
            _cmbVersion.BeginUpdate();
            try
            {
                _cmbVersion.Items.Clear();
                _cmbVersion.Items.Add(new VersionOption(_defaultVersionLabel, null));
                _cmbVersion.Items.Add(new VersionOption(display, selectedVersion));
                _cmbVersion.SelectedIndex = 1;
            }
            finally
            {
                _cmbVersion.EndUpdate();
            }
        }

        private static bool IsPrereleaseLike(string display, string value)
        {
            var s = ((value ?? string.Empty) + " " + (display ?? string.Empty)).Trim();
            if (string.IsNullOrWhiteSpace(s)) return false;
            s = s.ToLowerInvariant();

            // Python/PEP440-style prereleases like 3.14.0a1 / 3.14.0b1 / 3.14.0rc1.
            if (Regex.IsMatch(s, @"\b\d+(?:\.\d+){1,3}(?:a|b|rc)\d+\b", RegexOptions.IgnoreCase)) return true;

            // Semver-ish tokens with separators (covers: -rc.1, .rc1, -preview.2, .beta3, -ea, etc.)
            // Also handles token+digits like "-rc1" by allowing an optional numeric suffix.
            if (Regex.IsMatch(s, @"(?:^|[\s._-])(preview|pre(?:-)?release|prerelease|rc|beta|alpha|nightly|canary|insider|dev|ea)(?:\d+)?(?=[\s._-]|$)", RegexOptions.IgnoreCase))
            {
                return true;
            }

            // Compact token forms like: 2.52.0rc1, or 2.52.0-rc1 / 2.52.0.rc1
            if (Regex.IsMatch(s, @"\b\d+(?:\.\d+){1,3}[-._]?(?:preview|rc|beta|alpha|ea)\d+\b", RegexOptions.IgnoreCase))
            {
                return true;
            }

            return false;
        }

        private void ShowVersionPopup()
        {
            if (!_cmbVersion.Enabled) return;

            EnsureVersionPopup();
            if (_versionPopup == null || _versionPopupHost == null || _versionListView == null) return;

            // If versions haven't loaded yet, just show Latest.
            var total = _popupItems.Count;
            _virtualItemCache.Clear();
            _versionListView.VirtualListSize = total + 1;

            // Size + position.
            var width = Math.Max(200, _cmbVersion.Width);
            var visibleItems = Math.Min(_versionListView.VirtualListSize, 20);
            var rowHeight = GetListViewRowHeight(_versionListView);
            var rows = Math.Max(1, visibleItems);
            var height = ComputePopupHeightForRows(_versionListView, width, rows, rowHeight);
            _versionPopupHost.Size = new Size(width, height);
            _versionPopup.Size = _versionPopupHost.Size;

            if (_versionListView.Columns.Count > 0)
            {
                _versionListView.Columns[0].Width = Math.Max(10, width - SystemInformation.VerticalScrollBarWidth - 6);
            }

            // Preselect current version.
            var idx = 0;
            if (_cmbVersion.SelectedItem is VersionOption vo && !string.IsNullOrWhiteSpace(vo.Version))
            {
                if (_versionIndex.TryGetValue(vo.Version, out var found)) idx = found;
            }

            _versionListView.SelectedIndices.Clear();
            if (idx >= 0 && idx < _versionListView.VirtualListSize)
            {
                _versionListView.SelectedIndices.Add(idx);
                _versionListView.EnsureVisible(idx);
            }

            var screenPt = _cmbVersion.PointToScreen(new Point(0, _cmbVersion.Height));
            _versionPopup.Show(screenPt);
            _versionListView.Focus();
        }

        private void EnsureVersionPopup()
        {
            if (_versionPopup != null) return;

            _versionListView = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                HeaderStyle = ColumnHeaderStyle.None,
                FullRowSelect = true,
                HotTracking = false,
                HoverSelection = false,
                HideSelection = false,
                MultiSelect = false,
                VirtualMode = true,
                BorderStyle = BorderStyle.FixedSingle
            };
            _versionListView.Columns.Add(string.Empty, -2);

            _versionListView.RetrieveVirtualItem += (_, e) =>
            {
                if (_virtualItemCache.TryGetValue(e.ItemIndex, out var cached))
                {
                    e.Item = cached;
                    return;
                }

                string text;
                if (e.ItemIndex == 0)
                {
                    text = _defaultVersionLabel;
                }
                else
                {
                    var i = e.ItemIndex - 1;
                    text = i >= 0 && i < _popupItems.Count ? _popupItems[i].Text : string.Empty;
                }

                var item = new ListViewItem(text);
                if (e.ItemIndex > 0)
                {
                    var i = e.ItemIndex - 1;
                    if (i >= 0 && i < _popupItems.Count && !_popupItems[i].Selectable)
                    {
                        item.ForeColor = SystemColors.GrayText;
                    }
                }
                _virtualItemCache[e.ItemIndex] = item;
                e.Item = item;
            };

            _versionListView.ItemSelectionChanged += (_, e) =>
            {
                if (_suppressSelectionFix) return;
                if (!e.IsSelected) return;
                if (_versionListView == null) return;
                if (e.ItemIndex <= 0) return;

                var i = e.ItemIndex - 1;
                if (i < 0 || i >= _popupItems.Count) return;
                if (_popupItems[i].Selectable) return;

                // Never allow headers to become selected (keyboard navigation can land on them).
                var next = FindNearestSelectablePopupIndex(e.ItemIndex);
                if (next <= 0) return;

                try
                {
                    _suppressSelectionFix = true;
                    _versionListView.SelectedIndices.Clear();
                    _versionListView.SelectedIndices.Add(next);
                }
                finally
                {
                    _suppressSelectionFix = false;
                }
            };

            _versionListView.KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.Handled = true;
                    AcceptVersionFromPopup();
                }
                else if (e.KeyCode == Keys.Escape)
                {
                    e.Handled = true;
                    _versionPopup?.Close();
                }
            };

            _versionListView.MouseUp += (_, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                var hit = _versionListView.HitTest(e.Location);
                if (hit.Item == null) return;
                AcceptVersionFromPopup();
            };

            _versionListView.MouseMove += (_, e) =>
            {
                // VirtualMode ListView doesn't always highlight on hover the way ComboBox does.
                // Ensure the row under the mouse is selected so it highlights consistently.
                try
                {
                    var hit = _versionListView.HitTest(e.Location);
                    if (hit.Item == null) return;
                    var idx = hit.Item.Index;
                    if (idx < 0 || idx >= _versionListView.VirtualListSize) return;

                    // Don't select headers; jump to nearest selectable item.
                    idx = FindNearestSelectablePopupIndex(idx);
                    if (idx <= 0) return;

                    if (_versionListView.SelectedIndices.Count == 1 && _versionListView.SelectedIndices[0] == idx) return;
                    _versionListView.SelectedIndices.Clear();
                    _versionListView.SelectedIndices.Add(idx);
                }
                catch
                {
                    // ignore
                }
            };

            _versionPopup = new ToolStripDropDown
            {
                AutoSize = false,
                Padding = Padding.Empty,
                Margin = Padding.Empty
            };

            _versionPopupHost = new ToolStripControlHost(_versionListView)
            {
                AutoSize = false,
                Margin = Padding.Empty,
                Padding = Padding.Empty
            };
            _versionPopup.Items.Add(_versionPopupHost);

            _versionPopup.Closed += (_, __) =>
            {
                _virtualItemCache.Clear();
            };
        }

        private void AcceptVersionFromPopup()
        {
            if (_versionListView == null) return;
            if (_versionPopup == null) return;
            if (_versionListView.SelectedIndices.Count == 0) return;

            var idx = _versionListView.SelectedIndices[0];
            VersionOption selection;
            if (idx <= 0)
            {
                selection = new VersionOption(_defaultVersionLabel, null);
            }
            else
            {
                var i = idx - 1;
                var item = (i >= 0 && i < _popupItems.Count) ? _popupItems[i] : null;
                if (item == null || !item.Selectable || string.IsNullOrWhiteSpace(item.Value))
                {
                    return; // headers are not selectable
                }
                else
                {
                    selection = new VersionOption(item.Text, item.Value);
                }
            }

            _cmbVersion.BeginUpdate();
            try
            {
                _cmbVersion.Items.Clear();
                _cmbVersion.Items.Add(new VersionOption(_defaultVersionLabel, null));
                if (!string.IsNullOrWhiteSpace(selection.Version))
                {
                    _cmbVersion.Items.Add(selection);
                    _cmbVersion.SelectedIndex = 1;
                }
                else
                {
                    _cmbVersion.SelectedIndex = 0;
                }
            }
            finally
            {
                _cmbVersion.EndUpdate();
            }

            _versionPopup.Close();
        }

        private int FindNearestSelectablePopupIndex(int listViewIndex)
        {
            // listViewIndex: 0 is Latest (selectable). Other indices map to _popupItems[index-1].
            if (listViewIndex <= 0) return 0;
            if (listViewIndex - 1 >= 0 && listViewIndex - 1 < _popupItems.Count && _popupItems[listViewIndex - 1].Selectable)
            {
                return listViewIndex;
            }

            for (var d = 1; d <= 20; d++)
            {
                var down = listViewIndex + d;
                if (down > 0 && down - 1 < _popupItems.Count && _popupItems[down - 1].Selectable) return down;
                var up = listViewIndex - d;
                if (up > 0 && up - 1 >= 0 && _popupItems[up - 1].Selectable) return up;
            }
            return 0;
        }

        private static List<VersionRecord> BuildVersionRecords(string runtimeKey, IEnumerable<VersionRecord> versions)
        {
            var raw = (versions ?? Array.Empty<VersionRecord>())
                .Where(v => v != null)
                .Select(v => v with { Display = (v.Display ?? string.Empty).Trim(), Value = (v.Value ?? string.Empty).Trim() })
                .Where(v => !string.IsNullOrWhiteSpace(v.Value))
                .ToList();

            // De-dup by Value, prefer a record with a date.
            var dedup = raw
                .GroupBy(v => v.Value, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.OrderByDescending(x => x.ReleaseDate.HasValue).ThenByDescending(x => x.ReleaseDate).First())
                .ToList();

            // Final display formatting (keep Value stable for installer resolution).
            if (runtimeKey == "java")
            {
                dedup = dedup
                    .Select(v => v with { Display = FormatJavaDisplayVersion(CleanJavaDisplayVersion(v.Value)) })
                    .ToList();
            }
            else
            {
                dedup = dedup
                    .Select(v => v with { Display = FormatDisplayVersion(runtimeKey, v.Value) })
                    .ToList();
            }

            // Sort: stable first, then prerelease; within each: release date desc (unknown last), then version desc.
            Func<VersionRecord, int> preKey = v => v.IsPrerelease ? 1 : 0;
            Func<VersionRecord, DateOnly> dateKey = v => v.ReleaseDate ?? new DateOnly(1, 1, 1);

            if (runtimeKey == "java")
            {
                return dedup
                    .OrderBy(preKey)
                    .ThenByDescending(dateKey)
                    .ThenByDescending(v => GetJavaSortKey(v.Display))
                    .ThenByDescending(v => v.Display, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            return dedup
                .OrderBy(preKey)
                .ThenByDescending(dateKey)
                .ThenByDescending(v => v.Display, LooseVersionComparer.Instance)
                .ThenByDescending(v => v.Display, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private void RebuildPopupItems()
        {
            _popupItems.Clear();

            var runtimeKey = (_cmbRuntime.SelectedItem as RuntimeOption)?.Key ?? string.Empty;
            var sort = GetSortMode();

            if (string.Equals(sort, "version", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var section in new[] { false, true })
                {
                    var items = _visibleVersions.Where(v => v.IsPrerelease == section);

                    if (runtimeKey == "java")
                    {
                        items = items
                            .OrderByDescending(v => GetJavaSortKey(CleanJavaDisplayVersion(v.Value)))
                            .ThenByDescending(v => v.Value, StringComparer.OrdinalIgnoreCase);
                    }
                    else
                    {
                        items = items
                            .OrderByDescending(v => v.Value, LooseVersionComparer.Instance)
                            .ThenByDescending(v => v.Value, StringComparer.OrdinalIgnoreCase);
                    }

                    foreach (var v in items)
                    {
                        _popupItems.Add(new PopupItem(v.Display, v.Value, Selectable: true));
                    }
                }

                _versionIndex.Clear();
                for (var i = 0; i < _popupItems.Count; i++)
                {
                    var it = _popupItems[i];
                    if (!it.Selectable) continue;
                    if (string.IsNullOrWhiteSpace(it.Value)) continue;
                    if (!_versionIndex.ContainsKey(it.Value)) _versionIndex[it.Value] = i + 1;
                }
                return;
            }

            // Build two sections to guarantee stable releases remain above prereleases even if prereleases are newer.
            foreach (var section in new[] { false, true })
            {
                var group = _visibleVersions
                    .Where(v => v.IsPrerelease == section)
                    .GroupBy(v => v.ReleaseDate)
                    .OrderByDescending(g => g.Key ?? new DateOnly(1, 1, 1));

                foreach (var g in group)
                {
                    var headerText = FormatDateHeader(g.Key);
                    _popupItems.Add(new PopupItem(headerText, null, Selectable: false));

                    IEnumerable<VersionRecord> within = g;
                    if (runtimeKey == "java")
                    {
                        within = within
                            .OrderByDescending(v => GetJavaSortKey(CleanJavaDisplayVersion(v.Value)))
                            .ThenByDescending(v => v.Value, StringComparer.OrdinalIgnoreCase);
                    }
                    else
                    {
                        within = within
                            .OrderByDescending(v => v.Value, LooseVersionComparer.Instance)
                            .ThenByDescending(v => v.Value, StringComparer.OrdinalIgnoreCase);
                    }

                    foreach (var v in within)
                    {
                        _popupItems.Add(new PopupItem(v.Display, v.Value, Selectable: true));
                    }
                }
            }

            _versionIndex.Clear();
            for (var i = 0; i < _popupItems.Count; i++)
            {
                var it = _popupItems[i];
                if (!it.Selectable) continue;
                if (string.IsNullOrWhiteSpace(it.Value)) continue;
                // +1 because 0 is the default "Latest" row.
                if (!_versionIndex.ContainsKey(it.Value)) _versionIndex[it.Value] = i + 1;
            }
        }

        private string FormatDateHeader(DateOnly? date)
        {
            if (!date.HasValue) return "Unknown date";
            var zeroPad = _chkZeroPadDates.Checked;
            var fourYear = _chkFourDigitYear.Checked;

            var fmt = BuildCustomDateFormat(_userSettings.GetInstallRuntimeCustomDatePattern(), zeroPad, fourYear);

            try
            {
                return date.Value.ToString(fmt);
            }
            catch
            {
                return date.Value.ToString("M/d/yyyy");
            }
        }

        private static string BuildCustomDateFormat(string? pattern, bool zeroPad, bool fourDigitYear)
        {
            var p = NormalizeCustomDatePatternFromCheckboxes(pattern ?? string.Empty, zeroPad, fourDigitYear);
            if (string.IsNullOrWhiteSpace(p)) p = "mm/dd/yy";

            // Convert the normalized user-facing pattern tokens into .NET DateOnly format tokens.
            // user: m/mm, d/dd, yy/yyyy
            var outChars = new List<string>();
            for (var i = 0; i < p.Length;)
            {
                var c = char.ToLowerInvariant(p[i]);
                if (c == 'd')
                {
                    var j = i;
                    while (j < p.Length && char.ToLowerInvariant(p[j]) == 'd') j++;
                    outChars.Add((j - i) >= 2 ? "dd" : "d");
                    i = j;
                    continue;
                }
                if (c == 'm')
                {
                    var j = i;
                    while (j < p.Length && char.ToLowerInvariant(p[j]) == 'm') j++;
                    outChars.Add((j - i) >= 2 ? "MM" : "M");
                    i = j;
                    continue;
                }
                if (c == 'y')
                {
                    var j = i;
                    while (j < p.Length && char.ToLowerInvariant(p[j]) == 'y') j++;
                    var len = j - i;
                    if (len == 3) len = 4; // round 3-digit year to 4
                    outChars.Add(len >= 4 ? "yyyy" : "yy");
                    i = j;
                    continue;
                }

                outChars.Add(p[i].ToString());
                i++;
            }

            var fmt = string.Concat(outChars);
            return string.IsNullOrWhiteSpace(fmt) ? "M/d/yyyy" : fmt;
        }

        private static string FormatJavaDisplayVersion(string cleaned)
        {
            var s = (cleaned ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(s)) return s;

            // Expand common suffixes: -ea, -beta, -rc, -alpha
            s = Regex.Replace(s, @"(?i)(?<base>.+?)(?:-ea)(?<rest>\b.*)$", "${base} EARLY ACCESS${rest}");
            s = Regex.Replace(s, @"(?i)(?<base>.+?)(?:-beta)(?<rest>\b.*)$", "${base} BETA${rest}");
            s = Regex.Replace(s, @"(?i)(?<base>.+?)(?:-alpha)(?<rest>\b.*)$", "${base} ALPHA${rest}");
            s = Regex.Replace(s, @"(?i)(?<base>.+?)(?:-rc)(?<rest>\b.*)$", "${base} RELEASE CANDIDATE${rest}");
            return s.Trim();
        }

        private static string FormatDisplayVersion(string runtimeKey, string raw)
        {
            var v = (raw ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(v)) return v;

            // Python: 3.14.0b1 / 3.14.0rc1
            var py = Regex.Match(v, @"^(?<base>\d+\.\d+\.\d+)(?<tag>a|b|rc)(?<n>\d+)$", RegexOptions.IgnoreCase);
            if (py.Success)
            {
                var tag = py.Groups["tag"].Value.ToLowerInvariant();
                var label = tag == "a" ? "ALPHA" : tag == "b" ? "BETA" : "RELEASE CANDIDATE";
                return $"{py.Groups["base"].Value} {label} {py.Groups["n"].Value}";
            }

            // Go: go1.23rc1 / go1.23beta1
            var go = Regex.Match(v, @"^(?<go>go\d+(?:\.\d+){1,2})(?<tag>rc|beta)(?<n>\d+)$", RegexOptions.IgnoreCase);
            if (go.Success)
            {
                var label = go.Groups["tag"].Value.Equals("rc", StringComparison.OrdinalIgnoreCase)
                    ? "RELEASE CANDIDATE"
                    : "BETA";
                return $"{go.Groups["go"].Value} {label} {go.Groups["n"].Value}";
            }

            // General: 1.2.3-rc1 / 1.2.3-rc.1 / 1.2.3-preview.2
            v = Regex.Replace(v, @"(?i)(?<base>\d+(?:\.\d+){1,3})[-._]?rc\.?((?<n>\d+))", "${base} RELEASE CANDIDATE ${n}");
            v = Regex.Replace(v, @"(?i)(?<base>\d+(?:\.\d+){1,3})[-._]?beta\.?((?<n>\d+))", "${base} BETA ${n}");
            v = Regex.Replace(v, @"(?i)(?<base>\d+(?:\.\d+){1,3})[-._]?alpha\.?((?<n>\d+))", "${base} ALPHA ${n}");
            v = Regex.Replace(v, @"(?i)(?<base>\d+(?:\.\d+){1,3})[-._]?preview\.?((?<n>\d+))", "${base} PREVIEW ${n}");
            v = Regex.Replace(v, @"(?i)(?<base>\d+(?:\.\d+){1,3})[-._]?ea\.?((?<n>\d+))", "${base} EARLY ACCESS ${n}");

            return v;
        }

        private static string CleanJavaDisplayVersion(string adoptiumReleaseNameOrVersion)
        {
            var s = (adoptiumReleaseNameOrVersion ?? string.Empty).Trim();
            if (s.StartsWith("jdk-", StringComparison.OrdinalIgnoreCase)) s = s.Substring(4);
            else if (s.StartsWith("jdk", StringComparison.OrdinalIgnoreCase) && s.Length > 3 && char.IsDigit(s[3])) s = s.Substring(3);

            // Keep build metadata (+) and important update/build suffixes (e.g. 8u442-b06).
            // Only strip known cosmetic suffixes.
            if (s.EndsWith("-LTS", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 4);
            if (s.EndsWith("-GA", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 3);
            if (s.EndsWith("-ga", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 3);

            // Some tag names include extra parts after an underscore; strip those.
            var underscore = s.IndexOf('_');
            if (underscore > 0) s = s.Substring(0, underscore);

            return s.Trim();
        }

        private readonly struct JavaSortKey : IComparable<JavaSortKey>
        {
            public JavaSortKey(int major, int minor, int security, int patch, int update, int build, int extra)
            {
                Major = major;
                Minor = minor;
                Security = security;
                Patch = patch;
                Update = update;
                Build = build;
                Extra = extra;
            }

            public int Major { get; }
            public int Minor { get; }
            public int Security { get; }
            public int Patch { get; }
            public int Update { get; }
            public int Build { get; }
            public int Extra { get; }

            public int CompareTo(JavaSortKey other)
            {
                var c = Major.CompareTo(other.Major);
                if (c != 0) return c;
                c = Minor.CompareTo(other.Minor);
                if (c != 0) return c;
                c = Security.CompareTo(other.Security);
                if (c != 0) return c;
                c = Patch.CompareTo(other.Patch);
                if (c != 0) return c;
                c = Update.CompareTo(other.Update);
                if (c != 0) return c;
                c = Build.CompareTo(other.Build);
                if (c != 0) return c;
                return Extra.CompareTo(other.Extra);
            }
        }

        private static JavaSortKey GetJavaSortKey(string display)
        {
            var s = (display ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(s)) return new JavaSortKey(major: -1, minor: 0, security: 0, patch: 0, update: 0, build: 0, extra: 0);

            // If the display includes a prerelease suffix like "-ea" / "-rc1", strip it for sorting.
            // Do NOT strip Java 8 build suffixes like "-b06".
            var m = Regex.Match(s, @"-(ea|alpha|beta|rc)\b", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                s = s.Substring(0, m.Index);
            }

            if (TryParseJavaSortKey(s, out var key)) return key;
            return new JavaSortKey(major: -1, minor: 0, security: 0, patch: 0, update: 0, build: 0, extra: 0);
        }

        private static bool TryParseJavaSortKey(string input, out JavaSortKey key)
        {
            // Handles:
            // - 8u442-b06(.1)
            // - 21.0.6+7
            // - 17.0.4.1+1
            // - 25+36 (i.e., 25.0.0+36)
            // and tolerates cosmetic suffixes already stripped by CleanJavaDisplayVersion.

            key = default;
            var s = (input ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(s)) return false;

            // Java 8 update line
            var m8 = Regex.Match(s, @"^(?<major>\d+)u(?<update>\d+)(?:-b(?<build>\d+))?(?:\.(?<extra>\d+))?$", RegexOptions.IgnoreCase);
            if (m8.Success)
            {
                var major = SafeInt(m8.Groups["major"].Value);
                var update = SafeInt(m8.Groups["update"].Value);
                var buildNum8 = SafeInt(m8.Groups["build"].Value);
                var extra = SafeInt(m8.Groups["extra"].Value);
                key = new JavaSortKey(major, minor: 0, security: 0, patch: 0, update, buildNum8, extra);
                return major >= 0;
            }

            // Modern semver-ish, with optional +build
            // Split build
            var build = 0;
            var extraBuild = 0;
            var plus = s.IndexOf('+');
            if (plus >= 0)
            {
                var b = s.Substring(plus + 1);
                s = s.Substring(0, plus);
                // Sometimes build metadata itself contains dots; keep the first number as Build and next as Extra.
                var parts = b.Split('.');
                build = parts.Length > 0 ? SafeInt(parts[0]) : 0;
                extraBuild = parts.Length > 1 ? SafeInt(parts[1]) : 0;
            }

            var nums = s.Split('.');
            var majorNum = nums.Length > 0 ? SafeInt(nums[0]) : -1;
            var minorNum = nums.Length > 1 ? SafeInt(nums[1]) : 0;
            var secNum = nums.Length > 2 ? SafeInt(nums[2]) : 0;
            var patchNum = nums.Length > 3 ? SafeInt(nums[3]) : 0;

            // If input was like "25" that's fine; if it was non-numeric, bail.
            if (majorNum < 0) return false;

            key = new JavaSortKey(majorNum, minorNum, secNum, patchNum, update: 0, build, extra: extraBuild);
            return true;
        }

        private static int SafeInt(string s)
        {
            if (int.TryParse(s, out var i)) return i;
            return 0;
        }

        private static bool IsLikelyJavaReleaseTag(string tagName)
        {
            var t = (tagName ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(t)) return false;

            // Only accept tags that look like real JDK release names.
            // Examples we want:
            // - jdk-21.0.6+7
            // - jdk-25+36
            // - jdk8u442-b06
            // - jdk8u402-b06.1
            // Avoid noise like: java8-*, dates, etc.

            if (!t.StartsWith("jdk", StringComparison.OrdinalIgnoreCase)) return false;

            // Modern (9+) style with optional dash after jdk: jdk-<ver>+<build>
            if (Regex.IsMatch(t, @"^jdk-\d+(?:\.\d+){0,3}(?:\+\d+(?:\.\d+)*)?(?:-[A-Za-z].*)?$", RegexOptions.IgnoreCase))
            {
                // Require at least a major number.
                return true;
            }

            // Java 8 update style: jdk8u442-b06(.1)
            if (Regex.IsMatch(t, @"^jdk\d+u\d+-b\d+(?:\.\d+)?(?:-[A-Za-z].*)?$", RegexOptions.IgnoreCase))
            {
                return true;
            }

            // Java 8 update sometimes appears without -b in tags; still allow (rare).
            if (Regex.IsMatch(t, @"^jdk\d+u\d+(?:-[A-Za-z].*)?$", RegexOptions.IgnoreCase))
            {
                return true;
            }

            return false;
        }

        private async Task InstallSelectedAsync()
        {
            if (_cmbRuntime.SelectedItem is not RuntimeOption runtime) return;
            if (_cmbVersion.SelectedItem is not VersionOption verOpt) return;

            try
            {
                InstallAttempted = true;

                // Prefer version managers for Node.js if available.
                if (runtime.Key == "node")
                {
                    SetBusy(true, "Installing via version manager...");
                    var used = await TryInstallNodeViaManagerAsync(verOpt.Version);
                    if (used)
                    {
                        SetBusy(false, "");
                        DialogResult = DialogResult.OK;
                        Close();
                        return;
                    }
                }

                SetBusy(true, "Preparing download...");

                var selection = await ResolveInstallerAsync(runtime.Key, verOpt.Version);
                if (selection == null)
                {
                    SetBusy(false, "");
                    MessageBox.Show(
                        "Could not resolve an installer download for this selection.",
                        "Install runtime",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                    return;
                }

                var (downloadUrl, fileName, isMsi) = selection.Value;

                SetBusy(true, "Downloading installer...");
                var localPath = await DownloadToTempAsync(downloadUrl, fileName);

                SetBusy(true, "Launching installer (may require admin)...");
                var ok = await Task.Run(() => RunInstallerElevatedInteractive(localPath, isMsi));

                SetBusy(false, "");

                if (!ok)
                {
                    MessageBox.Show(
                        "The installer did not complete successfully (or was canceled).",
                        "Install runtime",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    return;
                }

                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                SetBusy(false, "");
                MessageBox.Show($"Install failed: {ex.Message}", "Install runtime", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void SetBusy(bool busy, string status, bool lockUi = true)
        {
            _progress.Visible = busy;
            _lblStatus.Text = status ?? string.Empty;
            if (!lockUi) return;

            _cmbRuntime.Enabled = !busy;
            _cmbVersion.Enabled = !busy && _cmbVersion.Items.Count > 0;
            _btnInstall.Enabled = !busy && _cmbVersion.Items.Count > 0;
            _btnClose.Enabled = !busy;
        }

        private static bool RunInstallerElevatedInteractive(string installerPath, bool isMsi)
        {
            try
            {
                var p = (installerPath ?? string.Empty).Trim().Trim('"');
                if (string.IsNullOrWhiteSpace(p) || !System.IO.File.Exists(p)) return false;

                ProcessStartInfo psi;

                if (isMsi)
                {
                    psi = new ProcessStartInfo
                    {
                        FileName = "msiexec.exe",
                        Arguments = $"/i \"{p}\"",
                        UseShellExecute = true,
                        Verb = "runas"
                    };
                }
                else
                {
                    psi = new ProcessStartInfo
                    {
                        FileName = p,
                        Arguments = string.Empty,
                        UseShellExecute = true,
                        Verb = "runas"
                    };
                }

                using var proc = Process.Start(psi);
                if (proc == null) return false;
                proc.WaitForExit();
                return proc.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        }

        private static async Task<List<VersionRecord>> FetchVersionRecordsAsync(string runtimeKey, bool includePrerelease)
        {
            return runtimeKey switch
            {
                "node" => await FetchNodeVersionRecordsAsync(includePrerelease),
                "go" => await FetchGoVersionRecordsAsync(),
                "python" => await FetchPythonVersionRecordsAsync(),
                "git" => await FetchGitVersionRecordsAsync(includePrerelease),
                "ruby" => await FetchRubyInstallerVersionRecordsAsync(includePrerelease),
                "cmake" => await FetchCMakeVersionRecordsAsync(includePrerelease),
                "dotnet" => await FetchDotNetSdkVersionRecordsAsync(includePrerelease),
                "java" => await FetchOpenJdkVersionRecordsAsync(includePrerelease),
                "rustup" => new List<VersionRecord>(),
                _ => new List<VersionRecord>()
            };
        }

        private static DateOnly? TryParseDateOnly(string? s)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(s)) return null;
                // Prefer DateOnly parsing for yyyy-MM-dd.
                if (DateOnly.TryParse(s, out var d)) return d;
                if (DateTime.TryParse(s, out var dt)) return DateOnly.FromDateTime(dt.ToUniversalTime());
                return null;
            }
            catch
            {
                return null;
            }
        }

        private static bool IsFutureDate(DateOnly? d)
        {
            if (!d.HasValue) return false;
            return d.Value > DateOnly.FromDateTime(DateTime.UtcNow);
        }

        private static async Task<List<VersionRecord>> FetchGitVersionRecordsAsync(bool includePrerelease)
        {
            try
            {
                var list = new List<VersionRecord>();

                for (var page = 1; page <= 50; page++)
                {
                    var url = $"https://api.github.com/repos/git-for-windows/git/releases?per_page=100&page={page}";
                    var json = await TryGetStringAsync(url);
                    if (string.IsNullOrWhiteSpace(json)) break;
                    using var doc = JsonDocument.Parse(json);

                    var any = false;
                    foreach (var rel in doc.RootElement.EnumerateArray())
                    {
                        any = true;
                        var isPre = rel.TryGetProperty("prerelease", out var pe) && pe.ValueKind == JsonValueKind.True;
                        var isDraft = rel.TryGetProperty("draft", out var de) && de.ValueKind == JsonValueKind.True;
                        if (isDraft) continue;
                        if (!includePrerelease && isPre) continue;

                        var tag = rel.TryGetProperty("tag_name", out var te) ? (te.GetString() ?? string.Empty) : string.Empty;
                        var clean = tag.TrimStart('v');
                        if (string.IsNullOrWhiteSpace(clean)) continue;
                        clean = clean.Split(' ').FirstOrDefault() ?? clean;

                        var date = rel.TryGetProperty("published_at", out var pa) && pa.ValueKind == JsonValueKind.String
                            ? TryParseDateOnly(pa.GetString())
                            : null;

                        if (isPre && IsFutureDate(date)) continue;

                        list.Add(new VersionRecord(Display: clean, Value: clean, ReleaseDate: date, IsPrerelease: isPre || IsPrereleaseLike(clean, clean)));
                    }

                    if (!any) break;
                }

                var distinct = list
                    .GroupBy(v => v.Value, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.OrderByDescending(x => x.ReleaseDate.HasValue).ThenByDescending(x => x.ReleaseDate).First())
                    .ToList();
                if (distinct.Count > 0) return distinct;

                // Fallback: Atom feed avoids API rate limiting.
                return await FetchGitVersionRecordsFromAtomAsync(includePrerelease);
            }
            catch
            {
                return await FetchGitVersionRecordsFromAtomAsync(includePrerelease);
            }
        }

        private static async Task<List<VersionRecord>> FetchGitVersionRecordsFromAtomAsync(bool includePrerelease)
        {
            try
            {
                var xml = await TryGetStringAsync("https://github.com/git-for-windows/git/releases.atom");
                if (string.IsNullOrWhiteSpace(xml)) return new List<VersionRecord>();

                var doc = XDocument.Parse(xml, LoadOptions.None);
                var list = new List<VersionRecord>();

                foreach (var entry in doc.Descendants().Where(e => e.Name.LocalName == "entry"))
                {
                    var updated = entry.Elements().FirstOrDefault(e => e.Name.LocalName == "updated")?.Value;
                    var date = TryParseDateOnly(updated);

                    var link = entry.Descendants().FirstOrDefault(e => e.Name.LocalName == "link" && (e.Attribute("rel")?.Value ?? "").Equals("alternate", StringComparison.OrdinalIgnoreCase))
                        ?? entry.Descendants().FirstOrDefault(e => e.Name.LocalName == "link");
                    var href = link?.Attribute("href")?.Value;
                    if (string.IsNullOrWhiteSpace(href)) continue;
                    href = WebUtility.HtmlDecode(href);
                    var idx = href.IndexOf("/releases/tag/", StringComparison.OrdinalIgnoreCase);
                    if (idx < 0) continue;
                    var tag = href.Substring(idx + "/releases/tag/".Length);
                    if (string.IsNullOrWhiteSpace(tag)) continue;
                    tag = tag.Split('?')[0];
                    tag = tag.Split('#')[0];
                    tag = tag.Trim().Trim('"');
                    var clean = tag.TrimStart('v');
                    if (string.IsNullOrWhiteSpace(clean)) continue;

                    var isPre = IsPrereleaseLike(clean, clean);
                    if (!includePrerelease && isPre) continue;
                    if (isPre && IsFutureDate(date)) continue;

                    list.Add(new VersionRecord(Display: clean, Value: clean, ReleaseDate: date, IsPrerelease: isPre));
                }

                return list
                    .GroupBy(v => v.Value, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.OrderByDescending(x => x.ReleaseDate.HasValue).ThenByDescending(x => x.ReleaseDate).First())
                    .ToList();
            }
            catch
            {
                return new List<VersionRecord>();
            }
        }

        private static async Task<List<VersionRecord>> FetchRubyInstallerVersionRecordsAsync(bool includePrerelease)
        {
            try
            {
                var list = new List<VersionRecord>();

                for (var page = 1; page <= 50; page++)
                {
                    var url = $"https://api.github.com/repos/oneclick/rubyinstaller2/releases?per_page=100&page={page}";
                    var json = await TryGetStringAsync(url);
                    if (string.IsNullOrWhiteSpace(json)) break;
                    using var doc = JsonDocument.Parse(json);

                    var any = false;
                    foreach (var rel in doc.RootElement.EnumerateArray())
                    {
                        any = true;
                        var isPre = rel.TryGetProperty("prerelease", out var pe) && pe.ValueKind == JsonValueKind.True;
                        var isDraft = rel.TryGetProperty("draft", out var de) && de.ValueKind == JsonValueKind.True;
                        if (isDraft) continue;
                        if (!includePrerelease && isPre) continue;

                        var date = rel.TryGetProperty("published_at", out var pa) && pa.ValueKind == JsonValueKind.String
                            ? TryParseDateOnly(pa.GetString())
                            : null;
                        if (isPre && IsFutureDate(date)) continue;

                        if (!rel.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) continue;
                        foreach (var a in assets.EnumerateArray())
                        {
                            var name = a.TryGetProperty("name", out var ne) ? ne.GetString() : null;
                            if (string.IsNullOrWhiteSpace(name)) continue;

                            // Example: rubyinstaller-devkit-3.3.0-1-x64.exe
                            var m = Regex.Match(name, @"rubyinstaller-devkit-(\d+\.\d+\.\d+)-", RegexOptions.IgnoreCase);
                            if (!m.Success) continue;
                            var ver = m.Groups[1].Value;
                            if (string.IsNullOrWhiteSpace(ver)) continue;

                            list.Add(new VersionRecord(Display: ver, Value: ver, ReleaseDate: date, IsPrerelease: isPre || IsPrereleaseLike(ver, ver)));
                        }
                    }

                    if (!any) break;
                }

                return list
                    .GroupBy(v => v.Value, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.OrderByDescending(x => x.ReleaseDate.HasValue).ThenByDescending(x => x.ReleaseDate).First())
                    .ToList();
            }
            catch
            {
                return new List<VersionRecord>();
            }
        }

        private static async Task<List<VersionRecord>> FetchCMakeVersionRecordsAsync(bool includePrerelease)
        {
            try
            {
                var list = new List<VersionRecord>();

                for (var page = 1; page <= 50; page++)
                {
                    var url = $"https://api.github.com/repos/Kitware/CMake/releases?per_page=100&page={page}";
                    var json = await TryGetStringAsync(url);
                    if (string.IsNullOrWhiteSpace(json)) break;
                    using var doc = JsonDocument.Parse(json);

                    var any = false;
                    foreach (var rel in doc.RootElement.EnumerateArray())
                    {
                        any = true;
                        var isPre = rel.TryGetProperty("prerelease", out var pe) && pe.ValueKind == JsonValueKind.True;
                        var isDraft = rel.TryGetProperty("draft", out var de) && de.ValueKind == JsonValueKind.True;
                        if (isDraft) continue;
                        if (!includePrerelease && isPre) continue;

                        var tag = rel.TryGetProperty("tag_name", out var te) ? (te.GetString() ?? string.Empty) : string.Empty;
                        var clean = tag.TrimStart('v');
                        if (string.IsNullOrWhiteSpace(clean)) continue;

                        var date = rel.TryGetProperty("published_at", out var pa) && pa.ValueKind == JsonValueKind.String
                            ? TryParseDateOnly(pa.GetString())
                            : null;
                        if (isPre && IsFutureDate(date)) continue;

                        list.Add(new VersionRecord(Display: clean, Value: clean, ReleaseDate: date, IsPrerelease: isPre || IsPrereleaseLike(clean, clean)));
                    }

                    if (!any) break;
                }

                return list
                    .GroupBy(v => v.Value, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.OrderByDescending(x => x.ReleaseDate.HasValue).ThenByDescending(x => x.ReleaseDate).First())
                    .ToList();
            }
            catch
            {
                return new List<VersionRecord>();
            }
        }

        private static async Task<List<VersionRecord>> FetchDotNetSdkVersionRecordsAsync(bool includePrerelease)
        {
            try
            {
                var list = new List<VersionRecord>();
                var channels = await FetchDotNetSupportedChannelsAsync();
                foreach (var channel in channels)
                {
                    var json = await _http.GetStringAsync(channel.ReleasesJsonUrl);
                    using var doc = JsonDocument.Parse(json);

                    void AddSdkVersionsFromArray(JsonElement arr, bool treatAsPrerelease)
                    {
                        if (arr.ValueKind != JsonValueKind.Array) return;
                        foreach (var rel in arr.EnumerateArray())
                        {
                            DateOnly? date = null;
                            if (rel.TryGetProperty("release-date", out var rde) && rde.ValueKind == JsonValueKind.String)
                            {
                                date = TryParseDateOnly(rde.GetString());
                            }
                            // Avoid showing not-yet-released entries that appear in metadata.
                            if (IsFutureDate(date)) continue;
                            if (!rel.TryGetProperty("sdk", out var sdk)) continue;
                            var sdkVer = sdk.TryGetProperty("version", out var ve) ? ve.GetString() : null;
                            if (string.IsNullOrWhiteSpace(sdkVer)) continue;
                            var isPre = treatAsPrerelease || IsPrereleaseLike(sdkVer, sdkVer);
                            if (isPre && !includePrerelease) continue;
                            list.Add(new VersionRecord(Display: sdkVer, Value: sdkVer, ReleaseDate: date, IsPrerelease: isPre));
                        }
                    }

                    if (doc.RootElement.TryGetProperty("releases", out var releases))
                    {
                        AddSdkVersionsFromArray(releases, treatAsPrerelease: false);
                    }

                    if (includePrerelease && doc.RootElement.TryGetProperty("releases-preview", out var previewReleases))
                    {
                        AddSdkVersionsFromArray(previewReleases, treatAsPrerelease: true);
                    }
                }

                return list
                    .GroupBy(v => v.Value, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.OrderByDescending(x => x.ReleaseDate.HasValue).ThenByDescending(x => x.ReleaseDate).First())
                    .ToList();
            }
            catch
            {
                return new List<VersionRecord>();
            }
        }

        private static List<VersionRecord> ExtractAdoptiumReleaseVersionRecords(JsonElement root, bool isPrerelease, bool includePrerelease)
        {
            var list = new List<VersionRecord>();
            try
            {
                JsonElement versions;
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("versions", out versions) && versions.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in versions.EnumerateArray())
                    {
                        if (el.ValueKind != JsonValueKind.Object) continue;

                        string? value = null;
                        if (el.TryGetProperty("release_name", out var rn) && rn.ValueKind == JsonValueKind.String)
                        {
                            value = rn.GetString();
                        }
                        if (string.IsNullOrWhiteSpace(value) && el.TryGetProperty("openjdk_version", out var ov) && ov.ValueKind == JsonValueKind.String)
                        {
                            value = ov.GetString();
                        }
                        if (string.IsNullOrWhiteSpace(value) && el.TryGetProperty("semver", out var sv) && sv.ValueKind == JsonValueKind.String)
                        {
                            value = sv.GetString();
                        }
                        if (string.IsNullOrWhiteSpace(value)) continue;
                        value = value.Trim();

                        if (isPrerelease)
                        {
                            if (!includePrerelease) continue;
                            if (!IsLikelyPublishedJavaPrereleaseReleaseName(value)) continue;
                        }

                        DateOnly? date = null;
                        if (el.TryGetProperty("release_date", out var rd) && rd.ValueKind == JsonValueKind.String)
                        {
                            date = TryParseDateOnly(rd.GetString());
                        }
                        else if (el.TryGetProperty("releaseDate", out var rd2) && rd2.ValueKind == JsonValueKind.String)
                        {
                            date = TryParseDateOnly(rd2.GetString());
                        }

                        if (isPrerelease && IsFutureDate(date)) continue;

                        list.Add(new VersionRecord(Display: value, Value: value, ReleaseDate: date, IsPrerelease: isPrerelease || IsPrereleaseLike(value, value)));
                    }
                }
                else if (root.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in root.EnumerateArray())
                    {
                        if (el.ValueKind != JsonValueKind.Object) continue;
                        var value = el.TryGetProperty("release_name", out var rn) && rn.ValueKind == JsonValueKind.String ? rn.GetString() : null;
                        if (string.IsNullOrWhiteSpace(value)) continue;
                        value = value.Trim();
                        if (isPrerelease)
                        {
                            if (!includePrerelease) continue;
                            if (!IsLikelyPublishedJavaPrereleaseReleaseName(value)) continue;
                        }
                        DateOnly? date = null;
                        if (el.TryGetProperty("release_date", out var rd) && rd.ValueKind == JsonValueKind.String) date = TryParseDateOnly(rd.GetString());
                        if (isPrerelease && IsFutureDate(date)) continue;
                        list.Add(new VersionRecord(Display: value, Value: value, ReleaseDate: date, IsPrerelease: isPrerelease || IsPrereleaseLike(value, value)));
                    }
                }
            }
            catch
            {
                // ignore
            }
            return list;
        }

        private static async Task<List<VersionRecord>> FetchOpenJdkVersionRecordsAsync(bool includePrerelease)
        {
            try
            {
                // Attempt to get dated release versions from Adoptium; fall back to release_names if needed.
                var availableJson = await _http.GetStringAsync("https://api.adoptium.net/v3/info/available_releases");
                using var availableDoc = JsonDocument.Parse(availableJson);

                var majors = new List<int>();
                if (availableDoc.RootElement.TryGetProperty("available_lts_releases", out var lts) && lts.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in lts.EnumerateArray())
                    {
                        if (el.TryGetInt32(out var i) && i > 0) majors.Add(i);
                    }
                }
                if (availableDoc.RootElement.TryGetProperty("available_releases", out var all) && all.ValueKind == JsonValueKind.Array)
                {
                    var last = -1;
                    foreach (var el in all.EnumerateArray())
                    {
                        if (el.TryGetInt32(out var i) && i > 0) last = i;
                    }
                    if (last > 0) majors.Add(last);
                }
                majors = majors.Distinct().Where(m => m > 0).OrderByDescending(m => m).ToList();
                if (majors.Count == 0) return new List<VersionRecord>();

                var gate = new System.Threading.SemaphoreSlim(initialCount: 3, maxCount: 3);
                var tasks = majors.Select(async major =>
                {
                    await gate.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        var combined = new List<VersionRecord>();

                        // GA (dated)
                        try
                        {
                            var urlGa = $"https://api.adoptium.net/v3/info/release_versions?feature_releases={major}&release_type=ga";
                            var jsonGa = await _http.GetStringAsync(urlGa).ConfigureAwait(false);
                            using var docGa = JsonDocument.Parse(jsonGa);
                            combined.AddRange(ExtractAdoptiumReleaseVersionRecords(docGa.RootElement, isPrerelease: false, includePrerelease: includePrerelease));
                        }
                        catch { }

                        // EA/prerelease (dated)
                        if (includePrerelease)
                        {
                            try
                            {
                                var urlEa = $"https://api.adoptium.net/v3/info/release_versions?feature_releases={major}&release_type=ea";
                                var jsonEa = await _http.GetStringAsync(urlEa).ConfigureAwait(false);
                                using var docEa = JsonDocument.Parse(jsonEa);
                                combined.AddRange(ExtractAdoptiumReleaseVersionRecords(docEa.RootElement, isPrerelease: true, includePrerelease: includePrerelease));
                            }
                            catch { }
                        }

                        // If the dated endpoint isn't returning much, fall back to release_names to keep the list rich.
                        if (combined.Count < 20)
                        {
                            try
                            {
                                var urlNamesGa = $"https://api.adoptium.net/v3/info/release_names?feature_releases={major}&release_type=ga";
                                var jsonNamesGa = await _http.GetStringAsync(urlNamesGa).ConfigureAwait(false);
                                using var docNamesGa = JsonDocument.Parse(jsonNamesGa);
                                foreach (var name in ExtractAdoptiumReleaseNames(docNamesGa.RootElement))
                                {
                                    if (string.IsNullOrWhiteSpace(name)) continue;
                                    combined.Add(new VersionRecord(Display: name.Trim(), Value: name.Trim(), ReleaseDate: null, IsPrerelease: false));
                                }
                            }
                            catch { }

                            if (includePrerelease)
                            {
                                try
                                {
                                    var urlNamesEa = $"https://api.adoptium.net/v3/info/release_names?feature_releases={major}&release_type=ea";
                                    var jsonNamesEa = await _http.GetStringAsync(urlNamesEa).ConfigureAwait(false);
                                    using var docNamesEa = JsonDocument.Parse(jsonNamesEa);
                                    foreach (var name in ExtractAdoptiumReleaseNames(docNamesEa.RootElement).Where(IsLikelyPublishedJavaPrereleaseReleaseName))
                                    {
                                        if (string.IsNullOrWhiteSpace(name)) continue;
                                        var n = name.Trim();
                                        combined.Add(new VersionRecord(Display: n, Value: n, ReleaseDate: null, IsPrerelease: true));
                                    }
                                }
                                catch { }
                            }

                            // Also merge tag history to maximize coverage.
                            try
                            {
                                foreach (var name in await FetchTemurinReleaseNamesFromGitHubTagsAsync(major).ConfigureAwait(false))
                                {
                                    if (string.IsNullOrWhiteSpace(name)) continue;
                                    var n = name.Trim();
                                    // Tags are GA releases; keep as stable.
                                    combined.Add(new VersionRecord(Display: n, Value: n, ReleaseDate: null, IsPrerelease: false));
                                }
                            }
                            catch { }
                        }

                        return combined;
                    }
                    catch
                    {
                        return new List<VersionRecord>();
                    }
                    finally
                    {
                        try { gate.Release(); } catch { }
                    }
                }).ToList();

                var results = await Task.WhenAll(tasks).ConfigureAwait(false);
                var list = new List<VersionRecord>();
                foreach (var r in results)
                {
                    if (r == null) continue;
                    list.AddRange(r);
                }

                // Dedup by Value; prefer those with a date.
                return list
                    .Where(v => !string.IsNullOrWhiteSpace(v.Value))
                    .GroupBy(v => v.Value, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.OrderByDescending(x => x.ReleaseDate.HasValue).ThenByDescending(x => x.ReleaseDate).First())
                    .ToList();
            }
            catch
            {
                return new List<VersionRecord>();
            }
        }

        private static async Task<(string Url, string FileName, bool IsMsi)?> ResolveInstallerAsync(string runtimeKey, string? version)
        {
            return runtimeKey switch
            {
                "python" => ResolvePythonInstaller(version),
                "node" => ResolveNodeInstaller(version),
                "go" => await ResolveGoInstallerAsync(version),
                "git" => await ResolveGitInstallerAsync(version),
                "ruby" => await ResolveRubyInstallerAsync(version),
                "cmake" => await ResolveCMakeInstallerAsync(version),
                "dotnet" => await ResolveDotNetInstallerAsync(version),
                "java" => await ResolveOpenJdkInstallerAsync(version),
                "rustup" => ResolveRustupInstaller(),
                _ => null
            };
        }

        private static (string Url, string FileName, bool IsMsi)? ResolvePythonInstaller(string? version)
        {
            try
            {
                // Python publishes installers on python.org FTP.
                var v = (version ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(v)) return null;

                var is64 = Environment.Is64BitOperatingSystem;
                var file = is64 ? $"python-{v}-amd64.exe" : $"python-{v}.exe";
                var url = $"https://www.python.org/ftp/python/{v}/{file}";
                return (url, file, false);
            }
            catch { return null; }
        }

        private static (string Url, string FileName, bool IsMsi)? ResolveNodeInstaller(string? version)
        {
            try
            {
                // Node publishes MSIs under nodejs.org/dist.
                var v = (version ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(v)) return null;

                // Our versions are in form v20.11.0
                var vv = v.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? v : "v" + v;
                var is64 = Environment.Is64BitOperatingSystem;
                var arch = is64 ? "x64" : "x86";
                var file = $"node-{vv}-{arch}.msi";
                var url = $"https://nodejs.org/dist/{vv}/{file}";
                return (url, file, true);
            }
            catch { return null; }
        }

        private static (string Url, string FileName, bool IsMsi)? ResolveRustupInstaller()
        {
            try
            {
                var is64 = Environment.Is64BitOperatingSystem;
                var url = is64 ? "https://win.rustup.rs/x86_64" : "https://win.rustup.rs/i686";
                var file = is64 ? "rustup-init-x86_64.exe" : "rustup-init-i686.exe";
                return (url, file, false);
            }
            catch { return null; }
        }

        private static async Task<(string Url, string FileName, bool IsMsi)?> ResolveGoInstallerAsync(string? version)
        {
            try
            {
                var v = (version ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(v)) return null;
                // Accept either "go1.22.1" or "1.22.1".
                var goVer = v.StartsWith("go", StringComparison.OrdinalIgnoreCase) ? v : "go" + v;

                // Use go.dev JSON to find the right MSI URL.
                var json = await _http.GetStringAsync("https://go.dev/dl/?mode=json");
                using var doc = JsonDocument.Parse(json);
                foreach (var rel in doc.RootElement.EnumerateArray())
                {
                    var ver = rel.TryGetProperty("version", out var ve) ? ve.GetString() : null;
                    if (!string.Equals(ver, goVer, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!rel.TryGetProperty("files", out var files)) continue;
                    foreach (var f in files.EnumerateArray())
                    {
                        var os = f.TryGetProperty("os", out var ose) ? ose.GetString() : null;
                        var arch = f.TryGetProperty("arch", out var ae) ? ae.GetString() : null;
                        var kind = f.TryGetProperty("kind", out var ke) ? ke.GetString() : null;
                        var fn = f.TryGetProperty("filename", out var fne) ? fne.GetString() : null;
                        if (os != "windows") continue;
                        if (Environment.Is64BitOperatingSystem && arch != "amd64") continue;
                        if (!Environment.Is64BitOperatingSystem && arch != "386") continue;
                        if (kind != "installer") continue;
                        if (string.IsNullOrWhiteSpace(fn)) continue;
                        var url = "https://go.dev/dl/" + fn;
                        return (url, fn, true);
                    }
                }
                return null;
            }
            catch
            {
                return null;
            }
        }

        private static async Task<(string Url, string FileName, bool IsMsi)?> ResolveGitInstallerAsync(string? version)
        {
            try
            {
                var v = (version ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(v)) return null;

                // Git for Windows publishes installers on GitHub.
                for (var page = 1; page <= 50; page++)
                {
                    var url = $"https://api.github.com/repos/git-for-windows/git/releases?per_page=100&page={page}";
                    var releasesJson = await _http.GetStringAsync(url);
                    using var doc = JsonDocument.Parse(releasesJson);

                    var any = false;
                    foreach (var rel in doc.RootElement.EnumerateArray())
                    {
                        any = true;
                        var tag = rel.TryGetProperty("tag_name", out var te) ? (te.GetString() ?? string.Empty) : string.Empty;
                        var clean = tag.TrimStart('v');
                        if (!clean.StartsWith(v, StringComparison.OrdinalIgnoreCase)) continue;

                        if (!rel.TryGetProperty("assets", out var assets)) continue;
                        foreach (var a in assets.EnumerateArray())
                        {
                            var name = a.TryGetProperty("name", out var ne) ? ne.GetString() : null;
                            var dl = a.TryGetProperty("browser_download_url", out var ue) ? ue.GetString() : null;
                            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dl)) continue;
                            if (!name.EndsWith("-64-bit.exe", StringComparison.OrdinalIgnoreCase)) continue;
                            return (dl, name, false);
                        }
                    }

                    if (!any) break;
                }
                return null;
            }
            catch
            {
                return null;
            }
        }

        private static async Task<(string Url, string FileName, bool IsMsi)?> ResolveRubyInstallerAsync(string? version)
        {
            try
            {
                var v = (version ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(v)) return null;

                for (var page = 1; page <= 50; page++)
                {
                    var url = $"https://api.github.com/repos/oneclick/rubyinstaller2/releases?per_page=100&page={page}";
                    var releasesJson = await _http.GetStringAsync(url);
                    using var doc = JsonDocument.Parse(releasesJson);

                    var any = false;
                    foreach (var rel in doc.RootElement.EnumerateArray())
                    {
                        any = true;
                        if (!rel.TryGetProperty("assets", out var assets)) continue;
                        foreach (var a in assets.EnumerateArray())
                        {
                            var name = a.TryGetProperty("name", out var ne) ? ne.GetString() : null;
                            var dl = a.TryGetProperty("browser_download_url", out var ue) ? ue.GetString() : null;
                            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dl)) continue;

                            // Example: rubyinstaller-devkit-3.3.0-1-x64.exe
                            if (!name.EndsWith("-x64.exe", StringComparison.OrdinalIgnoreCase)) continue;
                            if (!name.Contains("devkit", StringComparison.OrdinalIgnoreCase)) continue;
                            if (!name.Contains(v, StringComparison.OrdinalIgnoreCase)) continue;
                            return (dl, name, false);
                        }
                    }

                    if (!any) break;
                }
                return null;
            }
            catch
            {
                return null;
            }
        }

        private static async Task<(string Url, string FileName, bool IsMsi)?> ResolveCMakeInstallerAsync(string? version)
        {
            try
            {
                var v = (version ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(v)) return null;

                for (var page = 1; page <= 50; page++)
                {
                    var url = $"https://api.github.com/repos/Kitware/CMake/releases?per_page=100&page={page}";
                    var releasesJson = await _http.GetStringAsync(url);
                    using var doc = JsonDocument.Parse(releasesJson);

                    var any = false;
                    foreach (var rel in doc.RootElement.EnumerateArray())
                    {
                        any = true;
                        var tag = rel.TryGetProperty("tag_name", out var te) ? (te.GetString() ?? string.Empty) : string.Empty;
                        var clean = tag.TrimStart('v');
                        if (!string.Equals(clean, v, StringComparison.OrdinalIgnoreCase) && !clean.StartsWith(v, StringComparison.OrdinalIgnoreCase)) continue;

                        if (!rel.TryGetProperty("assets", out var assets)) continue;
                        foreach (var a in assets.EnumerateArray())
                        {
                            var name = a.TryGetProperty("name", out var ne) ? ne.GetString() : null;
                            var dl = a.TryGetProperty("browser_download_url", out var ue) ? ue.GetString() : null;
                            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dl)) continue;
                            if (!name.EndsWith("-windows-x86_64.msi", StringComparison.OrdinalIgnoreCase)) continue;
                            return (dl, name, true);
                        }
                    }

                    if (!any) break;
                }
                return null;
            }
            catch
            {
                return null;
            }
        }

        private static async Task<(string Url, string FileName, bool IsMsi)?> ResolveDotNetInstallerAsync(string? version)
        {
            try
            {
                var v = (version ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(v)) return null;

                // Use .NET release index so we always include the current major (e.g., .NET 10).
                var channels = await FetchDotNetSupportedChannelsAsync();
                foreach (var channel in channels)
                {
                    var json = await _http.GetStringAsync(channel.ReleasesJsonUrl);
                    using var doc = JsonDocument.Parse(json);
                    if (!doc.RootElement.TryGetProperty("releases", out var releases)) continue;

                    foreach (var rel in releases.EnumerateArray())
                    {
                        if (!rel.TryGetProperty("sdk", out var sdk)) continue;
                        var sdkVer = sdk.TryGetProperty("version", out var ve) ? ve.GetString() : null;
                        if (!string.Equals(sdkVer, v, StringComparison.OrdinalIgnoreCase)) continue;
                        if (!sdk.TryGetProperty("files", out var files)) continue;
                        foreach (var f in files.EnumerateArray())
                        {
                            var rid = f.TryGetProperty("rid", out var re) ? re.GetString() : null;
                            var name = f.TryGetProperty("name", out var ne) ? ne.GetString() : null;
                            var url = f.TryGetProperty("url", out var ue) ? ue.GetString() : null;
                            if (string.IsNullOrWhiteSpace(rid) || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url)) continue;
                            if (rid != "win-x64") continue;
                            if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                            return (url, name, false);
                        }
                    }
                }

                return null;
            }
            catch
            {
                return null;
            }
        }

        private static async Task<(string Url, string FileName, bool IsMsi)?> ResolveOpenJdkInstallerAsync(string? version)
        {
            try
            {
                // Use Adoptium's installer redirect endpoint. This avoids having to interpret
                // differing version formats (e.g., jdk8uXXX-bYY vs 21.0.6+7-LTS).
                // It also works well with the full release_name values returned by release_names.

                var wanted = (version ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(wanted)) return null;

                // The endpoint expects a release_name; accept both "jdk-21.0.6+7" and "21.0.6+7" inputs.
                // For modern versions we can prefix with jdk- if missing.
                var releaseName = wanted;
                if (!releaseName.StartsWith("jdk", StringComparison.OrdinalIgnoreCase))
                {
                    releaseName = "jdk-" + releaseName;
                }

                // /installer/version/{release_name}/{os}/{arch}/{image_type}/{jvm_impl}/{heap_size}/{vendor}
                var url = "https://api.adoptium.net/v3/installer/version/" + Uri.EscapeDataString(releaseName)
                    + "/windows/x64/jdk/hotspot/normal/eclipse";

                using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                if (!resp.IsSuccessStatusCode) return null;

                // Follow redirects; HttpClient does by default. Use final request URI.
                var finalUri = resp.RequestMessage?.RequestUri;
                if (finalUri == null) return null;
                var file = Path.GetFileName(finalUri.LocalPath);
                if (string.IsNullOrWhiteSpace(file)) file = "openjdk-installer.msi";
                if (!file.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)) return null;
                return (finalUri.ToString(), file, true);
            }
            catch
            {
                return null;
            }
        }

        private static async Task<string> DownloadToTempAsync(string url, string fileName)
        {
            var safeName = string.IsNullOrWhiteSpace(fileName) ? "installer.bin" : fileName;
            var tempPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), safeName);

            using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            resp.EnsureSuccessStatusCode();
            await using var src = await resp.Content.ReadAsStreamAsync();
            await using var dst = System.IO.File.Create(tempPath);
            await src.CopyToAsync(dst);
            return tempPath;
        }

        private static async Task<List<VersionRecord>> FetchNodeVersionRecordsAsync(bool includePrerelease)
        {
            try
            {
                var json = await _http.GetStringAsync("https://nodejs.org/dist/index.json");
                using var doc = JsonDocument.Parse(json);
                var list = new List<VersionRecord>();
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    var v = el.TryGetProperty("version", out var ve) ? ve.GetString() : null;
                    if (string.IsNullOrWhiteSpace(v)) continue;

                    DateOnly? date = null;
                    if (el.TryGetProperty("date", out var de) && de.ValueKind == JsonValueKind.String)
                    {
                        var ds = de.GetString();
                        if (!string.IsNullOrWhiteSpace(ds) && DateOnly.TryParse(ds, out var d)) date = d;
                    }

                    list.Add(new VersionRecord(Display: v, Value: v, ReleaseDate: date, IsPrerelease: false));
                }

                if (includePrerelease)
                {
                    // Node prereleases (RC) are published under a separate official index.
                    // Nightlies exist too, but those are effectively "unreleased" and are intentionally not included.
                    list.AddRange(await FetchNodeRcVersionRecordsAsync());
                }

                return list
                    .Where(v => v.ReleaseDate == null || v.ReleaseDate.Value <= DateOnly.FromDateTime(DateTime.UtcNow))
                    .GroupBy(v => v.Value, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First())
                    .ToList();
            }
            catch
            {
                return new List<VersionRecord>();
            }
        }

        private static async Task<List<VersionRecord>> FetchNodeRcVersionRecordsAsync()
        {
            try
            {
                var json = await _http.GetStringAsync("https://nodejs.org/download/rc/index.json");
                using var doc = JsonDocument.Parse(json);
                var list = new List<VersionRecord>();
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    var v = el.TryGetProperty("version", out var ve) ? ve.GetString() : null;
                    if (string.IsNullOrWhiteSpace(v)) continue;

                    DateOnly? date = null;
                    if (el.TryGetProperty("date", out var de) && de.ValueKind == JsonValueKind.String)
                    {
                        var ds = de.GetString();
                        if (!string.IsNullOrWhiteSpace(ds) && DateOnly.TryParse(ds, out var d)) date = d;
                    }

                    list.Add(new VersionRecord(Display: v, Value: v, ReleaseDate: date, IsPrerelease: true));
                }
                return list
                    .Where(v => v.ReleaseDate == null || v.ReleaseDate.Value <= DateOnly.FromDateTime(DateTime.UtcNow))
                    .ToList();
            }
            catch
            {
                return new List<VersionRecord>();
            }
        }

        private static async Task<List<VersionRecord>> FetchGoVersionRecordsAsync()
        {
            try
            {
                var json = await _http.GetStringAsync("https://go.dev/dl/?mode=json&include=all");
                using var doc = JsonDocument.Parse(json);
                var list = new List<VersionRecord>();
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    var v = el.TryGetProperty("version", out var ve) ? ve.GetString() : null;
                    if (string.IsNullOrWhiteSpace(v)) continue;

                    DateOnly? date = null;
                    if (el.TryGetProperty("time", out var te) && te.ValueKind == JsonValueKind.String)
                    {
                        var ts = te.GetString();
                        if (!string.IsNullOrWhiteSpace(ts) && DateTime.TryParse(ts, out var dt))
                        {
                            date = DateOnly.FromDateTime(dt.ToUniversalTime());
                        }
                    }

                    var isPre = IsPrereleaseLike(v, v);
                    list.Add(new VersionRecord(Display: v, Value: v, ReleaseDate: date, IsPrerelease: isPre));
                }
                return list
                    .Where(v => v.ReleaseDate == null || v.ReleaseDate.Value <= DateOnly.FromDateTime(DateTime.UtcNow))
                    .GroupBy(v => v.Value, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First())
                    .ToList();
            }
            catch
            {
                return new List<VersionRecord>();
            }
        }

        private static async Task<List<VersionRecord>> FetchPythonVersionRecordsAsync()
        {
            try
            {
                // Simple directory listing scrape.
                var html = await _http.GetStringAsync("https://www.python.org/ftp/python/");

                // Try to capture date per directory row; fallback to version-only if parsing fails.
                // Date format on python.org is typically like "21-Oct-2025".
                var rows = Regex.Matches(html,
                    @"href=""(?<ver>\d+\.\d+\.\d+(?:(?:a|b|rc)\d+)?)/""[^>]*>[^<]*</a>(?:(?!href=).){0,400}?(?<date>\d{2}-[A-Za-z]{3}-\d{4})",
                    RegexOptions.IgnoreCase | RegexOptions.Singleline);

                var list = new List<VersionRecord>();

                if (rows.Count > 0)
                {
                    foreach (Match m in rows)
                    {
                        var ver = m.Groups["ver"].Value;
                        if (string.IsNullOrWhiteSpace(ver)) continue;

                        DateOnly? date = null;
                        var ds = m.Groups["date"].Value;
                        if (!string.IsNullOrWhiteSpace(ds))
                        {
                            if (DateTime.TryParseExact(ds, "dd-MMM-yyyy", System.Globalization.CultureInfo.InvariantCulture,
                                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal,
                                out var dt))
                            {
                                date = DateOnly.FromDateTime(dt);
                            }
                        }

                        var isPre = IsPrereleaseLike(ver, ver);
                        list.Add(new VersionRecord(Display: ver, Value: ver, ReleaseDate: date, IsPrerelease: isPre));
                    }
                }
                else
                {
                    var matches = Regex.Matches(html, @"href=""(\d+\.\d+\.\d+(?:(?:a|b|rc)\d+)?)/""", RegexOptions.IgnoreCase);
                    foreach (Match m in matches)
                    {
                        var ver = m.Groups[1].Value;
                        if (string.IsNullOrWhiteSpace(ver)) continue;
                        var isPre = IsPrereleaseLike(ver, ver);
                        list.Add(new VersionRecord(Display: ver, Value: ver, ReleaseDate: null, IsPrerelease: isPre));
                    }
                }

                return list
                    .Where(v => v.ReleaseDate == null || v.ReleaseDate.Value <= DateOnly.FromDateTime(DateTime.UtcNow))
                    .GroupBy(v => v.Value, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First())
                    .ToList();
            }
            catch
            {
                return new List<VersionRecord>();
            }
        }

        private static async Task<List<string>> FetchGitVersionsAsync(bool includePrerelease)
        {
            try
            {
                var list = new List<string>();

                for (var page = 1; page <= 50; page++)
                {
                    var url = $"https://api.github.com/repos/git-for-windows/git/releases?per_page=100&page={page}";
                    var json = await TryGetStringAsync(url);
                    if (string.IsNullOrWhiteSpace(json)) break;
                    using var doc = JsonDocument.Parse(json);

                    var any = false;
                    foreach (var rel in doc.RootElement.EnumerateArray())
                    {
                        any = true;
                        var isPre = rel.TryGetProperty("prerelease", out var pe) && pe.ValueKind == JsonValueKind.True;
                        var isDraft = rel.TryGetProperty("draft", out var de) && de.ValueKind == JsonValueKind.True;
                        if (!includePrerelease && (isPre || isDraft)) continue;
                        var tag = rel.TryGetProperty("tag_name", out var te) ? (te.GetString() ?? string.Empty) : string.Empty;
                        var clean = tag.TrimStart('v');
                        if (string.IsNullOrWhiteSpace(clean)) continue;
                        clean = clean.Split(' ').FirstOrDefault() ?? clean;
                        list.Add(clean);
                    }

                    if (!any) break;
                }

                var distinct = list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (distinct.Count > 0) return distinct;

                // Fallback: Atom feed avoids API rate limiting.
                return await FetchGitVersionsFromAtomAsync();
            }
            catch
            {
                // Fallback: Atom feed avoids API rate limiting.
                return await FetchGitVersionsFromAtomAsync();
            }
        }

        private static async Task<List<string>> FetchGitVersionsFromAtomAsync()
        {
            try
            {
                var xml = await TryGetStringAsync("https://github.com/git-for-windows/git/releases.atom");
                if (string.IsNullOrWhiteSpace(xml)) return new List<string>();

                // Proper Atom parsing avoids weird entity artifacts showing up in the UI.
                var doc = XDocument.Parse(xml, LoadOptions.None);
                var list = new List<string>();

                foreach (var link in doc.Descendants().Where(e => e.Name.LocalName == "link"))
                {
                    var href = link.Attribute("href")?.Value;
                    if (string.IsNullOrWhiteSpace(href)) continue;
                    href = WebUtility.HtmlDecode(href);
                    var idx = href.IndexOf("/releases/tag/", StringComparison.OrdinalIgnoreCase);
                    if (idx < 0) continue;
                    var tag = href.Substring(idx + "/releases/tag/".Length);
                    if (string.IsNullOrWhiteSpace(tag)) continue;
                    tag = tag.Split('?')[0];
                    tag = tag.Split('#')[0];
                    tag = tag.Trim().Trim('"');
                    var clean = tag.TrimStart('v');
                    if (string.IsNullOrWhiteSpace(clean)) continue;
                    list.Add(clean);
                }

                // If XML parsing doesn't find links (unexpected), fall back to a safe regex + decode.
                if (list.Count == 0)
                {
                    var matches = Regex.Matches(xml, @"/releases/tag/(?<tag>[^""<\s]+)", RegexOptions.IgnoreCase);
                    foreach (Match m in matches)
                    {
                        var tag = WebUtility.HtmlDecode(m.Groups["tag"].Value);
                        if (string.IsNullOrWhiteSpace(tag)) continue;
                        var clean = tag.Trim().Trim('"').TrimStart('v');
                        if (string.IsNullOrWhiteSpace(clean)) continue;
                        list.Add(clean);
                    }
                }

                return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch
            {
                return new List<string>();
            }
        }

        private static async Task<List<string>> FetchRubyInstallerVersionsAsync(bool includePrerelease)
        {
            try
            {
                var list = new List<string>();

                for (var page = 1; page <= 50; page++)
                {
                    var url = $"https://api.github.com/repos/oneclick/rubyinstaller2/releases?per_page=100&page={page}";
                    var json = await _http.GetStringAsync(url);
                    using var doc = JsonDocument.Parse(json);

                    var any = false;
                    foreach (var rel in doc.RootElement.EnumerateArray())
                    {
                        any = true;
                        var isPre = rel.TryGetProperty("prerelease", out var pe) && pe.ValueKind == JsonValueKind.True;
                        var isDraft = rel.TryGetProperty("draft", out var de) && de.ValueKind == JsonValueKind.True;
                        if (!includePrerelease && (isPre || isDraft)) continue;
                        if (!rel.TryGetProperty("assets", out var assets)) continue;
                        foreach (var a in assets.EnumerateArray())
                        {
                            var name = a.TryGetProperty("name", out var ne) ? ne.GetString() : null;
                            if (string.IsNullOrWhiteSpace(name)) continue;
                            var m = Regex.Match(name, @"rubyinstaller-devkit-(\d+\.\d+\.\d+)-", RegexOptions.IgnoreCase);
                            if (m.Success) list.Add(m.Groups[1].Value);
                        }
                    }

                    if (!any) break;
                }
                return list.Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(v => v, LooseVersionComparer.Instance)
                    .ThenByDescending(v => v, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch
            {
                return new List<string>();
            }
        }

        private static async Task<List<string>> FetchCMakeVersionsAsync(bool includePrerelease)
        {
            try
            {
                var list = new List<string>();

                for (var page = 1; page <= 50; page++)
                {
                    var url = $"https://api.github.com/repos/Kitware/CMake/releases?per_page=100&page={page}";
                    var json = await _http.GetStringAsync(url);
                    using var doc = JsonDocument.Parse(json);

                    var any = false;
                    foreach (var rel in doc.RootElement.EnumerateArray())
                    {
                        any = true;
                        var isPre = rel.TryGetProperty("prerelease", out var pe) && pe.ValueKind == JsonValueKind.True;
                        var isDraft = rel.TryGetProperty("draft", out var de) && de.ValueKind == JsonValueKind.True;
                        if (!includePrerelease && (isPre || isDraft)) continue;
                        var tag = rel.TryGetProperty("tag_name", out var te) ? (te.GetString() ?? string.Empty) : string.Empty;
                        var clean = tag.TrimStart('v');
                        if (string.IsNullOrWhiteSpace(clean)) continue;
                        list.Add(clean);
                    }

                    if (!any) break;
                }
                return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch
            {
                return new List<string>();
            }
        }

        private static async Task<List<string>> FetchDotNetSdkVersionsAsync()
        {
            try
            {
                var list = new List<string>();

                // Use releases-index.json so the list tracks current supported majors (e.g., includes .NET 10).
                var channels = await FetchDotNetSupportedChannelsAsync();
                foreach (var channel in channels)
                {
                    var json = await _http.GetStringAsync(channel.ReleasesJsonUrl);
                    using var doc = JsonDocument.Parse(json);

                    static void AddSdkVersionsFromArray(JsonElement arr, List<string> dst)
                    {
                        if (arr.ValueKind != JsonValueKind.Array) return;
                        foreach (var rel in arr.EnumerateArray())
                        {
                            // Filter out entries that are published in metadata but have a future release date.
                            // (Keeps the dropdown from showing "not released yet" versions.)
                            if (rel.TryGetProperty("release-date", out var rde) && rde.ValueKind == JsonValueKind.String)
                            {
                                var ds = rde.GetString();
                                if (!string.IsNullOrWhiteSpace(ds) && DateTime.TryParse(ds, out var rd))
                                {
                                    if (rd.Date > DateTime.UtcNow.Date) continue;
                                }
                            }

                            if (!rel.TryGetProperty("sdk", out var sdk)) continue;
                            var sdkVer = sdk.TryGetProperty("version", out var ve) ? ve.GetString() : null;
                            if (string.IsNullOrWhiteSpace(sdkVer)) continue;
                            dst.Add(sdkVer);
                        }
                    }

                    if (doc.RootElement.TryGetProperty("releases", out var releases))
                    {
                        AddSdkVersionsFromArray(releases, list);
                    }

                    // Some releases.json files include preview releases separately.
                    if (doc.RootElement.TryGetProperty("releases-preview", out var previewReleases))
                    {
                        AddSdkVersionsFromArray(previewReleases, list);
                    }
                }
                return list.Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(v => v, LooseVersionComparer.Instance)
                    .ToList();
            }
            catch
            {
                return new List<string>();
            }
        }

        private static async Task<List<string>> FetchOpenJdkVersionsAsync()
        {
            try
            {
                // Cache to avoid repeated network calls when the user reopens the dropdown.
                if (_openJdkVersionsCache != null
                    && _openJdkVersionsCache.Count >= 200
                    && (DateTime.UtcNow - _openJdkVersionsCacheAtUtc) < TimeSpan.FromHours(6))
                {
                    return _openJdkVersionsCache;
                }

                // Full list: enumerate Adoptium release names across all available feature releases.
                // This is the only reliable way we've seen to get "hundreds" of entries.
                var list = await FetchOpenJdkReleaseNamesAllMajorsAsync();

                // Fallback: if that fails, attempt the global release_names endpoint.
                if (list.Count == 0)
                {
                    list.AddRange(await FetchOpenJdkReleaseNamesGlobalAsync());
                }

                var result = list
                    .Where(v => !string.IsNullOrWhiteSpace(v))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(v => v, LooseVersionComparer.Instance)
                    .ToList();

                _openJdkVersionsCache = result;
                _openJdkVersionsCacheAtUtc = DateTime.UtcNow;
                return result;
            }
            catch
            {
                return new List<string>();
            }
        }

        private static async Task<List<string>> FetchOpenJdkReleaseNamesAllMajorsAsync()
        {
            try
            {
                var availableJson = await _http.GetStringAsync("https://api.adoptium.net/v3/info/available_releases");
                using var availableDoc = JsonDocument.Parse(availableJson);

                // For a truly "full" list (hundreds of entries), Adoptium's info endpoints tend to
                // return only a small set. The most complete authoritative list we can access
                // quickly is the full tag history from Adoptium's Temurin binary repos.

                var majors = new List<int>();

                if (availableDoc.RootElement.TryGetProperty("available_lts_releases", out var lts) && lts.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in lts.EnumerateArray())
                    {
                        if (el.TryGetInt32(out var i) && i > 0) majors.Add(i);
                    }
                }

                // Also include the current latest feature release.
                if (availableDoc.RootElement.TryGetProperty("available_releases", out var all) && all.ValueKind == JsonValueKind.Array)
                {
                    var last = -1;
                    foreach (var el in all.EnumerateArray())
                    {
                        if (el.TryGetInt32(out var i) && i > 0) last = i;
                    }
                    if (last > 0) majors.Add(last);
                }

                majors = majors.Distinct().Where(m => m > 0).OrderByDescending(m => m).ToList();
                if (majors.Count == 0) return new List<string>();

                var gate = new System.Threading.SemaphoreSlim(initialCount: 3, maxCount: 3);
                var tasks = majors.Select(async major =>
                {
                    await gate.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        var combined = new List<string>();

                        // GA: prefer the full GitHub tag history.
                        var fromGitHub = await FetchTemurinReleaseNamesFromGitHubTagsAsync(major).ConfigureAwait(false);
                        if (fromGitHub.Count > 0) combined.AddRange(fromGitHub);

                        // GA fallback: Adoptium info endpoint for that major.
                        try
                        {
                            var urlGa = $"https://api.adoptium.net/v3/info/release_names?feature_releases={major}&release_type=ga";
                            var jsonGa = await _http.GetStringAsync(urlGa).ConfigureAwait(false);
                            using var docGa = JsonDocument.Parse(jsonGa);
                            combined.AddRange(ExtractAdoptiumReleaseNames(docGa.RootElement));
                        }
                        catch { }

                        // EA/prerelease: include when available so the checkbox can toggle them.
                        try
                        {
                            var urlEa = $"https://api.adoptium.net/v3/info/release_names?feature_releases={major}&release_type=ea";
                            var jsonEa = await _http.GetStringAsync(urlEa).ConfigureAwait(false);
                            using var docEa = JsonDocument.Parse(jsonEa);
                            combined.AddRange(ExtractAdoptiumReleaseNames(docEa.RootElement).Where(IsLikelyPublishedJavaPrereleaseReleaseName));
                        }
                        catch { }

                        return combined;
                    }
                    catch
                    {
                        return new List<string>();
                    }
                    finally
                    {
                        try { gate.Release(); } catch { }
                    }
                }).ToList();

                var results = await Task.WhenAll(tasks).ConfigureAwait(false);
                var list = new List<string>();
                foreach (var r in results)
                {
                    if (r == null) continue;
                    list.AddRange(r);
                }

                return list;
            }
            catch
            {
                return new List<string>();
            }
        }

        private static async Task<List<string>> FetchTemurinReleaseNamesFromGitHubTagsAsync(int major)
        {
            try
            {
                // Repo naming: adoptium/temurin8-binaries, adoptium/temurin11-binaries, ...
                var repo = $"adoptium/temurin{major}-binaries";
                var list = new List<string>();

                for (var page = 1; page <= 50; page++)
                {
                    var url = $"https://api.github.com/repos/{repo}/tags?per_page=100&page={page}";
                    var json = await TryGetStringAsync(url).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(json)) break;
                    using var doc = JsonDocument.Parse(json);

                    var any = false;
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        any = true;
                        var name = el.TryGetProperty("name", out var ne) ? (ne.GetString() ?? string.Empty) : string.Empty;
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        if (!IsLikelyJavaReleaseTag(name)) continue;
                        list.Add(name.Trim());
                    }

                    if (!any) break;
                    if (doc.RootElement.GetArrayLength() < 100) break;
                }

                return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch
            {
                return new List<string>();
            }
        }

        private static async Task<List<string>> FetchOpenJdkReleaseNamesGlobalAsync()
        {
            try
            {
                var list = new List<string>();

                try
                {
                    var jsonGa = await _http.GetStringAsync("https://api.adoptium.net/v3/info/release_names?release_type=ga");
                    using var docGa = JsonDocument.Parse(jsonGa);
                    list.AddRange(ExtractAdoptiumReleaseNames(docGa.RootElement));
                }
                catch { }

                try
                {
                    var jsonEa = await _http.GetStringAsync("https://api.adoptium.net/v3/info/release_names?release_type=ea");
                    using var docEa = JsonDocument.Parse(jsonEa);
                    list.AddRange(ExtractAdoptiumReleaseNames(docEa.RootElement).Where(IsLikelyPublishedJavaPrereleaseReleaseName));
                }
                catch { }

                return list;
            }
            catch
            {
                return new List<string>();
            }
        }

        private static bool IsLikelyPublishedJavaPrereleaseReleaseName(string releaseName)
        {
            var s = (releaseName ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(s)) return false;

            // We only call this for prerelease (ea) lists. Require it to look like a concrete build.
            // Accept:
            // - jdk-<major>[.<minor>...]+<build>
            // - jdk<major>u<upd>-b<build>(.extra)
            if (Regex.IsMatch(s, @"^jdk-\d+(?:\.\d+){0,3}\+\d+(?:\.\d+)*", RegexOptions.IgnoreCase)) return true;
            if (Regex.IsMatch(s, @"^jdk\d+u\d+-b\d+(?:\.\d+)?", RegexOptions.IgnoreCase)) return true;
            return false;
        }

        private static List<string>? _openJdkVersionsCache;
        private static DateTime _openJdkVersionsCacheAtUtc;

        private static List<string> ExtractAdoptiumReleaseNames(JsonElement root)
        {
            // Observed payload shape:
            // { "releases": ["jdk-25.0.1+8", ...] }
            // but be defensive.
            var list = new List<string>();
            try
            {
                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (root.TryGetProperty("releases", out var rel) && rel.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in rel.EnumerateArray())
                        {
                            var s = el.GetString();
                            if (!string.IsNullOrWhiteSpace(s)) list.Add(s);
                        }
                        return list;
                    }

                    if (root.TryGetProperty("versions", out var versions) && versions.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in versions.EnumerateArray())
                        {
                            if (el.ValueKind == JsonValueKind.String)
                            {
                                var s = el.GetString();
                                if (!string.IsNullOrWhiteSpace(s)) list.Add(s);
                                continue;
                            }

                            if (el.ValueKind == JsonValueKind.Object)
                            {
                                // release_versions returns objects; extract the relevant string field.
                                if (el.TryGetProperty("openjdk_version", out var ov) && ov.ValueKind == JsonValueKind.String)
                                {
                                    var s = ov.GetString();
                                    if (!string.IsNullOrWhiteSpace(s)) list.Add(s);
                                }
                                else if (el.TryGetProperty("semver", out var sv) && sv.ValueKind == JsonValueKind.String)
                                {
                                    var s = sv.GetString();
                                    if (!string.IsNullOrWhiteSpace(s)) list.Add(s);
                                }
                            }
                        }
                        return list;
                    }
                }

                if (root.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in root.EnumerateArray())
                    {
                        var s = el.GetString();
                        if (!string.IsNullOrWhiteSpace(s)) list.Add(s);
                    }
                }
            }
            catch
            {
                // ignore
            }

            return list;
        }

        private static string? NormalizeAdoptiumReleaseNameToVersion(string releaseName)
        {
            var s = (releaseName ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(s)) return null;

            // Examples:
            // - jdk-21.0.6+7
            // - jdk-21.0.2+13.0.1
            // - jdk-25+19
            // - jdk8u442-b06
            // Strip prefix and any suffix like -ea-beta.
            if (s.StartsWith("jdk-", StringComparison.OrdinalIgnoreCase)) s = s.Substring(4);

            // Some endpoints return suffixes like "-LTS"; treat those as non-semver suffixes.
            // We keep the numeric part that works with the assets/version installer resolver.

            // Handle JDK8 update naming (jdk8uXXX-bYY).
            var m8 = Regex.Match(s, @"^jdk(?<major>\d+)u(?<upd>\d+)", RegexOptions.IgnoreCase);
            if (m8.Success)
            {
                var major = m8.Groups["major"].Value;
                var upd = m8.Groups["upd"].Value;
                var v8 = $"{major}u{upd}";
                return string.IsNullOrWhiteSpace(v8) ? null : v8;
            }

            var dash = s.IndexOf('-');
            if (dash >= 0) s = s.Substring(0, dash);

            s = s.Trim();
            return string.IsNullOrWhiteSpace(s) ? null : s;
        }

        private static int TryGetJavaMajor(string version)
        {
            try
            {
                var v = (version ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(v)) return -1;

                // 8uXXX
                var mu = Regex.Match(v, @"^(?<major>\d+)u\d+", RegexOptions.IgnoreCase);
                if (mu.Success && int.TryParse(mu.Groups["major"].Value, out var um)) return um;

                // 21.0.6+7 / 25+19
                var core = v;
                var plus = core.IndexOf('+');
                if (plus >= 0) core = core.Substring(0, plus);
                var dash = core.IndexOf('-');
                if (dash >= 0) core = core.Substring(0, dash);
                var dot = core.IndexOf('.');
                var majorStr = dot >= 0 ? core.Substring(0, dot) : core;
                return int.TryParse(majorStr, out var m) ? m : -1;
            }
            catch
            {
                return -1;
            }
        }

        private static string? NormalizeOracleArchiveVersion(string version)
        {
            // Oracle archive file names do not include Adoptium build metadata.
            // Example input: 21.0.6+7 -> 21.0.6
            // Example input: 25+19 -> 25
            // Example input: 8u442 -> 8u442
            var v = (version ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(v)) return null;

            // Keep 8uXXX as-is.
            if (Regex.IsMatch(v, @"^\d+u\d+$", RegexOptions.IgnoreCase)) return v;

            var core = v;
            var plus = core.IndexOf('+');
            if (plus >= 0) core = core.Substring(0, plus);
            var dash = core.IndexOf('-');
            if (dash >= 0) core = core.Substring(0, dash);
            core = core.Trim();
            return string.IsNullOrWhiteSpace(core) ? null : core;
        }

        private static int GetListViewRowHeight(ListView lv)
        {
            // ListView item height isn't exposed; approximate it based on font.
            // Add a little padding so the last row isn't clipped.
            var h = TextRenderer.MeasureText("Ag", lv.Font).Height;
            return Math.Max(18, h + 6);
        }

        private static int ComputePopupHeightForRows(ListView lv, int width, int rows, int rowHeight)
        {
            // We want the ListView CLIENT height to be an integral number of rows.
            // Account for ListView borders/non-client so we don't end up with half a row.
            rows = Math.Max(1, rows);
            rowHeight = Math.Max(18, rowHeight);

            // First, size the host to something reasonable so layout happens.
            if (lv.Parent is Control parent)
            {
                parent.Size = new Size(width, 200);
                parent.PerformLayout();
            }

            lv.Size = new Size(width, 200);
            lv.PerformLayout();

            var nonClient = lv.Height - lv.ClientSize.Height;
            if (nonClient < 0) nonClient = 0;

            var desiredClient = rows * rowHeight;
            var height = desiredClient + nonClient;

            // Add a tiny cushion for ToolStrip host rounding / DPI.
            height += 2;
            return Math.Max(80, height);
        }

        private sealed record DotNetChannel(string ChannelVersion, string ReleasesJsonUrl);

        private static List<DotNetChannel>? _dotNetChannelsCache;
        private static DateTime _dotNetChannelsCacheAtUtc;

        private static async Task<List<DotNetChannel>> FetchDotNetSupportedChannelsAsync()
        {
            // Cache to keep the UI snappy when users reopen the popup.
            if (_dotNetChannelsCache != null && (DateTime.UtcNow - _dotNetChannelsCacheAtUtc) < TimeSpan.FromHours(6))
            {
                return _dotNetChannelsCache;
            }

            var url = "https://dotnetcli.blob.core.windows.net/dotnet/release-metadata/releases-index.json";
            var json = await _http.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);

            var list = new List<DotNetChannel>();
            if (doc.RootElement.TryGetProperty("releases-index", out var index))
            {
                foreach (var entry in index.EnumerateArray())
                {
                    // Keep only supported channels so users see current majors (e.g. 8/9/10) without an enormous list.
                    var support = entry.TryGetProperty("support-phase", out var sp) ? (sp.GetString() ?? string.Empty) : string.Empty;
                    if (support.Equals("eol", StringComparison.OrdinalIgnoreCase)) continue;

                    var channelVersion = entry.TryGetProperty("channel-version", out var cv) ? (cv.GetString() ?? string.Empty) : string.Empty;
                    var releasesJsonUrl = entry.TryGetProperty("releases.json", out var rj) ? (rj.GetString() ?? string.Empty) : string.Empty;
                    if (string.IsNullOrWhiteSpace(releasesJsonUrl)) continue;
                    if (string.IsNullOrWhiteSpace(channelVersion)) channelVersion = releasesJsonUrl;

                    list.Add(new DotNetChannel(channelVersion, releasesJsonUrl));
                }
            }

            // Prefer higher channels first.
            list = list
                .DistinctBy(c => c.ReleasesJsonUrl, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(c => c.ChannelVersion, LooseVersionComparer.Instance)
                .ToList();

            _dotNetChannelsCache = list;
            _dotNetChannelsCacheAtUtc = DateTime.UtcNow;
            return list;
        }

        private static string? ExtractJava21Version(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return null;

            // Common patterns include:
            // - microsoft-jdk-21.0.2.13
            // - 21.0.2
            var m = Regex.Match(input, @"\b21\.(\d+)\.(\d+)(?:\.(\d+))?\b", RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            var patch = m.Groups[0].Value;
            return patch;
        }

        private static bool IsWindowsX64Msi(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return false;
            if (!fileName.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)) return false;
            var lower = fileName.ToLowerInvariant();
            if (!lower.Contains("windows")) return false;
            return lower.Contains("x64") || lower.Contains("x86_64") || lower.Contains("amd64");
        }

        private static async Task<string?> TryGetStringAsync(string url)
        {
            try
            {
                using var resp = await _http.GetAsync(url);
                if (!resp.IsSuccessStatusCode) return null;
                return await resp.Content.ReadAsStringAsync();
            }
            catch
            {
                return null;
            }
        }

        private static async Task<string?> FindMsOpenJdkTagForVersionAsync(string wantedVersion)
        {
            var wanted = (wantedVersion ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(wanted)) return null;

            // Try API tags first.
            for (var page = 1; page <= 20; page++)
            {
                var url = $"https://api.github.com/repos/microsoft/openjdk/tags?per_page=100&page={page}";
                var json = await TryGetStringAsync(url);
                if (string.IsNullOrWhiteSpace(json)) break;
                using var doc = JsonDocument.Parse(json);
                foreach (var tag in doc.RootElement.EnumerateArray())
                {
                    var name = tag.TryGetProperty("name", out var ne) ? (ne.GetString() ?? string.Empty) : string.Empty;
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var v = ExtractJava21Version(name);
                    if (string.IsNullOrWhiteSpace(v)) continue;
                    if (v.StartsWith(wanted, StringComparison.OrdinalIgnoreCase) || wanted.StartsWith(v, StringComparison.OrdinalIgnoreCase))
                    {
                        return name;
                    }
                }
            }

            // Fall back to scraping tags HTML.
            for (var page = 1; page <= 10; page++)
            {
                var url = page == 1
                    ? "https://github.com/microsoft/openjdk/tags"
                    : $"https://github.com/microsoft/openjdk/tags?page={page}";
                var html = await TryGetStringAsync(url);
                if (string.IsNullOrWhiteSpace(html)) break;
                var matches = Regex.Matches(html, @"/microsoft/openjdk/releases/tag/(?<tag>[^""/\s]+)", RegexOptions.IgnoreCase);
                foreach (Match m in matches)
                {
                    var tag = m.Groups["tag"].Value;
                    if (string.IsNullOrWhiteSpace(tag)) continue;
                    var v = ExtractJava21Version(tag);
                    if (string.IsNullOrWhiteSpace(v)) continue;
                    if (v.StartsWith(wanted, StringComparison.OrdinalIgnoreCase) || wanted.StartsWith(v, StringComparison.OrdinalIgnoreCase))
                    {
                        return tag;
                    }
                }
            }

            return null;
        }

        private sealed class LooseVersionComparer : IComparer<string>
        {
            public static LooseVersionComparer Instance { get; } = new LooseVersionComparer();

            public int Compare(string? x, string? y)
            {
                var a = Normalize(x);
                var b = Normalize(y);

                var aParsed = TryParseLoose(a, out var av);
                var bParsed = TryParseLoose(b, out var bv);

                if (aParsed && bParsed)
                {
                    return av.CompareTo(bv);
                }

                if (aParsed != bParsed)
                {
                    // Parsed versions come after unparsed in ascending; caller uses OrderByDescending.
                    return aParsed ? 1 : -1;
                }

                return StringComparer.OrdinalIgnoreCase.Compare(a, b);
            }

            private static string Normalize(string? s)
            {
                var t = (s ?? string.Empty).Trim();
                if (t.StartsWith("v", StringComparison.OrdinalIgnoreCase)) t = t.Substring(1);
                    // Drop build metadata.
                var plus = t.IndexOf('+');
                if (plus >= 0) t = t.Substring(0, plus);

                    // Drop common prerelease separators (e.g. 1.2.3-rc.1).
                var dash = t.IndexOf('-');
                if (dash >= 0) t = t.Substring(0, dash);

                    // Drop PEP440 prerelease suffixes (e.g. 3.14.0rc1, 3.14.0b2).
                    var pep = Regex.Match(t, @"^(?<base>\d+(?:\.\d+){1,3})(?:a|b|rc)\d+$", RegexOptions.IgnoreCase);
                    if (pep.Success)
                    {
                        t = pep.Groups["base"].Value;
                    }

                // Map Java 8 update notation (e.g. 8u442) to a dotted version (8.0.442)
                // so Version.TryParse can sort it sanely relative to other versions.
                var m = Regex.Match(t, @"^(?<major>\d+)u(?<upd>\d+)$", RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    return $"{m.Groups["major"].Value}.0.{m.Groups["upd"].Value}";
                }
                    // Generic: extract up to 4 numeric components from anything like
                    // - 2.52.0.windows.1
                    // - 1.2.3p1
                    // - 1_2_3
                    var nums = Regex.Matches(t, @"\d+")
                        .Cast<Match>()
                        .Select(mm => mm.Value)
                        .Take(4)
                        .ToArray();

                    if (nums.Length >= 2)
                    {
                        return string.Join(".", nums);
                    }

                    return t;
            }

            private static bool TryParseLoose(string s, out Version v)
            {
                // Keep 2-4 components.
                var parts = s.Split('.').Where(p => p.Length > 0).Take(4).ToArray();
                var normalized = string.Join(".", parts);
                Version? parsed;
                var ok = Version.TryParse(normalized, out parsed);
                v = parsed ?? new Version(0, 0);
                return ok;
            }
        }

        private static Task<bool> TryInstallNodeViaManagerAsync(string? version)
        {
            // Try common Windows Node version managers.
            var v = (version ?? string.Empty).Trim();
            var explicitVersion = v.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? v.Substring(1) : v;
            var isExplicit = !string.IsNullOrWhiteSpace(explicitVersion);

            // fnm
            if (IsOnPath("fnm"))
            {
                if (isExplicit)
                {
                    if (!RunOk("fnm", $"install {explicitVersion}", timeoutMs: 15 * 60 * 1000)) return Task.FromResult(false);
                    RunOk("fnm", $"default {explicitVersion}", timeoutMs: 2 * 60 * 1000);
                    return Task.FromResult(true);
                }
                // Latest: best-effort LTS.
                if (!RunOk("fnm", "install --lts", timeoutMs: 15 * 60 * 1000)) return Task.FromResult(false);
                RunOk("fnm", "default lts-latest", timeoutMs: 2 * 60 * 1000);
                return Task.FromResult(true);
            }

            // volta
            if (IsOnPath("volta"))
            {
                var arg = isExplicit ? $"install node@{explicitVersion}" : "install node";
                return Task.FromResult(RunOk("volta", arg, timeoutMs: 15 * 60 * 1000));
            }

            // nvm-windows
            if (IsOnPath("nvm"))
            {
                if (!isExplicit) return Task.FromResult(false); // can't reliably install "latest" without querying.
                if (!RunOk("nvm", $"install {explicitVersion}", timeoutMs: 15 * 60 * 1000)) return Task.FromResult(false);
                RunOk("nvm", $"use {explicitVersion}", timeoutMs: 2 * 60 * 1000);
                return Task.FromResult(true);
            }

            return Task.FromResult(false);
        }

        private static bool IsOnPath(string exeName)
        {
            var (o, _, code) = RunProcess("where.exe", exeName, timeoutMs: 3000);
            return code == 0 && !string.IsNullOrWhiteSpace(o);
        }

        private static bool HasAnyNodeManager()
        {
            return IsOnPath("fnm") || IsOnPath("volta") || IsOnPath("nvm");
        }

        private static bool RunOk(string exe, string args, int timeoutMs)
        {
            var (_, _, code) = RunProcess(exe, args, timeoutMs);
            return code == 0;
        }

        private static (string StdOut, string StdErr, int ExitCode) RunProcess(string fileName, string arguments, int timeoutMs)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                using var proc = new Process { StartInfo = psi };
                proc.Start();

                var stdOutTask = proc.StandardOutput.ReadToEndAsync();
                var stdErrTask = proc.StandardError.ReadToEndAsync();

                if (!proc.WaitForExit(timeoutMs))
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                }

                Task.WaitAll(new Task[] { stdOutTask, stdErrTask }, millisecondsTimeout: Math.Max(500, timeoutMs));
                var stdout = stdOutTask.IsCompletedSuccessfully ? (stdOutTask.Result ?? string.Empty) : string.Empty;
                var stderr = stdErrTask.IsCompletedSuccessfully ? (stdErrTask.Result ?? string.Empty) : string.Empty;
                var exit = 0;
                try { exit = proc.HasExited ? proc.ExitCode : -1; } catch { exit = -1; }
                return (stdout, stderr, exit);
            }
            catch
            {
                return (string.Empty, string.Empty, -1);
            }
        }
    }
}
