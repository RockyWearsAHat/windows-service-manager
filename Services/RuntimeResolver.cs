using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using ServiceManager.Models;

namespace ServiceManager.Services
{
    internal static class RuntimeResolver
    {
        internal sealed record ToolchainCandidate(string Key, string DisplayName, string ExePath, string Version);

        private static readonly object _cacheLock = new();

        private static readonly ConcurrentDictionary<string, string?> _exeVersionCache = new(StringComparer.OrdinalIgnoreCase);

        private static string? _cachedGit;
        private static string? _cachedNode;
        private static string? _cachedNpm;
        private static string? _cachedPython;

        private static string? _cachedDotNetDir;
        private static string? _cachedJavaBinDir;
        private static string? _cachedGoBinDir;
        private static string? _cachedCargoBinDir;
        private static string? _cachedCMakeBinDir;
        private static string? _cachedMavenBinDir;
        private static string? _cachedGradleBinDir;

        private static string? _cachedPhpBinDir;
        private static string? _cachedRubyBinDir;
        private static string? _cachedPerlBinDir;
        private static string? _cachedRBinDir;
        private static string? _cachedJuliaBinDir;
        private static string? _cachedDenoBinDir;
        private static string? _cachedBunBinDir;
        private static string? _cachedFlutterBinDir;
        private static string? _cachedDartSdkBinDir;

        private static string? _cachedClangBinDir;
        private static string? _cachedGccBinDir;
        private static string? _cachedMsvcBinDir;
        private static string? _cachedVsInstallPath;

        public static bool TryAutoDetectAndFill(RuntimeSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            var changed = false;

            changed |= FillIfMissing(settings.GitExePath, DetectGit, v => settings.GitExePath = v);
            changed |= FillIfMissing(settings.NodeExePath, DetectNode, v => settings.NodeExePath = v);
            // Prefer npm that ships with the selected node version.
            if (string.IsNullOrWhiteSpace(settings.NpmCmdPath) || !File.Exists(settings.NpmCmdPath))
            {
                try
                {
                    var node = (settings.NodeExePath ?? string.Empty).Trim().Trim('"');
                    if (!string.IsNullOrWhiteSpace(node) && File.Exists(node))
                    {
                        var nodeDir = Path.GetDirectoryName(node);
                        if (!string.IsNullOrWhiteSpace(nodeDir))
                        {
                            var npmFromNode = Path.Combine(nodeDir, "npm.cmd");
                            if (File.Exists(npmFromNode))
                            {
                                settings.NpmCmdPath = npmFromNode;
                                changed = true;
                            }
                        }
                    }
                }
                catch { }
            }

            changed |= FillIfMissing(settings.NpmCmdPath, DetectNpm, v => settings.NpmCmdPath = v);
            changed |= FillIfMissing(settings.PythonExePath, DetectPython, v => settings.PythonExePath = v);

            // Seed extra PATH entries for common toolchains used by RepoBootstrapper.
            // These are directories (not executables) and are safe to append.
            changed |= AddPathEntryIfMissing(settings, DetectDotNetDir());
            changed |= AddPathEntryIfMissing(settings, DetectJavaBinDir());
            changed |= AddPathEntryIfMissing(settings, DetectGoBinDir());
            changed |= AddPathEntryIfMissing(settings, DetectCargoBinDir());
            changed |= AddPathEntryIfMissing(settings, DetectCMakeBinDir());
            changed |= AddPathEntryIfMissing(settings, DetectMavenBinDir());
            changed |= AddPathEntryIfMissing(settings, DetectGradleBinDir());

            // Additional common runtimes (best-effort, mostly for PATH injection)
            changed |= AddPathEntryIfMissing(settings, DetectPhpBinDir());
            changed |= AddPathEntryIfMissing(settings, DetectRubyBinDir());
            changed |= AddPathEntryIfMissing(settings, DetectPerlBinDir());
            changed |= AddPathEntryIfMissing(settings, DetectRBinDir());
            changed |= AddPathEntryIfMissing(settings, DetectJuliaBinDir());
            changed |= AddPathEntryIfMissing(settings, DetectDenoBinDir());
            changed |= AddPathEntryIfMissing(settings, DetectBunBinDir());
            changed |= AddPathEntryIfMissing(settings, DetectFlutterBinDir());
            changed |= AddPathEntryIfMissing(settings, DetectDartSdkBinDir());

            // Compilers / native toolchains (best-effort)
            changed |= AddPathEntryIfMissing(settings, DetectClangBinDir());
            changed |= AddPathEntryIfMissing(settings, DetectGccBinDir());
            changed |= AddPathEntryIfMissing(settings, DetectMsvcBinDir());

            return changed;
        }

