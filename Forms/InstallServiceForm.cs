using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ServiceManager.Models;
using ServiceManager.Services;
using Octokit;
using WinFormsLabel = System.Windows.Forms.Label;
using OctokitBranch = Octokit.Branch;
using OctokitRepository = Octokit.Repository;

namespace ServiceManager.Forms
{
    public partial class InstallServiceForm : Form
    {
        private readonly GitHubAuthService _githubAuth;
        private readonly UserSettings _userSettings;
        private Panel _tabHeader = null!;
        private Button _btnTabGitHub = null!;
        private Button _btnTabFile = null!;
        private Panel _tabUnderline = null!;
        private Panel _contentHost = null!;
        private Panel _githubPanel = null!;
        private Panel _filePanel = null!;
        
        // GitHub Tab Controls
        private Button _btnAuthGitHub = null!;
        private ComboBox _cboRepositories = null!;
        private ComboBox _cboBranch = null!;
        private TextBox _txtServiceName = null!;
        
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

            _githubPanel = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = ThemeManager.GetBackgroundColor(),
                Padding = new Padding(15)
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
                DialogResult = DialogResult.OK,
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
            
            ResumeLayout();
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

            // Repository Selection
            var lblRepo = new WinFormsLabel
            {
                Text = "2. Select Repository",
                Location = new Point(20, y),
                Size = new Size(500, 20),
                Font = new Font("Segoe UI", 10F, FontStyle.Bold),
                ForeColor = ThemeManager.GetPrimaryTextColor()
            };
            tab.Controls.Add(lblRepo);
            y += 30;

            _cboRepositories = new ComboBox
            {
                Location = new Point(20, y),
                Size = new Size(500, 25),
                DropDownStyle = ComboBoxStyle.DropDownList,
                Enabled = false,
                BackColor = ThemeManager.GetSurfaceColor(),
                ForeColor = ThemeManager.GetPrimaryTextColor(),
                FlatStyle = FlatStyle.Flat
            };
            _cboRepositories.SelectedIndexChanged += CboRepositories_SelectedIndexChanged;
            tab.Controls.Add(_cboRepositories);
            y += 40;

            // Branch Selection
            var lblBranch = new WinFormsLabel
            {
                Text = "3. Select Branch",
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

            // Service Name
            var lblServiceName = new WinFormsLabel
            {
                Text = "4. Service Name",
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
            _txtServiceName.TextChanged += (s, e) => ValidateGitHubForm();
            tab.Controls.Add(_txtServiceName);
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
                _cboRepositories.Items.Clear();
                _cboRepositories.Items.Add("Loading...");
                _cboRepositories.SelectedIndex = 0;

                var repos = await _githubAuth.Client!.Repository.GetAllForCurrent();
                var sortedRepos = repos.OrderByDescending(r => r.UpdatedAt).ToList();

                _cboRepositories.Items.Clear();
                foreach (var repo in sortedRepos)
                {
                    _cboRepositories.Items.Add(repo);
                }

                _cboRepositories.DisplayMember = "FullName";
                _cboRepositories.Enabled = true;

                if (_cboRepositories.Items.Count > 0)
                {
                    _cboRepositories.SelectedIndex = 0;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to load repositories: {ex.Message}", "Error", 
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private async void CboRepositories_SelectedIndexChanged(object? sender, EventArgs e)
        {
            if (_cboRepositories.SelectedItem is OctokitRepository repo)
            {
                await LoadBranches(repo);
                _txtServiceName.Text = repo.Name;
            }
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

        private void ValidateGitHubForm()
        {
            if (!_githubPanel.Visible)
            {
                return;
            }

            _btnInstall.Enabled = _githubAuth.IsAuthenticated &&
                                  _cboRepositories.SelectedItem is OctokitRepository &&
                                  _cboBranch.SelectedItem is OctokitBranch &&
                                  !string.IsNullOrWhiteSpace(_txtServiceName.Text);
        }

        private void ValidateFileForm()
        {
            if (!_filePanel.Visible)
            {
                return;
            }

            _btnInstall.Enabled = !string.IsNullOrWhiteSpace(_txtExePath.Text) &&
                                  File.Exists(_txtExePath.Text) &&
                                  !string.IsNullOrWhiteSpace(_txtFileServiceName.Text);
        }

        private void BtnInstall_Click(object? sender, EventArgs e)
        {
            if (_githubPanel.Visible) // GitHub
            {
                var repo = _cboRepositories.SelectedItem as OctokitRepository;
                var branch = _cboBranch.SelectedItem as OctokitBranch;

                if (repo != null && branch != null)
                {
                    Result = new ServiceConfiguration
                    {
                        ServiceName = _txtServiceName.Text.Trim(),
                        DisplayName = _txtServiceName.Text.Trim(),
                        Description = $"Service monitoring {repo.FullName} on branch {branch.Name}",
                        ExecutablePath = "" // Will be set after build
                    };
                }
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
            }

            DialogResult = DialogResult.OK;
            Close();
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
        }
    }
}
