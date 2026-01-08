using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ServiceManager.Models;
using System.Collections;

namespace ServiceManager.Services
{
    internal sealed class ManagedProcessService : ServiceBase
    {
        private readonly string _serviceName;
        private readonly ConfigurationManager _configurationManager;
        private CancellationTokenSource? _cts;
        private Task? _runLoop;
        private Process? _childProcess;
        private readonly object _processLock = new();

        public ManagedProcessService(string serviceName)
        {
            _serviceName = serviceName;
            ServiceName = serviceName;
            CanStop = true;
            CanPauseAndContinue = false;
            AutoLog = false;

            _configurationManager = new ConfigurationManager();
        }

        protected override void OnStart(string[] args)
        {
            ResetLogForNewRun();
            _cts = new CancellationTokenSource();
            _runLoop = Task.Run(() => RunAsync(_cts.Token));
        }

        protected override void OnStop()
        {
            try
            {
                _cts?.Cancel();
            }
            catch { }

            StopChildProcess();

            try
            {
                _runLoop?.Wait(TimeSpan.FromSeconds(10));
            }
            catch { }
        }

        private async Task RunAsync(CancellationToken token)
        {
            var config = _configurationManager.GetConfiguration(_serviceName);
            if (config == null)
            {
                AppendLog($"ERROR: No configuration found for service '{_serviceName}'.");
                try { Stop(); } catch { }
                return;
            }

            var runner = new RepoBootstrapper();

            while (!token.IsCancellationRequested)
            {
                try
                {
                    AppendLog("Starting bootstrap...");

                    await runner.EnsureRepoUpToDateAsync(config, AppendLog, token);
                    await runner.EnsureDependenciesAsync(config, AppendLog, token);

                    AppendLog("Launching target process...");
                    StartChildProcess(config);

                    var process = GetChildProcess();
                    if (process == null)
                    {
                        AppendLog("ERROR: Failed to start child process.");
                        if (!config.RestartOnFailure) break;
                    }
                    else
                    {
                        await WaitForExitAsync(process, token);
                        var exitCode = SafeGetExitCode(process);
                        AppendLog($"Target process exited with code {exitCode}.");
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (RuntimeNotFoundException ex)
                {
                    AppendLog("RUNTIME MISSING: " + ex.Message);
                    AppendLog("Stopping service because required runtime is not available.");
                    try { Stop(); } catch { }
                    break;
                }
                catch (Exception ex)
                {
                    AppendLog($"ERROR: {ex.GetType().Name}: {ex.Message}");
                }
                finally
                {
                    StopChildProcess();
                }

                if (!config.RestartOnFailure || token.IsCancellationRequested)
                {
                    break;
                }

                var delaySeconds = Math.Max(1, config.RestartDelaySeconds);
                AppendLog($"Restarting in {delaySeconds}s...");
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(delaySeconds), token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }

            AppendLog("Service loop ended.");
        }

        private static int SafeGetExitCode(Process process)
        {
            try
            {
                return process.HasExited ? process.ExitCode : -1;
            }
            catch
            {
                return -1;
            }
        }

        private static Task WaitForExitAsync(Process process, CancellationToken token)
        {
            try
            {
                return process.WaitForExitAsync(token);
            }
            catch
            {
                // Fallback for older runtimes (shouldn't be needed on .NET 6)
                return Task.Run(() =>
                {
                    while (!token.IsCancellationRequested)
                    {
                        try
                        {
                            if (process.HasExited) return;
                        }
                        catch { return; }
                        Thread.Sleep(250);
                    }
                }, token);
            }
        }

        private void StartChildProcess(ServiceConfiguration config)
        {
            StopChildProcess();

            var workingDir = ResolveWorkingDirectory(config);
            var startInfo = new ProcessStartInfo
            {
                FileName = config.ExecutablePath,
                Arguments = config.Arguments ?? string.Empty,
                WorkingDirectory = workingDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            foreach (KeyValuePair<string, string> kvp in config.EnvironmentVariables ?? new Dictionary<string, string>())
            {
                startInfo.Environment[kvp.Key] = kvp.Value;
            }

            // Apply runtime PATH (node/npm/git etc) for the *target process*.
            // This is required for wrappers like run-bot.bat that validate 'node' on PATH.
            try
            {
                var store = new RuntimeSettingsStore();
                var runtime = store.Load();
                RuntimeResolver.TryAutoDetectAndFill(runtime);
                ApplyRuntimeEnvironment(runtime, startInfo);
            }
            catch
            {
                // ignore
            }

            // Some CLIs behave better with explicit UTF-8 output.
            try
            {
                startInfo.Environment["DOTNET_SYSTEM_CONSOLE_ALLOW_ANSI_COLOR_REDIRECTION"] = "1";
            }
            catch { }

            var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) AppendLog(e.Data); };
            process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) AppendLog("ERR: " + e.Data); };

