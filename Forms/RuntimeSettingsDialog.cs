using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using ServiceManager.Models;
using ServiceManager.Services;
using ServiceManager.Utils;

namespace ServiceManager.Forms
{
    internal sealed class RuntimeSettingsDialog : Form
    {
        private const int ToolRowHeight = 36;

        private readonly RuntimeSettingsStore _store;
        private RuntimeSettings _settings;

        private TextBox _txtExtraPath;
        private TableLayoutPanel _table;

        private readonly Dictionary<string, (Label Label, ComboBox Combo, Button Browse)> _toolRows = new(StringComparer.OrdinalIgnoreCase);

        private readonly System.Windows.Forms.Timer _extraPathDebounce = new System.Windows.Forms.Timer();
        private int _extraPathScanVersion;
        private bool _suppressExtraPathTextChanged;
        private Dictionary<string, List<RuntimeResolver.ToolchainCandidate>>? _pendingSeedCandidates;
        private HashSet<string>? _pendingExtraPathLinesToRemove;
        private Dictionary<string, List<RuntimeResolver.ToolchainCandidate>>? _lastCandidates;
        private Button _btnMigrate;

        private readonly Dictionary<string, ComboBox> _toolCombos = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _toolRowIndex = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _toolLabels = new(StringComparer.OrdinalIgnoreCase)
        {
            ["git"] = "Git",
            ["node"] = "Node.js",
            ["python"] = "Python",
            ["dotnet"] = ".NET SDK (dotnet)",
            ["java"] = "Java (java)",
            ["go"] = "Go (go)",
            ["rustc"] = "Rust (rustc)",
            ["php"] = "PHP (php)",
            ["ruby"] = "Ruby (ruby)",
            ["perl"] = "Perl (perl)",
            ["r"] = "R (R)",
            ["julia"] = "Julia (julia)",
            ["deno"] = "Deno (deno)",
            ["bun"] = "Bun (bun)",
            ["flutter"] = "Flutter (flutter)",
            ["dart"] = "Dart (dart)",
            ["cmake"] = "CMake (cmake)",
            ["msvc-cl"] = "MSVC (cl)",
            ["clang"] = "Clang (clang)",
            ["gcc"] = "GCC (gcc)"
        };

        private ProgressBar _progressDetect;
        private Label _lblDetect;

        private Button _btnAutoDetect;
        private Button _btnInstall;
        private Button _btnSave;
        private Button _btnCancel;

        public RuntimeSettingsDialog()
        {
            _store = new RuntimeSettingsStore();
            _settings = _store.Load();

            Text = "Runtime Settings";
            StartPosition = FormStartPosition.CenterParent;
            MinimumSize = new Size(650, 430);
            Size = new Size(750, 460);

            BuildUi();
            LoadIntoControls();

            _extraPathDebounce.Interval = 650;
            _extraPathDebounce.Tick += async (_, __) => await RunSeedScanFromExtraPathAsync();

            Shown += (_, __) => ApplyTheme();
        }

        private void BuildUi()
        {
            var scroll = new Panel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true
            };

            _table = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                ColumnCount = 3,
                Padding = new Padding(14),
                AutoSize = true
            };

