namespace WebhookService.Models
{
    /// <summary>
    /// Represents the latest update information for a repository
    /// </summary>
    public class RepoUpdate
    {
        public string RepoFullName { get; set; } = ""; // e.g., "username/repo"
        public string Branch { get; set; } = "";
        public string LatestCommitSha { get; set; } = "";
        public string CommitMessage { get; set; } = "";
        public string CommitAuthor { get; set; } = "";
        public DateTime CommitDate { get; set; }
        public DateTime LastChecked { get; set; }
    }

    /// <summary>
    /// Response sent to desktop clients checking for updates
    /// </summary>
    public class UpdateCheckResponse
    {
        public bool HasUpdate { get; set; }
        public string? LatestCommitSha { get; set; }
        public string? CommitMessage { get; set; }
        public string? CommitAuthor { get; set; }
        public DateTime? CommitDate { get; set; }
    }

    /// <summary>
    /// GitHub webhook push event payload (simplified)
    /// </summary>
    public class GitHubPushEvent
    {
        public string? Ref { get; set; } // e.g., "refs/heads/main"
        public Repository? Repository { get; set; }
        public Commit? HeadCommit { get; set; }
    }

    public class Repository
    {
        public string? FullName { get; set; } // e.g., "username/repo"
    }

    public class Commit
    {
        public string? Id { get; set; } // SHA
        public string? Message { get; set; }
        public CommitAuthor? Author { get; set; }
        public DateTime Timestamp { get; set; }
    }

    public class CommitAuthor
    {
        public string? Name { get; set; }
        public string? Email { get; set; }
    }
}