        public static Dictionary<string, List<ToolchainCandidate>> DetectToolchainCandidates()
        {
            var result = new Dictionary<string, List<ToolchainCandidate>>(StringComparer.OrdinalIgnoreCase);

            AddCandidates(result, "git", "Git", ExpandCandidatesSmart("git", DetectCandidatesFromWhereAndConfig("git.exe", "git"), new[] { "git.exe" }));

            var nodeCandidates = ExpandCandidatesSmart("node", DetectNodeCandidates(), new[] { "node.exe" });
            AddCandidates(result, "node", "Node.js", nodeCandidates);

            // npm is coupled to Node on Windows (npm.cmd is usually in the same directory as node.exe).
            // Prefer showing npm candidates that match the discovered Node versions.
            var npmCandidates = new List<ToolchainCandidate>();
            try
            {
                foreach (var nodeExe in nodeCandidates)
                {
                    var p = (nodeExe ?? string.Empty).Trim().Trim('"');
                    if (string.IsNullOrWhiteSpace(p) || !File.Exists(p)) continue;
                    var nodeDir = Path.GetDirectoryName(p);
                    if (string.IsNullOrWhiteSpace(nodeDir) || !Directory.Exists(nodeDir)) continue;
                    var npm = Path.Combine(nodeDir, "npm.cmd");
                    if (!File.Exists(npm)) continue;

                    var nodeVer = TryGetExeVersion(p) ?? "";
                    npmCandidates.Add(new ToolchainCandidate("npm", "npm", npm, nodeVer));
                }
            }
            catch { }

            if (npmCandidates.Count == 0)
            {
                AddCandidates(result, "npm", "npm", ExpandCandidatesSmart("npm", DetectCandidatesFromWhereAndConfig("npm.cmd", "npm"), new[] { "npm.cmd" }));
            }
            else
            {
                result["npm"] = npmCandidates
                    .GroupBy(c => c.ExePath, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First())
                    .OrderByDescending(c => c.Version, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(c => c.ExePath, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            AddCandidates(result, "python", "Python", ExpandCandidatesSmart("python", DetectPythonCandidates(), new[] { "python.exe" }));
            AddCandidates(result, "dotnet", ".NET SDK (dotnet)", ExpandCandidatesSmart("dotnet", DetectCandidatesFromWhereAndConfig("dotnet.exe", "dotnet"), new[] { "dotnet.exe" }));
            AddCandidates(result, "java", "Java (java)", ExpandCandidatesSmart("java", DetectJavaCandidates(), new[] { "java.exe" }));
            AddCandidates(result, "go", "Go (go)", ExpandCandidatesSmart("go", DetectCandidatesFromWhereAndConfig("go.exe", "go"), new[] { "go.exe" }));
            AddCandidates(result, "rustc", "Rust (rustc)", ExpandCandidatesSmart("rustc", DetectRustCandidates(), new[] { "rustc.exe" }));
            AddCandidates(result, "php", "PHP (php)", ExpandCandidatesSmart("php", DetectCandidatesFromWhereAndConfig("php.exe", "php"), new[] { "php.exe" }));
            AddCandidates(result, "ruby", "Ruby (ruby)", ExpandCandidatesSmart("ruby", DetectCandidatesFromWhereAndConfig("ruby.exe", "ruby"), new[] { "ruby.exe" }));
            AddCandidates(result, "perl", "Perl (perl)", ExpandCandidatesSmart("perl", DetectCandidatesFromWhereAndConfig("perl.exe", "perl"), new[] { "perl.exe" }));
            AddCandidates(result, "r", "R (R)", ExpandCandidatesSmart("r", DetectRCandidates(), new[] { "R.exe", "Rscript.exe" }));
            AddCandidates(result, "julia", "Julia (julia)", ExpandCandidatesSmart("julia", DetectJuliaCandidates(), new[] { "julia.exe" }));
            AddCandidates(result, "deno", "Deno (deno)", ExpandCandidatesSmart("deno", DetectCandidatesFromWhereAndConfig("deno.exe", "deno"), new[] { "deno.exe" }));
            AddCandidates(result, "bun", "Bun (bun)", ExpandCandidatesSmart("bun", DetectCandidatesFromWhereAndConfig("bun.exe", "bun"), new[] { "bun.exe" }));
            AddCandidates(result, "flutter", "Flutter (flutter)", ExpandCandidatesSmart("flutter", DetectFlutterCandidates(), new[] { "flutter.bat", "flutter.exe" }));
            AddCandidates(result, "dart", "Dart (dart)", ExpandCandidatesSmart("dart", DetectDartCandidates(), new[] { "dart.exe" }));
            AddCandidates(result, "cmake", "CMake (cmake)", ExpandCandidatesSmart("cmake", DetectCandidatesFromWhereAndKnownPaths("cmake.exe", "cmake", new[]
            {
                @"C:\\Program Files\\CMake\\bin\\cmake.exe"
            }), new[] { "cmake.exe" }));

            AddCandidates(result, "msvc-cl", "MSVC (cl)", ExpandCandidatesSmart("msvc-cl", DetectMsvcClCandidates(), new[] { "cl.exe" }, upLevels: 2, maxDepth: 4));
            AddCandidates(result, "clang", "Clang (clang)", ExpandCandidatesSmart("clang", DetectCandidatesFromWhereAndKnownPaths("clang.exe", "clang", new[]
            {
                @"C:\\Program Files\\LLVM\\bin\\clang.exe"
            }), new[] { "clang.exe" }));
            AddCandidates(result, "gcc", "GCC (gcc)", ExpandCandidatesSmart("gcc", DetectCandidatesFromWhereAndKnownPaths("gcc.exe", "gcc", new[]
            {
                @"C:\\msys64\\mingw64\\bin\\gcc.exe",
                @"C:\\msys64\\ucrt64\\bin\\gcc.exe",
                @"C:\\msys64\\mingw32\\bin\\gcc.exe"
            }), new[] { "gcc.exe" }, upLevels: 2, maxDepth: 4));

            return result;
        }

        internal static List<string> ExpandCandidatesSmart(
            string toolchainKey,
            IEnumerable<string> initialCandidates,
            IReadOnlyList<string> targetExeNames,
            int upLevels = 3,
            int maxDepth = 5,
            int maxRoots = 64,
            int maxResults = 250)
        {
            var normalizedInitial = (initialCandidates ?? Array.Empty<string>())
                .Select(p => (p ?? string.Empty).Trim().Trim('"'))
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var roots = CollectScanRootsFromCandidates(normalizedInitial, upLevels)
                .Take(maxRoots)
                .ToList();

            if (roots.Count == 0) return normalizedInitial;

            var found = SmartScanForExecutables(roots, targetExeNames, maxDepth, maxResults);

            return normalizedInitial
                .Concat(found)
                .Select(p => (p ?? string.Empty).Trim().Trim('"'))
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static List<string> CollectScanRootsFromCandidates(IEnumerable<string> exePaths, int upLevels)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var roots = new List<string>();

            foreach (var exe in exePaths ?? Array.Empty<string>())
            {
                string? dir = null;
                try
                {
                    var p = (exe ?? string.Empty).Trim().Trim('"');
                    if (string.IsNullOrWhiteSpace(p) || !File.Exists(p)) continue;
                    dir = Path.GetDirectoryName(p);
                }
                catch { dir = null; }

                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;

                // Always include the immediate directory.
                if (seen.Add(dir) && !IsTooBroadRoot(dir)) roots.Add(dir);

                var current = dir;
                for (var i = 0; i < upLevels; i++)
                {
                    try
                    {
                        var parent = Directory.GetParent(current)?.FullName;
                        if (string.IsNullOrWhiteSpace(parent) || !Directory.Exists(parent)) break;
                        if (IsTooBroadRoot(parent)) break;
                        current = parent;
                        if (seen.Add(current)) roots.Add(current);
                    }
                    catch { break; }
                }
            }

            return roots;
        }

        private static bool IsTooBroadRoot(string directory)
        {
            try
            {
                var dir = (directory ?? string.Empty).Trim().Trim('"');
                if (string.IsNullOrWhiteSpace(dir)) return true;

                // Drive root (e.g., C:\)
                var root = Path.GetPathRoot(dir);
                if (!string.IsNullOrWhiteSpace(root) && string.Equals(NormalizeDir(dir), NormalizeDir(root), StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                if (!string.IsNullOrWhiteSpace(windows) && IsSameOrParent(dir, windows)) return true;

                var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                if (!string.IsNullOrWhiteSpace(pf) && string.Equals(NormalizeDir(dir), NormalizeDir(pf), StringComparison.OrdinalIgnoreCase)) return true;

                var pfx86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                if (!string.IsNullOrWhiteSpace(pfx86) && string.Equals(NormalizeDir(dir), NormalizeDir(pfx86), StringComparison.OrdinalIgnoreCase)) return true;

                // Avoid scanning AppData roots broadly; subfolders are fine.
                var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                if (!string.IsNullOrWhiteSpace(appData) && string.Equals(NormalizeDir(dir), NormalizeDir(appData), StringComparison.OrdinalIgnoreCase)) return true;

                var lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(lad) && string.Equals(NormalizeDir(dir), NormalizeDir(lad), StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch
            {
                return true;
            }

            return false;
        }

        private static string NormalizeDir(string path)
        {
            return (path ?? string.Empty).Trim().Trim('"').TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private static bool IsSameOrParent(string candidate, string parent)
        {
            try
            {
                var c = NormalizeDir(candidate);
                var p = NormalizeDir(parent);
                if (string.Equals(c, p, StringComparison.OrdinalIgnoreCase)) return true;
                return c.StartsWith(p + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private static List<string> SmartScanForExecutables(
            IReadOnlyList<string> roots,
            IReadOnlyList<string> exeNames,
            int maxDepth,
            int maxResults)
        {
            var results = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

            var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                ".git", ".svn", ".hg",
                "node_modules",
                "__pycache__",
                "venv", ".venv",
                "packages",
                "Logs", "log", "logs"
            };

            Parallel.ForEach(
                roots.Where(r => !string.IsNullOrWhiteSpace(r)).Distinct(StringComparer.OrdinalIgnoreCase),
                new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount) },
                (root, state) =>
                {
                    if (results.Count >= maxResults) { state.Stop(); return; }
                    try
                    {
                        ScanRootBfs(root, exeNames, excluded, maxDepth, results, maxResults, state);
                    }
                    catch
                    {
                        // ignore
                    }
                });

            return results.Keys.ToList();
        }

        private static void ScanRootBfs(
            string root,
            IReadOnlyList<string> exeNames,
            HashSet<string> excludedDirNames,
            int maxDepth,
            ConcurrentDictionary<string, byte> results,
            int maxResults,
            ParallelLoopState loopState)
        {
            var queue = new Queue<(string Dir, int Depth)>();
            queue.Enqueue((root, 0));

            while (queue.Count > 0)
            {
                if (loopState.IsStopped || results.Count >= maxResults) return;

                var (dir, depth) = queue.Dequeue();
                if (string.IsNullOrWhiteSpace(dir)) continue;

                try
                {
                    var name = Path.GetFileName(NormalizeDir(dir));
                    if (!string.IsNullOrWhiteSpace(name) && excludedDirNames.Contains(name))
                    {
                        continue;
                    }
                }
                catch { }

                // Check direct candidates in this directory.
                foreach (var exeName in exeNames ?? Array.Empty<string>())
                {
                    if (results.Count >= maxResults) return;
                    try
                    {
                        var candidate = Path.Combine(dir, exeName);
                        if (File.Exists(candidate)) results.TryAdd(candidate, 0);
                    }
                    catch { }
                }

                if (depth >= maxDepth) continue;

                // Enqueue subdirectories
                try
                {
                    foreach (var sub in Directory.EnumerateDirectories(dir))
                    {
                        if (results.Count >= maxResults) return;
                        queue.Enqueue((sub, depth + 1));
                    }
                }
                catch
                {
                    // ignore access issues
                }
            }
        }

        private static List<string> DetectRCandidates()
        {
            var list = new List<string>();
            list.AddRange(DetectCandidatesFromWhereAndConfig("R.exe", "R"));
            list.AddRange(DetectCandidatesFromWhereAndConfig("Rscript.exe", "Rscript"));

            // Common installs: C:\Program Files\R\R-<ver>\bin\R.exe
            try
            {
                foreach (var baseDir in new[]
                {
                    @"C:\\Program Files\\R",
                    @"C:\\Program Files (x86)\\R"
                })
                {
                    if (!Directory.Exists(baseDir)) continue;
                    foreach (var dir in Directory.EnumerateDirectories(baseDir, "R-*"))
                    {
                        list.Add(Path.Combine(dir, "bin", "R.exe"));
                    }
                }
            }
            catch { }

            return list;
        }

        private static List<string> DetectJuliaCandidates()
        {
            var list = new List<string>();
            list.AddRange(DetectCandidatesFromWhereAndConfig("julia.exe", "julia"));

            try
            {
                foreach (var pf in new[]
                {
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
                })
                {
                    if (string.IsNullOrWhiteSpace(pf) || !Directory.Exists(pf)) continue;
                    foreach (var dir in Directory.EnumerateDirectories(pf, "Julia*"))
                    {
                        list.Add(Path.Combine(dir, "bin", "julia.exe"));
                    }
                }
            }
            catch { }

            try
            {
                var lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(lad))
                {
                    var programs = Path.Combine(lad, "Programs");
                    if (Directory.Exists(programs))
                    {
                        foreach (var dir in Directory.EnumerateDirectories(programs, "Julia*"))
                        {
                            list.Add(Path.Combine(dir, "bin", "julia.exe"));
                        }
                    }
                }
            }
            catch { }

            return list;
        }

        private static List<string> DetectFlutterCandidates()
        {
            var list = new List<string>();
            list.AddRange(DetectCandidatesFromWhereAndConfig("flutter.bat", "flutter"));

            try
            {
                var flutterHome = Environment.GetEnvironmentVariable("FLUTTER_HOME") ?? Environment.GetEnvironmentVariable("FLUTTER_ROOT");
                flutterHome = (flutterHome ?? string.Empty).Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(flutterHome))
                {
                    list.Add(Path.Combine(flutterHome, "bin", "flutter.bat"));
                }
            }
            catch { }

            // Common dev checkout
            list.Add(@"C:\\src\\flutter\\bin\\flutter.bat");
            return list;
        }

        private static List<string> DetectDartCandidates()
        {
            var list = new List<string>();
            list.AddRange(DetectCandidatesFromWhereAndConfig("dart.exe", "dart"));

            // If Flutter is present, Dart SDK usually lives under flutter\bin\cache\dart-sdk\bin\dart.exe
            try
            {
                var flutter = DetectFlutterBinDir();
                if (!string.IsNullOrWhiteSpace(flutter) && Directory.Exists(flutter))
                {
                    var flutterRoot = Directory.GetParent(flutter)?.FullName;
                    if (!string.IsNullOrWhiteSpace(flutterRoot))
                    {
                        list.Add(Path.Combine(flutterRoot, "bin", "cache", "dart-sdk", "bin", "dart.exe"));
                    }
                }
            }
            catch { }

            return list;
        }

        private static List<string> DetectNodeCandidates()
        {
            var list = new List<string>();

            list.AddRange(DetectCandidatesFromWhereAndConfig("node.exe", "node"));

            // nvm-windows environment variables (most reliable for multi-version installs)
            try
            {
                var nvmHome = (Environment.GetEnvironmentVariable("NVM_HOME") ?? string.Empty).Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(nvmHome))
                {
                    list.AddRange(EnumerateNodeFromNvmWindowsRoot(nvmHome));

                    // settings.txt under the actual NVM_HOME may define a different root.
                    var settingsTxt = Path.Combine(nvmHome, "settings.txt");
                    var configuredRoot = TryReadNvmSetting(settingsTxt, "root");
                    if (!string.IsNullOrWhiteSpace(configuredRoot))
                    {
                        list.AddRange(EnumerateNodeFromNvmWindowsRoot(configuredRoot));
                    }
                }

                var nvmSymlink = (Environment.GetEnvironmentVariable("NVM_SYMLINK") ?? string.Empty).Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(nvmSymlink))
                {
                    list.Add(Path.Combine(nvmSymlink, "node.exe"));
                }
            }
            catch { }

            // Common system/user installs
            try
            {
                var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                if (!string.IsNullOrWhiteSpace(pf))
                {
                    list.Add(Path.Combine(pf, "nodejs", "node.exe"));
                }
            }
            catch { }

            try
            {
                var lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(lad))
                {
                    list.Add(Path.Combine(lad, "Programs", "nodejs", "node.exe"));
                }
            }
            catch { }

            // nvm-windows: %APPDATA%\nvm\versions\node\vX.Y.Z\node.exe
            try
            {
                var appdata = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                if (!string.IsNullOrWhiteSpace(appdata))
                {
                    // Newer nvm-windows layout
                    var nvmVersions = Path.Combine(appdata, "nvm", "versions", "node");
                    list.AddRange(EnumerateNodeFromNvmContainer(nvmVersions));

                    // Older/common layout: %APPDATA%\\nvm\\vX.Y.Z\\node.exe or custom root from settings.txt
                    var nvmDefaultRoot = Path.Combine(appdata, "nvm");
                    list.AddRange(EnumerateNodeFromNvmWindowsRoot(nvmDefaultRoot));

                    var settingsTxt = Path.Combine(nvmDefaultRoot, "settings.txt");
                    var configuredRoot = TryReadNvmSetting(settingsTxt, "root");
                    if (!string.IsNullOrWhiteSpace(configuredRoot))
                    {
                        list.AddRange(EnumerateNodeFromNvmWindowsRoot(configuredRoot));
                    }
                }
            }
            catch { }

            // nvm.exe location (often lives in the NVM root) + common roots
            try
            {
                foreach (var nvmExe in TryResolveAllFromWhere("nvm.exe"))
                {
                    var p = (nvmExe ?? string.Empty).Trim().Trim('"');
                    if (string.IsNullOrWhiteSpace(p) || !File.Exists(p)) continue;
                    var dir = Path.GetDirectoryName(p);
                    if (!string.IsNullOrWhiteSpace(dir))
                    {
                        list.AddRange(EnumerateNodeFromNvmWindowsRoot(dir));
                        var settingsTxt = Path.Combine(dir, "settings.txt");
                        var configuredRoot = TryReadNvmSetting(settingsTxt, "root");
                        if (!string.IsNullOrWhiteSpace(configuredRoot))
                        {
                            list.AddRange(EnumerateNodeFromNvmWindowsRoot(configuredRoot));
                        }
                    }
                }

                // Common nvm-windows roots if env vars are not present.
                list.AddRange(EnumerateNodeFromNvmWindowsRoot(@"C:\\nvm"));
                list.AddRange(EnumerateNodeFromNvmWindowsRoot(@"C:\\Program Files\\nvm"));
                list.AddRange(EnumerateNodeFromNvmWindowsRoot(@"C:\\ProgramData\\nvm"));
            }
            catch { }

            // Volta: %LOCALAPPDATA%\Volta\tools\image\node\<version>\bin\node.exe
            try
            {
                var lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(lad))
                {
                    var voltaRoot = Path.Combine(lad, "Volta", "tools", "image", "node");
                    if (Directory.Exists(voltaRoot))
                    {
                        foreach (var vdir in Directory.EnumerateDirectories(voltaRoot))
                        {
                            list.Add(Path.Combine(vdir, "bin", "node.exe"));
                            list.Add(Path.Combine(vdir, "bin", "node"));
                        }
                    }
                }
            }
            catch { }

            // fnm (fast node manager): %LOCALAPPDATA%\fnm\node-versions\<version>\installation\bin\node.exe
            try
            {
                var lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(lad))
                {
                    var fnmRoot = Path.Combine(lad, "fnm", "node-versions");
                    if (Directory.Exists(fnmRoot))
                    {
                        foreach (var vdir in Directory.EnumerateDirectories(fnmRoot))
                        {
                            list.Add(Path.Combine(vdir, "installation", "bin", "node.exe"));
                            // Some installs use "node.exe" directly under installation
                            list.Add(Path.Combine(vdir, "installation", "node.exe"));
                        }
                    }
                }
            }
            catch { }

            return list;
        }

        private static List<string> EnumerateNodeFromNvmContainer(string nvmContainer)
        {
            var list = new List<string>();
            try
            {
                if (string.IsNullOrWhiteSpace(nvmContainer) || !Directory.Exists(nvmContainer)) return list;

                foreach (var vdir in Directory.EnumerateDirectories(nvmContainer))
                {
                    var name = Path.GetFileName(vdir) ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    if (!(name.StartsWith("v", StringComparison.OrdinalIgnoreCase) || char.IsDigit(name[0]))) continue;
                    list.Add(Path.Combine(vdir, "node.exe"));
                }
            }
            catch { }
            return list;
        }

        private static List<string> EnumerateNodeFromNvmWindowsRoot(string nvmRoot)
        {
            var list = new List<string>();
            try
            {
                if (string.IsNullOrWhiteSpace(nvmRoot) || !Directory.Exists(nvmRoot)) return list;

                // Version dirs directly under root
                foreach (var vdir in Directory.EnumerateDirectories(nvmRoot))
                {
                    var name = Path.GetFileName(vdir) ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    // Avoid scanning non-version folders.
                    if (name.Equals("settings.txt", StringComparison.OrdinalIgnoreCase)) continue;
                    if (name.Equals("nodejs", StringComparison.OrdinalIgnoreCase)) continue;
                    if (name.Equals("versions", StringComparison.OrdinalIgnoreCase)) continue;

                    if (!(name.StartsWith("v", StringComparison.OrdinalIgnoreCase) || char.IsDigit(name[0]))) continue;
                    list.Add(Path.Combine(vdir, "node.exe"));
                }

                // Also support versions\\node\\vX.Y.Z layout if present.
                list.AddRange(EnumerateNodeFromNvmContainer(Path.Combine(nvmRoot, "versions", "node")));
            }
            catch { }

            return list;
        }

        private static string? TryReadNvmSetting(string settingsTxtPath, string key)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(settingsTxtPath) || !File.Exists(settingsTxtPath)) return null;
                var lines = File.ReadAllLines(settingsTxtPath);
                foreach (var line in lines)
                {
                    var trimmed = (line ?? string.Empty).Trim();
                    if (string.IsNullOrWhiteSpace(trimmed)) continue;
                    if (trimmed.StartsWith("#")) continue;

                    var idx = trimmed.IndexOf(':');
                    if (idx <= 0) continue;
                    var k = trimmed.Substring(0, idx).Trim();
                    if (!k.Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
                    var value = trimmed[(idx + 1)..].Trim().Trim('"');
                    return string.IsNullOrWhiteSpace(value) ? null : value;
                }
            }
            catch
            {
                // ignore
            }

