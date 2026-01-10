using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR.Client;
using ServiceManager.Models;

namespace ServiceManager.Services
{
    /// <summary>
    /// Monitors git repositories via webhook service SignalR hub for immediate updates
    /// </summary>
    public class GitMonitorService : IDisposable
    {
        private readonly string _serviceName;
        private readonly GitMonitorConfig _config;
        private readonly WindowsServiceManager _serviceManager;
        private string _lastCommitHash = string.Empty;
        private bool _isRunning = false;
        private static readonly HttpClient _httpClient = new HttpClient();
        private HubConnection? _hubConnection;
        private System.Threading.Timer? _pollTimer;
        private readonly SemaphoreSlim _updateGate = new SemaphoreSlim(1, 1);
        
        public event EventHandler<string>? StatusChanged;
        
        public GitMonitorService(string serviceName, GitMonitorConfig config, WindowsServiceManager serviceManager)
        {
            _serviceName = serviceName;
            _config = config;
            _serviceManager = serviceManager;
        }
        
        /// <summary>
        /// Start monitoring the repository for changes
        /// </summary>
        public async Task StartAsync()
        {
            if (_isRunning) return;
            
            _isRunning = true;
            OnStatusChanged("Starting git monitoring...");

            // Ensure the repository exists and is ready before we start polling.
            // This avoids silent failures where polling tries to `git fetch` in a missing/non-repo folder.
            try
            {
                await EnsureRepositoryReady();
            }
            catch (Exception ex)
            {
                OnStatusChanged($"Warning: Repository not ready yet: {ex.Message}");
            }
            
            // Get initial commit hash
            try
            {
                var currentHash = await ExecuteGitCommand($"rev-parse HEAD");
                _lastCommitHash = currentHash.Trim();
                OnStatusChanged($"Initial commit: {_lastCommitHash.Substring(0, 8)}");
            }
            catch (Exception ex)
            {
                OnStatusChanged($"Warning: Could not get initial commit: {ex.Message}");
            }

            // Always keep polling active so updates still apply even if:
            // - SignalR connects but webhooks aren't configured
            // - Repo URL parsing doesn't match webhook payloads (e.g., SSH URL)
            // - Network hiccups prevent real-time events
            StartPollingFallback();
            
            // Connect to SignalR hub for real-time notifications
            var connected = await ConnectToSignalRHub();
            if (!connected)
            {
                OnStatusChanged($"Git monitoring started (polling every {_config.CheckIntervalSeconds}s; SignalR unavailable).");
            }
            else
            {
                OnStatusChanged($"Git monitoring started (polling every {_config.CheckIntervalSeconds}s + instant updates via SignalR).");
            }
        }
        
