using System.ServiceProcess;

namespace ServiceManager.Models
{
    /// <summary>
    /// Extended service information combining ServiceController data with custom configuration
    /// </summary>
    public class ServiceInfo
    {
        public string ServiceName { get; set; }
        public string DisplayName { get; set; }
        public ServiceControllerStatus Status { get; set; }
        public ServiceStartMode StartType { get; set; }
        public string Description { get; set; }
        public string ExecutablePath { get; set; }
        public bool IsManagedByApp { get; set; }
        
        public string StatusText
        {
            get
            {
                return Status switch
                {
                    ServiceControllerStatus.Running => "Running",
                    ServiceControllerStatus.Stopped => "Stopped",
                    ServiceControllerStatus.Paused => "Paused",
                    ServiceControllerStatus.StartPending => "Starting...",
                    ServiceControllerStatus.StopPending => "Stopping...",
                    ServiceControllerStatus.ContinuePending => "Resuming...",
                    ServiceControllerStatus.PausePending => "Pausing...",
                    _ => "Unknown"
                };
            }
        }
        
        public string StartTypeText
        {
            get
            {
                return StartType switch
                {
                    ServiceStartMode.Automatic => "Automatic",
                    ServiceStartMode.Manual => "Manual",
                    ServiceStartMode.Disabled => "Disabled",
                    ServiceStartMode.AutomaticDelayed => "Automatic (Delayed)",
                    _ => "Unknown"
                };
            }
        }
    }
}
