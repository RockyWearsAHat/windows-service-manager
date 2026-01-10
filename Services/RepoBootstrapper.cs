using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ServiceManager.Models;

namespace ServiceManager.Services
{
    internal sealed class RepoBootstrapper
    {
        private readonly RuntimeSettingsStore _runtimeStore = new RuntimeSettingsStore();

        public async Task EnsureRepoUpToDateAsync(ServiceConfiguration config, Action<string> log, CancellationToken token)
        {
            if (config.GitMonitor == null)
                return;

            if (string.IsNullOrWhiteSpace(config.GitMonitor.LocalPath))
                return;

            var repoRoot = config.GitMonitor.LocalPath;
            var gitDir = Path.Combine(repoRoot, ".git");

            var branch = string.IsNullOrWhiteSpace(config.GitMonitor.Branch) ? "main" : config.GitMonitor.Branch;

            var runtime = _runtimeStore.Load();
            RuntimeResolver.TryAutoDetectAndFill(runtime);
            LogRuntimeSummary(runtime, log);
            try
            {
                // Best-effort persistence so future runs don't need to re-detect.
                _runtimeStore.Save(runtime);
            }
            catch
            {
                // ignore
            }

            var gitExe = RuntimeResolver.ResolveGit(runtime);
            if (string.Equals(gitExe, "git", StringComparison.OrdinalIgnoreCase) || string.Equals(gitExe, "git.exe", StringComparison.OrdinalIgnoreCase))
            {
                // If we couldn't resolve git to an existing file, still attempt to run "git" (PATH may be present).
                // We'll throw a clearer message if it fails.
            }

            // If the repo doesn't exist yet (or is not a git repo), clone it on service start.
            // This makes initial service start behave the same as update handling (ensure latest before launch).
            if (!Directory.Exists(repoRoot) || !Directory.Exists(gitDir))
            {
                var repoUrl = config.GitMonitor.RepositoryUrl;
                if (string.IsNullOrWhiteSpace(repoUrl))
                {
                    log("GitMonitor.RepositoryUrl is not set; cannot clone repository.");
                    return;
                }

                await CloneRepositoryAsync(gitExe, repoUrl, branch, repoRoot, log, token);
                return;
            }

            log("git fetch...");
            await RunGitWithSafeDirectoryRetryAsync(gitExe, "fetch origin", repoRoot, log, token);

            // Ensure we're on the right branch. If it's missing locally, create it from origin.
            try
            {
                log($"git checkout {branch}...");
                await RunGitWithSafeDirectoryRetryAsync(gitExe, $"checkout {branch}", repoRoot, log, token);
            }
            catch
            {
                log($"Branch '{branch}' missing locally. Creating from origin/{branch}...");
                await RunGitWithSafeDirectoryRetryAsync(gitExe, $"checkout -B {branch} origin/{branch}", repoRoot, log, token);
            }

            // Only do destructive reset/clean when we're actually behind.
            var remoteHash = (await RunGitCaptureWithSafeDirectoryRetryAsync(gitExe, $"rev-parse origin/{branch}", repoRoot, log, token)).Trim();
            var localHash = (await RunGitCaptureWithSafeDirectoryRetryAsync(gitExe, "rev-parse HEAD", repoRoot, log, token)).Trim();

            if (!string.IsNullOrWhiteSpace(remoteHash) && string.Equals(remoteHash, localHash, StringComparison.OrdinalIgnoreCase))
            {
                var shortSha = remoteHash.Substring(0, Math.Min(8, remoteHash.Length));
                log($"Repo already up to date at {shortSha}.");
                return;
            }

            // Deterministic update: fast-forward local branch to exactly match origin/<branch>.
            // This is intentionally destructive *within the repo folder* (resets local changes),
            // but avoids pull/merge failures and keeps services consistent.
            log($"Repo behind (local {ShortSha(localHash)} vs origin {ShortSha(remoteHash)}). Updating via reset --hard...");
            await RunGitWithSafeDirectoryRetryAsync(gitExe, $"reset --hard origin/{branch}", repoRoot, log, token);

            // Remove untracked files/dirs (keeps ignored files like typical .env if listed in .gitignore).
            // This stays scoped to the repo folder.
            await RunGitWithSafeDirectoryRetryAsync(gitExe, "clean -fd", repoRoot, log, token);
        }

