using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ServiceManager.Forms
{
    internal sealed class InstallRuntimeDialog : Form
    {
        private sealed class PopupComboBox : ComboBox
        {
            public event EventHandler? PopupRequested;

            private bool _suppressNativeDropDown;

            // Prevent the native dropdown from opening (it becomes laggy with many items).
            protected override void WndProc(ref Message m)
            {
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

        private readonly ComboBox _cmbRuntime;
        private readonly ComboBox _cmbVersion;
        private readonly Button _btnInstall;
        private readonly Button _btnClose;
        private readonly ProgressBar _progress;
        private readonly Label _lblStatus;

        public bool InstallAttempted { get; private set; }

        private int _versionLoadToken;

        private readonly List<string> _allVersions = new();
        private readonly Dictionary<string, int> _versionIndex = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, ListViewItem> _virtualItemCache = new();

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
            MinimumSize = new Size(520, 240);
            Size = new Size(560, 260);

            var table = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 4,
                Padding = new Padding(14),
                AutoSize = true
            };

            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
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

            table.Controls.Add(new Label { Text = "Version", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, 1);
            table.Controls.Add(_cmbVersion, 1, 1);

            table.Controls.Add(_progress, 0, 2);
            table.SetColumnSpan(_progress, 2);

            table.Controls.Add(_lblStatus, 0, 3);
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

            foreach (var opt in GetRuntimeOptions())
            {
                _cmbRuntime.Items.Add(opt);
            }

            if (_cmbRuntime.Items.Count > 0) _cmbRuntime.SelectedIndex = 0;
        }

        private static IEnumerable<RuntimeOption> GetRuntimeOptions()
        {
            // Curated list of runtimes.
            yield return new RuntimeOption("Python", "python");
            yield return new RuntimeOption("Node.js", "node");
            yield return new RuntimeOption("Git", "git");
            yield return new RuntimeOption(".NET SDK", "dotnet");
            yield return new RuntimeOption("Java (Temurin 21 JDK)", "temurin21");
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
                _versionIndex.Clear();
                _virtualItemCache.Clear();

                if (_cmbRuntime.SelectedItem is not RuntimeOption runtime) return;

                var token = ++_versionLoadToken;

                // Show something immediately.
                _cmbVersion.Items.Clear();
                _cmbVersion.Items.Add(new VersionOption("Latest", null));
                _cmbVersion.SelectedIndex = 0;
                _cmbVersion.Enabled = true;
                _btnInstall.Enabled = true;

                SetBusy(true, "Fetching versions...", lockUi: false);

                var versions = await FetchVersionsAsync(runtime.Key);
                if (token != _versionLoadToken) return;

                _allVersions.Clear();
                _allVersions.AddRange(NormalizeVersionList(runtime.Key, versions));

                _versionIndex.Clear();
                for (var i = 0; i < _allVersions.Count; i++)
                {
                    var v = _allVersions[i];
                    if (!_versionIndex.ContainsKey(v)) _versionIndex[v] = i;
                }

                // Keep the ComboBox lightweight: only show Latest + current selection.
                _cmbVersion.BeginUpdate();
                try
                {
                    _cmbVersion.Items.Clear();
                    _cmbVersion.Items.Add(new VersionOption("Latest", null));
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

        private void ShowVersionPopup()
        {
            if (!_cmbVersion.Enabled) return;

            EnsureVersionPopup();
            if (_versionPopup == null || _versionPopupHost == null || _versionListView == null) return;

            // If versions haven't loaded yet, just show Latest.
            var total = _allVersions.Count;
            _virtualItemCache.Clear();
            _versionListView.VirtualListSize = total + 1;

            // Size + position.
            var width = Math.Max(200, _cmbVersion.Width);
            var height = Math.Max(120, (_cmbVersion.ItemHeight * 20) + 4);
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
                if (_versionIndex.TryGetValue(vo.Version, out var found)) idx = found + 1;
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
                    text = "Latest";
                }
                else
                {
                    var i = e.ItemIndex - 1;
                    text = i >= 0 && i < _allVersions.Count ? _allVersions[i] : string.Empty;
                }

                var item = new ListViewItem(text);
                _virtualItemCache[e.ItemIndex] = item;
                e.Item = item;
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
                selection = new VersionOption("Latest", null);
            }
            else
            {
                var i = idx - 1;
                var v = (i >= 0 && i < _allVersions.Count) ? _allVersions[i] : null;
                if (string.IsNullOrWhiteSpace(v))
                {
                    selection = new VersionOption("Latest", null);
                }
                else
                {
                    selection = new VersionOption(v, v);
                }
            }

            _cmbVersion.BeginUpdate();
            try
            {
                _cmbVersion.Items.Clear();
                _cmbVersion.Items.Add(new VersionOption("Latest", null));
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

        private static List<string> NormalizeVersionList(string runtimeKey, IEnumerable<string> versions)
        {
            var list = (versions ?? Array.Empty<string>())
                .Select(v => (v ?? string.Empty).Trim())
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            // Node index.json is already newest-first; keep it.
            if (runtimeKey == "node") return list;
            if (runtimeKey == "go") return list;

            return list.OrderByDescending(v => v, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private async Task InstallSelectedAsync()
        {
            if (_cmbRuntime.SelectedItem is not RuntimeOption runtime) return;
            if (_cmbVersion.SelectedItem is not VersionOption verOpt) return;

            try
            {
                InstallAttempted = true;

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

        private static async Task<List<string>> FetchVersionsAsync(string runtimeKey)
        {
            // Return newest-first version strings.
            return runtimeKey switch
            {
                "node" => await FetchNodeVersionsAsync(),
                "go" => await FetchGoVersionsAsync(),
                "python" => await FetchPythonVersionsAsync(),
                "git" => await FetchGitVersionsAsync(),
                "ruby" => await FetchRubyInstallerVersionsAsync(),
                "cmake" => await FetchCMakeVersionsAsync(),
                "dotnet" => await FetchDotNetSdkVersionsAsync(),
                "temurin21" => await FetchTemurin21VersionsAsync(),
                // rustup doesn't have meaningful pinned versions for the installer.
                "rustup" => new List<string>(),
                _ => new List<string>()
            };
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
                "temurin21" => await ResolveTemurin21InstallerAsync(version),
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

                // .NET release metadata for 8.0 SDK.
                var json = await _http.GetStringAsync("https://dotnetcli.blob.core.windows.net/dotnet/release-metadata/8.0/releases.json");
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("releases", out var releases)) return null;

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

                return null;
            }
            catch
            {
                return null;
            }
        }

        private static async Task<(string Url, string FileName, bool IsMsi)?> ResolveTemurin21InstallerAsync(string? version)
        {
            try
            {
                // Use Adoptium API to get an MSI for Windows x64.
                var v = (version ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(v)) return null;

                // v may look like 21.0.2+13. We ask API for assets and match by semver prefix.
                var url = "https://api.adoptium.net/v3/assets/feature_releases/21/ga?architecture=x64&heap_size=normal&image_type=jdk&jvm_impl=hotspot&os=windows&vendor=eclipse";
                var json = await _http.GetStringAsync(url);
                using var doc = JsonDocument.Parse(json);
                foreach (var asset in doc.RootElement.EnumerateArray())
                {
                    if (!asset.TryGetProperty("version", out var verObj)) continue;
                    var semver = verObj.TryGetProperty("semver", out var se) ? se.GetString() : null;
                    if (string.IsNullOrWhiteSpace(semver)) continue;
                    if (!semver.StartsWith(v, StringComparison.OrdinalIgnoreCase) && !v.StartsWith(semver, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (!asset.TryGetProperty("binary", out var bin)) continue;
                    if (!bin.TryGetProperty("installer", out var installer)) continue;
                    var link = installer.TryGetProperty("link", out var le) ? le.GetString() : null;
                    var name = installer.TryGetProperty("name", out var ne) ? ne.GetString() : null;
                    if (string.IsNullOrWhiteSpace(link) || string.IsNullOrWhiteSpace(name)) continue;
                    if (!name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)) continue;
                    return (link, name, true);
                }

                // Fallback: just take first MSI.
                foreach (var asset in doc.RootElement.EnumerateArray())
                {
                    if (!asset.TryGetProperty("binary", out var bin)) continue;
                    if (!bin.TryGetProperty("installer", out var installer)) continue;
                    var link = installer.TryGetProperty("link", out var le) ? le.GetString() : null;
                    var name = installer.TryGetProperty("name", out var ne) ? ne.GetString() : null;
                    if (string.IsNullOrWhiteSpace(link) || string.IsNullOrWhiteSpace(name)) continue;
                    if (!name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)) continue;
                    return (link, name, true);
                }

                return null;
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

        private static async Task<List<string>> FetchNodeVersionsAsync()
        {
            try
            {
                var json = await _http.GetStringAsync("https://nodejs.org/dist/index.json");
                using var doc = JsonDocument.Parse(json);
                var list = new List<string>();
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    var v = el.TryGetProperty("version", out var ve) ? ve.GetString() : null;
                    if (string.IsNullOrWhiteSpace(v)) continue;
                    list.Add(v);
                }
                return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch
            {
                return new List<string>();
            }
        }

        private static async Task<List<string>> FetchGoVersionsAsync()
        {
            try
            {
                var json = await _http.GetStringAsync("https://go.dev/dl/?mode=json");
                using var doc = JsonDocument.Parse(json);
                var list = new List<string>();
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    var v = el.TryGetProperty("version", out var ve) ? ve.GetString() : null;
                    if (string.IsNullOrWhiteSpace(v)) continue;
                    list.Add(v);
                }
                return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch
            {
                return new List<string>();
            }
        }

        private static async Task<List<string>> FetchPythonVersionsAsync()
        {
            try
            {
                // Simple directory listing scrape.
                var html = await _http.GetStringAsync("https://www.python.org/ftp/python/");
                var matches = Regex.Matches(html, @"href=""(\d+\.\d+\.\d+)/""", RegexOptions.IgnoreCase);
                var list = matches.Select(m => m.Groups[1].Value)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(v => v, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                return list;
            }
            catch
            {
                return new List<string>();
            }
        }

        private static async Task<List<string>> FetchGitVersionsAsync()
        {
            try
            {
                var list = new List<string>();

                for (var page = 1; page <= 50; page++)
                {
                    var url = $"https://api.github.com/repos/git-for-windows/git/releases?per_page=100&page={page}";
                    var json = await _http.GetStringAsync(url);
                    using var doc = JsonDocument.Parse(json);

                    var any = false;
                    foreach (var rel in doc.RootElement.EnumerateArray())
                    {
                        any = true;
                        var tag = rel.TryGetProperty("tag_name", out var te) ? (te.GetString() ?? string.Empty) : string.Empty;
                        var clean = tag.TrimStart('v');
                        if (string.IsNullOrWhiteSpace(clean)) continue;
                        clean = clean.Split(' ').FirstOrDefault() ?? clean;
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

        private static async Task<List<string>> FetchRubyInstallerVersionsAsync()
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
                    .OrderByDescending(v => v, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch
            {
                return new List<string>();
            }
        }

        private static async Task<List<string>> FetchCMakeVersionsAsync()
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
                var json = await _http.GetStringAsync("https://dotnetcli.blob.core.windows.net/dotnet/release-metadata/8.0/releases.json");
                using var doc = JsonDocument.Parse(json);
                var list = new List<string>();
                if (!doc.RootElement.TryGetProperty("releases", out var releases)) return list;
                foreach (var rel in releases.EnumerateArray())
                {
                    if (!rel.TryGetProperty("sdk", out var sdk)) continue;
                    var sdkVer = sdk.TryGetProperty("version", out var ve) ? ve.GetString() : null;
                    if (string.IsNullOrWhiteSpace(sdkVer)) continue;
                    list.Add(sdkVer);
                }
                return list.Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(v => v, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch
            {
                return new List<string>();
            }
        }

        private static async Task<List<string>> FetchTemurin21VersionsAsync()
        {
            try
            {
                var list = new List<string>();

                for (var page = 0; page < 30; page++)
                {
                    var before = list.Count;
                    var url = $"https://api.adoptium.net/v3/assets/feature_releases/21/ga?architecture=x64&heap_size=normal&image_type=jdk&jvm_impl=hotspot&os=windows&vendor=eclipse&page={page}&page_size=100";
                    var json = await _http.GetStringAsync(url);
                    using var doc = JsonDocument.Parse(json);

                    var any = false;
                    foreach (var asset in doc.RootElement.EnumerateArray())
                    {
                        any = true;
                        if (!asset.TryGetProperty("version", out var verObj)) continue;
                        var semver = verObj.TryGetProperty("semver", out var se) ? se.GetString() : null;
                        if (string.IsNullOrWhiteSpace(semver)) continue;
                        list.Add(semver);
                    }

                    if (!any) break;
                    if (list.Count == before) break;
                }
                return list.Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(v => v, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch
            {
                return new List<string>();
            }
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