        /// <summary>
        /// Connect to SignalR hub for real-time push notifications
        /// </summary>
        private async Task<bool> ConnectToSignalRHub()
        {
            int maxRetries = 5;
            int retryCount = 0;
            int delayMs = 1000; // Start with 1 second
            
            while (retryCount < maxRetries && _isRunning)
            {
                try
                {
                    var webhookServiceUrl = AppSettings.WebhookServiceUrl;
                    var hubUrl = $"{webhookServiceUrl}/hubs/repoupdates";
                    
                    // Dispose old connection if exists
                    if (_hubConnection != null)
                    {
                        try
                        {
                            await _hubConnection.StopAsync().ConfigureAwait(false);
                            await _hubConnection.DisposeAsync().ConfigureAwait(false);
                        }
                        catch { }
                        _hubConnection = null;
                    }
                    
                    _hubConnection = new HubConnectionBuilder()
                        .WithUrl(hubUrl)
                        .WithAutomaticReconnect(new[] 
                        { 
                            TimeSpan.FromSeconds(0), 
                            TimeSpan.FromSeconds(2), 
                            TimeSpan.FromSeconds(10),
                            TimeSpan.FromSeconds(30)
                        })
                        .Build();
                    
                    // Configure for stable long-running connection
                    _hubConnection.HandshakeTimeout = TimeSpan.FromSeconds(15);
                    _hubConnection.ServerTimeout = TimeSpan.FromSeconds(60);
                    _hubConnection.KeepAliveInterval = TimeSpan.FromSeconds(15);
                    
                    // Handle repo update notifications
                    _hubConnection.On<object>("RepoUpdated", async (updateData) =>
                    {
                        try
                        {
                            var json = System.Text.Json.JsonSerializer.Serialize(updateData);
                            var update = System.Text.Json.JsonSerializer.Deserialize<RepoUpdateNotification>(json, new JsonSerializerOptions 
                            { 
                                PropertyNameCaseInsensitive = true 
                            });
                            
                            if (update == null) return;
                            
                            var myRepoName = ExtractRepoName(_config.RepositoryUrl);
                            var myRepoOnly = ExtractRepoOnly(myRepoName);
                            
                            // Check if this update is for our repo and branch
                            var repoMatches =
                                string.Equals(update.Repo, myRepoName, StringComparison.OrdinalIgnoreCase) ||
                                (!string.IsNullOrWhiteSpace(myRepoOnly) && string.Equals(update.Repo, myRepoOnly, StringComparison.OrdinalIgnoreCase));

                            var branchMatches = string.Equals(update.Branch, _config.Branch, StringComparison.OrdinalIgnoreCase);

                            if (repoMatches && branchMatches)
                            {
                                OnStatusChanged($"⚡ INSTANT UPDATE: New commit {update.CommitSha?.Substring(0, 8)} by {update.CommitAuthor}");
                                OnStatusChanged($"Message: {update.CommitMessage}");
                                
                                await HandleRepoUpdate(update.CommitSha ?? "");
                            }
                            else
                            {
                                OnStatusChanged($"Ignored SignalR update for repo '{update.Repo}' branch '{update.Branch}' (expecting '{myRepoName}' branch '{_config.Branch}').");
                            }
                        }
                        catch (Exception ex)
                        {
                            OnStatusChanged($"Error handling SignalR notification: {ex.Message}");
                        }
                    });
                    
                    _hubConnection.Reconnecting += (error) =>
                    {
                        OnStatusChanged("SignalR connection lost. Reconnecting...");
                        return Task.CompletedTask;
                    };
                    
                    _hubConnection.Reconnected += (connectionId) =>
                    {
                        OnStatusChanged("SignalR reconnected successfully!");
                        return Task.CompletedTask;
                    };
                    
                    _hubConnection.Closed += async (error) =>
                    {
                        OnStatusChanged("SignalR connection closed. Will retry connection...");
                        await Task.Delay(5000);
                        if (_isRunning)
                        {
                            await ConnectToSignalRHub(); // Retry connection (polling remains active regardless)
                        }
                    };
                    
                    // Start connection with timeout
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    await _hubConnection.StartAsync(cts.Token).ConfigureAwait(false);
                    
                    OnStatusChanged("✓ Connected to webhook service via SignalR - updates will be instant!");
                    return true; // Success
                }
                catch (Exception ex)
                {
                    retryCount++;
                    
                    if (retryCount < maxRetries)
                    {
                        OnStatusChanged($"SignalR connection attempt {retryCount} failed: {ex.Message}. Retrying in {delayMs/1000}s...");
                        await Task.Delay(delayMs);
                        delayMs = Math.Min(delayMs * 2, 30000); // Exponential backoff, max 30 seconds
                    }
                    else
                    {
                        OnStatusChanged($"Could not connect to SignalR hub after {maxRetries} attempts: {ex.Message}");
                        OnStatusChanged("Falling back to periodic polling...");
                        return false; // Give up and fall back to polling
                    }
                }
            }

            return false;
        }

        private void StartPollingFallback()
        {
            try
            {
                var seconds = _config.CheckIntervalSeconds;
                if (seconds < 15) seconds = 15;

                _pollTimer?.Dispose();
                _pollTimer = new System.Threading.Timer(CheckForUpdates, null, TimeSpan.FromSeconds(seconds), TimeSpan.FromSeconds(seconds));
            }
            catch
            {
                // ignore
            }
        }

        private void StopPollingFallback()
        {
            try
            {
                _pollTimer?.Dispose();
                _pollTimer = null;
            }
            catch
            {
                // ignore
            }
        }
        
