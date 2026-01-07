using ServiceManager.Forms;
using ServiceManager.Services;
using ServiceManager.Utils;
using System.ServiceProcess;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ServiceManager.Models;

namespace ServiceManager;

static class Program
{
    /// <summary>
    ///  The main entry point for the application.
    /// </summary>
    [STAThread]
    static void Main(string[] args)
    {
        // Elevated helper modes (UAC prompt happens in the parent process).
        // Important: only invoke these handlers when their flags are present.
        // This avoids loading helper-only dependencies during Windows Service startup.
        if (args != null && args.Length > 0)
        {
            if (args.Any(a => string.Equals(a, "--elevated-sc", StringComparison.OrdinalIgnoreCase)))
            {
                TryRunElevatedScMode(args);
                return;
            }

            if (args.Any(a => string.Equals(a, "--elevated-deploy-host", StringComparison.OrdinalIgnoreCase)))
            {
                TryRunElevatedDeployHostMode(args);
                return;
            }

            if (args.Any(a => string.Equals(a, "--elevated-install-service", StringComparison.OrdinalIgnoreCase)))
            {
                TryRunElevatedInstallServiceMode(args);
                return;
            }

            if (args.Any(a => string.Equals(a, "--elevated-uninstall-service", StringComparison.OrdinalIgnoreCase)))
            {
                TryRunElevatedUninstallServiceMode(args);
                return;
            }

            if (args.Any(a => string.Equals(a, "--elevated-save-runtimes", StringComparison.OrdinalIgnoreCase)))
            {
                TryRunElevatedSaveRuntimesMode(args);
                return;
            }

            if (args.Any(a => string.Equals(a, "--elevated-start-service", StringComparison.OrdinalIgnoreCase)))
            {
                TryRunElevatedStartServiceMode(args);
                return;
            }
        }

        // Service host mode (used by sc.exe installed services)
        var serviceName = TryGetServiceName(args);
        if (!string.IsNullOrWhiteSpace(serviceName))
        {
            try
            {
                try
                {
                    var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ServiceManager", "logs");
                    Directory.CreateDirectory(dir);
                    var logPath = Path.Combine(dir, "_service-host.log");
                    var cmdLine = Environment.CommandLine;
                    var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] Service host starting for '{serviceName}'. CommandLine: {cmdLine}";
                    // Start fresh each time the service-host process starts.
                    File.WriteAllText(logPath, line + Environment.NewLine, Encoding.UTF8);
                }
                catch
                {
                    // ignore
                }

                ServiceBase.Run(new ManagedProcessService(serviceName));
            }
            catch (Exception ex)
            {
                // Avoid throwing unhandled exceptions in service mode, but do log.
                try
                {
                    var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ServiceManager", "logs");
                    Directory.CreateDirectory(dir);
                    var logPath = Path.Combine(dir, "_service-host.log");
                    var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] Service host failed for '{serviceName}': {ex.GetType().Name}: {ex.Message}{Environment.NewLine}{ex.StackTrace}";
                    File.AppendAllText(logPath, line + Environment.NewLine, Encoding.UTF8);
                }
                catch
                {
                    // ignore
                }
            }
            return;
        }

        // Load application settings from .env file and environment variables
        AppSettings.Load();

        // To customize application configuration such as set high DPI settings or default font,
        // see https://aka.ms/applicationconfiguration.
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }    

    private static bool TryRunElevatedScMode(string[] args)
    {
        try
        {
            if (args == null || args.Length == 0) return false;

            // Args:
            // --elevated-sc --result "<path>" --payload "<base64(scArgs)>"
            if (!args.Any(a => string.Equals(a, "--elevated-sc", StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            string? resultPath = null;
            string? payload = null;

            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--result", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    resultPath = args[i + 1].Trim('"');
                }
                if (string.Equals(args[i], "--payload", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    payload = args[i + 1].Trim('"');
                }
            }

            if (string.IsNullOrWhiteSpace(resultPath))
            {
                return true; // can't report anywhere; just exit
            }

            var result = new ElevationHelper.ElevatedCommandResult();

            try
            {
                var scArgs = string.Empty;
                if (!string.IsNullOrWhiteSpace(payload))
                {
                    scArgs = Encoding.UTF8.GetString(Convert.FromBase64String(payload));
                }

                var startInfo = new ProcessStartInfo
                {
                    FileName = "sc.exe",
                    Arguments = scArgs,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var process = Process.Start(startInfo);
                if (process == null)
                {
                    result.Success = false;
                    result.Error = "Failed to start sc.exe.";
                }
                else
                {
                    var output = process.StandardOutput.ReadToEnd();
                    var error = process.StandardError.ReadToEnd();
                    process.WaitForExit();

                    result.Success = process.ExitCode == 0;
                    result.Output = output ?? string.Empty;
                    result.Error = error ?? string.Empty;
                }
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Error = ex.Message;
            }

            try
            {
                var json = JsonSerializer.Serialize(result);
                File.WriteAllText(resultPath, json);
            }
            catch
            {
                // ignore
            }

            Environment.ExitCode = result.Success ? 0 : 1;
            return true;
        }
        catch
        {
            // Never crash in elevated helper mode.
            return true;
        }
    }

    private static bool TryRunElevatedInstallServiceMode(string[] args)
    {
        return TryRunElevatedServiceOperationMode(
            args,
            "--elevated-install-service",
            payload =>
            {
                var json = Encoding.UTF8.GetString(Convert.FromBase64String(payload ?? string.Empty));
                var config = JsonSerializer.Deserialize<ServiceConfiguration>(json);
                if (config == null) throw new Exception("Invalid install payload.");

                var mgr = new WindowsServiceManager();
                mgr.InstallServiceAsync(config).GetAwaiter().GetResult();
                return "Service installed.";
            });
    }

    private static bool TryRunElevatedUninstallServiceMode(string[] args)
    {
        return TryRunElevatedServiceOperationMode(
            args,
            "--elevated-uninstall-service",
            payload =>
            {
                var serviceName = Encoding.UTF8.GetString(Convert.FromBase64String(payload ?? string.Empty)).Trim();
                if (string.IsNullOrWhiteSpace(serviceName)) throw new Exception("Invalid uninstall payload.");

                var mgr = new WindowsServiceManager();
                mgr.UninstallServiceAsync(serviceName).GetAwaiter().GetResult();
                return "Service uninstalled.";
            });
    }

    private static bool TryRunElevatedDeployHostMode(string[] args)
    {
        return TryRunElevatedServiceOperationMode(
            args,
            "--elevated-deploy-host",
            _ =>
            {
                ServiceHostDeployer.EnsureHostDeployed();
                return "Service host deployed.";
            });
    }

    private static bool TryRunElevatedSaveRuntimesMode(string[] args)
    {
        return TryRunElevatedServiceOperationMode(
            args,
            "--elevated-save-runtimes",
            payload =>
            {
                var json = Encoding.UTF8.GetString(Convert.FromBase64String(payload ?? string.Empty));
                var settings = JsonSerializer.Deserialize<RuntimeSettings>(json);
                if (settings == null) throw new Exception("Invalid runtime settings payload.");

                var store = new RuntimeSettingsStore();
                store.Save(settings);
                return "Runtime settings saved.";
            });
    }

    private static bool TryRunElevatedStartServiceMode(string[] args)
    {
        return TryRunElevatedServiceOperationMode(
            args,
            "--elevated-start-service",
            payload =>
            {
                var serviceName = Encoding.UTF8.GetString(Convert.FromBase64String(payload ?? string.Empty)).Trim();
                if (string.IsNullOrWhiteSpace(serviceName)) throw new Exception("Invalid service name payload.");

                // Ensure host is deployed before start.
                ServiceHostDeployer.EnsureHostDeployed();

                var startInfo = new ProcessStartInfo
                {
                    FileName = "sc.exe",
                    Arguments = $"start \"{serviceName}\"",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var process = Process.Start(startInfo);
                if (process == null)
                {
                    throw new Exception("Failed to start sc.exe.");
                }

                var output = process.StandardOutput.ReadToEnd();
                var error = process.StandardError.ReadToEnd();
                process.WaitForExit();

                if (process.ExitCode != 0)
                {
                    var msg = string.IsNullOrWhiteSpace(error) ? output : error;
                    throw new Exception(string.IsNullOrWhiteSpace(msg) ? $"sc.exe start failed ({process.ExitCode})." : msg);
                }

                return output;
            });
    }

    private static bool TryRunElevatedServiceOperationMode(string[] args, string modeFlag, Func<string?, string> run)
    {
        try
        {
            if (args == null || args.Length == 0) return false;
            if (!args.Any(a => string.Equals(a, modeFlag, StringComparison.OrdinalIgnoreCase))) return false;

            string? resultPath = null;
            string? payload = null;

            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--result", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    resultPath = args[i + 1].Trim('"');
                }
                if (string.Equals(args[i], "--payload", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    payload = args[i + 1].Trim('"');
                }
            }

            if (string.IsNullOrWhiteSpace(resultPath))
            {
                return true;
            }

            var result = new ElevationHelper.ElevatedCommandResult();
            try
            {
                result.Output = run(payload);
                result.Success = true;
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Error = ex.Message;
            }

            try
            {
                var json = JsonSerializer.Serialize(result);
                File.WriteAllText(resultPath, json);
            }
            catch
            {
                // ignore
            }

            Environment.ExitCode = result.Success ? 0 : 1;
            return true;
        }
        catch
        {
            return true;
        }
    }

    private static string? TryGetServiceName(string[] args)
    {
        if (args == null || args.Length == 0) return null;

        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (string.Equals(a, "--service", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(a, "--serviceName", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(a, "--service-name", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Length)
                {
                    var name = args[i + 1]?.Trim('"', ' ');
                    return string.IsNullOrWhiteSpace(name) ? null : name;
                }
            }
        }

        return null;
    }
}