using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using LibGit2Sharp;
using Octokit;
using ServiceManager.Models;
using ServiceManager.Services;
using GitHubRepository = Octokit.Repository;

namespace ServiceManager.Forms
{
    public class GitConfigDialog : Form
    {
        private readonly GitHubAuthService _authService;
        private readonly UserSettings _userSettings;
        private Button _btnLogin;
        private System.Windows.Forms.Label _lblStatus;
        private Panel _pnlConfig;
        
        // Configuration controls
        private RadioButton _rdoGitHub;
        private RadioButton _rdoLocal;
        private ComboBox _cmbRepositories;
        private ComboBox _cmbBranches;
        private TextBox _txtLocalPath;
        private Button _btnBrowseLocal;
        private Button _btnBrowseRepo;
        private CheckBox _chkAutoUpdate;
        private NumericUpDown _numCheckInterval;
        private TextBox _txtPostPullCommand;
        private Button _btnOK;
        private Button _btnCancel;
        
        private List<GitHubRepository>? _repositories;
        private GitHubRepository? _selectedRepo;
        
        public GitMonitorConfig? Result { get; private set; }
        
        public GitConfigDialog()
        {
            _authService = new GitHubAuthService();
            _userSettings = new UserSettings();
            InitializeComponent();
            
            // Try to restore saved authentication
            string? token = _userSettings.GetGitHubToken();
            if (!string.IsNullOrEmpty(token))
            {
                _authService.RestoreToken(token);
                if (_authService.IsAuthenticated)
                {
                    _lblStatus.Text = "✓ Connected to GitHub (restored)";
                    _lblStatus.ForeColor = Color.Green;
                    _btnLogin.Visible = false;
                    _pnlConfig.Enabled = true;
                    _ = LoadRepositoriesAsync(); // Fire and forget
                }
            }
        }
        
        private void InitializeComponent()
        {
            this.Text = "Configure Git Repository Monitoring";
            this.Size = new Size(700, 680);
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.BackColor = ThemeManager.GetBackgroundColor();
            
            // Title
            var lblTitle = new System.Windows.Forms.Label
            {
                Text = "Git Repository Monitoring",
                Location = new Point(20, 15),
                AutoSize = true,
                Font = new Font("Segoe UI", 14F, FontStyle.Bold),
                ForeColor = ThemeManager.GetAccentBlue()
            };
            this.Controls.Add(lblTitle);
            
            // Login panel
            var pnlLogin = new Panel
            {
                Location = new Point(20, 50),
                Size = new Size(640, 70),
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = ThemeManager.GetSurfaceColor()
            };
            
            var lblLoginTitle = new System.Windows.Forms.Label
            {
                Text = "Step 1: Connect to GitHub",
                Location = new Point(15, 10),
                AutoSize = true,
                Font = new Font("Segoe UI", 10F, FontStyle.Bold),
                ForeColor = ThemeManager.GetPrimaryTextColor()
            };
            pnlLogin.Controls.Add(lblLoginTitle);
            
            _lblStatus = new System.Windows.Forms.Label
            {
                Text = "Not connected",
                Location = new Point(15, 35),
                AutoSize = true,
                ForeColor = ThemeManager.GetSecondaryTextColor(),
                Font = new Font("Segoe UI", 9F)
            };
            pnlLogin.Controls.Add(_lblStatus);
            
            _btnLogin = new Button
            {
                Text = "Authenticate with GitHub",
                Location = new Point(480, 30),
                Size = new Size(145, 30),
                BackColor = Color.FromArgb(0, 122, 204),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9F, FontStyle.Bold)
            };
            _btnLogin.FlatAppearance.BorderSize = 0;
            _btnLogin.Click += BtnLogin_Click;
            pnlLogin.Controls.Add(_btnLogin);
            
            this.Controls.Add(pnlLogin);
            
            // Configuration panel
            _pnlConfig = new Panel
            {
                Location = new Point(20, 130),
                Size = new Size(640, 460),
                AutoScroll = true,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = ThemeManager.GetSurfaceColor(),
                Enabled = false
            };
            
            CreateConfigControls();
            this.Controls.Add(_pnlConfig);
            
            // Buttons
            _btnCancel = new Button
            {
                Text = "Cancel",
                DialogResult = DialogResult.Cancel,
                Location = new Point(470, 605),
                Size = new Size(90, 35),
                Font = new Font("Segoe UI", 9F)
            };
            