        /// <summary>
        /// Handle a repo update by pulling changes and restarting service
        /// </summary>
        private async Task HandleRepoUpdate(string newCommitSha)
        {
            if (newCommitSha == _lastCommitHash) return;

            await _updateGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (newCommitSha == _lastCommitHash) return;

                if (!_config.AutoUpdate)
                {
                    var shortShaPreview = newCommitSha.Substring(0, Math.Min(8, newCommitSha.Length));
                    OnStatusChanged($"Update available at {shortShaPreview} (AutoUpdate disabled). Not pulling/restarting.");
                    _lastCommitHash = newCommitSha;
                    return;
                }
            
                // Validate repository state before attempting update
                await EnsureRepositoryReady();

                // Deterministic update: fetch + reset (destructive within repo folder).
                OnStatusChanged("Updating repo (fetch + reset --hard)...");
                await ExecuteGitCommand("fetch origin");
                await ExecuteGitCommand($"checkout {_config.Branch}");
                await ExecuteGitCommand($"reset --hard origin/{_config.Branch}");
                await ExecuteGitCommand("clean -fd");
                
                // Run post-pull command if specified
                if (!string.IsNullOrWhiteSpace(_config.PostPullCommand))
                {
                    OnStatusChanged($"Running post-pull command: {_config.PostPullCommand}");
                    await ExecuteCommand(_config.PostPullCommand);
                }
                
                // Restart the service
                OnStatusChanged($"Restarting service {_serviceName}...");
                await _serviceManager.RestartServiceAsync(_serviceName);
                
                _lastCommitHash = newCommitSha;
                var shortSha = newCommitSha.Substring(0, Math.Min(8, newCommitSha.Length));
                OnStatusChanged($"✓ Service restarted successfully. Now at commit {shortSha}");
            }
            catch (Exception ex)
            {
                OnStatusChanged($"Error updating service: {ex.Message}");
            }
            finally
            {
                try { _updateGate.Release(); } catch { }
            }
        }
        
        /// <summary>
        /// Ensure repository exists and is ready for operations
        /// </summary>
        private async Task EnsureRepositoryReady()
        {
            // Check if local path exists
            if (!Directory.Exists(_config.LocalPath))
            {
                OnStatusChanged($"Local path does not exist. Cloning repository...");
                await CloneRepository();
                return;
            }
            
            // Check if it's a valid git repository
            var gitDir = Path.Combine(_config.LocalPath, ".git");
            if (!Directory.Exists(gitDir))
            {
                OnStatusChanged($"Not a git repository. Cloning...");
                
                // Delete directory if it exists but is not a repo
                try
                {
                    Directory.Delete(_config.LocalPath, true);
                }
                catch { }
                
                await CloneRepository();
                return;
            }
            
            // Verify the branch exists
            try
            {
                var branches = await ExecuteGitCommand("branch -a");
                if (!branches.Contains(_config.Branch))
                {
                    OnStatusChanged($"Branch '{_config.Branch}' not found. Fetching...");
                    await ExecuteGitCommand($"fetch origin {_config.Branch}");
                    await ExecuteGitCommand($"checkout -b {_config.Branch} origin/{_config.Branch}");
                }
                else
                {
                    // Ensure we're on the correct branch
                    var currentBranch = await ExecuteGitCommand("rev-parse --abbrev-ref HEAD");
                    if (!currentBranch.Trim().Equals(_config.Branch, StringComparison.OrdinalIgnoreCase))
                    {
                        OnStatusChanged($"Switching to branch '{_config.Branch}'...");
                        await ExecuteGitCommand($"checkout {_config.Branch}");
                    }
                }
            }
            catch (Exception ex)
            {
                OnStatusChanged($"Warning: Could not verify branch: {ex.Message}");
            }
        }
        
        /// <summary>
        /// Clone the repository to local path
        /// </summary>
        private async Task CloneRepository()
        {
            try
            {
                // Ensure parent directory exists
                var parentDir = Path.GetDirectoryName(_config.LocalPath);
                if (!string.IsNullOrEmpty(parentDir) && !Directory.Exists(parentDir))
                {
                    Directory.CreateDirectory(parentDir);
                }
                
                // Clone repository
                OnStatusChanged($"Cloning {_config.RepositoryUrl}...");
                var cloneCommand = $"clone --branch {_config.Branch} {_config.RepositoryUrl} \"{_config.LocalPath}\"";
                var result = await ExecuteGitCommand(cloneCommand, Directory.GetCurrentDirectory());
                
                OnStatusChanged($"✓ Repository cloned successfully");
                
                // Get initial commit hash
                var currentHash = await ExecuteGitCommand($"rev-parse HEAD");
                _lastCommitHash = currentHash.Trim();
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to clone repository: {ex.Message}", ex);
            }
        }
        