            _table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
            _table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            _table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));

            _txtExtraPath = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, Height = 110 };

            var row = 0;
            foreach (var key in _toolLabels.Keys)
            {
                var combo = new WheelFriendlyComboBox
                {
                    Dock = DockStyle.Fill,
                    DropDownStyle = ComboBoxStyle.DropDown,
                    IntegralHeight = false
                };
                combo.WheelScrollTarget = scroll;
                _toolCombos[key] = combo;

                _toolRowIndex[key] = row;
                var built = AddRow(_table, row++, _toolLabels[key], combo, () => BrowseExe(combo, SuggestedExeNameForKey(key)));
                _toolRows[key] = built;
            }

            // Background seed scan from Extra PATH (user types a path, we offer to migrate it into dropdowns).
            _txtExtraPath.TextChanged += (_, __) =>
            {
                if (_suppressExtraPathTextChanged) return;
                if (_btnMigrate != null) _btnMigrate.Visible = false;
                _pendingSeedCandidates = null;
                _pendingExtraPathLinesToRemove = null;
                _extraPathDebounce.Stop();
                _extraPathDebounce.Start();
            };

            _table.RowStyles.Add(new RowStyle(SizeType.Absolute, 14));
            _table.Controls.Add(new Label { Text = string.Empty, Dock = DockStyle.Fill }, 0, row);
            _table.SetColumnSpan(_table.GetControlFromPosition(0, row), 3);
            row++;

            var lblExtra = new Label { Text = "Extra PATH", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill };
            _table.Controls.Add(lblExtra, 0, row);
            _table.SetColumnSpan(lblExtra, 3);
            row++;

            var hint = new Label
            {
                Text = "One path entry per line. These will be appended to PATH for dependency/install commands.",
                Dock = DockStyle.Fill,
                AutoSize = true
            };
            _table.Controls.Add(hint, 0, row);
            _table.SetColumnSpan(hint, 3);
            row++;

            _table.Controls.Add(_txtExtraPath, 0, row);
            _table.SetColumnSpan(_txtExtraPath, 3);

            scroll.Controls.Add(_table);

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(14),
                Height = 56
            };

            _progressDetect = new ProgressBar
            {
                Style = ProgressBarStyle.Marquee,
                MarqueeAnimationSpeed = 30,
                Width = 140,
                Visible = false
            };

            _lblDetect = new Label
            {
                AutoSize = true,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(6, 8, 6, 0),
                Visible = false,
                Text = "Detecting..."
            };

            _btnSave = new Button { Text = "Save", Width = 110 };
            _btnSave.Click += (_, __) => SaveAndClose();

            _btnCancel = new Button { Text = "Cancel", Width = 110 };
            _btnCancel.Click += (_, __) => { DialogResult = DialogResult.Cancel; Close(); };

            _btnAutoDetect = new Button { Text = "Auto-detect", Width = 110 };
            _btnAutoDetect.Click += async (_, __) => await AutoDetectAsync();

            _btnInstall = new Button { Text = "Install runtime...", Width = 130 };
            _btnInstall.Click += async (_, __) => await OpenInstallDialogAsync();

            _btnMigrate = new Button { Text = "Migrate", Width = 110, Visible = false };
            _btnMigrate.Click += (_, __) => ApplySeedMigration();

            buttons.Controls.Add(_progressDetect);
            buttons.Controls.Add(_lblDetect);
            buttons.Controls.Add(_btnSave);
            buttons.Controls.Add(_btnCancel);
            buttons.Controls.Add(_btnMigrate);
            buttons.Controls.Add(_btnInstall);
            buttons.Controls.Add(_btnAutoDetect);

            Controls.Add(scroll);
            Controls.Add(buttons);
        }

        private (Label Label, ComboBox Combo, Button Browse) AddRow(TableLayoutPanel table, int row, string label, Control input, Action browse)
        {
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, ToolRowHeight));

            var lbl = new Label
            {
                Text = label,
                TextAlign = ContentAlignment.MiddleLeft,
                Dock = DockStyle.Fill
            };

            var btn = new Button
            {
                Text = "Browse",
                Dock = DockStyle.Fill
            };
            btn.Click += (_, __) => browse();

            table.Controls.Add(lbl, 0, row);
            table.Controls.Add(input, 1, row);
            table.Controls.Add(btn, 2, row);

            return (lbl, (ComboBox)input, btn);
        }

        private void ApplyTheme()
        {
            ThemeManager.ApplyTheme(this);
            Refresh();
        }

        private void LoadIntoControls()
        {
            SetComboPath("git", _settings.GitExePath);
            SetComboPath("node", _settings.NodeExePath);
            SetComboPath("python", _settings.PythonExePath);

            SetComboPath("dotnet", GetPreferred("dotnet"));
            SetComboPath("java", GetPreferred("java"));
            SetComboPath("go", GetPreferred("go"));
            SetComboPath("rustc", GetPreferred("rustc"));
            SetComboPath("php", GetPreferred("php"));
            SetComboPath("ruby", GetPreferred("ruby"));
            SetComboPath("perl", GetPreferred("perl"));
            SetComboPath("r", GetPreferred("r"));
            SetComboPath("julia", GetPreferred("julia"));
            SetComboPath("deno", GetPreferred("deno"));
            SetComboPath("bun", GetPreferred("bun"));
            SetComboPath("flutter", GetPreferred("flutter"));
            SetComboPath("dart", GetPreferred("dart"));
            SetComboPath("cmake", GetPreferred("cmake"));
            SetComboPath("msvc-cl", GetPreferred("msvc-cl"));
            SetComboPath("clang", GetPreferred("clang"));
            SetComboPath("gcc", GetPreferred("gcc"));

            _txtExtraPath.Text = string.Join(Environment.NewLine, _settings.AdditionalPathEntries ?? new System.Collections.Generic.List<string>());

            UpdateToolRowVisibility(_lastCandidates);
        }

        private void SaveFromControls()
        {
            _settings.GitExePath = NormalizeOrNull(GetComboPath("git"));
            _settings.NodeExePath = NormalizeOrNull(GetComboPath("node"));
            _settings.NpmCmdPath = NormalizeOrNull(DeriveNpmFromNode(_settings.NodeExePath));
            _settings.PythonExePath = NormalizeOrNull(GetComboPath("python"));

            SetPreferred("dotnet", NormalizeOrNull(GetComboPath("dotnet")));
            SetPreferred("java", NormalizeOrNull(GetComboPath("java")));
            SetPreferred("go", NormalizeOrNull(GetComboPath("go")));
            SetPreferred("rustc", NormalizeOrNull(GetComboPath("rustc")));
            SetPreferred("php", NormalizeOrNull(GetComboPath("php")));
            SetPreferred("ruby", NormalizeOrNull(GetComboPath("ruby")));
            SetPreferred("perl", NormalizeOrNull(GetComboPath("perl")));
            SetPreferred("r", NormalizeOrNull(GetComboPath("r")));
            SetPreferred("julia", NormalizeOrNull(GetComboPath("julia")));
            SetPreferred("deno", NormalizeOrNull(GetComboPath("deno")));
            SetPreferred("bun", NormalizeOrNull(GetComboPath("bun")));
            SetPreferred("flutter", NormalizeOrNull(GetComboPath("flutter")));
            SetPreferred("dart", NormalizeOrNull(GetComboPath("dart")));
            SetPreferred("cmake", NormalizeOrNull(GetComboPath("cmake")));
            SetPreferred("msvc-cl", NormalizeOrNull(GetComboPath("msvc-cl")));
            SetPreferred("clang", NormalizeOrNull(GetComboPath("clang")));
            SetPreferred("gcc", NormalizeOrNull(GetComboPath("gcc")));

            _settings.AdditionalPathEntries = (_txtExtraPath.Text ?? string.Empty)
                .Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim())
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static string? DeriveNpmFromNode(string? nodeExePath)
        {
            try
            {
                var node = (nodeExePath ?? string.Empty).Trim().Trim('"');
                if (string.IsNullOrWhiteSpace(node) || !File.Exists(node)) return null;
                var dir = Path.GetDirectoryName(node);
                if (string.IsNullOrWhiteSpace(dir)) return null;
                var npm = Path.Combine(dir, "npm.cmd");
                return File.Exists(npm) ? npm : null;
            }
            catch
            {
                return null;
            }
        }

        private string? GetPreferred(string key)
        {
            try
            {
                if (_settings.PreferredToolchainExePaths == null) return null;
                return _settings.PreferredToolchainExePaths.TryGetValue(key, out var v) ? v : null;
            }
            catch
            {
                return null;
            }
        }

        private void SetPreferred(string key, string? exePath)
        {
            _settings.PreferredToolchainExePaths ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (string.IsNullOrWhiteSpace(exePath))
            {
                _settings.PreferredToolchainExePaths.Remove(key);
                return;
            }

            _settings.PreferredToolchainExePaths[key] = exePath;
        }

        private static string? NormalizeOrNull(string text)
        {
            var t = (text ?? string.Empty).Trim().Trim('"');
            return string.IsNullOrWhiteSpace(t) ? null : t;
        }

        private async Task AutoDetectAsync()
        {
            try
            {
                SaveFromControls();
                SetDetecting(true);

                // IMPORTANT: The Extra PATH textbox is user-managed only.
                // Auto-detect should never modify AdditionalPathEntries.
                var candidates = await Task.Run(() => RuntimeResolver.DetectToolchainCandidates());

                ApplyDetectedDefaults(candidates);

                ApplyCandidatesToCombos(candidates);
                LoadIntoControls();

                // If the user has typed paths that point to known toolchains, offer to migrate them.
                _extraPathDebounce.Stop();
                _extraPathDebounce.Start();

                MessageBox.Show(
                    "Auto-detect completed. Pick the version you want from the dropdowns.\n" +
                    "Selected toolchains are prioritized first on PATH for service processes.",
                    "Auto-detect",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Auto-detect failed: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                SetDetecting(false);
            }
        }

        private void SetDetecting(bool detecting)
        {
            _progressDetect.Visible = detecting;
            _lblDetect.Visible = detecting;
            _btnAutoDetect.Enabled = !detecting;
            if (_btnInstall != null) _btnInstall.Enabled = !detecting;
            _btnSave.Enabled = !detecting;
            _btnCancel.Enabled = !detecting;
            if (_btnMigrate != null) _btnMigrate.Enabled = !detecting;

            foreach (var combo in _toolCombos.Values)
            {
                combo.Enabled = !detecting;
            }
        }

        private sealed class WheelFriendlyComboBox : ComboBox
        {
            public Control? WheelScrollTarget { get; set; }

            private const int WM_MOUSEWHEEL = 0x020A;

            [DllImport("user32.dll")]
            private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_MOUSEWHEEL)
                {
                    // Only handle wheel if the dropdown is open AND the dropdown actually scrolls.
                    // Otherwise, forward the message to the scroll panel so the dialog scrolls.
                    if (!DroppedDown || !IsDropdownScrollable())
                    {
                        ForwardWheel(ref m);
                        return;
                    }
                }

                base.WndProc(ref m);
            }

            private bool IsDropdownScrollable()
            {
                try
                {
                    return Items != null && Items.Count > MaxDropDownItems;
                }
                catch
                {
                    return false;
                }
            }

            private void ForwardWheel(ref Message m)
            {
                try
                {
                    var target = WheelScrollTarget ?? Parent;
                    if (target == null || !target.IsHandleCreated)
                    {
                        base.WndProc(ref m);
                        return;
                    }

                    SendMessage(target.Handle, m.Msg, m.WParam, m.LParam);
                }
                catch
                {
                    try { base.WndProc(ref m); } catch { }
                }
            }
        }

        private async Task OpenInstallDialogAsync()
        {
            try
            {
                using var dlg = new InstallRuntimeDialog();
                var res = dlg.ShowDialog(this);
                if (res != DialogResult.OK) return;

                // Installation completed; refresh runtime dropdowns.
                await AutoDetectAsync();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Install dialog failed: {ex.Message}", "Install runtime", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ApplyCandidatesToCombos(Dictionary<string, List<RuntimeResolver.ToolchainCandidate>> candidates)
        {
            if (candidates == null) return;

            _lastCandidates = candidates;

            foreach (var kvp in _toolCombos)
            {
                var key = kvp.Key;
                var combo = kvp.Value;

                var currentText = combo.Text;
                combo.BeginUpdate();
                try
                {
                    combo.Items.Clear();

                    if (candidates.TryGetValue(key, out var list) && list != null)
                    {
                        foreach (var c in list)
                        {
                            var version = string.IsNullOrWhiteSpace(c.Version) ? "(unknown version)" : c.Version;
                            combo.Items.Add(new ToolOption($"{version} — {c.ExePath}", c.ExePath));
                        }
                    }

                    // Keep current value as a selectable option.
                    var cur = NormalizeOrNull(currentText);
                    if (!string.IsNullOrWhiteSpace(cur))
                    {
                        var exists = combo.Items.OfType<ToolOption>().Any(o => string.Equals(o.ExePath, cur, StringComparison.OrdinalIgnoreCase));
                        if (!exists)
                        {
                            combo.Items.Insert(0, new ToolOption($"(current) — {cur}", cur));
                        }
                    }
                }
                finally
                {
                    combo.EndUpdate();
                }
            }

            UpdateToolRowVisibility(candidates);
        }

        private void UpdateToolRowVisibility(Dictionary<string, List<RuntimeResolver.ToolchainCandidate>>? candidates = null)
        {
            // Show only toolchains that were detected OR already have a value (so user can still edit).
            if (_table == null) return;

            _table.SuspendLayout();
            foreach (var key in _toolLabels.Keys)
            {
                if (!_toolRows.TryGetValue(key, out var row)) continue;

                var hasValue = false;
                try
                {
                    var cur = NormalizeOrNull(GetComboPath(key));
                    hasValue = !string.IsNullOrWhiteSpace(cur);
                }
                catch { hasValue = false; }

                var detected = false;
                try
                {
                    if (candidates != null && candidates.TryGetValue(key, out var list) && list != null && list.Count > 0) detected = true;
                }
                catch { detected = false; }

                var visible = hasValue || detected;
                row.Label.Visible = visible;
                row.Combo.Visible = visible;
                row.Browse.Visible = visible;

                if (_toolRowIndex.TryGetValue(key, out var rowIndex) && rowIndex >= 0 && rowIndex < _table.RowStyles.Count)
                {
                    _table.RowStyles[rowIndex].SizeType = SizeType.Absolute;
                    _table.RowStyles[rowIndex].Height = visible ? ToolRowHeight : 0;
                }
            }

            _table.ResumeLayout(true);
            _table.PerformLayout();
        }

        private async Task RunSeedScanFromExtraPathAsync()
        {
            _extraPathDebounce.Stop();
            if (_btnMigrate == null) return;
            if (_progressDetect.Visible) return;

            var thisRun = ++_extraPathScanVersion;
            var lines = (_txtExtraPath.Text ?? string.Empty)
                .Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                .Select(l => (l ?? string.Empty).Trim().Trim('"'))
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (lines.Count == 0)
            {
                _btnMigrate.Visible = false;
                _pendingSeedCandidates = null;
                _pendingExtraPathLinesToRemove = null;
                return;
            }

            var seedDirs = lines.Where(Directory.Exists).ToList();
            if (seedDirs.Count == 0)
            {
                _btnMigrate.Visible = false;
                _pendingSeedCandidates = null;
                _pendingExtraPathLinesToRemove = null;
                return;
            }

            // Run quick+deep scan in background from these directories.
            var scanned = await Task.Run(() => SeedScanCandidates(seedDirs));
            if (thisRun != _extraPathScanVersion) return;

            _pendingSeedCandidates = scanned.Candidates;
            _pendingExtraPathLinesToRemove = scanned.LinesToRemove;

            var count = 0;
            try
            {
                count = (_pendingSeedCandidates ?? new Dictionary<string, List<RuntimeResolver.ToolchainCandidate>>())
                    .Count(kvp => kvp.Value != null && kvp.Value.Count > 0);
            }
            catch { count = 0; }

            if (count <= 0)
            {
                _btnMigrate.Visible = false;
                return;
            }

            _btnMigrate.Text = $"Migrate ({count})";
            _btnMigrate.Visible = true;
        }

        private (Dictionary<string, List<RuntimeResolver.ToolchainCandidate>> Candidates, HashSet<string> LinesToRemove) SeedScanCandidates(List<string> seedDirs)
        {
            var candidates = new Dictionary<string, List<RuntimeResolver.ToolchainCandidate>>(StringComparer.OrdinalIgnoreCase);
            var linesToRemove = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var key in _toolLabels.Keys)
            {
                var exeNames = SeedExeNamesForKey(key);
                if (exeNames.Count == 0) continue;

                var seeds = new List<string>();
                foreach (var dir in seedDirs)
                {
                    foreach (var exeName in exeNames)
                    {
                        try
                        {
                            var candidate = Path.Combine(dir, exeName);
                            if (File.Exists(candidate))
                            {
                                seeds.Add(candidate);
                                linesToRemove.Add(dir);
                            }
                        }
                        catch { }
                    }
                }

                if (seeds.Count == 0) continue;

                // Quick: use direct seeds. Deep: expand around parent dirs.
                var expanded = RuntimeResolver.ExpandCandidatesSmart(key, seeds, exeNames, upLevels: 3, maxDepth: 6, maxRoots: 64, maxResults: 250);
                candidates[key] = RuntimeResolver.BuildCandidateList(key, _toolLabels[key], expanded);
            }

            return (candidates, linesToRemove);
        }

        private static List<string> SeedExeNamesForKey(string key)
        {
            return key switch
            {
                "git" => new List<string> { "git.exe" },
                "node" => new List<string> { "node.exe" },
                "python" => new List<string> { "python.exe" },
                "dotnet" => new List<string> { "dotnet.exe" },
                "java" => new List<string> { "java.exe" },
                "go" => new List<string> { "go.exe" },
                "rustc" => new List<string> { "rustc.exe" },
                "php" => new List<string> { "php.exe" },
                "ruby" => new List<string> { "ruby.exe" },
                "perl" => new List<string> { "perl.exe" },
                "r" => new List<string> { "R.exe", "Rscript.exe" },
                "julia" => new List<string> { "julia.exe" },
                "deno" => new List<string> { "deno.exe" },
                "bun" => new List<string> { "bun.exe" },
                "flutter" => new List<string> { "flutter.bat", "flutter.exe" },
                "dart" => new List<string> { "dart.exe" },
                "cmake" => new List<string> { "cmake.exe" },
                "msvc-cl" => new List<string> { "cl.exe" },
                "clang" => new List<string> { "clang.exe" },
                "gcc" => new List<string> { "gcc.exe" },
                _ => new List<string>()
            };
        }

        private void ApplySeedMigration()
        {
            if (_pendingSeedCandidates == null || _pendingSeedCandidates.Count == 0) return;

            // Apply candidates to dropdowns and select best option for empty toolchains.
            ApplyCandidatesToCombos(_pendingSeedCandidates);

            foreach (var kvp in _pendingSeedCandidates)
            {
                var key = kvp.Key;
                if (!_toolCombos.ContainsKey(key)) continue;

                var existing = NormalizeOrNull(GetComboPath(key));
                if (!string.IsNullOrWhiteSpace(existing) && File.Exists(existing)) continue;

                var best = kvp.Value?.FirstOrDefault()?.ExePath;
                if (!string.IsNullOrWhiteSpace(best)) SetComboPath(key, best);
            }

            // Clear the migrated lines from Extra PATH.
            if (_pendingExtraPathLinesToRemove != null && _pendingExtraPathLinesToRemove.Count > 0)
            {
                var updated = (_txtExtraPath.Text ?? string.Empty)
                    .Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(l => (l ?? string.Empty).Trim().Trim('"'))
                    .Where(l => !string.IsNullOrWhiteSpace(l))
                    .Where(l => !_pendingExtraPathLinesToRemove.Contains(l))
                    .ToList();

                _suppressExtraPathTextChanged = true;
                try
                {
                    _txtExtraPath.Text = string.Join(Environment.NewLine, updated);
                }
                finally
                {
                    _suppressExtraPathTextChanged = false;
                }
            }

            _pendingSeedCandidates = null;
            _pendingExtraPathLinesToRemove = null;
            _btnMigrate.Visible = false;

            // Refresh visibility based on what we now know.
            UpdateToolRowVisibility(_lastCandidates);
        }

        private void ApplyDetectedDefaults(Dictionary<string, List<RuntimeResolver.ToolchainCandidate>> candidates)
        {
            if (candidates == null) return;

            string? First(string key)
            {
                if (!candidates.TryGetValue(key, out var list) || list == null || list.Count == 0) return null;
                return list[0].ExePath;
            }

            // Only fill missing values; never touch AdditionalPathEntries here.
            if (string.IsNullOrWhiteSpace(_settings.GitExePath) || !File.Exists(_settings.GitExePath))
                _settings.GitExePath = NormalizeOrNull(First("git"));

            if (string.IsNullOrWhiteSpace(_settings.NodeExePath) || !File.Exists(_settings.NodeExePath))
                _settings.NodeExePath = NormalizeOrNull(First("node"));

            _settings.NpmCmdPath = NormalizeOrNull(DeriveNpmFromNode(_settings.NodeExePath));

            if (string.IsNullOrWhiteSpace(_settings.PythonExePath) || !File.Exists(_settings.PythonExePath))
                _settings.PythonExePath = NormalizeOrNull(First("python"));

            void FillPreferredIfMissing(string key)
            {
                var cur = GetPreferred(key);
                if (!string.IsNullOrWhiteSpace(cur) && File.Exists(cur)) return;
                SetPreferred(key, NormalizeOrNull(First(key)));
            }

            foreach (var key in new[]
            {
                "dotnet","java","go","rustc","php","ruby","perl","r","julia","deno","bun","flutter","dart","cmake","msvc-cl","clang","gcc"
            })
            {
                FillPreferredIfMissing(key);
            }
        }

        private sealed class ToolOption
        {
            public string Display { get; }
            public string ExePath { get; }

            public ToolOption(string display, string exePath)
            {
                Display = display;
                ExePath = exePath;
            }

            public override string ToString() => Display;
        }

        private static string SuggestedExeNameForKey(string key)
        {
            return key switch
            {
                "git" => "git.exe",
                "node" => "node.exe",
                "python" => "python.exe",
                "dotnet" => "dotnet.exe",
                "java" => "java.exe",
                "go" => "go.exe",
                "rustc" => "rustc.exe",
                "php" => "php.exe",
                "ruby" => "ruby.exe",
                "perl" => "perl.exe",
                "r" => "R.exe",
                "julia" => "julia.exe",
                "deno" => "deno.exe",
                "bun" => "bun.exe",
                "flutter" => "flutter.bat",
                "dart" => "dart.exe",
                "cmake" => "cmake.exe",
                "msvc-cl" => "cl.exe",
                "clang" => "clang.exe",
                "gcc" => "gcc.exe",
                _ => "*.exe"
            };
        }

        private string GetComboPath(string key)
        {
            if (!_toolCombos.TryGetValue(key, out var combo)) return string.Empty;

            if (combo.SelectedItem is ToolOption opt) return opt.ExePath;
            return combo.Text ?? string.Empty;
        }

        private void SetComboPath(string key, string? path)
        {
            if (!_toolCombos.TryGetValue(key, out var combo)) return;
            var p = (path ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(p))
            {
                combo.SelectedItem = null;
                combo.Text = string.Empty;
                return;
            }

            // If we have an option item matching this path, select it so the version label is visible.
            var opt = combo.Items
                .OfType<ToolOption>()
                .FirstOrDefault(o => string.Equals(o.ExePath, p, StringComparison.OrdinalIgnoreCase));

            if (opt != null)
            {
                combo.SelectedItem = opt;
            }
            else
            {
                combo.SelectedItem = null;
                combo.Text = p;
            }
        }

        private void SaveAndClose()
        {
            try
            {
                SaveFromControls();

                // Try non-elevated save first (works if ProgramData permissions allow it).
                try
                {
                    _store.Save(_settings);
                }
                catch (UnauthorizedAccessException)
                {
                    // Fall back to elevated save.
                    var elevated = ElevationHelper.RunElevatedSaveRuntimes(_settings);
                    if (!elevated.Success)
                    {
                        throw new Exception(string.IsNullOrWhiteSpace(elevated.Error) ? elevated.Output : elevated.Error);
                    }
                }

                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to save runtime settings: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void BrowseExe(ComboBox target, string suggestedName)
        {
            using var dialog = new OpenFileDialog
            {
                Title = $"Select {suggestedName}",
                Filter = "Executable/Command (*.exe;*.cmd)|*.exe;*.cmd|All files (*.*)|*.*",
                CheckFileExists = true
            };

            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                var picked = dialog.FileName;
                target.Text = picked;
                var exists = target.Items.OfType<ToolOption>().Any(o => string.Equals(o.ExePath, picked, StringComparison.OrdinalIgnoreCase));
                if (!exists)
                {
                    target.Items.Insert(0, new ToolOption($"(custom) — {picked}", picked));
                }
            }
        }
    }
}
