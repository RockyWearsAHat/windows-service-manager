using System.Collections.Concurrent;
using WebhookService.Models;

namespace WebhookService.Services
{
    /// <summary>
    /// In-memory store for repository updates
    /// For production, replace with Redis, SQL, or other persistent storage
    /// </summary>
    public class RepoUpdateStore
    {
        // Key format: "username/repo:branch"
        private readonly ConcurrentDictionary<string, RepoUpdate> _updates = new();

        public void UpdateRepo(string repoFullName, string branch, string commitSha, 
            string commitMessage, string commitAuthor, DateTime commitDate)
        {
            var key = GetKey(repoFullName, branch);
            var update = new RepoUpdate
            {
                RepoFullName = repoFullName,
                Branch = branch,
                LatestCommitSha = commitSha,
                CommitMessage = commitMessage,
                CommitAuthor = commitAuthor,
                CommitDate = commitDate,
                LastChecked = DateTime.UtcNow
            };

            _updates.AddOrUpdate(key, update, (_, _) => update);
        }

        public RepoUpdate? GetRepoUpdate(string repoFullName, string branch)
        {
            var key = GetKey(repoFullName, branch);
            _updates.TryGetValue(key, out var update);
            return update;
        }

        public bool HasUpdate(string repoFullName, string branch, string? lastKnownSha)
        {
            var update = GetRepoUpdate(repoFullName, branch);
            if (update == null) return false;
            if (string.IsNullOrEmpty(lastKnownSha)) return true;
            return update.LatestCommitSha != lastKnownSha;
        }

        public List<RepoUpdate> GetAllUpdates()
        {
            return _updates.Values.OrderByDescending(u => u.CommitDate).ToList();
        }

        private string GetKey(string repoFullName, string branch)
        {
            return $"{repoFullName}:{branch}".ToLowerInvariant();
        }
    }
}