            return null;
        }

        private static void AddCandidates(Dictionary<string, List<ToolchainCandidate>> dict, string key, string displayName, IEnumerable<string> exePaths)
        {
            dict[key] = BuildCandidateList(key, displayName, exePaths);
        }

        internal static List<ToolchainCandidate> BuildCandidateList(string key, string displayName, IEnumerable<string> exePaths)
        {
            var list = new List<ToolchainCandidate>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var exe in exePaths ?? Array.Empty<string>())
            {
                var p = (exe ?? string.Empty).Trim().Trim('"');
                if (string.IsNullOrWhiteSpace(p)) continue;
                if (!File.Exists(p)) continue;

                // Skip Windows Store alias stubs (commonly shows "Python was not found..." and is not a real interpreter).
                if (key.Equals("python", StringComparison.OrdinalIgnoreCase) && IsWindowsAppsAliasStub(p, "python.exe", "python3.exe"))
                {
                    continue;
                }

                if (!seen.Add(p)) continue;

                var ver = TryGetExeVersion(p) ?? "";
                list.Add(new ToolchainCandidate(key, displayName, p, ver));
            }

            if (list.Count == 0) return new List<ToolchainCandidate>();

            // Reduce noisy duplicates: keep only one path per (exe name + version) when version is available.
            // This collapses cases like Git where multiple shims/locations exist but the version is identical.
            var deduped = list
                .GroupBy(c =>
                {
                    var exeName = string.Empty;
                    try { exeName = Path.GetFileName(c.ExePath) ?? string.Empty; } catch { exeName = string.Empty; }
                    var v = (c.Version ?? string.Empty).Trim();
                    if (string.IsNullOrWhiteSpace(v)) v = "__noversion__" + c.ExePath; // fall back to path-uniqueness
                    return (Exe: exeName, Version: v);
                })
                .Select(g => g.OrderByDescending(c => ScoreCandidatePath(key, c.ExePath)).ThenBy(c => c.ExePath, StringComparer.OrdinalIgnoreCase).First())
                .OrderByDescending(c => c.Version, StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(c => ScoreCandidatePath(key, c.ExePath))
                .ThenBy(c => c.ExePath, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return deduped;
        }

        private static bool IsWindowsAppsAliasStub(string exePath, params string[] fileNames)
        {
            try
            {
                var p = (exePath ?? string.Empty).Trim().Trim('"');
                if (string.IsNullOrWhiteSpace(p)) return false;
                var lower = p.ToLowerInvariant();
                if (!lower.Contains("\\microsoft\\windowsapps\\")) return false;

                var name = string.Empty;
                try { name = (Path.GetFileName(p) ?? string.Empty).Trim(); } catch { name = string.Empty; }
                if (string.IsNullOrWhiteSpace(name)) return true;

                foreach (var fn in fileNames ?? Array.Empty<string>())
                {
                    if (name.Equals(fn, StringComparison.OrdinalIgnoreCase)) return true;
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        private static int ScoreCandidatePath(string toolchainKey, string exePath)
        {
            try
            {
                var p = (exePath ?? string.Empty).Trim().Trim('"');
                if (string.IsNullOrWhiteSpace(p)) return 0;

                var score = 0;
                var lower = p.ToLowerInvariant();

                var pf = (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) ?? string.Empty).ToLowerInvariant();
                if (!string.IsNullOrWhiteSpace(pf) && lower.StartsWith(pf + "\\")) score += 100;

                var pfx86 = (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) ?? string.Empty).ToLowerInvariant();
                if (!string.IsNullOrWhiteSpace(pfx86) && lower.StartsWith(pfx86 + "\\")) score += 90;

                var lad = (Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) ?? string.Empty).ToLowerInvariant();
                if (!string.IsNullOrWhiteSpace(lad) && lower.StartsWith(lad + "\\")) score += 80;

                var appdata = (Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) ?? string.Empty).ToLowerInvariant();
                if (!string.IsNullOrWhiteSpace(appdata) && lower.StartsWith(appdata + "\\")) score += 70;

                if (lower.Contains("\\nvm\\")) score += 60;
                if (lower.Contains("\\volta\\tools\\image\\")) score += 55;
                if (lower.Contains("\\fnm\\node-versions\\")) score += 50;

                // Prefer the user-facing shim location for Git.
                if (toolchainKey.Equals("git", StringComparison.OrdinalIgnoreCase))
                {
                    if (lower.Contains("\\git\\cmd\\git.exe")) score += 40;
                    if (lower.Contains("\\git\\bin\\git.exe")) score += 20;
                    if (lower.Contains("\\mingit\\cmd\\git.exe")) score += 35;
                }

                return score;
            }
            catch
            {
                return 0;
            }
        }

        internal static string? TryGetExeVersion(string exePath)
        {
            var normalized = (exePath ?? string.Empty).Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(normalized)) return null;

            if (_exeVersionCache.TryGetValue(normalized, out var cached)) return cached;

            string? version = null;

            try
            {
                var vi = FileVersionInfo.GetVersionInfo(normalized);
                var v = (vi.ProductVersion ?? vi.FileVersion ?? string.Empty).Trim();
                if (!string.IsNullOrWhiteSpace(v)) version = v;
            }
            catch
            {
                // ignore
            }

            // Many developer tools have no useful Win32 version resource; fall back to invoking "--version" style.
            if (string.IsNullOrWhiteSpace(version))
            {
                version = TryGetExeVersionFromCommand(normalized);
            }

