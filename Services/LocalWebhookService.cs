using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace ServiceManager.Services
{
    /// <summary>
    /// Manages the local webhook service for development mode
    /// </summary>
    public class LocalWebhookService : IDisposable
    {
        private Process? _webhookProcess;
        private bool _isRunning = false;

        /// <summary>
        /// Start the local webhook service if development mode is enabled
        /// </summary>
        public async Task<bool> StartIfDevelopmentModeAsync()
        {
            // Check if development mode is enabled
            if (!AppSettings.DevelopmentMode)
                return true; // Not in dev mode, assume production webhook URL is used

            // Check if already running
            if (_isRunning)
                return true;

            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string webhookProjectPath = Path.Combine(
                    Directory.GetParent(baseDir)?.Parent?.Parent?.Parent?.FullName ?? baseDir,
                    "WebhookService"
                );

                // If running from bin/Release, adjust path
                if (!Directory.Exists(webhookProjectPath))
                {
                    webhookProjectPath = Path.Combine(baseDir, "..", "..", "..", "..", "WebhookService");
                    webhookProjectPath = Path.GetFullPath(webhookProjectPath);
                }

                if (!Directory.Exists(webhookProjectPath))
                {
                    throw new DirectoryNotFoundException($"WebhookService project not found at: {webhookProjectPath}");
                }

                // Build the webhook service first
                var buildProcess = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = "dotnet",
                        Arguments = "build -c Release",
                        WorkingDirectory = webhookProjectPath,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    }
                };

                buildProcess.Start();
                await buildProcess.WaitForExitAsync();

                if (buildProcess.ExitCode != 0)
                {
                    string error = await buildProcess.StandardError.ReadToEndAsync();
                    throw new Exception($"Failed to build WebhookService: {error}");
                }

                // Start the webhook service
                _webhookProcess = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = "dotnet",
                        Arguments = "run --no-build -c Release",
                        WorkingDirectory = webhookProjectPath,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    }
                };

                // Set environment variables for the webhook service
                _webhookProcess.StartInfo.Environment["GITHUB_CLIENT_ID"] = AppSettings.GitHubClientId;
                _webhookProcess.StartInfo.Environment["GITHUB_CLIENT_SECRET"] = AppSettings.GitHubClientSecret;

                _webhookProcess.Start();
                _isRunning = true;

                // Wait a moment for the service to start
                await Task.Delay(3000);

                return true;
            }
            catch (Exception ex)
            {
                System.Windows.Forms.MessageBox.Show(
                    $"Failed to start local webhook service:\n{ex.Message}\n\n" +
                    "Please ensure the WebhookService project is available or disable DEVELOPMENT_MODE in .env",
                    "Webhook Service Error",
                    System.Windows.Forms.MessageBoxButtons.OK,
                    System.Windows.Forms.MessageBoxIcon.Error);
                return false;
            }
        }

        /// <summary>
        /// Stop the local webhook service
        /// </summary>
        public void Stop()
        {
            if (_webhookProcess != null && !_webhookProcess.HasExited)
            {
                try
                {
                    _webhookProcess.Kill(true); // Kill entire process tree
                    _webhookProcess.WaitForExit(5000);
                }
                catch { }
                finally
                {
                    _webhookProcess?.Dispose();
                    _webhookProcess = null;
                    _isRunning = false;
                }
            }
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
