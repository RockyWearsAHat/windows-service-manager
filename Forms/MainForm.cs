using System;
using System.Drawing;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using ServiceManager.Models;
using ServiceManager.Services;

namespace ServiceManager.Forms
{
    public partial class MainForm : Form
    {
        private readonly WindowsServiceManager _serviceManager;
        private readonly ConfigurationManager _configManager;
        private readonly GitMonitorManager _gitMonitorManager;
        private readonly WebhookServiceManager _webhookServiceManager;
        private readonly EventHandler<string> _gitMonitorStatusHandler;
        private readonly EventHandler<string> _webhookStatusHandler;
        private readonly EventHandler _themeChangedHandler;
        private bool _isClosing;
        private ListView _servicesListView;
        private ToolStrip _toolStrip;
        private StatusStrip _statusStrip;
        private ToolStripStatusLabel _statusLabel;
        private System.Windows.Forms.Timer _refreshTimer;
        private ToolStripButton _btnInstall;
        private ToolStripButton _btnUninstall;
        private ToolStripButton _btnStart;
        private ToolStripButton _btnStop;
        private ToolStripButton _btnRestart;
        private ToolStripButton _btnRefresh;
        private ToolStripButton _btnTheme;
        private ToolStripButton _btnSettings;
        private CheckBox _chkManagedOnly;
        private UserSettings _userSettings;
        private GitHubAuthService _authService;
        private string? _lastStartedServiceName;
        private DateTime _lastStartAttemptUtc;
        
        public MainForm()
        {
            _serviceManager = new WindowsServiceManager();
            _configManager = new ConfigurationManager();
            _gitMonitorManager = new GitMonitorManager(_serviceManager, _configManager);
            _gitMonitorStatusHandler = (_, msg) => UpdateStatus(msg);
            _gitMonitorManager.StatusChanged += _gitMonitorStatusHandler;
            
            _webhookServiceManager = new WebhookServiceManager();
            _webhookStatusHandler = (_, msg) => UpdateStatus(msg);
            _webhookServiceManager.StatusChanged += _webhookStatusHandler;
            
            _userSettings = new UserSettings();
            _authService = new GitHubAuthService();
            
            // Load saved theme
            ThemeManager.SetTheme(_userSettings.GetTheme());
            
            InitializeComponent();
            SetupForm();
            LoadServices();
            StartAutoRefresh();
            
            // Subscribe to theme changes
            _themeChangedHandler = (_, __) => ApplyCurrentTheme();
            ThemeManager.ThemeChanged += _themeChangedHandler;
            ApplyCurrentTheme();

            this.FormClosing += (_, __) =>
            {
                _isClosing = true;
                try { _refreshTimer?.Stop(); } catch { }
            };
            
            // Try to restore saved GitHub authentication
            RestoreGitHubAuth();
            
            // Start webhook service and git monitors
            _ = StartServicesAsync();
        }
        
        private async Task StartServicesAsync()
        {
            // Start webhook service and SignalR connection in parallel for speed
            var webhookTask = _webhookServiceManager.StartServiceAsync();
            var signalRTask = _gitMonitorManager.ConnectToSignalRAsync();
            
            await Task.WhenAll(webhookTask, signalRTask);
            
            // Start git monitors for configured services
            _gitMonitorManager.LoadAndStartMonitors();
        }
        
        private void ApplyCurrentTheme()
        {
            ThemeManager.ApplyTheme(this);
            
            // Reapply special button colors after theme change
            if (_btnStart != null)
            {
                _btnStart.ForeColor = ThemeManager.GetSuccessGreen();
                _btnStop.ForeColor = ThemeManager.GetErrorRed();
                _btnRestart.ForeColor = ThemeManager.GetAccentBlue();
                _btnUninstall.ForeColor = ThemeManager.GetErrorRed();
            }
            
            this.Refresh();
        }
        