        private static async Task CloneRepositoryAsync(string gitExe, string repoUrl, string branch, string repoRoot, Action<string> log, CancellationToken token)
        {
            try
            {
                var parent = Path.GetDirectoryName(repoRoot);
                if (!string.IsNullOrWhiteSpace(parent) && !Directory.Exists(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                // If directory exists but isn't a git repo, only delete if it's empty.
                if (Directory.Exists(repoRoot) && !Directory.Exists(Path.Combine(repoRoot, ".git")))
                {
                    try
                    {
                        var hasAny = Directory.EnumerateFileSystemEntries(repoRoot).Any();
                        if (hasAny)
                        {
                            log($"LocalPath exists but is not a git repo and is not empty: {repoRoot}. Skipping clone for safety.");
                            return;
                        }

                        Directory.Delete(repoRoot, true);
                    }
                    catch
                    {
                        // ignore
                    }
                }

                log($"Cloning repository '{repoUrl}' (branch {branch}) into: {repoRoot}");

                // Clone must run from the parent directory.
                var workingDir = !string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent)
                    ? parent
                    : Directory.GetCurrentDirectory();

                await RunProcessAsync(gitExe, $"clone --branch {branch} {repoUrl} \"{repoRoot}\"", workingDir, log, token);
                log("✓ Repository cloned.");
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Failed to clone repository to '{repoRoot}': {ex.Message}", ex);
            }
        }

        private static string ShortSha(string? sha)
        {
            if (string.IsNullOrWhiteSpace(sha)) return "(unknown)";
            sha = sha.Trim();
            return sha.Substring(0, Math.Min(8, sha.Length));
        }

        private static async Task<string> RunGitCaptureWithSafeDirectoryRetryAsync(string gitExe, string gitArgs, string repoRoot, Action<string> log, CancellationToken token)
        {
            var result = await RunProcessCaptureAsync(gitExe, gitArgs, repoRoot, log, token);
            if (result.ExitCode == 0)
            {
                return result.Stdout ?? string.Empty;
            }

            var combined = (result.Stdout ?? string.Empty) + "\n" + (result.Stderr ?? string.Empty);
            if (IsGitDubiousOwnershipError(combined))
            {
                var safePath = repoRoot.Replace('\\', '/');
                log($"Git reported dubious ownership. Marking as safe.directory for this account: {safePath}");

                try
                {
                    await RunProcessAsync(gitExe, $"config --global --add safe.directory \"{safePath}\"", repoRoot, log, token);
                }
                catch (Exception ex)
                {
                    log("ERR: Failed to set git safe.directory: " + ex.Message);
                }

                log("Retrying git command with per-invocation safe.directory...");
                result = await RunProcessCaptureAsync(gitExe, $"-c safe.directory=\"{safePath}\" {gitArgs}", repoRoot, log, token);
                if (result.ExitCode == 0)
                {
                    return result.Stdout ?? string.Empty;
                }
            }

            if (string.Equals(gitExe, "git", StringComparison.OrdinalIgnoreCase) || string.Equals(gitExe, "git.exe", StringComparison.OrdinalIgnoreCase))
            {
                throw new RuntimeNotFoundException(
                    "Git is required for repo bootstrap but was not found for the service account. " +
                    "Install Git system-wide or set git.exe in Runtime Settings (⚙)."
                );
            }

            throw new InvalidOperationException($"Command failed ({result.ExitCode}): {gitExe} {gitArgs}");
        }

        public async Task EnsureDependenciesAsync(ServiceConfiguration config, Action<string> log, CancellationToken token)
        {
            var runtime = _runtimeStore.Load();
            RuntimeResolver.TryAutoDetectAndFill(runtime);
            LogRuntimeSummary(runtime, log);
            try
            {
                _runtimeStore.Save(runtime);
            }
            catch
            {
                // ignore
            }

            var root = config.GitMonitor?.LocalPath;
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                root = config.WorkingDirectory;
            }

            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                return;

            // If a custom command is configured, treat it as the explicit build/deps step.
            // This enables: recommended default + user customization.
            var custom = config.GitMonitor?.PostPullCommand;
            if (!string.IsNullOrWhiteSpace(custom))
            {
                var rewritten = TryRewriteCustomCommand(custom, runtime, log);
                log($"Custom build/deps command configured. Running: {rewritten}");
                await RunProcessAsync("cmd.exe", $"/c {rewritten}", root, runtime, log, token);
                return;
            }

            // Rust (Cargo)
            var cargoToml = Path.Combine(root, "Cargo.toml");
            if (File.Exists(cargoToml))
            {
                log("Rust detected. Running: cargo build --release");
                await RunProcessAsync("cargo", "build --release", root, runtime, log, token);
                return;
            }

            // Java (Maven)
            var pomXml = Path.Combine(root, "pom.xml");
            if (File.Exists(pomXml))
            {
                log("Java (Maven) detected. Running: mvn -DskipTests package");
                await RunProcessAsync("mvn", "-DskipTests package", root, runtime, log, token);
                return;
            }

            // Java (Gradle)
            var gradlewBat = Path.Combine(root, "gradlew.bat");
            var gradlew = Path.Combine(root, "gradlew");
            var buildGradle = Path.Combine(root, "build.gradle");
            var buildGradleKts = Path.Combine(root, "build.gradle.kts");
            if (File.Exists(gradlewBat) || File.Exists(gradlew) || File.Exists(buildGradle) || File.Exists(buildGradleKts))
            {
                // Prefer wrapper if present.
                if (File.Exists(gradlewBat))
                {
                    log("Java (Gradle) detected. Running: gradlew.bat build (skip tests)");
                    await RunProcessAsync("cmd.exe", "/c gradlew.bat build -x test", root, runtime, log, token);
                }
                else if (File.Exists(gradlew))
                {
                    log("Java (Gradle) detected. Running: ./gradlew build (skip tests)");
                    await RunProcessAsync("cmd.exe", "/c gradlew build -x test", root, runtime, log, token);
                }
                else
                {
                    log("Java (Gradle) detected. Running: gradle build (skip tests)");
                    await RunProcessAsync("gradle", "build -x test", root, runtime, log, token);
                }
                return;
            }

            // C/C++ (CMake)
            var cmakeLists = Path.Combine(root, "CMakeLists.txt");
            if (File.Exists(cmakeLists))
            {
                var buildDir = Path.Combine(root, "build");
                log("C/C++ (CMake) detected. Configuring: cmake -S . -B build");
                await RunProcessAsync("cmake", "-S . -B build", root, runtime, log, token);
                log("Building: cmake --build build --config Release");
                await RunProcessAsync("cmake", "--build build --config Release", root, runtime, log, token);
                return;
            }

            // Node.js
            var packageJson = Path.Combine(root, "package.json");
            if (File.Exists(packageJson))
            {
                var lockFile = Path.Combine(root, "package-lock.json");
                var cmd = File.Exists(lockFile) ? "npm ci" : "npm install";
                var rewritten = TryRewriteCustomCommand(cmd, runtime, log);
                log($"Node detected. Running: {rewritten}");
                await RunProcessAsync("cmd.exe", $"/c {rewritten}", root, runtime, log, token);
                return;
            }

            // Python
            var requirements = Path.Combine(root, "requirements.txt");
            if (File.Exists(requirements))
            {
                var venvDir = Path.Combine(root, ".venv");
                var venvPython = Path.Combine(venvDir, "Scripts", "python.exe");

                if (!File.Exists(venvPython))
                {
                    log("Python detected. Creating venv (.venv)...");
                    await RunProcessAsync("python", "-m venv .venv", root, runtime, log, token);
                }

                log("Installing Python deps: pip install -r requirements.txt");
                await RunProcessAsync(venvPython, "-m pip install -r requirements.txt", root, runtime, log, token);
                return;
            }

            // .NET
            if (Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories).Any() ||
                Directory.EnumerateFiles(root, "*.fsproj", SearchOption.AllDirectories).Any() ||
                Directory.EnumerateFiles(root, "*.vbproj", SearchOption.AllDirectories).Any())
            {
                log(".NET project detected. Running: dotnet restore");
                await RunProcessAsync("dotnet", "restore", root, runtime, log, token);
                log("Running: dotnet build -c Release");
                await RunProcessAsync("dotnet", "build -c Release", root, runtime, log, token);
                return;
            }

