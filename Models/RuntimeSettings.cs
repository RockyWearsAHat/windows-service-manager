using System.Collections.Generic;

namespace ServiceManager.Models
{
    public sealed class RuntimeSettings
    {
        public string? GitExePath { get; set; }
        public string? NodeExePath { get; set; }
        public string? NpmCmdPath { get; set; }
        public string? PythonExePath { get; set; }

        // Preferred toolchain executable paths (used to prioritize version selection).
        // Key examples: dotnet, java, go, rustc, php, ruby, cmake, msvc-cl, clang, gcc
        public Dictionary<string, string> PreferredToolchainExePaths { get; set; } = new Dictionary<string, string>();

        // Optional: extra PATH entries to inject into child processes.
        public List<string> AdditionalPathEntries { get; set; } = new List<string>();
    }
}
