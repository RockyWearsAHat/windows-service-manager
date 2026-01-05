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
        private TabControl _tabControl = null!;
        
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
            InitializeComponent();
            InitializeUI();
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
        }

        private void InitializeUI()
        {
            SuspendLayout();

            // Create tab control
            _tabControl = new TabControl
            {
                Location = new Point(12, 12),
                Size = new Size(560, 390),
                Font = new Font("Segoe UI", 9.5F)
            };

            // Create tabs
            var githubTab = new TabPage("From GitHub");
            var fileTab = new TabPage("From File");

            InitializeGitHubTab(githubTab);
            InitializeFileTab(fileTab);

            _tabControl.TabPages.Add(githubTab);
            _tabControl.TabPages.Add(fileTab);
            Controls.Add(_tabControl);

            // Bottom buttons
            _btnInstall = new Button
            {
                Text = "Install",
                Location = new Point(390, 415),
                Size = new Size(90, 32),
                DialogResult = DialogResult.OK,
                Enabled = false
            };
            _btnInstall.Click += BtnInstall_Click;

            _btnCancel = new Button
            {
                Text = "Cancel",
                Location = new Point(485, 415),
                Size = new Size(90, 32),
                DialogResult = DialogResult.Cancel
            };

            Controls.Add(_btnInstall);
            Controls.Add(_btnCancel);
            AcceptButton = _btnInstall;
            CancelButton = _btnCancel;

            ResumeLayout();
        }

        private void InitializeGitHubTab(TabPage tab)
        {
            tab.Padding = new Padding(15);
            
            int y = 20;

            // GitHub Auth Button
            var lblGitHub = new WinFormsLabel
            {
                Text = "1. Authenticate with GitHub",
                Location = new Point(20, y),
                Size = new Size(500, 20),
                Font = new Font("Segoe UI", 10F, FontStyle.Bold)
            };
            tab.Controls.Add(lblGitHub);
            y += 30;

            _btnAuthGitHub = new Button
            {
                Text = "Sign in with GitHub",
                Location = new Point(20, y),
                Size = new Size(200, 35),
                BackColor = Color.FromArgb(36, 41, 46),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat
            };
            _btnAuthGitHub.Click += async (s, e) => await AuthenticateGitHub();
            tab.Controls.Add(_btnAuthGitHub);
            y += 55;

            // Repository Selection
            var lblRepo = new WinFormsLabel
            {
                Text = "2. Select Repository",
                Location = new Point(20, y),
                Size = new Size(500, 20),
                Font = new Font("Segoe UI", 10F, FontStyle.Bold)
            };
            tab.Controls.Add(lblRepo);
            y += 30;

            _cboRepositories = new ComboBox
            {
                Location = new Point(20, y),
                Size = new Size(500, 25),
                DropDownStyle = ComboBoxStyle.DropDownList,
                Enabled = false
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
                Font = new Font("Segoe UI", 10F, FontStyle.Bold)
            };
            tab.Controls.Add(lblBranch);
            y += 30;

            _cboBranch = new ComboBox
            {
                Location = new Point(20, y),
                Size = new Size(250, 25),
                DropDownStyle = ComboBoxStyle.DropDownList,
                Enabled = false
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
                Font = new Font("Segoe UI", 10F, FontStyle.Bold)
            };
            tab.Controls.Add(lblServiceName);
            y += 30;

            _txtServiceName = new TextBox
            {
                Location = new Point(20, y),
                Size = new Size(300, 25)
            };
            _txtServiceName.TextChanged += (s, e) => ValidateGitHubForm();
            tab.Controls.Add(_txtServiceName);
        }

        private void InitializeFileTab(TabPage tab)
        {
            tab.Padding = new Padding(15);
            
            int y = 20;

            // Executable Path
            var lblExe = new WinFormsLabel
            {
                Text = "Executable Path:",
                Location = new Point(20, y),
                Size = new Size(150, 20),
                Font = new Font("Segoe UI", 9.5F, FontStyle.Bold)
            };
            tab.Controls.Add(lblExe);
            y += 25;

            _txtExePath = new TextBox
            {
                Location = new Point(20, y),
                Size = new Size(400, 25)
            };
            _txtExePath.TextChanged += (s, e) => ValidateFileForm();
            tab.Controls.Add(_txtExePath);

            _btnBrowseExe = new Button
            {
                Text = "Browse...",
                Location = new Point(430, y - 2),
                Size = new Size(90, 29)
            };
            _btnBrowseExe.Click += BtnBrowseExe_Click;
            tab.Controls.Add(_btnBrowseExe);
            y += 40;

            // Working Directory
            var lblWorkDir = new WinFormsLabel
            {
                Text = "Working Directory:",
                Location = new Point(20, y),
                Size = new Size(150, 20),
                Font = new Font("Segoe UI", 9.5F, FontStyle.Bold)
            };
            tab.Controls.Add(lblWorkDir);
            y += 25;

            _txtWorkingDir = new TextBox
            {
                Location = new Point(20, y),
                Size = new Size(400, 25)
            };
            tab.Controls.Add(_txtWorkingDir);

            _btnBrowseWorkingDir = new Button
            {
                Text = "Browse...",
                Location = new Point(430, y - 2),
                Size = new Size(90, 29)
            };
            _btnBrowseWorkingDir.Click += BtnBrowseWorkingDir_Click;
            tab.Controls.Add(_btnBrowseWorkingDir);
            y += 40;

            // Arguments
            var lblArgs = new WinFormsLabel
            {
                Text = "Arguments (optional):",
                Location = new Point(20, y),
                Size = new Size(150, 20),
                Font = new Font("Segoe UI", 9.5F, FontStyle.Bold)
            };
            tab.Controls.Add(lblArgs);
            y += 25;

            _txtArguments = new TextBox
            {
                Location = new Point(20, y),
                Size = new Size(500, 25)
            };
            tab.Controls.Add(_txtArguments);
            y += 40;

            // Service Name
            var lblServiceName = new WinFormsLabel
            {
                Text = "Service Name:",
                Location = new Point(20, y),
                Size = new Size(150, 20),
                Font = new Font("Segoe UI", 9.5F, FontStyle.Bold)
            };
            tab.Controls.Add(lblServiceName);
            y += 25;

            _txtFileServiceName = new TextBox
            {
                Location = new Point(20, y),
                Size = new Size(300, 25)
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
                Font = new Font("Segoe UI", 9.5F, FontStyle.Bold)
            };
            tab.Controls.Add(lblDesc);
            y += 25;

            _txtDescription = new TextBox
            {
                Location = new Point(20, y),
                Size = new Size(500, 25)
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
                    _btnAuthGitHub.Text = "✓ Authenticated";
                    _btnAuthGitHub.BackColor = Color.FromArgb(40, 167, 69);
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
            _btnInstall.Enabled = _githubAuth.IsAuthenticated &&
                                  _cboRepositories.SelectedItem is OctokitRepository &&
                                  _cboBranch.SelectedItem is OctokitBranch &&
                                  !string.IsNullOrWhiteSpace(_txtServiceName.Text);
        }

        private void ValidateFileForm()
        {
            _btnInstall.Enabled = !string.IsNullOrWhiteSpace(_txtExePath.Text) &&
                                  File.Exists(_txtExePath.Text) &&
                                  !string.IsNullOrWhiteSpace(_txtFileServiceName.Text);
        }

        private void BtnInstall_Click(object? sender, EventArgs e)
        {
            if (_tabControl.SelectedIndex == 0) // GitHub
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