            log("No recognized dependency manifest found; skipping dependency install.");
        }

        private static Task RunProcessAsync(string fileName, string arguments, string workingDir, Action<string> log, CancellationToken token)
        {
            return RunProcessAsync(fileName, arguments, workingDir, new RuntimeSettings(), log, token);
        }

        private static async Task RunProcessAsync(string fileName, string arguments, string workingDir, RuntimeSettings runtime, Action<string> log, CancellationToken token)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                WorkingDirectory = workingDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            ApplyRuntimeEnvironment(runtime, startInfo);

            using var process = new Process { StartInfo = startInfo };
            process.Start();

            var stdoutTask = Task.Run(async () =>
            {
                while (!process.StandardOutput.EndOfStream)
                {
                    var line = await process.StandardOutput.ReadLineAsync();
                    if (!string.IsNullOrWhiteSpace(line)) log(line);
                }
            }, token);

            var stderrTask = Task.Run(async () =>
            {
                while (!process.StandardError.EndOfStream)
                {
                    var line = await process.StandardError.ReadLineAsync();
                    if (!string.IsNullOrWhiteSpace(line)) log("ERR: " + line);
                }
            }, token);

            await Task.WhenAll(stdoutTask, stderrTask, process.WaitForExitAsync(token));

            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"Command failed ({process.ExitCode}): {fileName} {arguments}");
            }
        }

        private static void ApplyRuntimeEnvironment(RuntimeSettings runtime, ProcessStartInfo startInfo)
        {
            try
            {
                if (runtime == null) return;

                var existing = startInfo.Environment.ContainsKey("PATH") ? startInfo.Environment["PATH"] : Environment.GetEnvironmentVariable("PATH") ?? string.Empty;

                var preferred = new System.Collections.Generic.List<string>();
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

                var extra = (runtime.AdditionalPathEntries ?? new System.Collections.Generic.List<string>())
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .Select(p => p.Trim().Trim('"'))
                    .Where(p => Directory.Exists(p))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                // Preferred entries should come first.
                if (preferred.Count > 0)
                {
                    extra.InsertRange(0, preferred);
                }

                // Also include directories of configured runtimes (helps even if the command isn't rewritten).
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

                // De-dup (preserve first occurrence/order)
                var seen = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
                extra = extra.Where(p => seen.Add(p)).ToList();

                if (extra.Count == 0) return;

                var appended = existing;
                foreach (var p in extra.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrWhiteSpace(appended)) appended = p;
                    else if (!appended.Contains(p, StringComparison.OrdinalIgnoreCase)) appended += ";" + p;
                }

                startInfo.Environment["PATH"] = appended;
            }
            catch
            {
                // ignore
            }
        }

        private static void LogRuntimeSummary(RuntimeSettings runtime, Action<string> log)
        {
            try
            {
                if (runtime == null) return;

                static string Format(string? p)
                {
                    if (string.IsNullOrWhiteSpace(p)) return "(unset)";
                    var trimmed = p.Trim().Trim('"');
                    return File.Exists(trimmed) ? trimmed : trimmed + " (missing)";
                }

                log("Runtime settings:");
                log("  git:   " + Format(runtime.GitExePath));
                log("  node:  " + Format(runtime.NodeExePath));
                log("  npm:   " + Format(runtime.NpmCmdPath));
                log("  python:" + Format(runtime.PythonExePath));

                var extra = runtime.AdditionalPathEntries?.Count ?? 0;
                if (extra > 0) log($"  extra PATH entries: {extra}");
            }
            catch
            {
                // ignore
            }
        }

        private static async Task RunGitWithSafeDirectoryRetryAsync(string gitExe, string gitArgs, string repoRoot, Action<string> log, CancellationToken token)
        {
            var result = await RunProcessCaptureAsync(gitExe, gitArgs, repoRoot, log, token);
            if (result.ExitCode == 0)
            {
                return;
            }

            var combined = (result.Stdout ?? string.Empty) + "\n" + (result.Stderr ?? string.Empty);
            if (IsGitDubiousOwnershipError(combined))
            {
                // Git refuses to operate on a repo whose owner doesn't match the current user.
                // Services typically run as LocalSystem (SID S-1-5-18), while the repo is owned by a normal user.
                // Mark this repo as safe for the *service account* (writes to that account's global .gitconfig).
                var safePath = repoRoot.Replace('\\', '/');
                log($"Git reported dubious ownership. Marking as safe.directory for this account: {safePath}");

                // Don't fail the whole service if the safe.directory write fails; we'll retry and throw if it still fails.
                try
                {
                    await RunProcessAsync(gitExe, $"config --global --add safe.directory \"{safePath}\"", repoRoot, log, token);
                }
                catch (Exception ex)
                {
                    log("ERR: Failed to set git safe.directory: " + ex.Message);
                }

                // Most reliable: set safe.directory only for this invocation (doesn't depend on global config paths).
                log("Retrying git command with per-invocation safe.directory...");
                result = await RunProcessCaptureAsync(gitExe, $"-c safe.directory=\"{safePath}\" {gitArgs}", repoRoot, log, token);
                if (result.ExitCode == 0)
                {
                    return;
                }
            }

            // If git isn't resolvable/runable, give an actionable error.
            if (string.Equals(gitExe, "git", StringComparison.OrdinalIgnoreCase) || string.Equals(gitExe, "git.exe", StringComparison.OrdinalIgnoreCase))
            {
                throw new RuntimeNotFoundException(
                    "Git is required for repo bootstrap but was not found for the service account. " +
                    "Install Git system-wide or set git.exe in Runtime Settings (⚙)."
                );
            }

            throw new InvalidOperationException($"Command failed ({result.ExitCode}): {gitExe} {gitArgs}");
        }

        private static bool IsGitDubiousOwnershipError(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            return text.IndexOf("detected dubious ownership", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("safe.directory", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string TryRewriteCustomCommand(string command, RuntimeSettings runtime, Action<string> log)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(command)) return command;

                // Optional: inject PATH entries (useful when service PATH is minimal)
                // This is handled at process level elsewhere; keep this method purely command rewriting.

                // Common service pitfall: LocalSystem often doesn't have npm/node on PATH.
                // If we see a direct npm invocation, rewrite it to an absolute npm.cmd if possible.
                var trimmed = command.TrimStart();
                if (trimmed.StartsWith("npm ", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(trimmed, "npm", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(trimmed, "npm.cmd", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("npm.cmd ", StringComparison.OrdinalIgnoreCase))
                {
                    var npm = RuntimeResolver.ResolveNpm(runtime);
                    if (!string.IsNullOrWhiteSpace(npm) && File.Exists(npm))
                    {
                        var suffix = trimmed.Length <= 3 ? string.Empty : trimmed.Substring(3); // keep the rest after 'npm'
                        suffix = suffix.TrimStart();
                        var rewritten = string.IsNullOrWhiteSpace(suffix)
                            ? $"\"{npm}\""
                            : $"\"{npm}\" {suffix}";
                        return rewritten;
                    }

                    // Fail-fast: don't attempt to run a known-missing runtime.
                    throw new RuntimeNotFoundException(
                        "npm is required but was not found for the service account. " +
                        "Install Node.js system-wide (so npm.cmd exists under C:\\Program Files\\nodejs) " +
                        "or set npm.cmd explicitly in Runtime Settings (⚙)."
                    );
                }

                // node
                if (trimmed.StartsWith("node ", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(trimmed, "node", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(trimmed, "node.exe", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("node.exe ", StringComparison.OrdinalIgnoreCase))
                {
                    var node = RuntimeResolver.ResolveNode(runtime);
                    if (!string.IsNullOrWhiteSpace(node) && File.Exists(node))
                    {
                        var suffix = trimmed.Length <= 4 ? string.Empty : trimmed.Substring(4);
                        suffix = suffix.TrimStart();
                        return string.IsNullOrWhiteSpace(suffix) ? $"\"{node}\"" : $"\"{node}\" {suffix}";
                    }

                    throw new RuntimeNotFoundException(
                        "node is required but was not found for the service account. " +
                        "Install Node.js system-wide or set node.exe in Runtime Settings (⚙)."
                    );
                }

                // python
                if (trimmed.StartsWith("python ", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(trimmed, "python", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(trimmed, "python.exe", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("python.exe ", StringComparison.OrdinalIgnoreCase))
                {
                    var python = RuntimeResolver.ResolvePython(runtime);
                    if (!string.IsNullOrWhiteSpace(python) && File.Exists(python))
                    {
                        var suffix = trimmed.Length <= 6 ? string.Empty : trimmed.Substring(6);
                        suffix = suffix.TrimStart();
                        return string.IsNullOrWhiteSpace(suffix) ? $"\"{python}\"" : $"\"{python}\" {suffix}";
                    }

                    throw new RuntimeNotFoundException(
                        "python is required but was not found for the service account. " +
                        "Install Python system-wide or set python.exe in Runtime Settings (⚙)."
                    );
                }

                return command;
            }
            catch (RuntimeNotFoundException)
            {
                throw;
            }
            catch
            {
                return command;
            }
        }

        private static async Task<(int ExitCode, string Stdout, string Stderr)> RunProcessCaptureAsync(
            string fileName,
            string arguments,
            string workingDir,
            Action<string> log,
            CancellationToken token)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                WorkingDirectory = workingDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using var process = new Process { StartInfo = startInfo };

            var stdout = new StringBuilder();
            var stderr = new StringBuilder();

            process.Start();

            var stdoutTask = Task.Run(async () =>
            {
                while (!process.StandardOutput.EndOfStream)
                {
                    var line = await process.StandardOutput.ReadLineAsync();
                    if (line == null) continue;
                    if (!string.IsNullOrWhiteSpace(line)) log(line);
                    stdout.AppendLine(line);
                }
            }, token);

            var stderrTask = Task.Run(async () =>
            {
                while (!process.StandardError.EndOfStream)
                {
                    var line = await process.StandardError.ReadLineAsync();
                    if (line == null) continue;
                    if (!string.IsNullOrWhiteSpace(line)) log("ERR: " + line);
                    stderr.AppendLine(line);
                }
            }, token);

            await Task.WhenAll(stdoutTask, stderrTask, process.WaitForExitAsync(token));
            return (process.ExitCode, stdout.ToString(), stderr.ToString());
        }
    }
}
