using System;
using System.Collections.Generic;

namespace ServiceManager.Models
{
    /// <summary>
    /// Represents the configuration for a Windows service
    /// </summary>
    public class ServiceConfiguration
    {
        public string ServiceName { get; set; }
        public string DisplayName { get; set; }
        public string Description { get; set; }
        
        // Execution details
        public string ExecutablePath { get; set; }
        public string Arguments { get; set; }
        public string WorkingDirectory { get; set; }
        
        // Service settings
        public ServiceStartMode StartMode { get; set; }
        public string ServiceAccount { get; set; }
        public string ServicePassword { get; set; }
        
        // Environment variables
        public Dictionary<string, string> EnvironmentVariables { get; set; }
        
        // Failure handling
        public bool RestartOnFailure { get; set; }
        public int RestartDelaySeconds { get; set; }
        public int MaxRestartAttempts { get; set; }
        
        // Git monitoring
        public GitMonitorConfig? GitMonitor { get; set; }
        
        // Metadata
        public DateTime CreatedDate { get; set; }
        public DateTime? ModifiedDate { get; set; }
        
        public ServiceConfiguration()
        {
            EnvironmentVariables = new Dictionary<string, string>();
            StartMode = ServiceStartMode.Automatic;
            ServiceAccount = "LocalSystem";
            RestartOnFailure = true;
            RestartDelaySeconds = 60;
            MaxRestartAttempts = 3;
            CreatedDate = DateTime.Now;
        }
    }
    
    public enum ServiceStartMode
    {
        Automatic = 2,
        Manual = 3,
        Disabled = 4,
        AutomaticDelayed = 5
    }
}
