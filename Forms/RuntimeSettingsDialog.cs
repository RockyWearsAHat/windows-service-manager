using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using ServiceManager.Models;
using ServiceManager.Services;
using ServiceManager.Utils;

namespace ServiceManager.Forms
{
    internal sealed class RuntimeSettingsDialog : Form
    {
        private readonly RuntimeSettingsStore _store;
        private RuntimeSettings _settings;

        private TextBox _txtGit;
        private TextBox _txtNode;
        private TextBox _txtNpm;
        private TextBox _txtPython;
        private TextBox _txtExtraPath;

        private Button _btnAutoDetect;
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

            Shown += (_, __) => ApplyTheme();
        }

        private void BuildUi()
        {
            var table = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 3,
                RowCount = 7,
                Padding = new Padding(14),
                AutoSize = true
            };

            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));

            _txtGit = new TextBox { Dock = DockStyle.Fill };
            _txtNode = new TextBox { Dock = DockStyle.Fill };
            _txtNpm = new TextBox { Dock = DockStyle.Fill };
            _txtPython = new TextBox { Dock = DockStyle.Fill };
            _txtExtraPath = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, Height = 110 };

            AddRow(table, 0, "git.exe", _txtGit, () => BrowseExe(_txtGit, "git.exe"));
            AddRow(table, 1, "node.exe", _txtNode, () => BrowseExe(_txtNode, "node.exe"));
            AddRow(table, 2, "npm.cmd", _txtNpm, () => BrowseExe(_txtNpm, "npm.cmd"));
            AddRow(table, 3, "python.exe", _txtPython, () => BrowseExe(_txtPython, "python.exe"));

            var lblExtra = new Label { Text = "Extra PATH", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill };
            table.Controls.Add(lblExtra, 0, 4);
            table.SetColumnSpan(lblExtra, 3);

            var hint = new Label
            {
                Text = "One path entry per line. These will be appended to PATH for dependency/install commands.",
                Dock = DockStyle.Fill,
                AutoSize = true
            };
            table.Controls.Add(hint, 0, 5);
            table.SetColumnSpan(hint, 3);

            table.Controls.Add(_txtExtraPath, 0, 6);
            table.SetColumnSpan(_txtExtraPath, 3);

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(14),
                Height = 56
            };

            _btnSave = new Button { Text = "Save", Width = 110 };
            _btnSave.Click += (_, __) => SaveAndClose();

            _btnCancel = new Button { Text = "Cancel", Width = 110 };
            _btnCancel.Click += (_, __) => { DialogResult = DialogResult.Cancel; Close(); };

            _btnAutoDetect = new Button { Text = "Auto-detect", Width = 110 };
            _btnAutoDetect.Click += (_, __) => AutoDetect();

            buttons.Controls.Add(_btnSave);
            buttons.Controls.Add(_btnCancel);
            buttons.Controls.Add(_btnAutoDetect);

            Controls.Add(table);
            Controls.Add(buttons);
        }

        private void AddRow(TableLayoutPanel table, int row, string label, Control input, Action browse)
        {
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));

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
        }

        private void ApplyTheme()
        {
            ThemeManager.ApplyTheme(this);
            Refresh();
        }

        private void LoadIntoControls()
        {
            _txtGit.Text = _settings.GitExePath ?? string.Empty;
            _txtNode.Text = _settings.NodeExePath ?? string.Empty;
            _txtNpm.Text = _settings.NpmCmdPath ?? string.Empty;
            _txtPython.Text = _settings.PythonExePath ?? string.Empty;

            _txtExtraPath.Text = string.Join(Environment.NewLine, _settings.AdditionalPathEntries ?? new System.Collections.Generic.List<string>());
        }

        private void SaveFromControls()
        {
            _settings.GitExePath = NormalizeOrNull(_txtGit.Text);
            _settings.NodeExePath = NormalizeOrNull(_txtNode.Text);
            _settings.NpmCmdPath = NormalizeOrNull(_txtNpm.Text);
            _settings.PythonExePath = NormalizeOrNull(_txtPython.Text);

            _settings.AdditionalPathEntries = (_txtExtraPath.Text ?? string.Empty)
                .Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim())
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static string? NormalizeOrNull(string text)
        {
            var t = (text ?? string.Empty).Trim().Trim('"');
            return string.IsNullOrWhiteSpace(t) ? null : t;
        }

        private void AutoDetect()
        {
            SaveFromControls();

            RuntimeResolver.TryAutoDetectAndFill(_settings);
            LoadIntoControls();

            MessageBox.Show(
                "Auto-detect filled any missing runtimes based on your current user PATH.\n" +
                "If your services run as LocalSystem, prefer system-wide installs (e.g. C:\\Program Files\\nodejs).",
                "Auto-detect",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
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

        private void BrowseExe(TextBox target, string suggestedName)
        {
            using var dialog = new OpenFileDialog
            {
                Title = $"Select {suggestedName}",
                Filter = "Executable/Command (*.exe;*.cmd)|*.exe;*.cmd|All files (*.*)|*.*",
                CheckFileExists = true
            };

            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                target.Text = dialog.FileName;
            }
        }
    }
}
