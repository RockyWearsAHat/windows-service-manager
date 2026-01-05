using System;

namespace ServiceManager.Models
{
    /// <summary>
    /// Configuration for git repository monitoring
    /// </summary>
    public class GitMonitorConfig
    {
        /// <summary>
        /// Git repository URL (e.g., https://github.com/user/repo.git)
        /// </summary>
        public string RepositoryUrl { get; set; } = string.Empty;
        
        /// <summary>
        /// Branch to monitor (e.g., main, master, develop)
        /// </summary>
        public string Branch { get; set; } = "main";
        
        /// <summary>
        /// Local path where repository is cloned
        /// </summary>
        public string LocalPath { get; set; } = string.Empty;
        
        /// <summary>
        /// Check interval in seconds
        /// </summary>
        public int CheckIntervalSeconds { get; set; } = 60;
        
        /// <summary>
        /// Whether git monitoring is enabled for this service
        /// </summary>
        public bool Enabled { get; set; } = false;
        
        /// <summary>
        /// Whether to automatically pull and restart when changes are detected
        /// </summary>
        public bool AutoUpdate { get; set; } = true;
        
        /// <summary>
        /// Command to run after pull (e.g., npm install, dotnet restore)
        /// </summary>
        public string PostPullCommand { get; set; } = string.Empty;
    }
}
