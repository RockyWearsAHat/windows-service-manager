using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ServiceManager.Services
{
    /// <summary>
    /// User preferences and session data
    /// </summary>
    public class UserPreferences
    {
        public string Theme { get; set; } = "Light";
        public string? GitHubAccessToken { get; set; }

        // Install Runtime dialog preferences
        public bool InstallRuntimeShowPrerelease { get; set; } = false;
        // "date" or "version"
        public string InstallRuntimeSortMode { get; set; } = "date";
        // "mdy", "dmy", or "custom"
        public string InstallRuntimeDateFormatMode { get; set; } = "mdy";
        // Pattern like "d/m/y" (only used when mode == custom)
        public string InstallRuntimeCustomDatePattern { get; set; } = "d/m/y";
        public bool InstallRuntimeZeroPadMonthDay { get; set; } = false;
        public bool InstallRuntimeFourDigitYear { get; set; } = true;
    }

    /// <summary>
    /// Manages user settings and preferences (theme, authentication, etc.)
    /// </summary>
    public class UserSettings
    {
        private readonly string _settingsDirectory;
        private readonly string _settingsFilePath;
        private UserPreferences _preferences;

        public UserSettings()
        {
            _settingsDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "ServiceManager"
            );
            _settingsFilePath = Path.Combine(_settingsDirectory, "settings.json");
            _preferences = new UserPreferences();
            
            EnsureSettingsDirectoryExists();
            Load();
        }

        private void EnsureSettingsDirectoryExists()
        {
            if (!Directory.Exists(_settingsDirectory))
            {
                Directory.CreateDirectory(_settingsDirectory);
            }
        }

        /// <summary>
        /// Load user settings from disk
        /// </summary>
        public void Load()
        {
            try
            {
                if (File.Exists(_settingsFilePath))
                {
                    string json = File.ReadAllText(_settingsFilePath);
                    _preferences = JsonSerializer.Deserialize<UserPreferences>(json) ?? new UserPreferences();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error loading user settings: {ex.Message}");
                _preferences = new UserPreferences();
            }
        }

        /// <summary>
        /// Save user settings to disk
        /// </summary>
        public void Save()
        {
            try
            {
                var options = new JsonSerializerOptions
                {
                    WriteIndented = true
                };
                string json = JsonSerializer.Serialize(_preferences, options);
                File.WriteAllText(_settingsFilePath, json);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error saving user settings: {ex.Message}");
            }
        }

        // Theme
        public AppTheme GetTheme()
        {
            return Enum.TryParse<AppTheme>(_preferences.Theme, out var theme) ? theme : AppTheme.Light;
        }

        public void SetTheme(AppTheme theme)
        {
            _preferences.Theme = theme.ToString();
            Save();
        }

        // GitHub Token
        public string? GetGitHubToken()
        {
            return _preferences.GitHubAccessToken;
        }

        public void SetGitHubToken(string? token)
        {
            _preferences.GitHubAccessToken = token;
            Save();
        }

        public void ClearGitHubToken()
        {
            _preferences.GitHubAccessToken = null;
            Save();
        }

        public bool HasGitHubToken()
        {
            return !string.IsNullOrEmpty(_preferences.GitHubAccessToken);
        }

        // Install Runtime dialog
        public bool GetInstallRuntimeShowPrerelease() => _preferences.InstallRuntimeShowPrerelease;
        public void SetInstallRuntimeShowPrerelease(bool value)
        {
            _preferences.InstallRuntimeShowPrerelease = value;
            Save();
        }

        public string GetInstallRuntimeSortMode()
        {
            var v = (_preferences.InstallRuntimeSortMode ?? string.Empty).Trim().ToLowerInvariant();
            return (v == "version" || v == "date") ? v : "date";
        }

        public void SetInstallRuntimeSortMode(string value)
        {
            var v = (value ?? string.Empty).Trim().ToLowerInvariant();
            _preferences.InstallRuntimeSortMode = (v == "version" || v == "date") ? v : "date";
            Save();
        }

        public string GetInstallRuntimeDateFormatMode()
        {
            var v = (_preferences.InstallRuntimeDateFormatMode ?? string.Empty).Trim().ToLowerInvariant();
            return (v == "mdy" || v == "dmy" || v == "custom") ? v : "mdy";
        }

        public void SetInstallRuntimeDateFormatMode(string value)
        {
            var v = (value ?? string.Empty).Trim().ToLowerInvariant();
            _preferences.InstallRuntimeDateFormatMode = (v == "mdy" || v == "dmy" || v == "custom") ? v : "mdy";
            Save();
        }

        public string GetInstallRuntimeCustomDatePattern()
        {
            var v = (_preferences.InstallRuntimeCustomDatePattern ?? string.Empty).Trim();
            return string.IsNullOrWhiteSpace(v) ? "d/m/y" : v;
        }

        public void SetInstallRuntimeCustomDatePattern(string pattern)
        {
            _preferences.InstallRuntimeCustomDatePattern = (pattern ?? string.Empty).Trim();
            Save();
        }

        public bool GetInstallRuntimeZeroPadMonthDay() => _preferences.InstallRuntimeZeroPadMonthDay;
        public void SetInstallRuntimeZeroPadMonthDay(bool value)
        {
            _preferences.InstallRuntimeZeroPadMonthDay = value;
            Save();
        }

        public bool GetInstallRuntimeFourDigitYear() => _preferences.InstallRuntimeFourDigitYear;
        public void SetInstallRuntimeFourDigitYear(bool value)
        {
            _preferences.InstallRuntimeFourDigitYear = value;
            Save();
        }
    }
}