        /// <summary>
        /// Response from SignalR notification
        /// </summary>
        private class RepoUpdateNotification
        {
            public string? Repo { get; set; }
            public string? Branch { get; set; }
            public string? CommitSha { get; set; }
            public string? CommitMessage { get; set; }
            public string? CommitAuthor { get; set; }
            public DateTime? CommitDate { get; set; }
        }
        
        private async void CheckForUpdates(object? state)
        {
            if (!_isRunning) return;

            // Don't overlap update checks and restarts.
            if (!await _updateGate.WaitAsync(0).ConfigureAwait(false))
                return;
            
            try
            {
                // Check webhook service for updates
                var webhookServiceUrl = AppSettings.WebhookServiceUrl;
                var repoName = ExtractRepoName(_config.RepositoryUrl);
                
                if (string.IsNullOrEmpty(repoName))
                {
                    // Fall back to direct git polling if webhook service not available
                    await CheckForUpdatesDirectGit();
                    return;
                }

                var checkUrl = $"{webhookServiceUrl}/api/updates/check?repo={Uri.EscapeDataString(repoName)}&branch={Uri.EscapeDataString(_config.Branch)}&lastKnownSha={Uri.EscapeDataString(_lastCommitHash)}";
                
                var response = await _httpClient.GetAsync(checkUrl);
                
                if (!response.IsSuccessStatusCode)
                {
                    // Fall back to direct git polling
                    await CheckForUpdatesDirectGit();
                    return;
                }

                var content = await response.Content.ReadAsStringAsync();
                var updateInfo = JsonSerializer.Deserialize<WebhookUpdateResponse>(content, new JsonSerializerOptions 
                { 
                    PropertyNameCaseInsensitive = true 
                });

                if (updateInfo?.HasUpdate == true && !string.IsNullOrEmpty(updateInfo.LatestCommitSha))
                {
                    var shortSha = updateInfo.LatestCommitSha.Substring(0, Math.Min(8, updateInfo.LatestCommitSha.Length));
                    OnStatusChanged($"New commit detected: {shortSha} by {updateInfo.CommitAuthor}");
                    OnStatusChanged($"Message: {updateInfo.CommitMessage}");

                    if (!_config.AutoUpdate)
                    {
                        OnStatusChanged($"AutoUpdate disabled. Not pulling/restarting.");
                        _lastCommitHash = updateInfo.LatestCommitSha;
                        return;
                    }

                    await EnsureRepositoryReady();
                    
                    OnStatusChanged("Updating repo (fetch + reset --hard)...");
                    await ExecuteGitCommand("fetch origin");
                    await ExecuteGitCommand($"checkout {_config.Branch}");
                    await ExecuteGitCommand($"reset --hard origin/{_config.Branch}");
                    await ExecuteGitCommand("clean -fd");
                    
                    // Run post-pull command if specified
                    if (!string.IsNullOrWhiteSpace(_config.PostPullCommand))
                    {
                        OnStatusChanged($"Running post-pull command: {_config.PostPullCommand}");
                        await ExecuteCommand(_config.PostPullCommand);
                    }
                    
                    // Restart the service
                    OnStatusChanged($"Restarting service {_serviceName}...");
                    await _serviceManager.RestartServiceAsync(_serviceName);
                    
                    _lastCommitHash = updateInfo.LatestCommitSha;
                    OnStatusChanged($"Service restarted successfully. Now at commit {shortSha}");
                }
            }
            catch (Exception ex)
            {
                OnStatusChanged($"Error checking webhook service: {ex.Message}. Trying direct git check...");
                
                // Fall back to direct git polling
                try
                {
                    await CheckForUpdatesDirectGit();
                }
                catch (Exception gitEx)
                {
                    OnStatusChanged($"Error checking git: {gitEx.Message}");
                }
            }
            finally
            {
                try { _updateGate.Release(); } catch { }
            }
        }

