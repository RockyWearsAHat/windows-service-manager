using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace ServiceManager.Services
{
    /// <summary>
    /// Manages the webhook service process lifecycle
    /// </summary>
    public class WebhookServiceManager : IDisposable
    {
        private Process? _webhookProcess;
        private static readonly HttpClient _httpClient = new HttpClient();
        private bool _isRunning = false;
        private readonly string _webhookServicePath;
        private System.Threading.Timer? _healthCheckTimer;
        private int _consecutiveFailures = 0;
        private const int MaxConsecutiveFailures = 3;
        
        public event EventHandler<string>? StatusChanged;
        
        public WebhookServiceManager()
        {
            // Find the WebhookService directory
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            _webhookServicePath = Path.Combine(
                Directory.GetParent(baseDir)?.Parent?.Parent?.Parent?.FullName ?? baseDir,
                "WebhookService"
            );
        }
        
        /// <summary>
        /// Start the webhook service if not already running
        /// </summary>
        public async Task<bool> StartServiceAsync()
        {
            if (_isRunning)
            {
                OnStatusChanged("✓ Webhook service already running successfully");
                return true;
            }
            
            // Check if service is already running (from another instance)
            if (await IsServiceRunningAsync())
            {
                _isRunning = true;
                OnStatusChanged("✓ Webhook service already running - connected on port 5000");
                return true;
            }
            
            // Kill and dispose old process if it exists (prevents orphaned processes)
            if (_webhookProcess != null)
            {
                try
                {
                    if (!_webhookProcess.HasExited)
                    {
                        _webhookProcess.Kill();
                        _webhookProcess.WaitForExit(2000);
                    }
                    _webhookProcess.Dispose();
                }
                catch { }
                finally
                {
                    _webhookProcess = null;
                }
            }
            
            // Service not running, need to start it
            OnStatusChanged("Starting webhook service on port 5000...");
            
            try
            {
                // Find the WebhookService.csproj or dll
                string webhookDll = Path.Combine(_webhookServicePath, "bin", "Release", "net6.0", "WebhookService.dll");
                
                if (!File.Exists(webhookDll))
                {
                    // Try to build it
                    OnStatusChanged("Building webhook service...");
                    if (!await BuildWebhookServiceAsync())
                    {
                        OnStatusChanged("Failed to build webhook service");
                        return false;
                    }
                }
                
                // Start the process
                var startInfo = new ProcessStartInfo
                {
                    FileName = "dotnet",
                    Arguments = $"\"{webhookDll}\"",
                    WorkingDirectory = Path.GetDirectoryName(webhookDll),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    Environment =
                    {
                        ["ASPNETCORE_URLS"] = "http://localhost:5000"
                    }
                };

                // Pass OAuth settings through to the webhook service when available
                if (!string.IsNullOrWhiteSpace(AppSettings.GitHubClientId))
                {
                    startInfo.Environment["GITHUB_CLIENT_ID"] = AppSettings.GitHubClientId;
                }
                if (!string.IsNullOrWhiteSpace(AppSettings.GitHubClientSecret))
                {
                    startInfo.Environment["GITHUB_CLIENT_SECRET"] = AppSettings.GitHubClientSecret;
                }
                
                _webhookProcess = Process.Start(startInfo);
                
                if (_webhookProcess == null)
                {
                    OnStatusChanged("Failed to start webhook service process");
                    return false;
                }
                
                // Wait for service to be ready (check every 100ms for instant startup)
                for (int i = 0; i < 50; i++)
                {
                    await Task.Delay(100);
                    if (await IsServiceRunningAsync())
                    {
                        _isRunning = true;
                        _consecutiveFailures = 0;
                        OnStatusChanged("✓ Webhook service started successfully on port 5000");
                        
                        // Start health monitoring
                        StartHealthMonitoring();
                        
                        return true;
                    }
                }
                
                // Check if process crashed
                if (_webhookProcess.HasExited)
                {
                    OnStatusChanged($"Webhook service crashed with exit code {_webhookProcess.ExitCode}");
                }
                else
                {
                    OnStatusChanged("Webhook service started but not responding - may be port conflict");
                }
                return false;
            }
            catch (Exception ex)
            {
                OnStatusChanged($"Error starting webhook service: {ex.Message}");
                return false;
            }
        }
        
        /// <summary>
        /// Build the webhook service
        /// </summary>
        private async Task<bool> BuildWebhookServiceAsync()
        {
            try
            {
                using var buildProcess = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = "dotnet",
                        Arguments = "build -c Release",
                        WorkingDirectory = _webhookServicePath,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    }
                };
                
                buildProcess.Start();
                await buildProcess.WaitForExitAsync();
                
                return buildProcess.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        }
        
        /// <summary>
        /// Check if the webhook service is responding
        /// </summary>
        private async Task<bool> IsServiceRunningAsync()
        {
            try
            {
                using (var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200)))
                {
                    var response = await _httpClient.GetAsync("http://localhost:5000/api/updates/health", cts.Token);
                    return response.IsSuccessStatusCode;
                }
            }
            catch
            {
                return false;
            }
        }
        
        /// <summary>
        /// Stop the webhook service
        /// </summary>
        public void StopService()
        {
            // Stop health monitoring
            _healthCheckTimer?.Dispose();
            _healthCheckTimer = null;

            var process = _webhookProcess;
            if (process != null)
            {
                try
                {
                    bool hasExited;
                    try
                    {
                        hasExited = process.HasExited;
                    }
                    catch (InvalidOperationException)
                    {
                        // No process is associated with this object.
                        hasExited = true;
                    }

                    if (!hasExited)
                    {
                        process.Kill();
                        process.WaitForExit(5000);
                    }

                    OnStatusChanged("Webhook service stopped");
                }
                catch (Exception ex)
                {
                    OnStatusChanged($"Error stopping webhook service: {ex.Message}");
                }
                finally
                {
                    try { process.Dispose(); } catch { }
                    if (ReferenceEquals(_webhookProcess, process))
                    {
                        _webhookProcess = null;
                    }
                }
            }
            
            _isRunning = false;
        }
        
        /// <summary>
        /// Start periodic health monitoring
        /// </summary>
        private void StartHealthMonitoring()
        {
            // Check health every 10 seconds
            _healthCheckTimer = new System.Threading.Timer(async _ =>
            {
                if (!_isRunning) return;
                
                var isHealthy = await IsServiceRunningAsync();
                
                if (!isHealthy)
                {
                    _consecutiveFailures++;
                    OnStatusChanged($"⚠ Webhook service health check failed ({_consecutiveFailures}/{MaxConsecutiveFailures})");
                    
                    if (_consecutiveFailures >= MaxConsecutiveFailures)
                    {
                        OnStatusChanged("🔄 Webhook service appears to be down. Attempting restart...");
                        _isRunning = false;
                        _consecutiveFailures = 0;
                        
                        // Attempt restart
                        _ = Task.Run(async () =>
                        {
                            await Task.Delay(2000); // Wait before restart
                            await StartServiceAsync();
                        });
                    }
                }
                else
                {
                    if (_consecutiveFailures > 0)
                    {
                        OnStatusChanged("✓ Webhook service health check passed - recovered");
                    }
                    _consecutiveFailures = 0;
                }
            }, null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
        }
        
        /// <summary>
        /// Kill any processes using the specified port
        /// </summary>
        private void KillProcessesOnPort(int port)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-Command \"Get-NetTCPConnection -LocalPort {port} -ErrorAction SilentlyContinue | Select-Object -ExpandProperty OwningProcess -Unique | ForEach-Object {{ Stop-Process -Id $_ -Force -ErrorAction SilentlyContinue }}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                
                var process = Process.Start(psi);
                if (process != null)
                {
                    process.WaitForExit(5000);
                }
            }
            catch
            {
                // Silently fail - not critical
            }
        }
        
        private void OnStatusChanged(string message)
        {
            StatusChanged?.Invoke(this, message);
        }
        
        public void Dispose()
        {
            _healthCheckTimer?.Dispose();
            StopService();
            _webhookProcess = null;
        }
    }
}
