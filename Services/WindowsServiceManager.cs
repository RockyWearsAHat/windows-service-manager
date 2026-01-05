using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Text;
using System.Threading.Tasks;
using ServiceManager.Models;

namespace ServiceManager.Services
{
    /// <summary>
    /// Core service management operations using ServiceController and sc.exe
    /// </summary>
    public class WindowsServiceManager
    {
        private readonly ConfigurationManager _configManager;
        
        public WindowsServiceManager()
        {
            _configManager = new ConfigurationManager();
        }
        
        /// <summary>
        /// Get all Windows services with their information
        /// </summary>
        public List<ServiceInfo> GetAllServices()
        {
            var serviceInfoList = new List<ServiceInfo>();
            
            try
            {
                // ServiceController.GetServices() will throw PlatformNotSupportedException 
                // on non-Windows platforms automatically, so no need for explicit check
                var services = ServiceController.GetServices();
                
                if (services == null || services.Length == 0)
                {
                    // No services found - this is unusual but not an error
                    return serviceInfoList;
                }
                
                foreach (var service in services)
                {
                    try
                    {
                        // Skip null or invalid services
                        if (service == null || string.IsNullOrEmpty(service.ServiceName))
                            continue;
                        
                        var info = new ServiceInfo
                        {
                            ServiceName = service.ServiceName,
                            DisplayName = service.DisplayName ?? service.ServiceName,
                            Status = service.Status,
                            IsManagedByApp = _configManager.IsManagedService(service.ServiceName)
                        };
                        
                        // Get additional details from registry/config
                        var config = _configManager.GetConfiguration(service.ServiceName);
                        if (config != null)
                        {
                            info.Description = config.Description;
                            info.ExecutablePath = config.ExecutablePath;
                            info.StartType = config.StartMode;
                        }
                        
                        serviceInfoList.Add(info);
                    }
                    catch
                    {
                        // Skip services we can't access
                    }
                }
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    "Failed to enumerate Windows services. Make sure you're running this application as Administrator.", 
                    ex);
            }
            
            return serviceInfoList.OrderBy(s => s.DisplayName).ToList();
        }
        
        /// <summary>
        /// Get managed services only
        /// </summary>
        public List<ServiceInfo> GetManagedServices()
        {
            return GetAllServices().Where(s => s.IsManagedByApp).ToList();
        }
        
        /// <summary>
        /// Install a new Windows service
        /// </summary>
        public async Task<bool> InstallServiceAsync(ServiceConfiguration config)
        {
            return await Task.Run(() =>
            {
                try
                {
                    // Validate inputs
                    if (string.IsNullOrWhiteSpace(config.ServiceName))
                        throw new ArgumentException("Service name is required");
                    
                    if (string.IsNullOrWhiteSpace(config.ExecutablePath))
                        throw new ArgumentException("Executable path is required");
                    
                    // Check if service already exists
                    if (ServiceExists(config.ServiceName))
                        throw new InvalidOperationException($"Service '{config.ServiceName}' already exists");
                    
                    // Build the binary path with arguments
                    string binPath = BuildBinaryPath(config);
                    
                    // Create service using sc.exe
                    var createArgs = new StringBuilder();
                    createArgs.Append($"create \"{config.ServiceName}\" ");
                    createArgs.Append($"binPath= \"{binPath}\" ");
                    createArgs.Append($"start= {GetStartModeString(config.StartMode)} ");
                    
                    if (!string.IsNullOrWhiteSpace(config.DisplayName))
                        createArgs.Append($"DisplayName= \"{config.DisplayName}\" ");
                    
                    var result = ExecuteScCommand(createArgs.ToString());
                    if (!result.Success)
                        throw new Exception($"Failed to create service: {result.Error}");
                    
                    // Set description if provided
                    if (!string.IsNullOrWhiteSpace(config.Description))
                    {
                        ExecuteScCommand($"description \"{config.ServiceName}\" \"{config.Description}\"");
                    }
                    
                    // Configure failure actions if requested
                    if (config.RestartOnFailure)
                    {
                        ConfigureFailureActions(config);
                    }
                    
                    // Save configuration
                    _configManager.SaveConfiguration(config);
                    
                    return true;
                }
                catch (Exception ex)
                {
                    throw new Exception($"Failed to install service: {ex.Message}", ex);
                }
            });
        }
        
