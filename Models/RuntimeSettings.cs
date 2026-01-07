using System.Collections.Generic;

namespace ServiceManager.Models
{
    public sealed class RuntimeSettings
    {
        public string? GitExePath { get; set; }
        public string? NodeExePath { get; set; }
        public string? NpmCmdPath { get; set; }
        public string? PythonExePath { get; set; }

        // Optional: extra PATH entries to inject into child processes.
        public List<string> AdditionalPathEntries { get; set; } = new List<string>();
    }
}
