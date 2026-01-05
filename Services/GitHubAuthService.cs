using System;
using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using Octokit;
using WinFormsLabel = System.Windows.Forms.Label;

namespace ServiceManager.Services
{
    /// <summary>
    /// Handles GitHub OAuth 2.0 authentication using web-based OAuth flow through webhook service
    /// </summary>
    public class GitHubAuthService
    {
        private GitHubClient? _client;
        private static readonly HttpClient _httpClient = new HttpClient();
        private string? _accessToken;
        
        public bool IsAuthenticated => _client != null;
        public GitHubClient? Client => _client;
        public string? AccessToken => _accessToken;
        
        /// <summary>
        /// Restore authentication from a saved token
        /// </summary>
        public void RestoreToken(string accessToken)
        {
            try
            {
                _accessToken = accessToken;
                _client = new GitHubClient(new ProductHeaderValue("ServiceManager"))
                {
                    Credentials = new Credentials(accessToken)
                };
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error restoring token: {ex.Message}");
                _client = null;
                _accessToken = null;
            }
        }
        
        /// <summary>
        /// Authenticate with GitHub using browser-based OAuth (simple and secure)
        /// </summary>
        public async Task<bool> AuthenticateAsync()
        {
            try
            {
                // Check if GitHub Client ID is configured
                if (!AppSettings.HasValue("GITHUB_CLIENT_ID"))
                {
                    MessageBox.Show(
                        "GitHub Client ID is not configured.\n\n" +
                        "Please set up your .env file with your GitHub OAuth App credentials.\n" +
                        "See SETUP_GUIDE.md for instructions.",
                        "Configuration Required",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    return false;
                }

                string clientId = AppSettings.GitHubClientId;
                var webhookUrl = AppSettings.WebhookServiceUrl;

                // Step 1: Start OAuth flow
                var startResponse = await _httpClient.GetAsync($"{webhookUrl}/oauth/github/start?clientId={clientId}");
                if (!startResponse.IsSuccessStatusCode)
                {
                    MessageBox.Show("Failed to start GitHub authentication. Make sure the webhook service is running.", 
                        "Authentication Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return false;
                }

                var startData = await startResponse.Content.ReadAsStringAsync();
                var startJson = JsonDocument.Parse(startData);
                var authUrl = startJson.RootElement.GetProperty("authUrl").GetString();
                var state = startJson.RootElement.GetProperty("state").GetString();

                // Step 2: Open browser for user to authorize
                Process.Start(new ProcessStartInfo
                {
                    FileName = authUrl,
                    UseShellExecute = true
                });

                // Step 3: Show waiting dialog and poll for completion
                var waitForm = new Form
                {
                    Text = "Waiting for GitHub Authorization",
                    Size = new System.Drawing.Size(400, 150),
                    StartPosition = FormStartPosition.CenterParent,
                    FormBorderStyle = FormBorderStyle.FixedDialog,
                    MaximizeBox = false,
                    MinimizeBox = false
                };

                var label = new WinFormsLabel
                {
                    Text = "Please authorize in your browser...\n\nWaiting for confirmation...",
                    AutoSize = false,
                    TextAlign = System.Drawing.ContentAlignment.MiddleCenter,
                    Dock = DockStyle.Fill,
                    Font = new System.Drawing.Font("Segoe UI", 10F)
                };
                waitForm.Controls.Add(label);

                var cancelButton = new Button
                {
                    Text = "Cancel",
                    DialogResult = DialogResult.Cancel,
                    Dock = DockStyle.Bottom,
                    Height = 35
                };
                waitForm.Controls.Add(cancelButton);
                waitForm.CancelButton = cancelButton;

                // Poll for token in background
                bool authCompleted = false;
                string? accessToken = null;

                var pollTask = Task.Run(async () =>
                {
                    for (int i = 0; i < 60; i++) // Poll for up to 60 seconds
                    {
                        await Task.Delay(1000);
                        
                        try
                        {
                            var statusResponse = await _httpClient.GetAsync($"{webhookUrl}/oauth/github/status/{state}");
                            if (statusResponse.IsSuccessStatusCode)
                            {
                                var statusData = await statusResponse.Content.ReadAsStringAsync();
                                var statusJson = JsonDocument.Parse(statusData);
                                var status = statusJson.RootElement.GetProperty("status").GetString();

                                if (status == "success")
                                {
                                    accessToken = statusJson.RootElement.GetProperty("accessToken").GetString();
                                    authCompleted = true;
                                    waitForm.Invoke(new Action(() => waitForm.Close()));
                                    break;
                                }
                                else if (status == "error")
                                {
                                    waitForm.Invoke(new Action(() => waitForm.Close()));
                                    break;
                                }
                            }
                        }
                        catch { }
                    }

                    if (!authCompleted)
                    {
                        waitForm.Invoke(new Action(() => waitForm.Close()));
                    }
                });

                waitForm.ShowDialog();

                if (authCompleted && !string.IsNullOrEmpty(accessToken))
                {
                    // Store token
                    _accessToken = accessToken;
                    
                    // Create authenticated GitHub client
                    _client = new GitHubClient(new ProductHeaderValue("ServiceManager"))
                    {
                        Credentials = new Credentials(accessToken)
                    };

                    return true;
                }
                else
                {
                    MessageBox.Show("GitHub authentication was cancelled or timed out.", 
                        "Authentication Cancelled", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return false;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Authentication error: {ex.Message}", 
                    "Authentication Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }
        
        public void Logout()
        {
            _client = null;
            _accessToken = null;
        }
    }
}