        /// <summary>
        /// Uninstall a Windows service
        /// </summary>
        public async Task<bool> UninstallServiceAsync(string serviceName)
        {
            return await Task.Run(() =>
            {
                try
                {
                    if (!ServiceExists(serviceName))
                        throw new InvalidOperationException($"Service '{serviceName}' does not exist");
                    
                    // Stop service if running
                    var service = new ServiceController(serviceName);
                    if (service.Status != ServiceControllerStatus.Stopped)
                    {
                        service.Stop();
                        service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
                    }
                    
                    // Delete service using sc.exe
                    var result = ExecuteScCommand($"delete \"{serviceName}\"");
                    if (!result.Success)
                        throw new Exception($"Failed to delete service: {result.Error}");
                    
                    // Remove configuration
                    _configManager.RemoveConfiguration(serviceName);
                    
                    return true;
                }
                catch (Exception ex)
                {
                    throw new Exception($"Failed to uninstall service: {ex.Message}", ex);
                }
            });
        }
        
        /// <summary>
        /// Start a Windows service
        /// </summary>
        public async Task<bool> StartServiceAsync(string serviceName)
        {
            return await Task.Run(() =>
            {
                try
                {
                    var service = new ServiceController(serviceName);
                    
                    if (service.Status == ServiceControllerStatus.Running)
                        return true;
                    
                    if (service.Status == ServiceControllerStatus.Stopped)
                    {
                        service.Start();
                        service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
                        return true;
                    }
                    
                    throw new InvalidOperationException($"Cannot start service in {service.Status} state");
                }
                catch (Exception ex)
                {
                    throw new Exception($"Failed to start service: {ex.Message}", ex);
                }
            });
        }
        
        /// <summary>
        /// Stop a Windows service
        /// </summary>
        public async Task<bool> StopServiceAsync(string serviceName)
        {
            return await Task.Run(() =>
            {
                try
                {
                    var service = new ServiceController(serviceName);
                    
                    if (service.Status == ServiceControllerStatus.Stopped)
                        return true;
                    
                    if (service.Status == ServiceControllerStatus.Running)
                    {
                        service.Stop();
                        service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
                        return true;
                    }
                    
                    throw new InvalidOperationException($"Cannot stop service in {service.Status} state");
                }
                catch (Exception ex)
                {
                    throw new Exception($"Failed to stop service: {ex.Message}", ex);
                }
            });
        }
        
        /// <summary>
        /// Restart a Windows service
        /// </summary>
        public async Task<bool> RestartServiceAsync(string serviceName)
        {
            await StopServiceAsync(serviceName);
            await Task.Delay(1000); // Brief pause between stop and start
            await StartServiceAsync(serviceName);
            return true;
        }
        
        /// <summary>
        /// Check if a service exists
        /// </summary>
        public bool ServiceExists(string serviceName)
        {
            try
            {
                var service = ServiceController.GetServices()
                    .FirstOrDefault(s => s.ServiceName.Equals(serviceName, StringComparison.OrdinalIgnoreCase));
                return service != null;
            }
            catch
            {
                return false;
            }
        }
        
        /// <summary>
        /// Get current service status
        /// </summary>
        public ServiceControllerStatus GetServiceStatus(string serviceName)
        {
            try
            {
                var service = new ServiceController(serviceName);
                return service.Status;
            }
            catch
            {
                return ServiceControllerStatus.Stopped;
            }
        }
        
        #region Helper Methods
        
