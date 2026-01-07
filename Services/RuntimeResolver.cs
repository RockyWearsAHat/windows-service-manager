using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using ServiceManager.Models;

namespace ServiceManager.Services
{
    internal static class RuntimeResolver
    {
        public static bool TryAutoDetectAndFill(RuntimeSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            var changed = false;

            changed |= FillIfMissing(settings.GitExePath, DetectGit, v => settings.GitExePath = v);
            changed |= FillIfMissing(settings.NodeExePath, DetectNode, v => settings.NodeExePath = v);
            changed |= FillIfMissing(settings.NpmCmdPath, DetectNpm, v => settings.NpmCmdPath = v);
            changed |= FillIfMissing(settings.PythonExePath, DetectPython, v => settings.PythonExePath = v);

            return changed;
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
            return TryResolveFromWhere("git.exe") ?? TryResolveFromWhere("git");
        }

        private static string? DetectNode()
        {
            return TryResolveFromWhere("node.exe") ?? TryResolveFromWhere("node") ??
                   TryCommonNodePath("node.exe");
        }

        private static string? DetectNpm()
        {
            return TryResolveFromWhere("npm.cmd") ?? TryResolveFromWhere("npm") ??
                   TryCommonNodePath("npm.cmd");
        }

        private static string? DetectPython()
        {
            return TryResolveFromWhere("python.exe") ?? TryResolveFromWhere("python");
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
    }
}