        private void InitializeComponent()
        {
            this.SuspendLayout();
            
            // Form settings
            this.Text = "Service Manager";
            this.Size = new Size(1000, 600);
            this.StartPosition = FormStartPosition.CenterScreen;
            this.MinimumSize = new Size(900, 500);
            this.BackColor = ThemeManager.GetBackgroundColor();
            this.Font = new Font("Segoe UI", 9F, FontStyle.Regular);
            
            // Create controls
            CreateToolStrip();
            CreateListView();
            CreateRefreshTimer();

            // Ensure docked bars reserve space (avoid overlay/clipping)
            try
            {
                _statusStrip?.SendToBack();
                _toolStrip?.SendToBack();
            }
            catch
            {
                // ignore
            }
            
            this.ResumeLayout(false);
            this.PerformLayout();
        }
        
        private void CreateToolStrip()
        {
            _toolStrip = new ToolStrip
            {
                Dock = DockStyle.Top,
                GripStyle = ToolStripGripStyle.Hidden,
                Padding = new Padding(5),
                BackColor = ThemeManager.GetToolbarBackground(),
                RenderMode = ToolStripRenderMode.System
            };
            
            _btnInstall = new ToolStripButton("New")
            {
                BackColor = ThemeManager.GetAccentBlue(),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9F, FontStyle.Bold)
            };
            _btnInstall.Click += BtnInstall_Click;
            
            _btnStart = new ToolStripButton("Start") { Enabled = false };
            _btnStart.Click += BtnStart_Click;
            
            _btnStop = new ToolStripButton("Stop") { Enabled = false };
            _btnStop.Click += BtnStop_Click;
            
            _btnRestart = new ToolStripButton("Restart") { Enabled = false };
            _btnRestart.Click += BtnRestart_Click;
            
            _btnUninstall = new ToolStripButton("Delete") { Enabled = false };
            _btnUninstall.Click += BtnUninstall_Click;
            
            _btnRefresh = new ToolStripButton("⟳");
            _btnRefresh.Click += (s, e) => LoadServices();
            
            _btnTheme = new ToolStripButton(ThemeManager.CurrentTheme == AppTheme.Light ? "☀" : "☾");
            _btnTheme.Click += (s, e) => 
            {
                ThemeManager.ToggleTheme();
                _btnTheme.Text = ThemeManager.CurrentTheme == AppTheme.Light ? "☀" : "☾";
                _userSettings.SetTheme(ThemeManager.CurrentTheme);
            };

            _btnSettings = new ToolStripButton("⚙")
            {
                ToolTipText = "Runtime settings"
            };
            _btnSettings.Click += (_, __) =>
            {
                using var dlg = new RuntimeSettingsDialog();
                dlg.ShowDialog(this);
            };
            
            _toolStrip.Items.Add(_btnInstall);
            _toolStrip.Items.Add(_btnStart);
            _toolStrip.Items.Add(_btnStop);
            _toolStrip.Items.Add(_btnRestart);
            _toolStrip.Items.Add(_btnUninstall);
            _toolStrip.Items.Add(new ToolStripSeparator());
            _toolStrip.Items.Add(_btnRefresh);
            _toolStrip.Items.Add(_btnTheme);
            _toolStrip.Items.Add(_btnSettings);
            
            this.Controls.Add(_toolStrip);
        }
        
        private void CreateListView()
        {
            _servicesListView = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = false,
                MultiSelect = false,
                Sorting = SortOrder.Ascending,
                Font = new Font("Segoe UI", 10.5F),
                BackColor = ThemeManager.GetBackgroundColor(),
                ForeColor = ThemeManager.GetPrimaryTextColor(),
                BorderStyle = BorderStyle.None,
                Padding = new Padding(5)
            };

            _chkManagedOnly = new CheckBox
            {
                Text = "Show my services only",
                AutoSize = true,
                Padding = new Padding(20, 10, 10, 10),
                Font = new Font("Segoe UI", 10F),
                ForeColor = ThemeManager.GetPrimaryTextColor(),
                Checked = true  // Default to showing managed services for simplicity
            };
            _chkManagedOnly.CheckedChanged += (s, e) => LoadServices();
            