        private string BuildBinaryPath(ServiceConfiguration config)
        {
            string binPath = config.ExecutablePath;
            string arguments = config.Arguments ?? "";
            
            // Handle different input types
            if (File.Exists(binPath))
            {
                string extension = Path.GetExtension(binPath).ToLowerInvariant();
                
                // Wrap script files with their appropriate interpreter
                switch (extension)
                {
                    case ".bat":
                    case ".cmd":
                        // Batch files need to be run through cmd.exe
                        // Use /c to execute and close, /k to keep window open
                        string batchPath = binPath.Contains(" ") ? $"\"{binPath}\"" : binPath;
                        if (!string.IsNullOrWhiteSpace(arguments))
                        {
                            binPath = $"cmd.exe /c \"{batchPath} {arguments}\"";
                        }
                        else
                        {
                            binPath = $"cmd.exe /c \"{batchPath}\"";
                        }
                        arguments = ""; // Arguments already included
                        break;
                    
                    case ".ps1":
                        // PowerShell scripts
                        string psPath = binPath.Contains(" ") ? $"\"{binPath}\"" : binPath;
                        string psArgs = string.IsNullOrWhiteSpace(arguments) ? "" : $" {arguments}";
                        binPath = $"powershell.exe -ExecutionPolicy Bypass -NoProfile -File {psPath}{psArgs}";
                        arguments = ""; // Arguments already included
                        break;
                    
                    case ".vbs":
                        // VBScript files
                        string vbsPath = binPath.Contains(" ") ? $"\"{binPath}\"" : binPath;
                        binPath = $"cscript.exe //B //NoLogo {vbsPath}";
                        // Keep arguments separate for VBScript
                        break;
                    
                    case ".py":
                        // Python scripts - requires python to be in PATH
                        string pyPath = binPath.Contains(" ") ? $"\"{binPath}\"" : binPath;
                        binPath = $"python.exe {pyPath}";
                        // Keep arguments separate for Python
                        break;
                    
                    case ".js":
                        // Node.js scripts - requires node to be in PATH
                        string jsPath = binPath.Contains(" ") ? $"\"{binPath}\"" : binPath;
                        binPath = $"node.exe {jsPath}";
                        // Keep arguments separate for Node
                        break;
                    
                    default:
                        // Regular executables (.exe, .com, etc.)
                        if (binPath.Contains(" ") && !binPath.StartsWith("\""))
                        {
                            binPath = $"\"{binPath}\"";
                        }
                        break;
                }
            }
            else if (Directory.Exists(binPath))
            {
                throw new ArgumentException("Path points to a directory, not an executable");
            }
            else
            {
                // File doesn't exist - might be a command in PATH
                // Still try to quote if it has spaces
                if (binPath.Contains(" ") && !binPath.StartsWith("\""))
                {
                    binPath = $"\"{binPath}\"";
                }
            }
            
            // Add remaining arguments if any
            if (!string.IsNullOrWhiteSpace(arguments))
            {
                binPath = $"{binPath} {arguments}";
            }
            
            return binPath;
        }
        
        private string GetStartModeString(Models.ServiceStartMode mode)
        {
            return mode switch
            {
                Models.ServiceStartMode.Automatic => "auto",
                Models.ServiceStartMode.Manual => "demand",
                Models.ServiceStartMode.Disabled => "disabled",
                Models.ServiceStartMode.AutomaticDelayed => "delayed-auto",
                _ => "demand"
            };
        }
        
        private void ConfigureFailureActions(ServiceConfiguration config)
        {
            try
            {
                // Configure service to restart on failure
                var failureArgs = $"failure \"{config.ServiceName}\" reset= 86400 actions= restart/{config.RestartDelaySeconds * 1000}/restart/{config.RestartDelaySeconds * 1000}/restart/{config.RestartDelaySeconds * 1000}";
                ExecuteScCommand(failureArgs);
            }
            catch
            {
                // Failure actions are optional, don't throw
            }
        }
        
        private (bool Success, string Output, string Error) ExecuteScCommand(string arguments)
        {
            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = "sc.exe",
                    Arguments = arguments,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                
                using var process = Process.Start(startInfo);
                string output = process.StandardOutput.ReadToEnd();
                string error = process.StandardError.ReadToEnd();
                process.WaitForExit();
                
                bool success = process.ExitCode == 0;
                return (success, output, error);
            }
            catch (Exception ex)
            {
                return (false, string.Empty, ex.Message);
            }
        }
        
        #endregion
    }
}
