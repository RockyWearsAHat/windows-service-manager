using System;
using System.IO;
using System.Threading;

namespace ServiceManager.Services
{
    internal static class ServiceHostDeployer
    {
        public static string EnsureHostDeployed()
        {
            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var programData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ServiceManager", "host");
            Directory.CreateDirectory(programData);

            // Copy the full set of build output files into ProgramData so the service-host has all dependencies.
            // Copying only the primary artifacts (exe/dll/deps/runtimeconfig) is not sufficient when the app
            // has additional assemblies that are not part of the shared runtime.
            foreach (var file in Directory.EnumerateFiles(baseDir, "*", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(file);

                // Avoid copying transient or dev-only artifacts.
                if (string.Equals(name, ".DS_Store", StringComparison.OrdinalIgnoreCase)) continue;
                if (name.EndsWith(".vshost.exe", StringComparison.OrdinalIgnoreCase)) continue;
                if (name.EndsWith(".vshost.exe.config", StringComparison.OrdinalIgnoreCase)) continue;
                if (name.EndsWith(".vshost.exe.manifest", StringComparison.OrdinalIgnoreCase)) continue;

                var dst = Path.Combine(programData, name);
                CopyFileWithRetries(file, dst, overwrite: true);
            }

            CopyRequired(baseDir, programData, "ServiceManager.exe");
            CopyRequired(baseDir, programData, "ServiceManager.dll");
            CopyRequired(baseDir, programData, "ServiceManager.deps.json");
            CopyRequired(baseDir, programData, "ServiceManager.runtimeconfig.json");

            var runtimesSrc = Path.Combine(baseDir, "runtimes");
            var runtimesDst = Path.Combine(programData, "runtimes");
            if (Directory.Exists(runtimesSrc))
            {
                CopyDirectory(runtimesSrc, runtimesDst);
            }

            // Verify required host artifacts exist. If these are missing, services will fail to start (often as 1053)
            // and we won't get any logs because the host process can't even launch.
            VerifyExists(programData, "ServiceManager.exe");
            VerifyExists(programData, "ServiceManager.dll");
            VerifyExists(programData, "ServiceManager.deps.json");
            VerifyExists(programData, "ServiceManager.runtimeconfig.json");

            return Path.Combine(programData, "ServiceManager.exe");
        }

        private static void CopyRequired(string fromDir, string toDir, string fileName)
        {
            var src = Path.Combine(fromDir, fileName);
            if (!File.Exists(src))
            {
                throw new FileNotFoundException($"Required host file not found: {src}");
            }

            var dst = Path.Combine(toDir, fileName);
            CopyFileWithRetries(src, dst, overwrite: true);
        }

        private static void VerifyExists(string dir, string fileName)
        {
            var path = Path.Combine(dir, fileName);
            if (!File.Exists(path))
            {
                throw new FileNotFoundException($"Service host deployment is incomplete. Missing: {path}");
            }
        }

        private static void CopyFileWithRetries(string src, string dst, bool overwrite)
        {
            Exception? last = null;
            for (int attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    File.Copy(src, dst, overwrite);
                    return;
                }
                catch (Exception ex)
                {
                    last = ex;
                    Thread.Sleep(200);
                }
            }

            throw new IOException($"Failed to copy '{src}' to '{dst}'. The file may be locked by a running process.", last);
        }

        private static void CopyDirectory(string sourceDir, string destDir)
        {
            Directory.CreateDirectory(destDir);

            foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(sourceDir, file);
                var dst = Path.Combine(destDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                CopyFileWithRetries(file, dst, overwrite: true);
            }
        }
    }
}
