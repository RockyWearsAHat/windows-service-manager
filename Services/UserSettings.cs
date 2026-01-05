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
    }
}