        /// <summary>
        /// Fallback: Direct git polling if webhook service is unavailable
        /// </summary>
        private async Task CheckForUpdatesDirectGit()
        {
            try
            {
                await EnsureRepositoryReady();

                // Fetch latest changes
                var fetchResult = await ExecuteGitCommand("fetch origin");
                
                // Get remote commit hash
                var remoteHash = await ExecuteGitCommand($"rev-parse origin/{_config.Branch}");
                remoteHash = remoteHash.Trim();
                
                // Compare with local
                if (remoteHash != _lastCommitHash && !string.IsNullOrWhiteSpace(remoteHash))
                {
                    OnStatusChanged($"New commit detected: {remoteHash.Substring(0, 8)}. Pulling changes...");

                    if (!_config.AutoUpdate)
                    {
                        OnStatusChanged($"AutoUpdate disabled. Not pulling/restarting.");
                        _lastCommitHash = remoteHash;
                        return;
                    }
                    
                    // Deterministic update
                    await ExecuteGitCommand($"checkout {_config.Branch}");
                    await ExecuteGitCommand($"reset --hard origin/{_config.Branch}");
                    await ExecuteGitCommand("clean -fd");
                    
                    // Run post-pull command if specified
                    if (!string.IsNullOrWhiteSpace(_config.PostPullCommand))
                    {
                        OnStatusChanged($"Running post-pull command: {_config.PostPullCommand}");
                        await ExecuteCommand(_config.PostPullCommand);
                    }
                    
                    // Restart the service
                    OnStatusChanged($"Restarting service {_serviceName}...");
                    await _serviceManager.RestartServiceAsync(_serviceName);
                    
                    _lastCommitHash = remoteHash;
                    OnStatusChanged($"Service restarted successfully. Now at commit {remoteHash.Substring(0, 8)}");
                }
            }
            catch (Exception ex)
            {
                OnStatusChanged($"Error in direct git check: {ex.Message}");
            }
        }

