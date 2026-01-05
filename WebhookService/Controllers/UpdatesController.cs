using Microsoft.AspNetCore.Mvc;
using WebhookService.Models;
using WebhookService.Services;

namespace WebhookService.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class UpdatesController : ControllerBase
    {
        private readonly RepoUpdateStore _store;
        private readonly ILogger<UpdatesController> _logger;

        public UpdatesController(RepoUpdateStore store, ILogger<UpdatesController> logger)
        {
            _store = store;
            _logger = logger;
        }

        /// <summary>
        /// Check if a repository/branch has updates
        /// Desktop apps call this endpoint to check for new commits
        /// </summary>
        /// <param name="repo">Repository full name (e.g., "username/repo")</param>
        /// <param name="branch">Branch name (e.g., "main")</param>
        /// <param name="lastKnownSha">Last known commit SHA (optional)</param>
        /// <returns>Update information</returns>
        [HttpGet("check")]
        public IActionResult CheckForUpdates(
            [FromQuery] string repo, 
            [FromQuery] string branch = "main",
            [FromQuery] string? lastKnownSha = null)
        {
            if (string.IsNullOrEmpty(repo))
            {
                return BadRequest(new { error = "repo parameter is required" });
            }

            var update = _store.GetRepoUpdate(repo, branch);
            
            if (update == null)
            {
                return Ok(new UpdateCheckResponse
                {
                    HasUpdate = false
                });
            }

            var hasUpdate = string.IsNullOrEmpty(lastKnownSha) || 
                           update.LatestCommitSha != lastKnownSha;

            return Ok(new UpdateCheckResponse
            {
                HasUpdate = hasUpdate,
                LatestCommitSha = update.LatestCommitSha,
                CommitMessage = update.CommitMessage,
                CommitAuthor = update.CommitAuthor,
                CommitDate = update.CommitDate
            });
        }

        /// <summary>
        /// Get all tracked repositories and their latest commits
        /// </summary>
        [HttpGet("all")]
        public IActionResult GetAllUpdates()
        {
            var updates = _store.GetAllUpdates();
            return Ok(updates);
        }

        /// <summary>
        /// Get detailed info for a specific repo/branch
        /// </summary>
        [HttpGet("{repo}/{branch}")]
        public IActionResult GetRepoUpdate(string repo, string branch)
        {
            // URL decode the repo name (in case it contains special characters)
            repo = Uri.UnescapeDataString(repo);
            
            var update = _store.GetRepoUpdate(repo, branch);
            
            if (update == null)
            {
                return NotFound(new { error = "Repository not found or no updates received yet" });
            }

            return Ok(update);
        }

        /// <summary>
        /// Health check endpoint
        /// </summary>
        [HttpGet("health")]
        public IActionResult Health()
        {
            return Ok(new 
            { 
                status = "healthy", 
                timestamp = DateTime.UtcNow,
                trackedRepos = _store.GetAllUpdates().Count
            });
        }
    }
}
