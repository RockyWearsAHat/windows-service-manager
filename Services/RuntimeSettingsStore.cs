using System;
using System.IO;
using System.Text.Json;
using ServiceManager.Models;

namespace ServiceManager.Services
{
    internal sealed class RuntimeSettingsStore
    {
        private readonly string _dir;
        private readonly string _path;

        public RuntimeSettingsStore()
        {
            _dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ServiceManager");
            _path = Path.Combine(_dir, "runtimes.json");
        }

        public string FilePath => _path;

        public RuntimeSettings Load()
        {
            try
            {
                if (!File.Exists(_path)) return new RuntimeSettings();

                var json = File.ReadAllText(_path);
                if (string.IsNullOrWhiteSpace(json)) return new RuntimeSettings();

                return JsonSerializer.Deserialize<RuntimeSettings>(json) ?? new RuntimeSettings();
            }
            catch
            {
                return new RuntimeSettings();
            }
        }

        public void Save(RuntimeSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            Directory.CreateDirectory(_dir);
            var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_path, json);
        }
    }
}
