using System;
using System.IO;
using System.Collections.Generic;

namespace ServiceManager.Services
{
    /// <summary>
    /// Manages application settings from environment variables and .env file
    /// </summary>
    public static class AppSettings
    {
        private static Dictionary<string, string> _envVariables = new Dictionary<string, string>();
        private static bool _loaded = false;

        /// <summary>
        /// Load settings from .env file and environment variables
        /// </summary>
        public static void Load()
        {
            if (_loaded) return;

            // Load from .env file if it exists
            LoadFromEnvFile();

            // Environment variables take precedence over .env file
            LoadFromEnvironment();

            _loaded = true;
        }

        private static void LoadFromEnvFile()
        {
            string envFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ".env");
            
            if (!File.Exists(envFile))
            {
                // Try one level up (for development)
                envFile = Path.Combine(Directory.GetParent(AppDomain.CurrentDomain.BaseDirectory)?.Parent?.Parent?.Parent?.FullName ?? "", ".env");
            }

            if (File.Exists(envFile))
            {
                foreach (string line in File.ReadAllLines(envFile))
                {
                    // Skip empty lines and comments
                    if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith("#"))
                        continue;

                    int separatorIndex = line.IndexOf('=');
                    if (separatorIndex > 0)
                    {
                        string key = line.Substring(0, separatorIndex).Trim();
                        string value = line.Substring(separatorIndex + 1).Trim();
                        _envVariables[key] = value;
                    }
                }
            }
        }

        private static void LoadFromEnvironment()
        {
            // Check system environment variables
            string? developmentMode = Environment.GetEnvironmentVariable("DEVELOPMENT_MODE");
            if (!string.IsNullOrEmpty(developmentMode))
            {
                _envVariables["DEVELOPMENT_MODE"] = developmentMode;
            }

            string? githubClientId = Environment.GetEnvironmentVariable("GITHUB_CLIENT_ID");
            if (!string.IsNullOrEmpty(githubClientId))
            {
                _envVariables["GITHUB_CLIENT_ID"] = githubClientId;
            }

            string? githubClientSecret = Environment.GetEnvironmentVariable("GITHUB_CLIENT_SECRET");
            if (!string.IsNullOrEmpty(githubClientSecret))
            {
                _envVariables["GITHUB_CLIENT_SECRET"] = githubClientSecret;
            }

            string? webhookServiceUrl = Environment.GetEnvironmentVariable("WEBHOOK_SERVICE_URL");
            if (!string.IsNullOrEmpty(webhookServiceUrl))
            {
                _envVariables["WEBHOOK_SERVICE_URL"] = webhookServiceUrl;
            }
        }

        /// <summary>
        /// Get a setting value by key
        /// </summary>
        public static string Get(string key, string defaultValue = "")
        {
            if (!_loaded) Load();

            return _envVariables.TryGetValue(key, out string? value) ? value : defaultValue;
        }

        /// <summary>
        /// Check if a setting exists and has a non-empty value
        /// </summary>
        public static bool HasValue(string key)
        {
            if (!_loaded) Load();

            return _envVariables.TryGetValue(key, out string? value) && !string.IsNullOrEmpty(value);
        }

        // Convenient property accessors
        public static bool DevelopmentMode => Get("DEVELOPMENT_MODE", "false").ToLower() == "true";
        public static string GitHubClientId => Get("GITHUB_CLIENT_ID");
        public static string GitHubClientSecret => Get("GITHUB_CLIENT_SECRET");
        public static string WebhookServiceUrl => Get("WEBHOOK_SERVICE_URL", "http://localhost:5000");
    }
}