            var panel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 45,
                BackColor = ThemeManager.GetBackgroundColor()
            };
            panel.Controls.Add(_chkManagedOnly);
            
            _servicesListView.Columns.Add("Service", 250);
            _servicesListView.Columns.Add("Status", 120);
            _servicesListView.Columns.Add("Startup", 120);
            _servicesListView.Columns.Add("Description", 400);
            
            _servicesListView.SelectedIndexChanged += ServicesListView_SelectedIndexChanged;
            _servicesListView.DoubleClick += ServicesListView_DoubleClick;

            // Add in this order so Dock layout places checkbox above the list.
            this.Controls.Add(_servicesListView);
            this.Controls.Add(panel);
            
            // Create status bar
            _statusStrip = new StatusStrip
            {
                Dock = DockStyle.Bottom,
                BackColor = ThemeManager.GetToolbarBackground(),
                RenderMode = ToolStripRenderMode.System
            };
            _statusLabel = new ToolStripStatusLabel
            {
                Text = "Ready",
                Spring = true,
                TextAlign = ContentAlignment.MiddleLeft
            };
            _statusStrip.Items.Add(_statusLabel);
            this.Controls.Add(_statusStrip);
        }
        
        private void CreateRefreshTimer()
        {
            _refreshTimer = new System.Windows.Forms.Timer
            {
                Interval = 3000 // Refresh every 3 seconds
            };
            _refreshTimer.Tick += (s, e) => RefreshServiceStatus();
        }
        
        private void SetupForm()
        {
            // App runs non-admin by default; privileged operations will prompt for elevation when needed.
        }
        
        private void RestoreGitHubAuth()
        {
            try
            {
                string? token = _userSettings.GetGitHubToken();
                if (!string.IsNullOrEmpty(token))
                {
                    _authService.RestoreToken(token);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error restoring GitHub auth: {ex.Message}");
            }
        }
        
        private void StartAutoRefresh()
        {
            _refreshTimer.Start();
        }
        
        private async void LoadServices()
        {
            try
            {
                if (_isClosing || IsDisposed || Disposing)
                    return;

                UpdateStatus("Loading services...");
                if (_servicesListView == null || _servicesListView.IsDisposed)
                    return;

                _servicesListView.Items.Clear();
                
                var services = await Task.Run(() =>
                {
                    if (_chkManagedOnly.Checked)
                        return _serviceManager.GetManagedServices();
                    else
                        return _serviceManager.GetAllServices();
                });

                if (_isClosing || IsDisposed || Disposing)
                    return;

                if (_servicesListView == null || _servicesListView.IsDisposed)
                    return;
                
                foreach (var service in services)
                {
                    var item = new ListViewItem(service.DisplayName ?? service.ServiceName);
                    item.SubItems.Add(service.StatusText);
                    item.SubItems.Add(service.StartTypeText);
                    item.SubItems.Add(service.Description ?? "");
                    item.Tag = service;
                    
                    // Simple, clean color-coding
                    if (service.Status == System.ServiceProcess.ServiceControllerStatus.Running)
                    {
                        item.ForeColor = ThemeManager.GetSuccessGreen();
                        item.Font = new Font(_servicesListView.Font, FontStyle.Bold);
                    }
                    else if (service.Status == System.ServiceProcess.ServiceControllerStatus.Stopped)
                    {
                        item.ForeColor = ThemeManager.GetErrorRed();
                    }
                    else // Transitioning
                    {
                        item.ForeColor = ThemeManager.GetAccentBlue();
                    }
                    
                    _servicesListView.Items.Add(item);
                }
                
                UpdateStatus($"{services.Count} service{(services.Count != 1 ? "s" : "")} loaded");
            }
            catch (Exception ex)
            {
                UpdateStatus("Error loading services");
                
                // Build detailed error message
                var errorMsg = $"Failed to load services: {ex.Message}";
                if (ex.InnerException != null)
                {
                    errorMsg += $"\n\nDetails: {ex.InnerException.Message}";
                }
                
                errorMsg += $"\n\nError Type: {ex.GetType().Name}";
                
                MessageBox.Show(errorMsg, "Error Loading Services", 
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        
        private void RefreshServiceStatus()
        {
            if (_isClosing || IsDisposed || Disposing)
                return;

            if (_servicesListView == null || _servicesListView.IsDisposed)
                return;

            if (_servicesListView.Items.Count == 0)
                return;
            
            try
            {
                foreach (ListViewItem item in _servicesListView.Items)
                {
                    var service = item.Tag as ServiceInfo;
                    if (service != null)
                    {
                        var status = _serviceManager.GetServiceStatus(service.ServiceName);
                        var statusText = GetStatusText(status);
                        
                        // Column order: [0]=Service, [1]=Status, [2]=Startup, [3]=Description
                        if (item.SubItems.Count > 1 && item.SubItems[1].Text != statusText)
                        {
                            item.SubItems[1].Text = statusText;
                            
                            // Update color
                            if (status == System.ServiceProcess.ServiceControllerStatus.Running)
                                item.ForeColor = ThemeManager.GetSuccessGreen();
                            else if (status == System.ServiceProcess.ServiceControllerStatus.Stopped)
                                item.ForeColor = ThemeManager.GetErrorRed();
                            else
                                item.ForeColor = ThemeManager.GetAccentBlue();
                        }

                        service.Status = status;

                        // If the selected item changed status, refresh button enablement.
                        if (item.Selected)
                        {
                            ServicesListView_SelectedIndexChanged(null, EventArgs.Empty);

                            // If the service we just tried to start stopped quickly, surface the error.
                            if (!string.IsNullOrWhiteSpace(_lastStartedServiceName) &&
                                string.Equals(_lastStartedServiceName, service.ServiceName, StringComparison.OrdinalIgnoreCase) &&
                                status == System.ServiceProcess.ServiceControllerStatus.Stopped)
                            {
                                var age = DateTime.UtcNow - _lastStartAttemptUtc;
                                if (age.TotalSeconds <= 20)
                                {
                                    _ = Task.Run(() => ShowServiceStopReasonOnUiThread(service.ServiceName));
                                }
                            }
                        }
                    }
                }
            }
            catch
            {
                // Ignore refresh errors
            }
        }

        private void ShowServiceStopReasonOnUiThread(string serviceName)
        {
            try
            {
                if (_isClosing || IsDisposed || Disposing) return;

                var (headline, details, isRuntimeMissing) = GetServiceLogDiagnosis(serviceName);
                if (string.IsNullOrWhiteSpace(headline) && string.IsNullOrWhiteSpace(details))
                {
                    headline = "Service stopped.";
                    details = "No additional details were found in the service log.";
                }

                BeginInvoke(new Action(() =>
                {
                    if (_isClosing || IsDisposed || Disposing) return;

                    if (isRuntimeMissing)
                    {
                        var result = MessageBox.Show(
                            $"{headline}\n\n{details}\n\nOpen Runtime Settings now?",
                            "Service stopped",
                            MessageBoxButtons.YesNo,
                            MessageBoxIcon.Warning);

                        if (result == DialogResult.Yes)
                        {
                            using var dlg = new RuntimeSettingsDialog();
                            dlg.ShowDialog(this);
                        }
                    }
                    else
                    {
                        MessageBox.Show(
                            $"{headline}\n\n{details}",
                            "Service stopped",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Warning);
                    }
                }));
            }
            catch
            {
                // ignore
            }
        }

        private (string Headline, string Details, bool IsRuntimeMissing) GetServiceLogDiagnosis(string serviceName)
        {
            try
            {
                var logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ServiceManager", "logs");
                var logPath = Path.Combine(logDir, $"{serviceName}.log");
                if (!File.Exists(logPath))
                {
                    return ("Service stopped.", $"No log found at {logPath}", false);
                }

                // Read tail for quick diagnosis.
                var all = File.ReadAllLines(logPath);
                var tail = all.Skip(Math.Max(0, all.Length - 60)).ToArray();
                var joined = string.Join(Environment.NewLine, tail);

                var runtimeMissing = joined.IndexOf("RUNTIME MISSING:", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                     joined.IndexOf("npm is required", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                     joined.IndexOf("node is required", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                     joined.IndexOf("python is required", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                     joined.IndexOf("Git is required", StringComparison.OrdinalIgnoreCase) >= 0;

                // Prefer the most recent ERROR/RUNTIME line as headline.
                var headlineLine = tail.Reverse().FirstOrDefault(l =>
                    l.IndexOf("RUNTIME MISSING:", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    l.IndexOf("ERROR:", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    l.IndexOf("ERR:", StringComparison.OrdinalIgnoreCase) >= 0);

                var headline = string.IsNullOrWhiteSpace(headlineLine) ? "Service stopped." : headlineLine;
                return (headline, joined, runtimeMissing);
            }
            catch (Exception ex)
            {
                return ("Service stopped.", "Failed to read service log: " + ex.Message, false);
            }
        }
        
        private string GetStatusText(System.ServiceProcess.ServiceControllerStatus status)
        {
            return status switch
            {
                System.ServiceProcess.ServiceControllerStatus.Running => "Running",
                System.ServiceProcess.ServiceControllerStatus.Stopped => "Stopped",
                System.ServiceProcess.ServiceControllerStatus.Paused => "Paused",
                System.ServiceProcess.ServiceControllerStatus.StartPending => "Starting...",
                System.ServiceProcess.ServiceControllerStatus.StopPending => "Stopping...",
                System.ServiceProcess.ServiceControllerStatus.ContinuePending => "Resuming...",
                System.ServiceProcess.ServiceControllerStatus.PausePending => "Pausing...",
                _ => "Unknown"
            };
        }
        
        private void ServicesListView_SelectedIndexChanged(object sender, EventArgs e)
        {
            bool hasSelection = _servicesListView.SelectedItems.Count > 0;
            
            if (hasSelection)
            {
                var service = _servicesListView.SelectedItems[0].Tag as ServiceInfo;
                if (service != null)
                {
                    _btnUninstall.Enabled = service.IsManagedByApp;
                    _btnStart.Enabled = service.Status == System.ServiceProcess.ServiceControllerStatus.Stopped;
                    _btnStop.Enabled = service.Status == System.ServiceProcess.ServiceControllerStatus.Running;
                    _btnRestart.Enabled = service.Status == System.ServiceProcess.ServiceControllerStatus.Running;
                }
            }
            else
            {
                _btnUninstall.Enabled = false;
                _btnStart.Enabled = false;
                _btnStop.Enabled = false;
                _btnRestart.Enabled = false;
            }
        }
        
        private void ServicesListView_DoubleClick(object sender, EventArgs e)
        {
            if (_servicesListView.SelectedItems.Count > 0)
            {
                var service = _servicesListView.SelectedItems[0].Tag as ServiceInfo;
                if (service != null && service.IsManagedByApp)
                {
                    // TODO: Open edit dialog
                    MessageBox.Show($"Edit functionality coming soon for: {service.DisplayName}");
                }
            }
        }
        
        private void BtnInstall_Click(object sender, EventArgs e)
        {
            var installForm = new InstallServiceForm();
            if (installForm.ShowDialog() == DialogResult.OK)
            {
                InstallService(installForm.Result);
            }
        }
        
        private async void InstallService(ServiceConfiguration config)
        {
            try
            {
                UpdateStatus($"Installing service '{config.ServiceName}'...");
                DisableButtons();
                
                await _serviceManager.InstallServiceAsync(config);
                
                // Start git monitor if configured
                if (config.GitMonitor != null && config.GitMonitor.Enabled)
                {
                    UpdateStatus($"Starting git monitoring for service '{config.ServiceName}'...");
                    _gitMonitorManager.StartMonitor(config.ServiceName, config.GitMonitor);
                }
                
                UpdateStatus($"Service '{config.ServiceName}' installed successfully");
                MessageBox.Show($"Service '{config.DisplayName}' has been installed successfully!" +
                    (config.GitMonitor?.Enabled == true ? "\n\nGit monitoring is now active." : ""), 
                    "Success", MessageBoxButtons.OK, MessageBoxIcon.Information);
                
                LoadServices();
            }
            catch (Exception ex)
            {
                UpdateStatus("Installation failed");
                MessageBox.Show($"Failed to install service: {ex.Message}", "Error", 
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                EnableButtons();
            }
        }
        
        private async void BtnUninstall_Click(object sender, EventArgs e)
        {
            if (_servicesListView.SelectedItems.Count == 0)
                return;
            
            var service = _servicesListView.SelectedItems[0].Tag as ServiceInfo;
            if (service == null || !service.IsManagedByApp)
                return;
            
            var result = MessageBox.Show(
                $"Are you sure you want to uninstall the service '{service.DisplayName}'?\n\n" +
                "This action cannot be undone.",
                "Confirm Uninstall",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning
            );
            
            if (result != DialogResult.Yes)
                return;
            
            try
            {
                UpdateStatus($"Uninstalling service '{service.ServiceName}'...");
                DisableButtons();
                
                // Stop git monitoring if active
                if (_gitMonitorManager.IsMonitoring(service.ServiceName))
                {
                    UpdateStatus($"Stopping git monitoring for '{service.ServiceName}'...");
                    _gitMonitorManager.StopMonitor(service.ServiceName);
                }
                
                await _serviceManager.UninstallServiceAsync(service.ServiceName);
                
                UpdateStatus($"Service '{service.ServiceName}' uninstalled successfully");
                MessageBox.Show($"Service '{service.DisplayName}' has been uninstalled successfully!", 
                    "Success", MessageBoxButtons.OK, MessageBoxIcon.Information);
                
                LoadServices();
            }
            catch (Exception ex)
            {
                UpdateStatus("Uninstall failed");
                MessageBox.Show($"Failed to uninstall service: {ex.Message}", "Error", 
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                EnableButtons();
            }
        }
        
        private async void BtnStart_Click(object sender, EventArgs e)
        {
            if (_servicesListView.SelectedItems.Count == 0)
                return;
            
            var service = _servicesListView.SelectedItems[0].Tag as ServiceInfo;
            if (service == null)
                return;
            
            try
            {
                UpdateStatus($"Starting service '{service.ServiceName}'...");
                DisableButtons();
                
                await _serviceManager.StartServiceAsync(service.ServiceName);

                _lastStartedServiceName = service.ServiceName;
                _lastStartAttemptUtc = DateTime.UtcNow;
                
                UpdateStatus($"Service '{service.ServiceName}' started successfully");
                RefreshServiceStatus();

                // Watch briefly for immediate stop/crash so the user gets a visible error.
                _ = Task.Run(async () =>
                {
                    try
                    {
                        for (int i = 0; i < 10; i++)
                        {
                            await Task.Delay(1000);
                            var status = _serviceManager.GetServiceStatus(service.ServiceName);
                            if (status == System.ServiceProcess.ServiceControllerStatus.Stopped)
                            {
                                ShowServiceStopReasonOnUiThread(service.ServiceName);
                                return;
                            }
                        }
                    }
                    catch
                    {
                        // ignore
                    }
                });
            }
            catch (Exception ex)
            {
                UpdateStatus("Start failed");

                var message = $"Failed to start service: {ex.Message}";

                // Provide best-effort diagnosis from logs.
                try
                {
                    var diag = GetServiceLogDiagnosis(service.ServiceName);
                    if (!string.IsNullOrWhiteSpace(diag.Details))
                    {
                        message += "\n\n--- Recent service log ---\n" + diag.Details;
                    }
                }
                catch { }

                MessageBox.Show(message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                EnableButtons();
            }
        }
        
        private async void BtnStop_Click(object sender, EventArgs e)
        {
            if (_servicesListView.SelectedItems.Count == 0)
                return;
            
            var service = _servicesListView.SelectedItems[0].Tag as ServiceInfo;
            if (service == null)
                return;
            
            try
            {
                UpdateStatus($"Stopping service '{service.ServiceName}'...");
                DisableButtons();
                
                await _serviceManager.StopServiceAsync(service.ServiceName);
                
                UpdateStatus($"Service '{service.ServiceName}' stopped successfully");
                RefreshServiceStatus();
            }
            catch (Exception ex)
            {
                UpdateStatus("Stop failed");
                MessageBox.Show($"Failed to stop service: {ex.Message}", "Error", 
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                EnableButtons();
            }
        }
        
        private async void BtnRestart_Click(object sender, EventArgs e)
        {
            if (_servicesListView.SelectedItems.Count == 0)
                return;
            
            var service = _servicesListView.SelectedItems[0].Tag as ServiceInfo;
            if (service == null)
                return;
            
            try
            {
                UpdateStatus($"Restarting service '{service.ServiceName}'...");
                DisableButtons();
                
                await _serviceManager.RestartServiceAsync(service.ServiceName);
                
                UpdateStatus($"Service '{service.ServiceName}' restarted successfully");
                RefreshServiceStatus();
            }
            catch (Exception ex)
            {
                UpdateStatus("Restart failed");
                MessageBox.Show($"Failed to restart service: {ex.Message}", "Error", 
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                EnableButtons();
            }
        }
        
        
        private void UpdateStatus(string message)
        {
            if (_isClosing || IsDisposed || Disposing)
                return;

            if (_statusLabel == null || _statusLabel.IsDisposed)
                return;

            var owner = _statusLabel.Owner;
            if (owner == null || owner.IsDisposed || owner.Disposing)
                return;

            try
            {
                if (owner.InvokeRequired)
                {
                    owner.BeginInvoke(new Action(() =>
                    {
                        if (_isClosing || IsDisposed || Disposing || _statusLabel == null || _statusLabel.IsDisposed)
                            return;
                        UpdateStatusInternal(message);
                    }));
                }
                else
                {
                    UpdateStatusInternal(message);
                }
            }
            catch
            {
                // Ignore status updates during shutdown/disposal
            }
        }
        
        private void UpdateStatusInternal(string message)
        {
            _statusLabel.Text = message;
            
            // Color code special messages
            if (message.Contains("⚡") || message.Contains("INSTANT"))
            {
                _statusLabel.ForeColor = ThemeManager.GetSuccessGreen();
                _statusLabel.Font = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            }
            else if (message.Contains("✓") || message.Contains("Connected") || message.Contains("SignalR") || message.Contains("Webhook"))
            {
                _statusLabel.ForeColor = ThemeManager.GetAccentBlue();
                _statusLabel.Font = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            }
            else if (message.Contains("Error") || message.Contains("failed"))
            {
                _statusLabel.ForeColor = ThemeManager.GetErrorRed();
                _statusLabel.Font = new Font("Segoe UI", 9.5F, FontStyle.Regular);
            }
            else
            {
                _statusLabel.ForeColor = ThemeManager.GetPrimaryTextColor();
                _statusLabel.Font = new Font("Segoe UI", 9.5F, FontStyle.Regular);
            }
        }
        
        private void DisableButtons()
        {
            _btnInstall.Enabled = false;
            _btnUninstall.Enabled = false;
            _btnStart.Enabled = false;
            _btnStop.Enabled = false;
            _btnRestart.Enabled = false;
            _btnRefresh.Enabled = false;
        }
        
        private void EnableButtons()
        {
            _btnInstall.Enabled = true;
            _btnRefresh.Enabled = true;
            ServicesListView_SelectedIndexChanged(null, EventArgs.Empty);
        }
        
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _isClosing = true;

                _refreshTimer?.Stop();
                _refreshTimer?.Dispose();

                try
                {
                    ThemeManager.ThemeChanged -= _themeChangedHandler;
                }
                catch { }

                try
                {
                    _gitMonitorManager.StatusChanged -= _gitMonitorStatusHandler;
                }
                catch { }

                try
                {
                    _webhookServiceManager.StatusChanged -= _webhookStatusHandler;
                }
                catch { }

                _webhookServiceManager?.Dispose();
                _gitMonitorManager?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