        /// <summary>
        /// Extract repository name from URL (e.g., https://github.com/user/repo.git → user/repo)
        /// </summary>
        private string ExtractRepoName(string repoUrl)
        {
            try
            {
                if (string.IsNullOrEmpty(repoUrl)) return "";

                repoUrl = repoUrl.Trim();

                // Accept already-normalized form: "owner/repo"
                if (!repoUrl.Contains("://", StringComparison.OrdinalIgnoreCase) &&
                    !repoUrl.Contains("@") &&
                    repoUrl.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries).Length == 2)
                {
                    return repoUrl.Trim('/');
                }

                // SSH form: git@github.com:owner/repo.git
                if (repoUrl.StartsWith("git@", StringComparison.OrdinalIgnoreCase))
                {
                    var colon = repoUrl.IndexOf(':');
                    if (colon > 0 && colon + 1 < repoUrl.Length)
                    {
                        var sshPath = repoUrl.Substring(colon + 1).Trim().Trim('/');
                        if (sshPath.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
                            sshPath = sshPath.Substring(0, sshPath.Length - 4);
                        return sshPath;
                    }
                }

                // Remove .git suffix
                repoUrl = repoUrl.TrimEnd('/');
                if (repoUrl.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
                {
                    repoUrl = repoUrl.Substring(0, repoUrl.Length - 4);
                }

                // Extract user/repo from URL
                var uri = new Uri(repoUrl);
                var path = uri.AbsolutePath.Trim('/');
                
                return path; // Should be "user/repo"
            }
            catch
            {
                return "";
            }
        }

        private static string ExtractRepoOnly(string fullName)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(fullName)) return string.Empty;
                var trimmed = fullName.Trim().Trim('/');
                var parts = trimmed.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                return parts.Length == 0 ? string.Empty : parts[parts.Length - 1];
            }
            catch
            {
                return string.Empty;
            }
        }

        /// <summary>
        /// Response from webhook service
        /// </summary>
        private class WebhookUpdateResponse
        {
            public bool HasUpdate { get; set; }
            public string? LatestCommitSha { get; set; }
            public string? CommitMessage { get; set; }
            public string? CommitAuthor { get; set; }
            public DateTime? CommitDate { get; set; }
        }
        
        private async void CheckForUpdates_Old(object? state)
        {
            if (!_isRunning) return;
            
            try
            {
                // Fetch latest changes
                var fetchResult = await ExecuteGitCommand("fetch origin");
                
                // Get remote commit hash
                var remoteHash = await ExecuteGitCommand($"rev-parse origin/{_config.Branch}");
                remoteHash = remoteHash.Trim();
                
                // Compare with local
                if (remoteHash != _lastCommitHash && !string.IsNullOrWhiteSpace(remoteHash))
                {
                    OnStatusChanged($"New commit detected: {remoteHash.Substring(0, 8)}. Pulling changes...");
                    
                    // Pull changes
                    var pullResult = await ExecuteGitCommand($"pull origin {_config.Branch}");
                    
                    // Run post-pull command if specified
                    if (!string.IsNullOrWhiteSpace(_config.PostPullCommand))
                    {
                        OnStatusChanged($"Running post-pull command: {_config.PostPullCommand}");
                        await ExecuteCommand(_config.PostPullCommand);
                    }
                    
                    // Restart the service
                    OnStatusChanged($"Restarting service {_serviceName}...");
                    await _serviceManager.RestartServiceAsync(_serviceName);
                    
                    _lastCommitHash = remoteHash;
                    OnStatusChanged($"Service restarted successfully. Now at commit {remoteHash.Substring(0, 8)}");
                }
            }
            catch (Exception ex)
            {
                OnStatusChanged($"Error checking for updates: {ex.Message}");
            }
        }
        
        private string GetCurrentCommitHash()
        {
            try
            {
                var result = ExecuteGitCommandSync($"rev-parse {_config.Branch}");
                return result.Output.Trim();
            }
            catch
            {
                return string.Empty;
            }
        }
        
        private Task<string> ExecuteGitCommand(string arguments, string? workingDirectory = null)
        {
            return Task.Run(() =>
            {
                var result = ExecuteGitCommandSync(arguments, workingDirectory);
                if (result.ExitCode != 0 && !string.IsNullOrWhiteSpace(result.Error))
                {
                    throw new Exception(result.Error);
                }
                return result.Output;
            });
        }
        
        private (string Output, string Error, int ExitCode) ExecuteGitCommandSync(string arguments, string? workingDirectory = null)
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "git",
                    Arguments = arguments,
                    WorkingDirectory = workingDirectory ?? _config.LocalPath,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            
            var output = new StringBuilder();
            var error = new StringBuilder();
            
            process.OutputDataReceived += (s, e) => { if (e.Data != null) output.AppendLine(e.Data); };
            process.ErrorDataReceived += (s, e) => { if (e.Data != null) error.AppendLine(e.Data); };
            
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            process.WaitForExit();
            
            return (output.ToString(), error.ToString(), process.ExitCode);
        }
        
        private Task<string> ExecuteCommand(string command)
        {
            return Task.Run(() =>
            {
                using var process = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = $"/c {command}",
                        WorkingDirectory = _config.LocalPath,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    }
                };
                
                var output = new StringBuilder();
                var error = new StringBuilder();
                
                process.OutputDataReceived += (s, e) => { if (e.Data != null) output.AppendLine(e.Data); };
                process.ErrorDataReceived += (s, e) => { if (e.Data != null) error.AppendLine(e.Data); };
                
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                process.WaitForExit();
                
                if (process.ExitCode != 0 && error.Length > 0)
                {
                    throw new Exception($"Command failed: {error}");
                }
                
                return output.ToString();
            });
        }
        
        private void OnStatusChanged(string message)
        {
            StatusChanged?.Invoke(this, $"[{DateTime.Now:HH:mm:ss}] {_serviceName}: {message}");
        }
        
        /// <summary>
        /// Stop monitoring
        /// </summary>
        public async Task StopAsync()
        {
            _isRunning = false;

            StopPollingFallback();
            
            // Disconnect SignalR
            if (_hubConnection != null)
            {
                try
                {
                    await _hubConnection.StopAsync().ConfigureAwait(false);
                    await _hubConnection.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    OnStatusChanged($"Warning during SignalR disposal: {ex.Message}");
                }
                finally
                {
                    _hubConnection = null;
                }
            }
            
            OnStatusChanged("Git monitoring stopped.");
        }
        
        /// <summary>
        /// Synchronous stop for compatibility - runs async operation on background thread
        /// </summary>
        public void Stop()
        {
            // Use Task.Run to avoid deadlock when called from UI thread
            Task.Run(async () => await StopAsync().ConfigureAwait(false)).GetAwaiter().GetResult();
        }
        
        public void Dispose()
        {
            Stop();
        }
    }
}