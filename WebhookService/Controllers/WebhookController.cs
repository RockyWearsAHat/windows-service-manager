using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using System.Security.Cryptography;
using System.Text;
using WebhookService.Hubs;
using WebhookService.Models;
using WebhookService.Services;

namespace WebhookService.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class WebhookController : ControllerBase
    {
        private readonly RepoUpdateStore _store;
        private readonly IConfiguration _configuration;
        private readonly ILogger<WebhookController> _logger;
        private readonly IHubContext<RepoUpdateHub> _hubContext;

        public WebhookController(RepoUpdateStore store, IConfiguration configuration, 
            ILogger<WebhookController> logger, IHubContext<RepoUpdateHub> hubContext)
        {
            _store = store;
            _configuration = configuration;
            _logger = logger;
            _hubContext = hubContext;
        }

        /// <summary>
        /// Endpoint for GitHub webhooks to POST to
        /// Configure in GitHub: Settings → Webhooks → Add webhook
        /// Payload URL: https://your-server.com/api/webhook/github
        /// Content type: application/json
        /// Secret: (set in appsettings.json)
        /// Events: Just the push event
        /// </summary>
        [HttpPost("github")]
        public async Task<IActionResult> GitHubWebhook()
        {
            try
            {
                // Read the raw body
                using var reader = new StreamReader(Request.Body);
                var payload = await reader.ReadToEndAsync();

                // Verify GitHub signature (optional but recommended)
                var secret = _configuration["GitHub:WebhookSecret"];
                if (!string.IsNullOrEmpty(secret))
                {
                    var signature = Request.Headers["X-Hub-Signature-256"].ToString();
                    if (!VerifySignature(payload, secret, signature))
                    {
                        _logger.LogWarning("Invalid webhook signature");
                        return Unauthorized("Invalid signature");
                    }
                }

                // Parse the event
                var pushEvent = System.Text.Json.JsonSerializer.Deserialize<GitHubPushEvent>(
                    payload, 
                    new System.Text.Json.JsonSerializerOptions 
                    { 
                        PropertyNameCaseInsensitive = true 
                    });

                if (pushEvent?.Repository?.FullName == null || pushEvent.HeadCommit == null)
                {
                    _logger.LogWarning("Invalid push event payload");
                    return BadRequest("Invalid payload");
                }

                // Extract branch name from ref (refs/heads/main → main)
                var branch = pushEvent.Ref?.Replace("refs/heads/", "") ?? "main";

                // Store the update
                _store.UpdateRepo(
                    pushEvent.Repository.FullName,
                    branch,
                    pushEvent.HeadCommit.Id ?? "",
                    pushEvent.HeadCommit.Message ?? "",
                    pushEvent.HeadCommit.Author?.Name ?? "Unknown",
                    pushEvent.HeadCommit.Timestamp
                );

                _logger.LogInformation(
                    "Webhook received: {Repo}:{Branch} - {Sha}", 
                    pushEvent.Repository.FullName, 
                    branch, 
                    pushEvent.HeadCommit.Id);
                
                // Push real-time notification to all connected desktop apps via SignalR
                await _hubContext.Clients.All.SendAsync("RepoUpdated", new
                {
                    repo = pushEvent.Repository.FullName,
                    branch = branch,
                    commitSha = pushEvent.HeadCommit.Id,
                    commitMessage = pushEvent.HeadCommit.Message,
                    commitAuthor = pushEvent.HeadCommit.Author?.Name,
                    commitDate = pushEvent.HeadCommit.Timestamp
                });
                
                _logger.LogInformation("Pushed real-time notification for {Repo}:{Branch}", pushEvent.Repository.FullName, branch);

                return Ok(new { message = "Webhook processed successfully" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing webhook");
                return StatusCode(500, new { error = "Internal server error" });
            }
        }

        private bool VerifySignature(string payload, string secret, string signatureHeader)
        {
            if (string.IsNullOrEmpty(signatureHeader) || !signatureHeader.StartsWith("sha256="))
                return false;

            var signature = signatureHeader.Substring(7); // Remove "sha256=" prefix
            var secretBytes = Encoding.UTF8.GetBytes(secret);
            var payloadBytes = Encoding.UTF8.GetBytes(payload);

            using var hmac = new HMACSHA256(secretBytes);
            var hash = hmac.ComputeHash(payloadBytes);
            var computedSignature = BitConverter.ToString(hash).Replace("-", "").ToLower();

            return signature == computedSignature;
        }
    }
}