            _exeVersionCache[normalized] = string.IsNullOrWhiteSpace(version) ? null : version;
            return _exeVersionCache[normalized];
        }

        private static string? TryGetExeVersionFromCommand(string exePath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return null;

                var fileName = string.Empty;
                try { fileName = (Path.GetFileName(exePath) ?? string.Empty).Trim(); } catch { fileName = string.Empty; }
                var lower = fileName.ToLowerInvariant();

                // Choose arguments + special casing based on known tool names.
                // Keep this conservative: only common version flags for common toolchains.
                string args;
                bool javaStyleStderr = false;
                if (lower == "java.exe") { args = "-version"; javaStyleStderr = true; }
                else if (lower == "python.exe") args = "--version";
                else if (lower == "git.exe") args = "--version";
                else if (lower == "node.exe") args = "--version";
                else if (lower == "dotnet.exe") args = "--version";
                else if (lower == "go.exe") args = "version";
                else if (lower == "rustc.exe") args = "--version";
                else if (lower == "php.exe") args = "-v";
                else if (lower == "ruby.exe") args = "-v";
                else if (lower == "perl.exe") args = "-v";
                else if (lower == "julia.exe") args = "--version";
                else if (lower == "deno.exe") args = "--version";
                else if (lower == "bun.exe") args = "--version";
                else if (lower == "dart.exe") args = "--version";
                else if (lower == "cmake.exe") args = "--version";
                else if (lower == "clang.exe") args = "--version";
                else if (lower == "gcc.exe") args = "--version";
                else if (lower == "cl.exe") args = "/Bv"; // MSVC prints version/build info
                else if (lower == "flutter.bat" || lower == "flutter.exe") args = "--version";
                else
                {
                    // Unknown tool; don't execute it.
                    return null;
                }

                var (stdout, stderr, exitCode) = RunForVersion(exePath, args, timeoutMs: 2000);

                // Some tools print version to stderr (java, sometimes python/dart).
                var text = javaStyleStderr ? (stderr + "\n" + stdout) : (stdout + "\n" + stderr);

                // Windows Store alias stubs / execution-alias hints should never be treated as versions.
                if (LooksLikeWindowsStoreAliasMessage(text)) return null;

                var parsed = ParseVersionFromOutput(lower, text);
                if (!string.IsNullOrWhiteSpace(parsed)) return parsed;

                // If parsing fails, fall back to first non-empty line as a human label.
                var firstLine = (text ?? string.Empty)
                    .Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(l => (l ?? string.Empty).Trim())
                    .FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));

                if (string.IsNullOrWhiteSpace(firstLine)) return null;

                if (LooksLikeWindowsStoreAliasMessage(firstLine)) return null;

                // Avoid overly long labels in dropdown.
                if (firstLine.Length > 80) firstLine = firstLine.Substring(0, 80).Trim();
                return firstLine;
            }
            catch
            {
                return null;
            }
        }

        private static bool LooksLikeWindowsStoreAliasMessage(string text)
        {
            try
            {
                var t = (text ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(t)) return false;

                // Typical message from WindowsApps python execution alias when Python isn't installed.
                if (t.IndexOf("Python was not found", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                if (t.IndexOf("install from the Microsoft Store", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                if (t.IndexOf("App execution aliases", StringComparison.OrdinalIgnoreCase) >= 0) return true;

                return false;
            }
            catch
            {
                return false;
            }
        }

        private static (string StdOut, string StdErr, int ExitCode) RunForVersion(string exePath, string arguments, int timeoutMs)
        {
            try
            {
                var p = (exePath ?? string.Empty).Trim().Trim('"');
                var args = (arguments ?? string.Empty).Trim();

                ProcessStartInfo psi;
                // .cmd/.bat cannot be started directly when UseShellExecute=false.
                if (p.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
                {
                    psi = new ProcessStartInfo
                    {
                        FileName = Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe",
                        Arguments = $"/c \"\"{p}\" {args}\"",
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true
                    };
                }
                else
                {
                    psi = new ProcessStartInfo
                    {
                        FileName = p,
                        Arguments = args,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true
                    };
                }

                using var proc = new Process { StartInfo = psi };
                proc.Start();

                var stdOutTask = proc.StandardOutput.ReadToEndAsync();
                var stdErrTask = proc.StandardError.ReadToEndAsync();

                if (!proc.WaitForExit(timeoutMs))
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                }

                Task.WaitAll(new Task[] { stdOutTask, stdErrTask }, millisecondsTimeout: Math.Max(250, timeoutMs));
                var stdout = stdOutTask.IsCompletedSuccessfully ? (stdOutTask.Result ?? string.Empty) : string.Empty;
                var stderr = stdErrTask.IsCompletedSuccessfully ? (stdErrTask.Result ?? string.Empty) : string.Empty;
                var exit = 0;
                try { exit = proc.HasExited ? proc.ExitCode : -1; } catch { exit = -1; }
                return (stdout, stderr, exit);
            }
            catch
            {
                return (string.Empty, string.Empty, -1);
            }
        }

        private static string? ParseVersionFromOutput(string exeNameLower, string output)
        {
            try
            {
                var text = (output ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(text)) return null;

                // Prefer first meaningful line.
                var line = text
                    .Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(l => (l ?? string.Empty).Trim())
                    .FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));

                if (string.IsNullOrWhiteSpace(line)) return null;

                // Common patterns
                if (exeNameLower == "node.exe")
                {
                    // v20.11.0
                    var m = Regex.Match(line, @"v\d+\.\d+\.\d+([\w\.-]+)?", RegexOptions.IgnoreCase);
                    return m.Success ? m.Value : line;
                }

                if (exeNameLower == "dotnet.exe")
                {
                    var m = Regex.Match(line, @"\d+\.\d+\.\d+(?:\.\d+)?", RegexOptions.IgnoreCase);
                    return m.Success ? m.Value : line;
                }

                if (exeNameLower == "python.exe")
                {
                    // Python 3.11.6
                    var m = Regex.Match(line, @"Python\s+(\d+\.\d+\.\d+)", RegexOptions.IgnoreCase);
                    return m.Success ? m.Groups[1].Value : line;
                }

                if (exeNameLower == "java.exe")
                {
                    // java version "17.0.9" ...
                    var m = Regex.Match(line, @"""(\d+(?:\.\d+)+[^""]*)""", RegexOptions.IgnoreCase);
                    if (m.Success) return m.Groups[1].Value;
                    m = Regex.Match(line, @"(\d+\.\d+\.\d+(?:\.\d+)*)", RegexOptions.IgnoreCase);
                    return m.Success ? m.Groups[1].Value : line;
                }

                if (exeNameLower == "git.exe")
                {
                    // git version 2.45.1.windows.1
                    var m = Regex.Match(line, @"git\s+version\s+(.+)$", RegexOptions.IgnoreCase);
                    return m.Success ? m.Groups[1].Value.Trim() : line;
                }

                if (exeNameLower == "go.exe")
                {
                    // go version go1.22.1 windows/amd64
                    var m = Regex.Match(line, @"go\s+version\s+(go[0-9\.]+)", RegexOptions.IgnoreCase);
                    return m.Success ? m.Groups[1].Value : line;
                }

                if (exeNameLower == "rustc.exe")
                {
                    // rustc 1.74.1 (...)
                    var m = Regex.Match(line, @"rustc\s+(\d+\.\d+\.\d+)", RegexOptions.IgnoreCase);
                    return m.Success ? m.Groups[1].Value : line;
                }

                if (exeNameLower == "php.exe")
                {
                    // PHP 8.2.12 ...
                    var m = Regex.Match(line, @"PHP\s+(\d+\.\d+\.\d+)", RegexOptions.IgnoreCase);
                    return m.Success ? m.Groups[1].Value : line;
                }

                if (exeNameLower == "ruby.exe")
                {
                    // ruby 3.2.2p...
                    var m = Regex.Match(line, @"ruby\s+(\d+\.\d+\.\d+)", RegexOptions.IgnoreCase);
                    return m.Success ? m.Groups[1].Value : line;
                }

                if (exeNameLower == "perl.exe")
                {
                    // This is perl 5, version 38, subversion 2...
                    var m = Regex.Match(text, @"perl\s+(\d+),\s+version\s+(\d+),\s+subversion\s+(\d+)", RegexOptions.IgnoreCase);
                    if (m.Success) return $"{m.Groups[1].Value}.{m.Groups[2].Value}.{m.Groups[3].Value}";
                    return line;
                }

                if (exeNameLower == "julia.exe")
                {
                    // julia version 1.10.0
                    var m = Regex.Match(line, @"(\d+\.\d+\.\d+)", RegexOptions.IgnoreCase);
                    return m.Success ? m.Groups[1].Value : line;
                }

                if (exeNameLower == "deno.exe" || exeNameLower == "bun.exe")
                {
                    // deno 1.40.2 / bun 1.0.22
                    var m = Regex.Match(line, @"(\d+\.\d+\.\d+)", RegexOptions.IgnoreCase);
                    return m.Success ? m.Groups[1].Value : line;
                }

                if (exeNameLower == "dart.exe")
                {
                    // Dart SDK version: 3.2.0 (stable)...
                    var m = Regex.Match(text, @"Dart\s+SDK\s+version\s*:\s*(\d+\.\d+\.\d+)", RegexOptions.IgnoreCase);
                    if (m.Success) return m.Groups[1].Value;
                    m = Regex.Match(line, @"(\d+\.\d+\.\d+)", RegexOptions.IgnoreCase);
                    return m.Success ? m.Groups[1].Value : line;
                }

                if (exeNameLower == "cmake.exe")
                {
                    // cmake version 3.28.1
                    var m = Regex.Match(line, @"cmake\s+version\s+(\d+\.\d+\.\d+)", RegexOptions.IgnoreCase);
                    return m.Success ? m.Groups[1].Value : line;
                }

                if (exeNameLower == "clang.exe" || exeNameLower == "gcc.exe")
                {
                    var m = Regex.Match(line, @"(\d+\.\d+\.\d+)", RegexOptions.IgnoreCase);
                    return m.Success ? m.Groups[1].Value : line;
                }

                if (exeNameLower == "cl.exe")
                {
                    // cl /Bv prints a line like: "Microsoft (R) C/C++ Optimizing Compiler Version 19.38.33135 for x64"
                    var m = Regex.Match(text, @"Compiler\s+Version\s+(\d+\.\d+\.\d+\.\d+)", RegexOptions.IgnoreCase);
                    if (m.Success) return m.Groups[1].Value;
                    m = Regex.Match(text, @"Version\s+(\d+\.\d+\.\d+\.\d+)", RegexOptions.IgnoreCase);
                    return m.Success ? m.Groups[1].Value : line;
                }

                if (exeNameLower == "flutter.bat" || exeNameLower == "flutter.exe")
                {
                    // Flutter 3.19.2 ...
                    var m = Regex.Match(text, @"Flutter\s+(\d+\.\d+\.\d+)", RegexOptions.IgnoreCase);
                    if (m.Success) return m.Groups[1].Value;
                    m = Regex.Match(text, @"(\d+\.\d+\.\d+)", RegexOptions.IgnoreCase);
                    return m.Success ? m.Groups[1].Value : line;
                }

                // Generic: first semantic version-ish token.
                {
                    var m = Regex.Match(line, @"\d+\.\d+\.\d+(?:\.\d+)?", RegexOptions.IgnoreCase);
                    if (m.Success) return m.Value;
                }

                return null;
            }
            catch
            {
                return null;
            }
        }

        private static List<string> DetectCandidatesFromWhereAndConfig(string exeName, string fallback)
        {
            var list = new List<string>();
            list.AddRange(TryResolveAllFromWhere(exeName));
            list.AddRange(TryResolveAllFromWhere(fallback));

            try
            {
                var fromAppPaths = TryResolveFromAppPaths(exeName);
                if (!string.IsNullOrWhiteSpace(fromAppPaths)) list.Add(fromAppPaths);
            }
            catch { }

            return list;
        }

        private static List<string> DetectCandidatesFromWhereAndKnownPaths(string exeName, string fallback, IEnumerable<string> knownPaths)
        {
            var list = new List<string>();
            list.AddRange(DetectCandidatesFromWhereAndConfig(exeName, fallback));
            if (knownPaths != null)
            {
                foreach (var k in knownPaths)
                {
                    if (!string.IsNullOrWhiteSpace(k)) list.Add(k);
                }
            }
            return list;
        }

        private static List<string> DetectPythonCandidates()
        {
            var list = new List<string>();
            list.AddRange(DetectCandidatesFromWhereAndConfig("python.exe", "python"));

            // py.exe provides a fast enumeration of installed Python versions for the current user.
            try
            {
                var py = TryResolveFromWhere("py.exe") ?? TryResolveFromWhere("py") ?? TryResolveFromAppPaths("py.exe");
                if (!string.IsNullOrWhiteSpace(py) && File.Exists(py))
                {
                    var output = TryRunAndCaptureAllText(py, "-0p");
                    if (!string.IsNullOrWhiteSpace(output))
                    {
                        var lines = output.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                        foreach (var line in lines)
                        {
                            var idx = line.LastIndexOf(' ');
                            if (idx <= 0) continue;
                            var path = line[(idx + 1)..].Trim().Trim('"');
                            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                            {
                                list.Add(path);
                            }
                        }
                    }
                }
            }
            catch { }

            list.AddRange(EnumeratePythonFromRegistry());

            // Common per-user install root.
            try
            {
                var lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                var baseDir = Path.Combine(lad, "Programs", "Python");
                if (Directory.Exists(baseDir))
                {
                    foreach (var dir in Directory.EnumerateDirectories(baseDir, "Python*"))
                    {
                        var candidate = Path.Combine(dir, "python.exe");
                        if (File.Exists(candidate)) list.Add(candidate);
                    }
                }
            }
            catch { }

            return list;
        }

        private static List<string> EnumeratePythonFromRegistry()
        {
            var list = new List<string>();

            // Registry layout: Software\Python\PythonCore\<version>\InstallPath
            var roots = new[]
            {
                Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Python\PythonCore"),
                Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Python\PythonCore"),
                Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Python\PythonCore")
            };

            foreach (var root in roots)
            {
                if (root == null) continue;
                using (root)
                {
                    string[] versions;
                    try { versions = root.GetSubKeyNames() ?? Array.Empty<string>(); }
                    catch { versions = Array.Empty<string>(); }

                    foreach (var v in versions)
                    {
                        try
                        {
                            using var vk = root.OpenSubKey(v + @"\InstallPath");
                            var installPath = (vk?.GetValue(null) as string) ?? (vk?.GetValue("ExecutablePath") as string);
                            if (string.IsNullOrWhiteSpace(installPath)) continue;

                            var trimmed = installPath.Trim().Trim('"');
                            var exe = trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                                ? trimmed
                                : Path.Combine(trimmed, "python.exe");

                            if (File.Exists(exe)) list.Add(exe);
                        }
                        catch { }
                    }
                }
            }

            return list;
        }

        private static List<string> DetectJavaCandidates()
        {
            var list = new List<string>();
            list.AddRange(DetectCandidatesFromWhereAndConfig("java.exe", "java"));

            foreach (var home in EnumerateJavaHomesFromRegistry())
            {
                try
                {
                    var candidate = Path.Combine(home, "bin", "java.exe");
                    if (File.Exists(candidate)) list.Add(candidate);
                }
                catch { }
            }

            return list;
        }

        private static List<string> EnumerateJavaHomesFromRegistry()
        {
            var homes = new List<string>();

            foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
            {
                foreach (var baseKeyPath in new[]
                {
                    @"SOFTWARE\JavaSoft\Java Runtime Environment",
                    @"SOFTWARE\JavaSoft\JDK",
                    @"SOFTWARE\WOW6432Node\JavaSoft\Java Runtime Environment",
                    @"SOFTWARE\WOW6432Node\JavaSoft\JDK"
                })
                {
                    RegistryKey? baseKey = null;
                    try { baseKey = hive.OpenSubKey(baseKeyPath); }
                    catch { baseKey = null; }
                    if (baseKey == null) continue;

                    using (baseKey)
                    {
                        string[] versions;
                        try { versions = baseKey.GetSubKeyNames() ?? Array.Empty<string>(); }
                        catch { versions = Array.Empty<string>(); }

                        foreach (var v in versions)
                        {
                            try
                            {
                                using var vk = baseKey.OpenSubKey(v);
                                var home = (vk?.GetValue("JavaHome") as string) ?? string.Empty;
                                home = home.Trim().Trim('"');
                                if (!string.IsNullOrWhiteSpace(home) && Directory.Exists(home))
                                {
                                    homes.Add(home);
                                }
                            }
                            catch { }
                        }
                    }
                }
            }

            return homes;
        }

        private static List<string> DetectRustCandidates()
        {
            var list = new List<string>();
            list.AddRange(DetectCandidatesFromWhereAndConfig("rustc.exe", "rustc"));

            // rustup toolchains for current user
            try
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrWhiteSpace(home))
                {
                    var toolchains = Path.Combine(home, ".rustup", "toolchains");
                    if (Directory.Exists(toolchains))
                    {
                        foreach (var tc in Directory.EnumerateDirectories(toolchains))
                        {
                            var candidate = Path.Combine(tc, "bin", "rustc.exe");
                            if (File.Exists(candidate)) list.Add(candidate);
                        }
                    }
                }
            }
            catch { }

            return list;
        }

        private static List<string> DetectMsvcClCandidates()
        {
            var list = new List<string>();

            // If cl.exe is already resolvable, include it.
            list.AddRange(TryResolveAllFromWhere("cl.exe"));
            list.AddRange(TryResolveAllFromWhere("cl"));

            // Enumerate MSVC toolsets under VS install.
            try
            {
                var vs = TryGetVsInstallPath();
                if (!string.IsNullOrWhiteSpace(vs) && Directory.Exists(vs))
                {
                    var msvcRoot = Path.Combine(vs, "VC", "Tools", "MSVC");
                    if (Directory.Exists(msvcRoot))
                    {
                        foreach (var vdir in Directory.EnumerateDirectories(msvcRoot))
                        {
                            // Prefer Hostx64/x64 if present.
                            var candidate = Path.Combine(vdir, "bin", "Hostx64", "x64", "cl.exe");
                            if (File.Exists(candidate)) { list.Add(candidate); continue; }

                            candidate = Path.Combine(vdir, "bin", "Hostx86", "x86", "cl.exe");
                            if (File.Exists(candidate)) { list.Add(candidate); continue; }
                        }
                    }
                }
            }
            catch { }

            return list;
        }

        private static string? TryRunAndCaptureAllText(string exe, string args)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = args,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                using var p = new Process { StartInfo = psi };
                p.Start();

                var stdout = p.StandardOutput.ReadToEnd();
                var stderr = p.StandardError.ReadToEnd();
                try { p.WaitForExit(1500); } catch { }

                var combined = (stdout ?? string.Empty) + "\n" + (stderr ?? string.Empty);
                return combined;
            }
            catch
            {
                return null;
            }
        }

        private static List<string> TryResolveAllFromWhere(string command)
        {
            var list = new List<string>();
            try
            {
                var output = TryRunAndCaptureAllText("where.exe", command);
                if (string.IsNullOrWhiteSpace(output)) return list;

                var lines = output.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var line in lines)
                {
                    var trimmed = (line ?? string.Empty).Trim().Trim('"');
                    if (string.IsNullOrWhiteSpace(trimmed)) continue;
                    if (File.Exists(trimmed)) list.Add(trimmed);
                }
            }
            catch
            {
                return list;
            }

            return list;
        }

        private static bool AddPathEntryIfMissing(RuntimeSettings settings, string? directory)
        {
            if (settings == null) return false;
            if (string.IsNullOrWhiteSpace(directory)) return false;

            var dir = directory.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return false;

            settings.AdditionalPathEntries ??= new System.Collections.Generic.List<string>();
            if (settings.AdditionalPathEntries.Any(p => string.Equals((p ?? string.Empty).Trim().Trim('"'), dir, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            settings.AdditionalPathEntries.Add(dir);
            return true;
        }

        private static bool FillIfMissing(string? currentValue, Func<string?> detect, Action<string> assign)
        {
            if (!string.IsNullOrWhiteSpace(currentValue) && File.Exists(currentValue)) return false;

            var found = detect();
            if (string.IsNullOrWhiteSpace(found)) return false;

            assign(found);
            return true;
        }

        public static string ResolveGit(RuntimeSettings settings) => ResolveOrFallback(settings?.GitExePath, "git.exe", "git");
        public static string ResolveNode(RuntimeSettings settings) => ResolveOrFallback(settings?.NodeExePath, "node.exe", "node");
        public static string ResolveNpm(RuntimeSettings settings) => ResolveOrFallback(settings?.NpmCmdPath, "npm.cmd", "npm");
        public static string ResolvePython(RuntimeSettings settings) => ResolveOrFallback(settings?.PythonExePath, "python.exe", "python");

        private static string ResolveOrFallback(string? configuredPath, string fileName, string fallbackCommand)
        {
            if (!string.IsNullOrWhiteSpace(configuredPath) && File.Exists(configuredPath))
            {
                return configuredPath;
            }

            // Best effort: where.exe
            var where = TryResolveFromWhere(fileName) ?? TryResolveFromWhere(fallbackCommand);
            if (!string.IsNullOrWhiteSpace(where) && File.Exists(where))
            {
                return where;
            }

            // Best effort: common system paths
            try
            {
                var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                if (!string.IsNullOrWhiteSpace(pf))
                {
                    var candidate = Path.Combine(pf, "nodejs", fileName);
                    if (File.Exists(candidate)) return candidate;
                }

                var pfx86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                if (!string.IsNullOrWhiteSpace(pfx86))
                {
                    var candidate = Path.Combine(pfx86, "nodejs", fileName);
                    if (File.Exists(candidate)) return candidate;
                }
            }
            catch
            {
                // ignore
            }

            return fallbackCommand;
        }

        private static string? DetectGit()
        {
            lock (_cacheLock)
            {
                if (!string.IsNullOrWhiteSpace(_cachedGit) && File.Exists(_cachedGit)) return _cachedGit;
            }

             // Prefer PATH (fast & accurate for the interactive user), then fall back to registry/App Paths.
            var found = TryResolveFromWhere("git.exe")
                 ?? TryResolveFromWhere("git")
                 ?? TryResolveFromAppPaths("git.exe")
                 ?? TryResolveGitForWindowsInstall();

            lock (_cacheLock)
            {
                _cachedGit = (!string.IsNullOrWhiteSpace(found) && File.Exists(found)) ? found : null;
                return found;
            }
        }

        private static string? DetectNode()
        {
            lock (_cacheLock)
            {
                if (!string.IsNullOrWhiteSpace(_cachedNode) && File.Exists(_cachedNode)) return _cachedNode;
            }

            // Prefer PATH (fast & accurate for the interactive user), then fall back to registry/App Paths.
            var found = TryResolveFromWhere("node.exe")
                   ?? TryResolveFromWhere("node")
                   ?? TryResolveFromAppPaths("node.exe")
                   ?? TryResolveNodeFromRegistry()
                   ?? TryCommonNodePath("node.exe");

            lock (_cacheLock)
            {
                _cachedNode = (!string.IsNullOrWhiteSpace(found) && File.Exists(found)) ? found : null;
                return found;
            }
        }

        private static string? DetectNpm()
        {
            lock (_cacheLock)
            {
                if (!string.IsNullOrWhiteSpace(_cachedNpm) && File.Exists(_cachedNpm)) return _cachedNpm;
            }

            // Prefer PATH (fast & accurate for the interactive user), then fall back.
            var found = TryResolveFromWhere("npm.cmd")
                   ?? TryResolveFromWhere("npm")
                   ?? TryResolveFromAppPaths("npm.cmd")
                   ?? TryCommonNodePath("npm.cmd");

            lock (_cacheLock)
            {
                _cachedNpm = (!string.IsNullOrWhiteSpace(found) && File.Exists(found)) ? found : null;
                return found;
            }
        }

        private static string? DetectPython()
        {
            lock (_cacheLock)
            {
                if (!string.IsNullOrWhiteSpace(_cachedPython) && File.Exists(_cachedPython)) return _cachedPython;
            }

             // Prefer PATH (fast & accurate for the interactive user), then fall back.
            var found = TryResolveFromWhere("python.exe")
                 ?? TryResolveFromWhere("python")
                 ?? TryResolveFromAppPaths("python.exe")
                 ?? TryResolvePythonFromRegistry();

            lock (_cacheLock)
            {
                _cachedPython = (!string.IsNullOrWhiteSpace(found) && File.Exists(found)) ? found : null;
                return found;
            }
        }

        private static string? DetectDotNetDir()
        {
            lock (_cacheLock)
            {
                if (!string.IsNullOrWhiteSpace(_cachedDotNetDir) && Directory.Exists(_cachedDotNetDir)) return _cachedDotNetDir;
            }

            // Default system-wide dotnet
            try
            {
                var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                if (!string.IsNullOrWhiteSpace(pf))
                {
                    var candidate = Path.Combine(pf, "dotnet", "dotnet.exe");
                    if (File.Exists(candidate))
                    {
                        var dir = Path.GetDirectoryName(candidate);
                        lock (_cacheLock) { _cachedDotNetDir = dir; }
                        return dir;
                    }
                }
            }
            catch { }

            var app = TryResolveFromAppPaths("dotnet.exe");
            if (!string.IsNullOrWhiteSpace(app) && File.Exists(app))
            {
                var dir = Path.GetDirectoryName(app);
                lock (_cacheLock) { _cachedDotNetDir = dir; }
                return dir;
            }

            return null;
        }

        private static string? DetectJavaBinDir()
        {
            lock (_cacheLock)
            {
                if (!string.IsNullOrWhiteSpace(_cachedJavaBinDir) && Directory.Exists(_cachedJavaBinDir)) return _cachedJavaBinDir;
            }

            try
            {
                var javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
                if (!string.IsNullOrWhiteSpace(javaHome))
                {
                    var bin = Path.Combine(javaHome.Trim().Trim('"'), "bin");
                    if (File.Exists(Path.Combine(bin, "java.exe")))
                    {
                        lock (_cacheLock) { _cachedJavaBinDir = bin; }
                        return bin;
                    }
                }
            }
            catch { }

            var javaExe = TryResolveFromAppPaths("java.exe") ?? TryResolveFromWhere("java.exe") ?? TryResolveFromWhere("java");
            if (!string.IsNullOrWhiteSpace(javaExe) && File.Exists(javaExe))
            {
                var dir = Path.GetDirectoryName(javaExe);
                lock (_cacheLock) { _cachedJavaBinDir = dir; }
                return dir;
            }

            try
            {
                var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                if (!string.IsNullOrWhiteSpace(pf))
                {
                    var javaDir = Path.Combine(pf, "Java");
                    if (Directory.Exists(javaDir))
                    {
                        // Avoid expensive recursive scanning; check typical JDK/JRE layout: <root>\Java\<folder>\bin\java.exe
                        foreach (var dir in Directory.EnumerateDirectories(javaDir))
                        {
                            var candidate = Path.Combine(dir, "bin", "java.exe");
                            if (File.Exists(candidate))
                            {
                                var bin = Path.GetDirectoryName(candidate);
                                lock (_cacheLock) { _cachedJavaBinDir = bin; }
                                return bin;
                            }
                        }
                    }
                }
            }
            catch { }

            return null;
        }

        private static string? DetectGoBinDir()
        {
            lock (_cacheLock)
            {
                if (!string.IsNullOrWhiteSpace(_cachedGoBinDir) && Directory.Exists(_cachedGoBinDir)) return _cachedGoBinDir;
            }

            try
            {
                var goRoot = Environment.GetEnvironmentVariable("GOROOT");
                if (!string.IsNullOrWhiteSpace(goRoot))
                {
                    var bin = Path.Combine(goRoot.Trim().Trim('"'), "bin");
                    if (File.Exists(Path.Combine(bin, "go.exe")))
                    {
                        lock (_cacheLock) { _cachedGoBinDir = bin; }
                        return bin;
                    }
                }
            }
            catch { }

            var app = TryResolveFromAppPaths("go.exe");
            if (!string.IsNullOrWhiteSpace(app) && File.Exists(app))
            {
                var dir = Path.GetDirectoryName(app);
                lock (_cacheLock) { _cachedGoBinDir = dir; }
                return dir;
            }

            try
            {
                var candidate = Path.Combine("C:\\Go", "bin", "go.exe");
                if (File.Exists(candidate))
                {
                    var dir = Path.GetDirectoryName(candidate);
                    lock (_cacheLock) { _cachedGoBinDir = dir; }
                    return dir;
                }
            }
            catch { }

            return null;
        }

        private static string? DetectCargoBinDir()
        {
            lock (_cacheLock)
            {
                if (!string.IsNullOrWhiteSpace(_cachedCargoBinDir) && Directory.Exists(_cachedCargoBinDir)) return _cachedCargoBinDir;
            }

            // Most common Rust install is rustup: %USERPROFILE%\.cargo\bin\cargo.exe
            try
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrWhiteSpace(home))
                {
                    var bin = Path.Combine(home, ".cargo", "bin");
                    if (File.Exists(Path.Combine(bin, "cargo.exe")))
                    {
                        lock (_cacheLock) { _cachedCargoBinDir = bin; }
                        return bin;
                    }
                }
            }
            catch { }

            var app = TryResolveFromAppPaths("cargo.exe");
            if (!string.IsNullOrWhiteSpace(app) && File.Exists(app))
            {
                var dir = Path.GetDirectoryName(app);
                lock (_cacheLock) { _cachedCargoBinDir = dir; }
                return dir;
            }

            return null;
        }

        private static string? DetectCMakeBinDir()
        {
            lock (_cacheLock)
            {
                if (!string.IsNullOrWhiteSpace(_cachedCMakeBinDir) && Directory.Exists(_cachedCMakeBinDir)) return _cachedCMakeBinDir;
            }

            var app = TryResolveFromAppPaths("cmake.exe");
            if (!string.IsNullOrWhiteSpace(app) && File.Exists(app))
            {
                var dir = Path.GetDirectoryName(app);
                lock (_cacheLock) { _cachedCMakeBinDir = dir; }
                return dir;
            }

            try
            {
                var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                if (!string.IsNullOrWhiteSpace(pf))
                {
                    var candidate = Path.Combine(pf, "CMake", "bin", "cmake.exe");
                    if (File.Exists(candidate))
                    {
                        var dir = Path.GetDirectoryName(candidate);
                        lock (_cacheLock) { _cachedCMakeBinDir = dir; }
                        return dir;
                    }
                }
            }
            catch { }

            return null;
        }

        private static string? DetectMavenBinDir()
        {
            lock (_cacheLock)
            {
                if (!string.IsNullOrWhiteSpace(_cachedMavenBinDir) && Directory.Exists(_cachedMavenBinDir)) return _cachedMavenBinDir;
            }

            try
            {
                foreach (var envName in new[] { "MAVEN_HOME", "M2_HOME" })
                {
                    var home = Environment.GetEnvironmentVariable(envName);
                    if (string.IsNullOrWhiteSpace(home)) continue;
                    var bin = Path.Combine(home.Trim().Trim('"'), "bin");
                    if (File.Exists(Path.Combine(bin, "mvn.cmd")))
                    {
                        lock (_cacheLock) { _cachedMavenBinDir = bin; }
                        return bin;
                    }
                }
            }
            catch { }

            var app = TryResolveFromAppPaths("mvn.cmd");
            if (!string.IsNullOrWhiteSpace(app) && File.Exists(app))
            {
                var dir = Path.GetDirectoryName(app);
                lock (_cacheLock) { _cachedMavenBinDir = dir; }
                return dir;
            }

            return null;
        }

        private static string? DetectGradleBinDir()
        {
            lock (_cacheLock)
            {
                if (!string.IsNullOrWhiteSpace(_cachedGradleBinDir) && Directory.Exists(_cachedGradleBinDir)) return _cachedGradleBinDir;
            }

            try
            {
                var home = Environment.GetEnvironmentVariable("GRADLE_HOME");
                if (!string.IsNullOrWhiteSpace(home))
                {
                    var bin = Path.Combine(home.Trim().Trim('"'), "bin");
                    if (File.Exists(Path.Combine(bin, "gradle.bat")))
                    {
                        lock (_cacheLock) { _cachedGradleBinDir = bin; }
                        return bin;
                    }
                }
            }
            catch { }

            var app = TryResolveFromAppPaths("gradle.bat");
            if (!string.IsNullOrWhiteSpace(app) && File.Exists(app))
            {
                var dir = Path.GetDirectoryName(app);
                lock (_cacheLock) { _cachedGradleBinDir = dir; }
                return dir;
            }

            return null;
        }

        private static string? TryCommonNodePath(string file)
        {
            try
            {
                var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                if (!string.IsNullOrWhiteSpace(pf))
                {
                    var candidate = Path.Combine(pf, "nodejs", file);
                    if (File.Exists(candidate)) return candidate;
                }

                var pfx86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                if (!string.IsNullOrWhiteSpace(pfx86))
                {
                    var candidate = Path.Combine(pfx86, "nodejs", file);
                    if (File.Exists(candidate)) return candidate;
                }
            }
            catch
            {
                // ignore
            }

            return null;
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
                p.WaitForExit(2500);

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

        private static string? DetectPhpBinDir()
        {
            lock (_cacheLock)
            {
                if (!string.IsNullOrWhiteSpace(_cachedPhpBinDir) && Directory.Exists(_cachedPhpBinDir)) return _cachedPhpBinDir;
            }

            var php = TryResolveFromAppPaths("php.exe")
                      ?? TryResolveFromWhere("php.exe")
                      ?? TryResolveFromWhere("php");
            if (!string.IsNullOrWhiteSpace(php) && File.Exists(php))
            {
                var dir = Path.GetDirectoryName(php);
                lock (_cacheLock) { _cachedPhpBinDir = dir; }
                return dir;
            }

            try
            {
                var xampp = @"C:\\xampp\\php\\php.exe";
                if (File.Exists(xampp))
                {
                    var dir = Path.GetDirectoryName(xampp);
                    lock (_cacheLock) { _cachedPhpBinDir = dir; }
                    return dir;
                }
            }
            catch { }

            // Best-effort check common stacks (WAMP/Laragon) without deep recursion.
            foreach (var baseDir in new[] { @"C:\\wamp64\\bin\\php", @"C:\\wamp\\bin\\php", @"C:\\laragon\\bin\\php" })
            {
                try
                {
                    if (!Directory.Exists(baseDir)) continue;
                    // Typical: <base>\<versionFolder>\php.exe
                    foreach (var dir in Directory.EnumerateDirectories(baseDir))
                    {
                        var candidate = Path.Combine(dir, "php.exe");
                        if (File.Exists(candidate))
                        {
                            var found = Path.GetDirectoryName(candidate);
                            lock (_cacheLock) { _cachedPhpBinDir = found; }
                            return found;
                        }
                    }
                }
                catch { }
            }

            return null;
        }

        private static string? DetectRubyBinDir()
        {
            lock (_cacheLock)
            {
                if (!string.IsNullOrWhiteSpace(_cachedRubyBinDir) && Directory.Exists(_cachedRubyBinDir)) return _cachedRubyBinDir;
            }

            var ruby = TryResolveFromAppPaths("ruby.exe")
                       ?? TryResolveFromWhere("ruby.exe")
                       ?? TryResolveFromWhere("ruby");
            if (!string.IsNullOrWhiteSpace(ruby) && File.Exists(ruby))
            {
                var dir = Path.GetDirectoryName(ruby);
                lock (_cacheLock) { _cachedRubyBinDir = dir; }
                return dir;
            }

            // RubyInstaller common locations: C:\Ruby*\bin\ruby.exe
            // Avoid expensive scans of the entire drive.
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(@"C:\\", "Ruby*"))
                {
                    var candidate = Path.Combine(dir, "bin", "ruby.exe");
                    if (File.Exists(candidate))
                    {
                        var found = Path.GetDirectoryName(candidate);
                        lock (_cacheLock) { _cachedRubyBinDir = found; }
                        return found;
                    }
                }
            }
            catch { }

            return null;
        }

        private static string? DetectPerlBinDir()
        {
            lock (_cacheLock)
            {
                if (!string.IsNullOrWhiteSpace(_cachedPerlBinDir) && Directory.Exists(_cachedPerlBinDir)) return _cachedPerlBinDir;
            }

            var perl = TryResolveFromAppPaths("perl.exe")
                       ?? TryResolveFromWhere("perl.exe")
                       ?? TryResolveFromWhere("perl");
            if (!string.IsNullOrWhiteSpace(perl) && File.Exists(perl))
            {
                var dir = Path.GetDirectoryName(perl);
                lock (_cacheLock) { _cachedPerlBinDir = dir; }
                return dir;
            }

            try
            {
                var strawberry = @"C:\\Strawberry\\perl\\bin\\perl.exe";
                if (File.Exists(strawberry))
                {
                    var dir = Path.GetDirectoryName(strawberry);
                    lock (_cacheLock) { _cachedPerlBinDir = dir; }
                    return dir;
                }
            }
            catch { }

            return null;
        }

        private static string? DetectRBinDir()
        {
            lock (_cacheLock)
            {
                if (!string.IsNullOrWhiteSpace(_cachedRBinDir) && Directory.Exists(_cachedRBinDir)) return _cachedRBinDir;
            }

            var r = TryResolveFromAppPaths("R.exe")
                    ?? TryResolveFromAppPaths("Rscript.exe")
                    ?? TryResolveFromWhere("R.exe")
                    ?? TryResolveFromWhere("Rscript.exe")
                    ?? TryResolveFromWhere("R")
                    ?? TryResolveFromWhere("Rscript");
            if (!string.IsNullOrWhiteSpace(r) && File.Exists(r))
            {
                var dir = Path.GetDirectoryName(r);
                lock (_cacheLock) { _cachedRBinDir = dir; }
                return dir;
            }

            try
            {
                var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                if (!string.IsNullOrWhiteSpace(pf))
                {
                    var baseDir = Path.Combine(pf, "R");
                    if (Directory.Exists(baseDir))
                    {
                        // Typical: C:\Program Files\R\R-<ver>\bin\R.exe
                        foreach (var dir in Directory.EnumerateDirectories(baseDir))
                        {
                            var candidate = Path.Combine(dir, "bin", "R.exe");
                            if (File.Exists(candidate))
                            {
                                var found = Path.GetDirectoryName(candidate);
                                lock (_cacheLock) { _cachedRBinDir = found; }
                                return found;
                            }
                        }
                    }
                }
            }
            catch { }

            return null;
        }

        private static string? DetectJuliaBinDir()
        {
            lock (_cacheLock)
            {
                if (!string.IsNullOrWhiteSpace(_cachedJuliaBinDir) && Directory.Exists(_cachedJuliaBinDir)) return _cachedJuliaBinDir;
            }

            var julia = TryResolveFromAppPaths("julia.exe")
                        ?? TryResolveFromWhere("julia.exe")
                        ?? TryResolveFromWhere("julia");
            if (!string.IsNullOrWhiteSpace(julia) && File.Exists(julia))
            {
                var dir = Path.GetDirectoryName(julia);
                lock (_cacheLock) { _cachedJuliaBinDir = dir; }
                return dir;
            }

            // Common layouts (avoid recursive scanning):
            // - %ProgramFiles%\Julia-*\bin\julia.exe
            // - %LocalAppData%\Programs\Julia-*\bin\julia.exe
            try
            {
                var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                if (!string.IsNullOrWhiteSpace(pf) && Directory.Exists(pf))
                {
                    foreach (var dir in Directory.EnumerateDirectories(pf, "Julia*"))
                    {
                        var candidate = Path.Combine(dir, "bin", "julia.exe");
                        if (File.Exists(candidate))
                        {
                            var found = Path.GetDirectoryName(candidate);
                            lock (_cacheLock) { _cachedJuliaBinDir = found; }
                            return found;
                        }
                    }
                }
            }
            catch { }

            try
            {
                var lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(lad))
                {
                    var programs = Path.Combine(lad, "Programs");
                    if (Directory.Exists(programs))
                    {
                        foreach (var dir in Directory.EnumerateDirectories(programs, "Julia*"))
                        {
                            var candidate = Path.Combine(dir, "bin", "julia.exe");
                            if (File.Exists(candidate))
                            {
                                var found = Path.GetDirectoryName(candidate);
                                lock (_cacheLock) { _cachedJuliaBinDir = found; }
                                return found;
                            }
                        }
                    }
                }
            }
            catch { }

            return null;
        }

        private static string? DetectDenoBinDir()
        {
            lock (_cacheLock)
            {
                if (!string.IsNullOrWhiteSpace(_cachedDenoBinDir) && Directory.Exists(_cachedDenoBinDir)) return _cachedDenoBinDir;
            }

            var deno = TryResolveFromAppPaths("deno.exe")
                       ?? TryResolveFromWhere("deno.exe")
                       ?? TryResolveFromWhere("deno");
            if (!string.IsNullOrWhiteSpace(deno) && File.Exists(deno))
            {
                var dir = Path.GetDirectoryName(deno);
                lock (_cacheLock) { _cachedDenoBinDir = dir; }
                return dir;
            }

            try
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrWhiteSpace(home))
                {
                    var candidate = Path.Combine(home, ".deno", "bin", "deno.exe");
                    if (File.Exists(candidate))
                    {
                        var dir = Path.GetDirectoryName(candidate);
                        lock (_cacheLock) { _cachedDenoBinDir = dir; }
                        return dir;
                    }
                }
            }
            catch { }

            try
            {
                var lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(lad))
                {
                    var candidate = Path.Combine(lad, "deno", "deno.exe");
                    if (File.Exists(candidate))
                    {
                        var dir = Path.GetDirectoryName(candidate);
                        lock (_cacheLock) { _cachedDenoBinDir = dir; }
                        return dir;
                    }
                }
            }
            catch { }

            return null;
        }

        private static string? DetectBunBinDir()
        {
            lock (_cacheLock)
            {
                if (!string.IsNullOrWhiteSpace(_cachedBunBinDir) && Directory.Exists(_cachedBunBinDir)) return _cachedBunBinDir;
            }

            var bun = TryResolveFromAppPaths("bun.exe")
                      ?? TryResolveFromWhere("bun.exe")
                      ?? TryResolveFromWhere("bun");
            if (!string.IsNullOrWhiteSpace(bun) && File.Exists(bun))
            {
                var dir = Path.GetDirectoryName(bun);
                lock (_cacheLock) { _cachedBunBinDir = dir; }
                return dir;
            }

            try
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrWhiteSpace(home))
                {
                    var candidate = Path.Combine(home, ".bun", "bin", "bun.exe");
                    if (File.Exists(candidate))
                    {
                        var dir = Path.GetDirectoryName(candidate);
                        lock (_cacheLock) { _cachedBunBinDir = dir; }
                        return dir;
                    }
                }
            }
            catch { }

            return null;
        }

        private static string? DetectFlutterBinDir()
        {
            lock (_cacheLock)
            {
                if (!string.IsNullOrWhiteSpace(_cachedFlutterBinDir) && Directory.Exists(_cachedFlutterBinDir)) return _cachedFlutterBinDir;
            }

            try
            {
                var flutterHome = Environment.GetEnvironmentVariable("FLUTTER_HOME") ?? Environment.GetEnvironmentVariable("FLUTTER_ROOT");
                if (!string.IsNullOrWhiteSpace(flutterHome))
                {
                    var bin = Path.Combine(flutterHome.Trim().Trim('"'), "bin");
                    if (File.Exists(Path.Combine(bin, "flutter.bat")) || File.Exists(Path.Combine(bin, "flutter")))
                    {
                        lock (_cacheLock) { _cachedFlutterBinDir = bin; }
                        return bin;
                    }
                }
            }
            catch { }

            var flutter = TryResolveFromAppPaths("flutter.bat")
                          ?? TryResolveFromWhere("flutter.bat")
                          ?? TryResolveFromWhere("flutter");
            if (!string.IsNullOrWhiteSpace(flutter) && File.Exists(flutter))
            {
                var dir = Path.GetDirectoryName(flutter);
                lock (_cacheLock) { _cachedFlutterBinDir = dir; }
                return dir;
            }

            try
            {
                var candidate = @"C:\\src\\flutter\\bin";
                if (File.Exists(Path.Combine(candidate, "flutter.bat")))
                {
                    lock (_cacheLock) { _cachedFlutterBinDir = candidate; }
                    return candidate;
                }
            }
            catch { }

            return null;
        }

        private static string? DetectDartSdkBinDir()
        {
            lock (_cacheLock)
            {
                if (!string.IsNullOrWhiteSpace(_cachedDartSdkBinDir) && Directory.Exists(_cachedDartSdkBinDir)) return _cachedDartSdkBinDir;
            }

            // If Flutter is present, Dart SDK usually lives under flutter\bin\cache\dart-sdk\bin
            try
            {
                var flutterBin = DetectFlutterBinDir();
                if (!string.IsNullOrWhiteSpace(flutterBin) && Directory.Exists(flutterBin))
                {
                    var flutterRoot = Directory.GetParent(flutterBin)?.FullName;
                    if (!string.IsNullOrWhiteSpace(flutterRoot))
                    {
                        var dartBin = Path.Combine(flutterRoot, "bin", "cache", "dart-sdk", "bin");
                        if (File.Exists(Path.Combine(dartBin, "dart.exe")))
                        {
                            lock (_cacheLock) { _cachedDartSdkBinDir = dartBin; }
                            return dartBin;
                        }
                    }
                }
            }
            catch { }

            var dart = TryResolveFromAppPaths("dart.exe")
                       ?? TryResolveFromWhere("dart.exe")
                       ?? TryResolveFromWhere("dart");
            if (!string.IsNullOrWhiteSpace(dart) && File.Exists(dart))
            {
                var dir = Path.GetDirectoryName(dart);
                lock (_cacheLock) { _cachedDartSdkBinDir = dir; }
                return dir;
            }

            return null;
        }

        private static string? DetectClangBinDir()
        {
            lock (_cacheLock)
            {
                if (!string.IsNullOrWhiteSpace(_cachedClangBinDir) && Directory.Exists(_cachedClangBinDir)) return _cachedClangBinDir;
            }

            var clang = TryResolveFromAppPaths("clang.exe")
                        ?? TryResolveFromWhere("clang.exe")
                        ?? TryResolveFromWhere("clang");
            if (!string.IsNullOrWhiteSpace(clang) && File.Exists(clang))
            {
                var dir = Path.GetDirectoryName(clang);
                lock (_cacheLock) { _cachedClangBinDir = dir; }
                return dir;
            }

            // Common LLVM install
            try
            {
                var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                if (!string.IsNullOrWhiteSpace(pf))
                {
                    var candidate = Path.Combine(pf, "LLVM", "bin", "clang.exe");
                    if (File.Exists(candidate))
                    {
                        var dir = Path.GetDirectoryName(candidate);
                        lock (_cacheLock) { _cachedClangBinDir = dir; }
                        return dir;
                    }
                }
            }
            catch { }

            // Clang bundled with Visual Studio (best-effort)
            try
            {
                var vs = TryGetVsInstallPath();
                if (!string.IsNullOrWhiteSpace(vs))
                {
                    var candidate = Path.Combine(vs, "VC", "Tools", "Llvm", "bin", "clang.exe");
                    if (File.Exists(candidate))
                    {
                        var dir = Path.GetDirectoryName(candidate);
                        lock (_cacheLock) { _cachedClangBinDir = dir; }
                        return dir;
                    }

                    candidate = Path.Combine(vs, "VC", "Tools", "Llvm", "x64", "bin", "clang.exe");
                    if (File.Exists(candidate))
                    {
                        var dir = Path.GetDirectoryName(candidate);
                        lock (_cacheLock) { _cachedClangBinDir = dir; }
                        return dir;
                    }
                }
            }
            catch { }

            return null;
        }

        private static string? DetectGccBinDir()
        {
            lock (_cacheLock)
            {
                if (!string.IsNullOrWhiteSpace(_cachedGccBinDir) && Directory.Exists(_cachedGccBinDir)) return _cachedGccBinDir;
            }

            var gcc = TryResolveFromAppPaths("gcc.exe")
                      ?? TryResolveFromWhere("gcc.exe")
                      ?? TryResolveFromWhere("gcc");
            if (!string.IsNullOrWhiteSpace(gcc) && File.Exists(gcc))
            {
                var dir = Path.GetDirectoryName(gcc);
                lock (_cacheLock) { _cachedGccBinDir = dir; }
                return dir;
            }

            foreach (var candidate in new[]
            {
                @"C:\\msys64\\mingw64\\bin\\gcc.exe",
                @"C:\\msys64\\ucrt64\\bin\\gcc.exe",
                @"C:\\msys64\\clang64\\bin\\gcc.exe",
                @"C:\\mingw64\\bin\\gcc.exe",
                @"C:\\MinGW\\bin\\gcc.exe"
            })
            {
                try
                {
                    if (File.Exists(candidate))
                    {
                        var dir = Path.GetDirectoryName(candidate);
                        lock (_cacheLock) { _cachedGccBinDir = dir; }
                        return dir;
                    }
                }
                catch { }
            }

            return null;
        }

        private static string? DetectMsvcBinDir()
        {
            lock (_cacheLock)
            {
                if (!string.IsNullOrWhiteSpace(_cachedMsvcBinDir) && Directory.Exists(_cachedMsvcBinDir)) return _cachedMsvcBinDir;
            }

            // Add cl.exe directory (includes link.exe, lib.exe, etc.)
            try
            {
                // Fast path if cl is already resolvable.
                var cl = TryResolveFromWhere("cl.exe") ?? TryResolveFromWhere("cl");
                if (!string.IsNullOrWhiteSpace(cl) && File.Exists(cl))
                {
                    var dir = Path.GetDirectoryName(cl);
                    lock (_cacheLock) { _cachedMsvcBinDir = dir; }
                    return dir;
                }
            }
            catch { }

            var vs = TryGetVsInstallPath();
            if (string.IsNullOrWhiteSpace(vs) || !Directory.Exists(vs)) return null;

            try
            {
                var msvcRoot = Path.Combine(vs, "VC", "Tools", "MSVC");
                if (!Directory.Exists(msvcRoot)) return null;

                var versions = Directory.EnumerateDirectories(msvcRoot)
                    .Select(d => new { Dir = d, Name = Path.GetFileName(d) })
                    .OrderByDescending(x => x.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                foreach (var v in versions)
                {
                    foreach (var bin in new[]
                    {
                        Path.Combine(v.Dir, "bin", "Hostx64", "x64"),
                        Path.Combine(v.Dir, "bin", "Hostx86", "x86"),
                        Path.Combine(v.Dir, "bin", "Hostx64", "x86"),
                        Path.Combine(v.Dir, "bin", "Hostx86", "x64")
                    })
                    {
                        var clExe = Path.Combine(bin, "cl.exe");
                        if (File.Exists(clExe))
                        {
                            lock (_cacheLock) { _cachedMsvcBinDir = bin; }
                            return bin;
                        }
                    }
                }
            }
            catch
            {
                // ignore
            }

            return null;
        }

        private static string? TryGetVsInstallPath()
        {
            lock (_cacheLock)
            {
                if (!string.IsNullOrWhiteSpace(_cachedVsInstallPath) && Directory.Exists(_cachedVsInstallPath)) return _cachedVsInstallPath;
            }

            // Use vswhere if available (fast and avoids directory crawling).
            try
            {
                var pfx86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                if (!string.IsNullOrWhiteSpace(pfx86))
                {
                    var vswhere = Path.Combine(pfx86, "Microsoft Visual Studio", "Installer", "vswhere.exe");
                    if (File.Exists(vswhere))
                    {
                        var installPath = TryRunAndCaptureFirstLine(vswhere, "-latest -products * -requires Microsoft.Component.MSBuild -property installationPath");
                        installPath = (installPath ?? string.Empty).Trim().Trim('"');
                        if (!string.IsNullOrWhiteSpace(installPath) && Directory.Exists(installPath))
                        {
                            lock (_cacheLock) { _cachedVsInstallPath = installPath; }
                            return installPath;
                        }
                    }
                }
            }
            catch { }

            // Common hard-coded fallbacks
            foreach (var candidate in new[]
            {
                @"C:\\Program Files\\Microsoft Visual Studio\\2022\\BuildTools",
                @"C:\\Program Files\\Microsoft Visual Studio\\2022\\Community",
                @"C:\\Program Files (x86)\\Microsoft Visual Studio\\2019\\BuildTools",
                @"C:\\Program Files (x86)\\Microsoft Visual Studio\\2019\\Community"
            })
            {
                try
                {
                    if (Directory.Exists(candidate))
                    {
                        lock (_cacheLock) { _cachedVsInstallPath = candidate; }
                        return candidate;
                    }
                }
                catch { }
            }

            return null;
        }

        private static string? TryRunAndCaptureFirstLine(string fileName, string arguments)
        {
            try
            {
                using var p = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = fileName,
                        Arguments = arguments,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true
                    }
                };

                p.Start();
                var output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(2500);

                return (output ?? string.Empty)
                    .Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(l => l.Trim())
                    .FirstOrDefault();
            }
            catch
            {
                return null;
            }
        }

        private static string? TryResolveFromAppPaths(string exeName)
        {
            try
            {
                var path = TryResolveFromAppPathsInternal(RegistryHive.CurrentUser, RegistryView.Registry64, exeName)
                           ?? TryResolveFromAppPathsInternal(RegistryHive.CurrentUser, RegistryView.Registry32, exeName)
                           ?? TryResolveFromAppPathsInternal(RegistryHive.LocalMachine, RegistryView.Registry64, exeName)
                           ?? TryResolveFromAppPathsInternal(RegistryHive.LocalMachine, RegistryView.Registry32, exeName);

                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) return path;
            }
            catch
            {
                // ignore
            }

            return null;
        }

        private static string? TryResolveFromAppPathsInternal(RegistryHive hive, RegistryView view, string exeName)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var subKey = baseKey.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{exeName}");
                if (subKey == null) return null;

                var raw = subKey.GetValue(null) as string;
                var value = (raw ?? string.Empty).Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(value))
                {
                    try { value = Environment.ExpandEnvironmentVariables(value); } catch { }
                    if (File.Exists(value)) return value;
                }

                return null;
            }
            catch
            {
                return null;
            }
        }

        private static string? TryResolveNodeFromRegistry()
        {
            try
            {
                var install = TryGetRegistryString(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Node.js", "InstallPath")
                              ?? TryGetRegistryString(RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Node.js", "InstallPath")
                              ?? TryGetRegistryString(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\WOW6432Node\Node.js", "InstallPath")
                              ?? TryGetRegistryString(RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\WOW6432Node\Node.js", "InstallPath");

                if (string.IsNullOrWhiteSpace(install)) return null;
                install = install.Trim().Trim('"');
                var candidate = Path.Combine(install, "node.exe");
                return File.Exists(candidate) ? candidate : null;
            }
            catch
            {
                return null;
            }
        }

        private static string? TryResolveGitForWindowsInstall()
        {
            try
            {
                var install = TryGetRegistryString(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\GitForWindows", "InstallPath")
                              ?? TryGetRegistryString(RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\GitForWindows", "InstallPath");

                if (string.IsNullOrWhiteSpace(install)) return null;
                install = install.Trim().Trim('"');

                var cmd = Path.Combine(install, "cmd", "git.exe");
                if (File.Exists(cmd)) return cmd;

                var bin = Path.Combine(install, "bin", "git.exe");
                if (File.Exists(bin)) return bin;

                return null;
            }
            catch
            {
                return null;
            }
        }

        private static string? TryResolvePythonFromRegistry()
        {
            // Python installer writes to HKLM/HKCU\SOFTWARE\Python\PythonCore\<version>\InstallPath
            foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            {
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    try
                    {
                        using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                        using var core = baseKey.OpenSubKey(@"SOFTWARE\Python\PythonCore");
                        if (core == null) continue;

                        var versions = core.GetSubKeyNames().OrderByDescending(v => v, StringComparer.OrdinalIgnoreCase);
                        foreach (var v in versions)
                        {
                            using var installPathKey = core.OpenSubKey($@"{v}\InstallPath");
                            if (installPathKey == null) continue;

                            var installDir = (installPathKey.GetValue(null) as string ?? string.Empty).Trim().Trim('"');
                            if (string.IsNullOrWhiteSpace(installDir)) continue;

                            try { installDir = Environment.ExpandEnvironmentVariables(installDir); } catch { }

                            var candidate = Path.Combine(installDir, "python.exe");
                            if (File.Exists(candidate)) return candidate;
                        }
                    }
                    catch
                    {
                        // ignore
                    }
                }
            }

            return null;
        }

        private static string? TryGetRegistryString(RegistryHive hive, RegistryView view, string subKeyPath, string valueName)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var subKey = baseKey.OpenSubKey(subKeyPath);
                if (subKey == null) return null;

                var raw = subKey.GetValue(valueName) as string;
                if (string.IsNullOrWhiteSpace(raw)) return null;
                return raw;
            }
            catch
            {
                return null;
            }
        }
    }
}
