using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Text;
using System.Threading.Tasks;
using System.Threading;
using Microsoft.Win32;
using System.Management;
using ServiceManager.Models;
using ServiceManager.Utils;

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
                    "Failed to enumerate Windows services.", 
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
            if (!ElevationHelper.IsRunningAsAdministrator())
            {
                var elevated = ElevationHelper.RunElevatedInstallService(config);
                if (!elevated.Success)
                {
                    throw new Exception(string.IsNullOrWhiteSpace(elevated.Error) ? elevated.Output : elevated.Error);
                }

                return true;
            }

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
                    {
                        if (IsServiceMarkedForDeletion(config.ServiceName))
                        {
                            throw new InvalidOperationException(
                                $"Service '{config.ServiceName}' was recently deleted but is still being removed by Windows (marked for deletion). " +
                                "Wait a few seconds and try again. If it persists, reboot Windows to complete the deletion.");
                        }

                        throw new InvalidOperationException($"Service '{config.ServiceName}' already exists");
                    }
                    
                    // Deploy the service host binaries into ProgramData and install the service to run in host mode.
                    // The host reads the real executable/args from our saved configuration and runs it as a child process.
                    var hostExe = ServiceHostDeployer.EnsureHostDeployed();

                    // Install the service to run our service host mode.
                    // We run the host via dotnet + ServiceManager.dll so the service doesn't depend on launching a WinExe
                    // apphost directly (and so the binPath is stable across deployments).
                    var hostDir = Path.GetDirectoryName(hostExe) ?? throw new Exception("Failed to resolve host directory.");
                    var hostDll = Path.Combine(hostDir, "ServiceManager.dll");

                    string binPath;
                    if (File.Exists(hostDll))
                    {
                        var dotnetExe = ResolveDotnetExePath();
                        // sc.exe is extremely sensitive to quoting. Canonical pattern:
                        //   binPath= "\"<dotnet>\" \"<dll>\" --service \"Name\""
                        // which stores as: "<dotnet>" "<dll>" --service "Name"
                        binPath = $"\\\"{dotnetExe}\\\" \\\"{hostDll}\\\" --service \\\"{config.ServiceName}\\\"";
                    }
                    else
                    {
                        // Fallback (should be rare): run the host exe directly.
                        binPath = $"\\\"{hostExe}\\\" --service \\\"{config.ServiceName}\\\"";
                    }
                    
                    // Create service using sc.exe
                    var createArgs = new StringBuilder();
                    createArgs.Append($"create \"{config.ServiceName}\" ");
                    createArgs.Append($"binPath= \"{binPath}\" ");
                    createArgs.Append($"start= {GetStartModeString(config.StartMode)} ");
                    
                    if (!string.IsNullOrWhiteSpace(config.DisplayName))
                        createArgs.Append($"DisplayName= \"{config.DisplayName}\" ");
                    
                    var result = ExecuteScCommand(createArgs.ToString());
                    if (!result.Success)
                    {
                        if (IsMarkedForDeletionText(result.Output) || IsMarkedForDeletionText(result.Error))
                        {
                            throw new InvalidOperationException(
                                $"Service '{config.ServiceName}' was recently deleted but is still being removed by Windows (marked for deletion). " +
                                "Wait a few seconds and try again. If it persists, reboot Windows to complete the deletion.");
                        }

                        throw new Exception($"Failed to create service: {result.Error}");
                    }
                    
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

                    // Start immediately after install (unless explicitly disabled).
                    // If the UI is non-admin, the install already happens via an elevated helper process,
                    // so this start occurs with the required privileges.
                    if (config.StartMode != Models.ServiceStartMode.Disabled)
                    {
                        try
                        {
                            StartServiceAsync(config.ServiceName).GetAwaiter().GetResult();
                        }
                        catch
                        {
                            // Service may still be initializing/registered; don't fail the install.
                        }
                    }
                    
                    return true;
                }
                catch (Exception ex)
                {
                    throw new Exception($"Failed to install service: {ex.Message}", ex);
                }
            });
        }

        private static string ResolveDotnetExePath()
        {
            try
            {
                // Prefer DOTNET_ROOT when set.
                var dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
                if (!string.IsNullOrWhiteSpace(dotnetRoot))
                {
                    var candidate = Path.Combine(dotnetRoot.Trim().Trim('"'), "dotnet.exe");
                    if (File.Exists(candidate))
                        return candidate;
                }

                // Registry install location (more reliable than PATH for services).
                try
                {
                    var regX64 = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\dotnet\Setup\InstalledVersions\x64", "InstallLocation", null) as string;
                    if (!string.IsNullOrWhiteSpace(regX64))
                    {
                        var candidate = Path.Combine(regX64.Trim().Trim('"'), "dotnet.exe");
                        if (File.Exists(candidate)) return candidate;
                    }

                    var regX86 = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\dotnet\Setup\InstalledVersions\x86", "InstallLocation", null) as string;
                    if (!string.IsNullOrWhiteSpace(regX86))
                    {
                        var candidate = Path.Combine(regX86.Trim().Trim('"'), "dotnet.exe");
                        if (File.Exists(candidate)) return candidate;
                    }
                }
                catch
                {
                    // ignore registry lookup failures
                }

                // Common install locations.
                var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                var pfx86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

                var candidate1 = Path.Combine(pf, "dotnet", "dotnet.exe");
                if (File.Exists(candidate1)) return candidate1;

                if (!string.IsNullOrWhiteSpace(pfx86))
                {
                    var candidate2 = Path.Combine(pfx86, "dotnet", "dotnet.exe");
                    if (File.Exists(candidate2)) return candidate2;
                }

                // Try resolving via where.exe (works when dotnet is on PATH for the installing user).
                var fromWhere = TryResolveFromWhere("dotnet");
                if (!string.IsNullOrWhiteSpace(fromWhere))
                    return fromWhere;

                // Last resort: rely on PATH.
                return "dotnet";
            }
            catch
            {
                return "dotnet";
            }
        }

        private static string? TryResolveFromWhere(string command)
        {
            try
            {
                using var p = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = "where.exe",
                        Arguments = command,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true
                    }
                };

                p.Start();
                var output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(3000);

                var first = (output ?? string.Empty)
                    .Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(l => l.Trim())
                    .FirstOrDefault();

                return string.IsNullOrWhiteSpace(first) ? null : first;
            }
            catch
            {
                return null;
            }
        }
        
        /// <summary>
        /// Uninstall a Windows service
        /// </summary>
        public async Task<bool> UninstallServiceAsync(string serviceName)
        {
            if (!ElevationHelper.IsRunningAsAdministrator())
            {
                var elevated = ElevationHelper.RunElevatedUninstallService(serviceName);
                if (!elevated.Success)
                {
                    throw new Exception(string.IsNullOrWhiteSpace(elevated.Error) ? elevated.Output : elevated.Error);
                }

                return true;
            }

            return await Task.Run(() =>
            {
                try
                {
                    ServiceConfiguration? configSnapshot = null;
                    try { configSnapshot = _configManager.GetConfiguration(serviceName); } catch { }

                    // If the service is already gone (e.g., removed externally), still clean up our persisted
                    // configuration and attempt to release any file locks held by orphaned processes.
                    if (!ServiceExists(serviceName))
                    {
                        try
                        {
                            var lockPath = ResolveLikelyLockPath(configSnapshot);
                            if (!string.IsNullOrWhiteSpace(lockPath) && Directory.Exists(lockPath))
                            {
                                TryKillProcessesReferencingPath(lockPath);
                            }
                        }
                        catch
                        {
                            // best effort
                        }

                        _configManager.RemoveConfiguration(serviceName);
                        return true;
                    }

                    // Capture the service PID up-front. If stop/delete fails, a stuck service host can keep
                    // the repo/working directory locked and prevent cleanup/reinstall.
                    int? servicePid = TryGetServiceProcessId(serviceName);

                    // Stop service if running (may require elevation)
                    try
                    {
                        var service = new ServiceController(serviceName);
                        if (service.Status != ServiceControllerStatus.Stopped)
                        {
                            // Prefer the existing stop logic (which will fall back to sc.exe + elevation).
                            StopServiceAsync(serviceName).GetAwaiter().GetResult();
                        }
                    }
                    catch
                    {
                        // If we can't query/stop via ServiceController, try sc.exe stop anyway.
                        ExecuteScCommand($"stop \"{serviceName}\"");
                    }

                    // If the service is still running, force-kill it (and its child processes).
                    // This avoids orphaned processes holding file locks after uninstall.
                    try
                    {
                        var status = GetServiceStatus(serviceName);
                        if (status != ServiceControllerStatus.Stopped)
                        {
                            servicePid ??= TryGetServiceProcessId(serviceName);
                            if (servicePid.HasValue)
                            {
                                TryKillProcessTree(servicePid.Value);
                            }
                        }
                    }
                    catch
                    {
                        // best effort
                    }

                    // Extra cleanup: kill any processes still referencing the service repo/working directory.
                    // This is what typically causes "folder is in use" even when Services.msc shows Stopped.
                    try
                    {
                        var lockPath = ResolveLikelyLockPath(configSnapshot);
                        if (!string.IsNullOrWhiteSpace(lockPath) && Directory.Exists(lockPath))
                        {
                            TryKillProcessesReferencingPath(lockPath);
                        }
                    }
                    catch
                    {
                        // best effort
                    }
                    
                    // Delete service using sc.exe
                    var result = ExecuteScCommand($"delete \"{serviceName}\"");
                    if (!result.Success)
                        throw new Exception($"Failed to delete service: {result.Error}");

                    // sc.exe can return success while the service is still present/marked for deletion.
                    // Wait a bit so immediate re-creates don't trip over the pending removal.
                    var deleted = WaitForServiceDeletion(serviceName, timeout: TimeSpan.FromSeconds(60));
                    if (!deleted)
                    {
                        var msg = IsServiceMarkedForDeletion(serviceName)
                            ? $"Service '{serviceName}' is marked for deletion and Windows hasn't finished removing it yet. " +
                              "Wait a bit and try again; if it persists, reboot Windows."
                            : $"Windows hasn't finished deleting service '{serviceName}' yet. Wait a bit and try again.";

                        throw new Exception(msg);
                    }
                    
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

        private static string? ResolveLikelyLockPath(ServiceConfiguration? config)
        {
            try
            {
                if (config == null) return null;

                if (!string.IsNullOrWhiteSpace(config.WorkingDirectory))
                    return config.WorkingDirectory;

                if (config.GitMonitor != null && !string.IsNullOrWhiteSpace(config.GitMonitor.LocalPath))
                    return config.GitMonitor.LocalPath;

                if (!string.IsNullOrWhiteSpace(config.ExecutablePath) && File.Exists(config.ExecutablePath))
                    return Path.GetDirectoryName(config.ExecutablePath);

                return null;
            }
            catch
            {
                return null;
            }
        }

        private void TryKillProcessesReferencingPath(string path)
        {
            try
            {
                var normalized = Path.GetFullPath(path)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    .ToLowerInvariant();

                using var searcher = new ManagementObjectSearcher(
                    "SELECT ProcessId, ExecutablePath, CommandLine FROM Win32_Process");

                foreach (ManagementObject mo in searcher.Get())
                {
                    try
                    {
                        var pidObj = mo["ProcessId"];
                        if (pidObj == null) continue;
                        var pid = Convert.ToInt32(pidObj);

                        var exePath = (mo["ExecutablePath"] as string) ?? string.Empty;
                        var cmdLine = (mo["CommandLine"] as string) ?? string.Empty;

                        var haystack = (exePath + "\n" + cmdLine).ToLowerInvariant();
                        if (haystack.Contains(normalized))
                        {
                            TryKillProcessTree(pid);
                        }
                    }
                    catch
                    {
                        // ignore per-process errors
                    }
                }
            }
            catch
            {
                // ignore
            }
        }

        private int? TryGetServiceProcessId(string serviceName)
        {
            try
            {
                var q = ExecuteScCommand($"queryex \"{serviceName}\"");
                var text = (q.Output ?? string.Empty) + "\n" + (q.Error ?? string.Empty);

                // Typical output contains a line like: "PID                : 1234"
                foreach (var line in text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var trimmed = line.Trim();
                    if (!trimmed.StartsWith("PID", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var idx = trimmed.IndexOf(':');
                    if (idx < 0 || idx + 1 >= trimmed.Length)
                        continue;

                    var pidText = trimmed.Substring(idx + 1).Trim();
                    if (int.TryParse(pidText, out var pid) && pid > 0)
                        return pid;
                }

                return null;
            }
            catch
            {
                return null;
            }
        }

        private void TryKillProcessTree(int pid)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                try
                {
                    if (process.HasExited) return;
                }
                catch
                {
                    // Can't determine; still try to kill.
                }

                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    try { process.Kill(); } catch { }
                }

                try { process.WaitForExit(5000); } catch { }
            }
            catch
            {
                // ignore
            }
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
                    // Starting/stopping services typically requires elevation. If we're not elevated,
                    // use the dedicated elevated-sc helper so the user gets a UAC prompt.
                    if (!ElevationHelper.IsRunningAsAdministrator())
                    {
                        // Single UAC prompt: deploy host + start.
                        var elevated = ElevationHelper.RunElevatedStartService(serviceName);
                        if (!elevated.Success)
                        {
                            throw new Exception(string.IsNullOrWhiteSpace(elevated.Error) ? elevated.Output : elevated.Error);
                        }

                        // Best-effort wait for status to reflect running.
                        var deadline = DateTime.UtcNow.AddSeconds(30);
                        while (DateTime.UtcNow < deadline)
                        {
                            var status = GetServiceStatus(serviceName);
                            if (status == ServiceControllerStatus.Running)
                                break;
                            Task.Delay(500).Wait();
                        }

                        var finalStatus = GetServiceStatus(serviceName);
                        if (finalStatus != ServiceControllerStatus.Running)
                        {
                            throw new Exception($"Service did not reach Running state (current: {finalStatus}).");
                        }

                        // Guard against immediate crash/Stop (common when service-host fails fast).
                        Task.Delay(2000).Wait();
                        var stable = GetServiceStatus(serviceName);
                        if (stable != ServiceControllerStatus.Running)
                        {
                            throw new Exception($"Service started but did not stay running (current: {stable}). Check logs in C:\\ProgramData\\ServiceManager\\logs.");
                        }

                        return true;
                    }

                    // If we are elevated, refresh the host before starting.
                    try
                    {
                        ServiceHostDeployer.EnsureHostDeployed();
                    }
                    catch
                    {
                        // Best effort; starting the service may still succeed if host is already valid.
                    }

                    try
                    {
                        var service = new ServiceController(serviceName);

                        if (service.Status == ServiceControllerStatus.Running)
                            return true;

                        if (service.Status == ServiceControllerStatus.Stopped)
                        {
                            service.Start();
                            service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));

                            Task.Delay(2000).Wait();
                            var stable = GetServiceStatus(serviceName);
                            if (stable != ServiceControllerStatus.Running)
                            {
                                throw new Exception($"Service started but did not stay running (current: {stable}). Check logs in C:\\ProgramData\\ServiceManager\\logs.");
                            }

                            return true;
                        }

                        throw new InvalidOperationException($"Cannot start service in {service.Status} state");
                    }
                    catch (Exception)
                    {
                        // If starting via ServiceController fails (common without admin), try sc.exe.
                        var sc = ExecuteScCommand($"start \"{serviceName}\"");
                        if (!sc.Success)
                        {
                            throw new Exception(string.IsNullOrWhiteSpace(sc.Error) ? sc.Output : sc.Error);
                        }

                        // Best-effort wait for status to reflect running.
                        var deadline = DateTime.UtcNow.AddSeconds(30);
                        while (DateTime.UtcNow < deadline)
                        {
                            var status = GetServiceStatus(serviceName);
                            if (status == ServiceControllerStatus.Running)
                                break;
                            Task.Delay(500).Wait();
                        }

                        var finalStatus = GetServiceStatus(serviceName);
                        if (finalStatus != ServiceControllerStatus.Running)
                        {
                            throw new Exception($"Service did not reach Running state (current: {finalStatus}).");
                        }

                        Task.Delay(2000).Wait();
                        var stable = GetServiceStatus(serviceName);
                        if (stable != ServiceControllerStatus.Running)
                        {
                            throw new Exception($"Service started but did not stay running (current: {stable}). Check logs in C:\\ProgramData\\ServiceManager\\logs.");
                        }

                        return true;
                    }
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
                    // Stopping services typically requires elevation. If we're not elevated,
                    // use the dedicated elevated-sc helper so the user gets a UAC prompt.
                    if (!ElevationHelper.IsRunningAsAdministrator())
                    {
                        var elevated = ElevationHelper.RunElevatedScCommand($"stop \"{serviceName}\"");
                        if (!elevated.Success)
                        {
                            throw new Exception(string.IsNullOrWhiteSpace(elevated.Error) ? elevated.Output : elevated.Error);
                        }

                        var deadline = DateTime.UtcNow.AddSeconds(30);
                        while (DateTime.UtcNow < deadline)
                        {
                            var status = GetServiceStatus(serviceName);
                            if (status == ServiceControllerStatus.Stopped)
                                return true;
                            Task.Delay(500).Wait();
                        }

                        // If it's still not stopped, attempt to force-kill the service process.
                        try
                        {
                            var pid = TryGetServiceProcessId(serviceName);
                            if (pid.HasValue)
                            {
                                TryKillProcessTree(pid.Value);
                            }
                        }
                        catch
                        {
                            // best effort
                        }

                        var killDeadline = DateTime.UtcNow.AddSeconds(10);
                        while (DateTime.UtcNow < killDeadline)
                        {
                            var status = GetServiceStatus(serviceName);
                            if (status == ServiceControllerStatus.Stopped)
                                return true;
                            Task.Delay(500).Wait();
                        }

                        throw new Exception("Service did not reach Stopped state.");
                    }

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
                    catch (Exception)
                    {
                        var sc = ExecuteScCommand($"stop \"{serviceName}\"");
                        if (!sc.Success)
                        {
                            throw new Exception(string.IsNullOrWhiteSpace(sc.Error) ? sc.Output : sc.Error);
                        }

                        var deadline = DateTime.UtcNow.AddSeconds(30);
                        while (DateTime.UtcNow < deadline)
                        {
                            var status = GetServiceStatus(serviceName);
                            if (status == ServiceControllerStatus.Stopped)
                                return true;
                            Task.Delay(500).Wait();
                        }

                        // If it's still not stopped, attempt to force-kill the service process.
                        try
                        {
                            var pid = TryGetServiceProcessId(serviceName);
                            if (pid.HasValue)
                            {
                                TryKillProcessTree(pid.Value);
                            }
                        }
                        catch
                        {
                            // best effort
                        }

                        var killDeadline = DateTime.UtcNow.AddSeconds(10);
                        while (DateTime.UtcNow < killDeadline)
                        {
                            var status = GetServiceStatus(serviceName);
                            if (status == ServiceControllerStatus.Stopped)
                                return true;
                            Task.Delay(500).Wait();
                        }

                        throw new Exception("Service did not reach Stopped state.");
                    }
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
            // Brief pause between stop and start, plus final verification.
            await Task.Delay(500);

            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                var status = GetServiceStatus(serviceName);
                if (status == ServiceControllerStatus.Stopped)
                    break;
                await Task.Delay(250);
            }

            var finalStatus = GetServiceStatus(serviceName);
            if (finalStatus != ServiceControllerStatus.Stopped)
            {
                throw new Exception($"Service did not fully stop before restart (current: {finalStatus}).");
            }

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
                // When running elevated (install/uninstall), prefer sc.exe to avoid stale caches.
                if (ElevationHelper.IsRunningAsAdministrator())
                {
                    var q = ExecuteScCommand($"query \"{serviceName}\"");
                    if (!q.Success)
                    {
                        // sc.exe returns non-zero when service doesn't exist.
                        return false;
                    }

                    return true;
                }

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
            if (config == null) throw new ArgumentNullException(nameof(config));

            string binPath = (config.ExecutablePath ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(binPath))
            {
                throw new ArgumentException("ExecutablePath is required.");
            }

            string arguments = config.Arguments ?? string.Empty;
            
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
                if (success)
                {
                    return (true, output, error);
                }

                // If we're not admin and SC reports access denied, retry via UAC prompt.
                if (!ElevationHelper.IsRunningAsAdministrator() &&
                    (ElevationHelper.IsAccessDenied(output) || ElevationHelper.IsAccessDenied(error) || process.ExitCode == 5))
                {
                    return ElevationHelper.RunElevatedScCommand(arguments);
                }

                return (false, output, error);
            }
            catch (Exception ex)
            {
                return (false, string.Empty, ex.Message);
            }
        }

        private bool IsServiceMarkedForDeletion(string serviceName)
        {
            try
            {
                // Query often returns:
                // - exit code 1072 / message "marked for deletion"
                // - or output/error containing "MARKED FOR DELETE" / "marked for deletion"
                var q = ExecuteScCommand($"query \"{serviceName}\"");
                return IsMarkedForDeletionText(q.Output) || IsMarkedForDeletionText(q.Error);
            }
            catch
            {
                return false;
            }
        }

        private bool WaitForServiceDeletion(string serviceName, TimeSpan timeout)
        {
            try
            {
                var deadline = DateTime.UtcNow.Add(timeout);
                while (DateTime.UtcNow < deadline)
                {
                    if (!ServiceExists(serviceName))
                    {
                        return true;
                    }

                    // If it's marked for deletion, still wait, but don't spin too fast.
                    Thread.Sleep(500);
                }

                return !ServiceExists(serviceName);
            }
            catch
            {
                return false;
            }
        }

        private static bool IsMarkedForDeletionText(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            return text.IndexOf("marked for deletion", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("marked for delete", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("OpenService FAILED 1072", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("FAILED 1072", StringComparison.OrdinalIgnoreCase) >= 0;
        }
        
        #endregion
    }
}
