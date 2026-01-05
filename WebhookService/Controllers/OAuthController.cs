using Microsoft.AspNetCore.Mvc;
using System.Text;
using System.Text.Json;

namespace WebhookService.Controllers
{
    [ApiController]
    [Route("oauth")]
    public class OAuthController : ControllerBase
    {
        private static readonly Dictionary<string, TokenResponse> _pendingTokens = new();
        private static readonly HttpClient _httpClient = new HttpClient();

        /// <summary>
        /// Initiate GitHub OAuth flow - returns state ID for polling
        /// </summary>
        [HttpGet("github/start")]
        public IActionResult StartGitHubAuth([FromQuery] string clientId)
        {
            var state = Guid.NewGuid().ToString();
            var redirectUri = "http://localhost:5000/oauth/github/callback";
            var scope = "repo";
            
            var authUrl = $"https://github.com/login/oauth/authorize?" +
                         $"client_id={clientId}&redirect_uri={Uri.EscapeDataString(redirectUri)}&" +
                         $"scope={scope}&state={state}";

            _pendingTokens[state] = new TokenResponse { State = state, Status = "pending" };

            return Ok(new { authUrl, state });
        }

        /// <summary>
        /// GitHub OAuth callback - exchanges code for token
        /// </summary>
        [HttpGet("github/callback")]
        public async Task<ContentResult> GitHubCallback([FromQuery] string code, [FromQuery] string state)
        {
            if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(state))
            {
                return new ContentResult
                {
                    ContentType = "text/html",
                    Content = "<html><body><h1>Error</h1><p>Missing code or state</p></body></html>"
                };
            }

            try
            {
                // Exchange code for token
                var clientId = Environment.GetEnvironmentVariable("GITHUB_CLIENT_ID") ?? "";
                var clientSecret = Environment.GetEnvironmentVariable("GITHUB_CLIENT_SECRET") ?? "";

                var tokenRequest = new HttpRequestMessage(HttpMethod.Post, "https://github.com/login/oauth/access_token");
                tokenRequest.Headers.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/json"));
                
                var requestBody = new
                {
                    client_id = clientId,
                    client_secret = clientSecret,
                    code = code,
                    redirect_uri = "http://localhost:5000/oauth/github/callback"
                };
                
                tokenRequest.Content = new StringContent(
                    JsonSerializer.Serialize(requestBody),
                    Encoding.UTF8,
                    "application/json");

                var response = await _httpClient.SendAsync(tokenRequest);
                var responseBody = await response.Content.ReadAsStringAsync();
                var tokenData = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(responseBody);

                if (tokenData != null && tokenData.ContainsKey("access_token"))
                {
                    var accessToken = tokenData["access_token"].GetString();
                    
                    if (_pendingTokens.ContainsKey(state))
                    {
                        _pendingTokens[state] = new TokenResponse
                        {
                            State = state,
                            Status = "success",
                            AccessToken = accessToken
                        };
                    }

                    return new ContentResult
                    {
                        ContentType = "text/html",
                        Content = @"
                            <html>
                            <head><style>
                                body { font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Arial, sans-serif; 
                                       display: flex; justify-content: center; align-items: center; height: 100vh; 
                                       margin: 0; background: linear-gradient(135deg, #667eea 0%, #764ba2 100%); }
                                .container { background: white; padding: 40px; border-radius: 10px; text-align: center; 
                                           box-shadow: 0 10px 40px rgba(0,0,0,0.2); }
                                h1 { color: #28a745; margin: 0 0 20px 0; }
                                p { color: #666; margin: 0; }
                            </style></head>
                            <body>
                                <div class='container'>
                                    <h1>✓ Authorization Successful!</h1>
                                    <p>You can close this window and return to the application.</p>
                                </div>
                            </body>
                            </html>"
                    };
                }
                else
                {
                    if (_pendingTokens.ContainsKey(state))
                    {
                        _pendingTokens[state] = new TokenResponse
                        {
                            State = state,
                            Status = "error",
                            Error = "Failed to get access token"
                        };
                    }

                    return new ContentResult
                    {
                        ContentType = "text/html",
                        Content = "<html><body><h1>Error</h1><p>Failed to get access token from GitHub</p></body></html>"
                    };
                }
            }
            catch (Exception ex)
            {
                if (_pendingTokens.ContainsKey(state))
                {
                    _pendingTokens[state] = new TokenResponse
                    {
                        State = state,
                        Status = "error",
                        Error = ex.Message
                    };
                }

                return new ContentResult
                {
                    ContentType = "text/html",
                    Content = $"<html><body><h1>Error</h1><p>{ex.Message}</p></body></html>"
                };
            }
        }

        /// <summary>
        /// Poll for OAuth completion
        /// </summary>
        [HttpGet("github/status/{state}")]
        public IActionResult GetAuthStatus(string state)
        {
            if (_pendingTokens.TryGetValue(state, out var response))
            {
                if (response.Status == "success")
                {
                    // Remove from pending after successful retrieval
                    _pendingTokens.Remove(state);
                }
                return Ok(response);
            }

            return NotFound(new { status = "not_found" });
        }
    }

    public class TokenResponse
    {
        public string State { get; set; } = "";
        public string Status { get; set; } = "pending"; // pending, success, error
        public string? AccessToken { get; set; }
        public string? Error { get; set; }
    }
}