            _btnOK = new Button
            {
                Text = "Save Configuration",
                DialogResult = DialogResult.OK,
                Location = new Point(570, 605),
                Size = new Size(90, 35),
                BackColor = Color.FromArgb(0, 122, 204),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9F, FontStyle.Bold)
            };
            _btnOK.FlatAppearance.BorderSize = 0;
            _btnOK.Click += BtnOK_Click;
            
            this.Controls.Add(_btnCancel);
            this.Controls.Add(_btnOK);
            this.AcceptButton = _btnOK;
            this.CancelButton = _btnCancel;
            
            // Apply theme styling to all controls
            ThemeManager.ApplyTheme(this);
        }
        
        private void CreateConfigControls()
        {
            int yPos = 15;
            
            // Step 2 header
            var lblStep2 = new System.Windows.Forms.Label
            {
                Text = "Step 2: Select Repository",
                Location = new Point(15, yPos),
                AutoSize = true,
                Font = new Font("Segoe UI", 10F, FontStyle.Bold)
            };
            _pnlConfig.Controls.Add(lblStep2);
            yPos += 35;
            
            // Repository dropdown
            _cmbRepositories = new ComboBox
            {
                Location = new Point(30, yPos),
                Size = new Size(480, 25),
                DropDownStyle = ComboBoxStyle.DropDownList,
                Font = new Font("Segoe UI", 9F)
            };
            _cmbRepositories.SelectedIndexChanged += Repository_Selected;
            _pnlConfig.Controls.Add(_cmbRepositories);
            
            _btnBrowseRepo = new Button
            {
                Text = "🔄 Refresh",
                Location = new Point(520, yPos),
                Size = new Size(85, 25)
            };
            _btnBrowseRepo.Click += BtnRefreshRepos_Click;
            _pnlConfig.Controls.Add(_btnBrowseRepo);
            yPos += 40;
            
            // Branch selection
            var lblBranchTitle = new System.Windows.Forms.Label
            {
                Text = "Step 3: Select Branch",
                Location = new Point(15, yPos),
                AutoSize = true,
                Font = new Font("Segoe UI", 10F, FontStyle.Bold)
            };
            _pnlConfig.Controls.Add(lblBranchTitle);
            yPos += 35;
            
            _cmbBranches = new ComboBox
            {
                Location = new Point(30, yPos),
                Size = new Size(300, 25),
                DropDownStyle = ComboBoxStyle.DropDownList,
                Font = new Font("Segoe UI", 9F)
            };
            _pnlConfig.Controls.Add(_cmbBranches);
            yPos += 40;
            
            // Local path
            var lblPathTitle = new System.Windows.Forms.Label
            {
                Text = "Step 4: Choose Local Path",
                Location = new Point(15, yPos),
                AutoSize = true,
                Font = new Font("Segoe UI", 10F, FontStyle.Bold)
            };
            _pnlConfig.Controls.Add(lblPathTitle);
            yPos += 30;
            
            var lblPathDesc = new System.Windows.Forms.Label
            {
                Text = "Where should the repository be cloned/pulled?",
                Location = new Point(30, yPos),
                AutoSize = true,
                ForeColor = ThemeManager.GetSecondaryTextColor(),
                Font = new Font("Segoe UI", 8.5F)
            };
            _pnlConfig.Controls.Add(lblPathDesc);
            yPos += 25;
            
            _txtLocalPath = new TextBox
            {
                Location = new Point(30, yPos),
                Size = new Size(480, 25),
                Font = new Font("Segoe UI", 9F)
            };
            _pnlConfig.Controls.Add(_txtLocalPath);
            
            _btnBrowseLocal = new Button
            {
                Text = "Browse...",
                Location = new Point(520, yPos),
                Size = new Size(85, 25)
            };
            _btnBrowseLocal.Click += BtnBrowseLocal_Click;
            _pnlConfig.Controls.Add(_btnBrowseLocal);
            yPos += 40;
            
            // Auto-update checkbox
            var lblAutoUpdateTitle = new System.Windows.Forms.Label
            {
                Text = "Step 5: Auto-Update Settings",
                Location = new Point(15, yPos),
                AutoSize = true,
                Font = new Font("Segoe UI", 10F, FontStyle.Bold)
            };
            _pnlConfig.Controls.Add(lblAutoUpdateTitle);
            yPos += 35;
            
            _chkAutoUpdate = new CheckBox
            {
                Text = "Automatically pull changes and restart service when updates are detected",
                Location = new Point(30, yPos),
                AutoSize = true,
                Checked = true,
                Font = new Font("Segoe UI", 9F)
            };
            _chkAutoUpdate.CheckedChanged += ChkAutoUpdate_CheckedChanged;
            _pnlConfig.Controls.Add(_chkAutoUpdate);
            yPos += 35;
            
            // Check interval (only visible if auto-update is enabled)
            var lblInterval = new System.Windows.Forms.Label
            {
                Text = "Check for updates every:",
                Location = new Point(50, yPos),
                AutoSize = true,
                Font = new Font("Segoe UI", 9F)
            };
            _pnlConfig.Controls.Add(lblInterval);
            
            _numCheckInterval = new NumericUpDown
            {
                Location = new Point(220, yPos - 3),
                Size = new Size(60, 25),
                Minimum = 10,
                Maximum = 3600,
                Value = 60,
                Font = new Font("Segoe UI", 9F)
            };
            _pnlConfig.Controls.Add(_numCheckInterval);
            
            var lblSeconds = new System.Windows.Forms.Label
            {
                Text = "seconds",
                Location = new Point(290, yPos),
                AutoSize = true,
                Font = new Font("Segoe UI", 9F)
            };
            _pnlConfig.Controls.Add(lblSeconds);
            yPos += 40;
            
            // Post-pull command
            var lblPostPullTitle = new System.Windows.Forms.Label
            {
                Text = "Step 6: Build/Dependency Command (Optional)",
                Location = new Point(15, yPos),
                AutoSize = true,
                Font = new Font("Segoe UI", 10F, FontStyle.Bold)
            };
            _pnlConfig.Controls.Add(lblPostPullTitle);
            yPos += 30;
            
            var lblPostPullDesc = new System.Windows.Forms.Label
            {
                Text = "Command to run after pulling changes and before (re)start (leave blank to auto-detect)",
                Location = new Point(30, yPos),
                AutoSize = true,
                ForeColor = ThemeManager.GetSecondaryTextColor(),
                Font = new Font("Segoe UI", 8.5F)
            };
            _pnlConfig.Controls.Add(lblPostPullDesc);
            yPos += 25;
            
            _txtPostPullCommand = new TextBox
            {
                Location = new Point(30, yPos),
                Size = new Size(575, 25),
                PlaceholderText = "e.g., npm ci, cargo build --release, cmake -S . -B build && cmake --build build --config Release",
                Font = new Font("Segoe UI", 9F)
            };
            _pnlConfig.Controls.Add(_txtPostPullCommand);
            yPos += 40;
            
            // Info box
            var pnlInfo = new Panel
            {
                Location = new Point(15, yPos),
                Size = new Size(590, 75),
                BackColor = ThemeManager.GetBackgroundColor(),
                BorderStyle = BorderStyle.FixedSingle
            };
            
            var lblInfo = new System.Windows.Forms.Label
            {
                Text = "ℹ️ How it works:\n" +
                       "  • Monitors the selected repository and branch for new commits\n" +
                       "  • If auto-update is enabled: pulls changes, runs post-update command, and restarts the service\n" +
                       "  • If disabled: notifies you but does not take action",
                Location = new Point(10, 10),
                Size = new Size(560, 60),
                Font = new Font("Segoe UI", 8.5F),
                ForeColor = ThemeManager.GetSecondaryTextColor()
            };
            pnlInfo.Controls.Add(lblInfo);
            _pnlConfig.Controls.Add(pnlInfo);
        }
        
        private void ChkAutoUpdate_CheckedChanged(object sender, EventArgs e)
        {
            // Enable/disable interval controls based on auto-update setting
            _numCheckInterval.Enabled = _chkAutoUpdate.Checked;
        }
        
        private async void BtnLogin_Click(object sender, EventArgs e)
        {
            _btnLogin.Enabled = false;
            _btnLogin.Text = "Authenticating...";
            
            bool success = await _authService.AuthenticateAsync();
            
            if (success)
            {
                // Save the token
                _userSettings.SetGitHubToken(_authService.AccessToken);
                
                _lblStatus.Text = "✓ Connected to GitHub";
                _lblStatus.ForeColor = Color.Green;
                _btnLogin.Visible = false;
                _pnlConfig.Enabled = true;
                
                // Load repositories
                await LoadRepositoriesAsync();
            }
            else
            {
                _lblStatus.Text = "Not connected";
                _lblStatus.ForeColor = Color.Red;
                _btnLogin.Text = "Authenticate with GitHub";
                _btnLogin.Enabled = true;
            }
        }
        
        private async Task LoadRepositoriesAsync()
        {
            if (_authService.Client == null) return;
            
            try
            {
                _cmbRepositories.Items.Clear();
                _cmbRepositories.Items.Add("Loading...");
                _cmbRepositories.SelectedIndex = 0;
                _btnBrowseRepo.Enabled = false;
                
                _repositories = (await _authService.Client.Repository.GetAllForCurrent()).ToList();
                
                _cmbRepositories.Items.Clear();
                foreach (var repo in _repositories)
                {
                    _cmbRepositories.Items.Add($"{repo.FullName} ({repo.DefaultBranch})");
                }
                
                _btnBrowseRepo.Enabled = true;
                
                if (_cmbRepositories.Items.Count > 0)
                {
                    _cmbRepositories.SelectedIndex = 0;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to load repositories: {ex.Message}", "Error",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                _cmbRepositories.Items.Clear();
                _btnBrowseRepo.Enabled = true;
            }
        }
        
        private async void Repository_Selected(object sender, EventArgs e)
        {
            if (_cmbRepositories.SelectedIndex < 0 || _repositories == null) return;
            
            _selectedRepo = _repositories[_cmbRepositories.SelectedIndex];
            
            // Load branches
            await LoadBranchesAsync();
            
            // Suggest local path
            if (string.IsNullOrWhiteSpace(_txtLocalPath.Text))
            {
                var suggestedPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "source",
                    "repos",
                    _selectedRepo.Name
                );
                _txtLocalPath.Text = suggestedPath;
            }
        }
        
        private async Task LoadBranchesAsync()
        {
            if (_authService.Client == null || _selectedRepo == null) return;
            
            try
            {
                _cmbBranches.Items.Clear();
                _cmbBranches.Items.Add("Loading...");
                _cmbBranches.SelectedIndex = 0;
                
                var branches = await _authService.Client.Repository.Branch.GetAll(_selectedRepo.Id);
                
                _cmbBranches.Items.Clear();
                foreach (var branch in branches)
                {
                    _cmbBranches.Items.Add(branch.Name);
                }
                
                // Select default branch
                var defaultIdx = _cmbBranches.Items.IndexOf(_selectedRepo.DefaultBranch);
                _cmbBranches.SelectedIndex = defaultIdx >= 0 ? defaultIdx : 0;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to load branches: {ex.Message}", "Error",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                _cmbBranches.Items.Clear();
            }
        }
        
        private void BtnBrowseLocal_Click(object sender, EventArgs e)
        {
            using var folderDialog = new FolderBrowserDialog
            {
                Description = "Select where to clone/pull the repository",
                ShowNewFolderButton = true
            };
            
            if (!string.IsNullOrWhiteSpace(_txtLocalPath.Text))
            {
                folderDialog.SelectedPath = _txtLocalPath.Text;
            }
            
            if (folderDialog.ShowDialog() == DialogResult.OK)
            {
                var selectedPath = folderDialog.SelectedPath;
                if (_selectedRepo != null)
                {
                    var lastSegment = new DirectoryInfo(selectedPath).Name;
                    if (!string.Equals(lastSegment, _selectedRepo.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        selectedPath = Path.Combine(selectedPath, _selectedRepo.Name);
                    }
                }

                _txtLocalPath.Text = selectedPath;
            }
        }
        
        
        private async void BtnRefreshRepos_Click(object sender, EventArgs e)
        {
            await LoadRepositoriesAsync();
        }
        
        private void BtnOK_Click(object sender, EventArgs e)
        {
            // Validate
            if (string.IsNullOrWhiteSpace(_txtLocalPath.Text))
            {
                MessageBox.Show("Please specify a local path where the repository will be stored.", 
                    "Validation Error",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                this.DialogResult = DialogResult.None;
                return;
            }
            
            if (_cmbBranches.SelectedItem == null)
            {
                MessageBox.Show("Please select a branch to monitor.", 
                    "Validation Error",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                this.DialogResult = DialogResult.None;
                return;
            }
            
            if (_selectedRepo == null)
            {
                MessageBox.Show("Please select a repository.", 
                    "Validation Error",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                this.DialogResult = DialogResult.None;
                return;
            }
            
            // Build result
            Result = new GitMonitorConfig
            {
                Enabled = true,
                RepositoryUrl = _selectedRepo.CloneUrl,
                Branch = _cmbBranches.SelectedItem.ToString() ?? "main",
                LocalPath = _txtLocalPath.Text,
                AutoUpdate = _chkAutoUpdate.Checked,
                CheckIntervalSeconds = (int)_numCheckInterval.Value,
                PostPullCommand = _txtPostPullCommand.Text
            };
        }
    }
}