            if (!process.Start())
            {
                AppendLog("ERROR: Process.Start returned false.");
                process.Dispose();
                return;
            }

            try { process.BeginOutputReadLine(); } catch { }
            try { process.BeginErrorReadLine(); } catch { }

            lock (_processLock)
            {
                _childProcess = process;
            }

            AppendLog($"Started: {startInfo.FileName} {startInfo.Arguments}");
            AppendLog($"WorkingDirectory: {startInfo.WorkingDirectory}");
        }

        private static void ApplyRuntimeEnvironment(RuntimeSettings runtime, ProcessStartInfo startInfo)
        {
            if (runtime == null) return;

            string existing;
            try
            {
                existing = startInfo.Environment.ContainsKey("PATH")
                    ? startInfo.Environment["PATH"]
                    : Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            }
            catch
            {
                existing = string.Empty;
            }

            var preferred = new List<string>();
            var extra = new List<string>();

            // Preferred toolchain selections should come first on PATH.
            try
            {
                if (runtime.PreferredToolchainExePaths != null)
                {
                    foreach (var kvp in runtime.PreferredToolchainExePaths)
                    {
                        var exe = (kvp.Value ?? string.Empty).Trim().Trim('"');
                        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe)) continue;
                        var dir = Path.GetDirectoryName(exe);
                        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir)) preferred.Add(dir);
                    }
                }
            }
            catch { }

            try
            {
                if (runtime.AdditionalPathEntries != null)
                {
                    foreach (var p in runtime.AdditionalPathEntries)
                    {
                        var trimmed = (p ?? string.Empty).Trim().Trim('"');
                        if (string.IsNullOrWhiteSpace(trimmed)) continue;
                        if (Directory.Exists(trimmed)) extra.Add(trimmed);
                    }
                }
            }
            catch { }

            foreach (var path in new[] { runtime.GitExePath, runtime.NodeExePath, runtime.NpmCmdPath, runtime.PythonExePath })
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(path)) continue;
                    var dir = Path.GetDirectoryName(path.Trim().Trim('"'));
                    if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                    {
                        extra.Add(dir);
                    }
                }
                catch { }
            }

            // Prepend preferred directories so selected versions win.
            try
            {
                if (preferred.Count > 0)
                {
                    extra.InsertRange(0, preferred);
                }
            }
            catch { }

            // De-dup (preserve first occurrence/order)
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            extra = extra
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Where(p => seen.Add(p))
                .ToList();

            if (extra.Count == 0) return;

            var updated = existing;
            foreach (var p in extra)
            {
                if (string.IsNullOrWhiteSpace(updated))
                {
                    updated = p;
                }
                else if (!updated.Contains(p, StringComparison.OrdinalIgnoreCase))
                {
                    updated += ";" + p;
                }
            }

            startInfo.Environment["PATH"] = updated;
        }

        private Process? GetChildProcess()
        {
            lock (_processLock)
            {
                return _childProcess;
            }
        }

        private void StopChildProcess()
        {
            Process? process;
            lock (_processLock)
            {
                process = _childProcess;
                _childProcess = null;
            }

            if (process == null)
                return;

            try
            {
                if (!process.HasExited)
                {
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
            }
            catch { }
            finally
            {
                try { process.Dispose(); } catch { }
            }
        }

        private static string ResolveWorkingDirectory(ServiceConfiguration config)
        {
            if (!string.IsNullOrWhiteSpace(config.WorkingDirectory) && Directory.Exists(config.WorkingDirectory))
            {
                return config.WorkingDirectory;
            }

            if (config.GitMonitor != null && !string.IsNullOrWhiteSpace(config.GitMonitor.LocalPath) && Directory.Exists(config.GitMonitor.LocalPath))
            {
                return config.GitMonitor.LocalPath;
            }

            return AppDomain.CurrentDomain.BaseDirectory;
        }

        private void AppendLog(string message)
        {
            try
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ServiceManager", "logs");
                Directory.CreateDirectory(dir);
                var logPath = Path.Combine(dir, $"{_serviceName}.log");
                var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}";
                File.AppendAllText(logPath, line + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // ignore
            }
        }

        private void ResetLogForNewRun()
        {
            try
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ServiceManager", "logs");
                Directory.CreateDirectory(dir);
                var logPath = Path.Combine(dir, $"{_serviceName}.log");
                File.WriteAllText(logPath, string.Empty, Encoding.UTF8);
            }
            catch
            {
                // ignore
            }
        }
    }
}
