using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Security.Principal;
using System.Text;
using ServiceManager.Models;

namespace ServiceManager.Utils
{
    internal static class ElevationHelper
    {
        internal sealed class ElevatedCommandResult
        {
            public bool Success { get; set; }
            public string Output { get; set; } = string.Empty;
            public string Error { get; set; } = string.Empty;
        }

        public static bool IsRunningAsAdministrator()
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                var principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        public static bool IsAccessDenied(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            return text.IndexOf("access is denied", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("ERROR_ACCESS_DENIED", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("OpenService FAILED 5", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("FAILED 5", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static (bool Success, string Output, string Error) RunElevatedScCommand(string scArguments)
        {
            var resultPath = Path.Combine(Path.GetTempPath(), $"ServiceManager_sc_{Guid.NewGuid():N}.json");
            try
            {
                var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(scArguments ?? string.Empty));

                var exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    return (false, string.Empty, "Cannot determine current executable path for elevation.");
                }

                var startInfo = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = $"--elevated-sc --result \"{resultPath}\" --payload \"{payload}\"",
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                };

                using var proc = Process.Start(startInfo);
                if (proc == null)
                {
                    return (false, string.Empty, "Failed to start elevated process.");
                }

                proc.WaitForExit();

                if (!File.Exists(resultPath))
                {
                    // If the user cancels UAC, we may never get a result file.
                    return (false, string.Empty, "Elevation did not produce a result.");
                }

                var json = File.ReadAllText(resultPath);
                var result = JsonSerializer.Deserialize<ElevatedCommandResult>(json) ?? new ElevatedCommandResult
                {
                    Success = false,
                    Error = "Failed to parse elevated result."
                };

                return (result.Success, result.Output ?? string.Empty, result.Error ?? string.Empty);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                // ERROR_CANCELLED: The operation was canceled by the user.
                return (false, string.Empty, "Administrator elevation was cancelled.");
            }
            catch (Exception ex)
            {
                return (false, string.Empty, ex.Message);
            }
            finally
            {
                try
                {
                    if (File.Exists(resultPath)) File.Delete(resultPath);
                }
                catch
                {
                    // ignore
                }
            }
        }

        public static (bool Success, string Output, string Error) RunElevatedInstallService(ServiceConfiguration config)
        {
            try
            {
                var json = JsonSerializer.Serialize(config);
                var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
                return RunElevatedOperation("--elevated-install-service", payload);
            }
            catch (Exception ex)
            {
                return (false, string.Empty, ex.Message);
            }
        }

        public static (bool Success, string Output, string Error) RunElevatedUninstallService(string serviceName)
        {
            try
            {
                var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(serviceName ?? string.Empty));
                return RunElevatedOperation("--elevated-uninstall-service", payload);
            }
            catch (Exception ex)
            {
                return (false, string.Empty, ex.Message);
            }
        }

        public static (bool Success, string Output, string Error) RunElevatedDeployHost()
        {
            try
            {
                // No payload needed for this operation.
                return RunElevatedOperation("--elevated-deploy-host", string.Empty);
            }
            catch (Exception ex)
            {
                return (false, string.Empty, ex.Message);
            }
        }

        public static (bool Success, string Output, string Error) RunElevatedSaveRuntimes(RuntimeSettings settings)
        {
            try
            {
                var json = JsonSerializer.Serialize(settings);
                var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
                return RunElevatedOperation("--elevated-save-runtimes", payload);
            }
            catch (Exception ex)
            {
                return (false, string.Empty, ex.Message);
            }
        }

        public static (bool Success, string Output, string Error) RunElevatedStartService(string serviceName)
        {
            try
            {
                var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(serviceName ?? string.Empty));
                return RunElevatedOperation("--elevated-start-service", payload);
            }
            catch (Exception ex)
            {
                return (false, string.Empty, ex.Message);
            }
        }

        private static (bool Success, string Output, string Error) RunElevatedOperation(string modeFlag, string payloadBase64)
        {
            var resultPath = Path.Combine(Path.GetTempPath(), $"ServiceManager_op_{Guid.NewGuid():N}.json");
            try
            {
                var exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    return (false, string.Empty, "Cannot determine current executable path for elevation.");
                }

                var startInfo = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = $"{modeFlag} --result \"{resultPath}\" --payload \"{payloadBase64}\"",
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                };

                using var proc = Process.Start(startInfo);
                if (proc == null)
                {
                    return (false, string.Empty, "Failed to start elevated process.");
                }

                proc.WaitForExit();

                if (!File.Exists(resultPath))
                {
                    return (false, string.Empty, "Elevation did not produce a result.");
                }

                var resultJson = File.ReadAllText(resultPath);
                var result = JsonSerializer.Deserialize<ElevatedCommandResult>(resultJson) ?? new ElevatedCommandResult
                {
                    Success = false,
                    Error = "Failed to parse elevated result."
                };

                return (result.Success, result.Output ?? string.Empty, result.Error ?? string.Empty);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                return (false, string.Empty, "Administrator elevation was cancelled.");
            }
            catch (Exception ex)
            {
                return (false, string.Empty, ex.Message);
            }
            finally
            {
                try
                {
                    if (File.Exists(resultPath)) File.Delete(resultPath);
                }
                catch
                {
                    // ignore
                }
            }
        }
    }
}
