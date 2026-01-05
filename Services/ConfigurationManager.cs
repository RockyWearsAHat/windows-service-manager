using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using ServiceManager.Models;

namespace ServiceManager.Services
{
    /// <summary>
    /// Manages saving and loading service configurations to/from JSON
    /// </summary>
    public class ConfigurationManager
    {
        private readonly string _configDirectory;
        private readonly string _configFilePath;
        
        public ConfigurationManager()
        {
            _configDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "ServiceManager"
            );
            _configFilePath = Path.Combine(_configDirectory, "services.json");
            
            EnsureConfigDirectoryExists();
        }
        
        private void EnsureConfigDirectoryExists()
        {
            if (!Directory.Exists(_configDirectory))
            {
                Directory.CreateDirectory(_configDirectory);
            }
        }
        
        /// <summary>
        /// Load all service configurations
        /// </summary>
        public Dictionary<string, ServiceConfiguration> LoadConfigurations()
        {
            try
            {
                if (!File.Exists(_configFilePath))
                {
                    return new Dictionary<string, ServiceConfiguration>();
                }
                
                string json = File.ReadAllText(_configFilePath);
                
                // Handle empty file
                if (string.IsNullOrWhiteSpace(json))
                {
                    return new Dictionary<string, ServiceConfiguration>();
                }
                
                var configs = JsonConvert.DeserializeObject<Dictionary<string, ServiceConfiguration>>(json);
                return configs ?? new Dictionary<string, ServiceConfiguration>();
            }
            catch (Exception ex)
            {
                // Log but don't throw - return empty dictionary instead
                // This prevents the app from crashing if config file is corrupted
                System.Diagnostics.Debug.WriteLine($"Failed to load configurations: {ex.Message}");
                return new Dictionary<string, ServiceConfiguration>();
            }
        }
        
        /// <summary>
        /// Save all service configurations
        /// </summary>
        public void SaveConfigurations(Dictionary<string, ServiceConfiguration> configurations)
        {
            try
            {
                EnsureConfigDirectoryExists();
                string json = JsonConvert.SerializeObject(configurations, Formatting.Indented);
                File.WriteAllText(_configFilePath, json);
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to save configurations: {ex.Message}", ex);
            }
        }
        
        /// <summary>
        /// Add or update a service configuration
        /// </summary>
        public void SaveConfiguration(ServiceConfiguration config)
        {
            var configurations = LoadConfigurations();
            
            if (configurations.ContainsKey(config.ServiceName))
            {
                config.ModifiedDate = DateTime.Now;
            }
            
            configurations[config.ServiceName] = config;
            SaveConfigurations(configurations);
        }
        
        /// <summary>
        /// Get a specific service configuration
        /// </summary>
        public ServiceConfiguration GetConfiguration(string serviceName)
        {
            var configurations = LoadConfigurations();
            return configurations.ContainsKey(serviceName) ? configurations[serviceName] : null;
        }
        
        /// <summary>
        /// Remove a service configuration
        /// </summary>
        public void RemoveConfiguration(string serviceName)
        {
            var configurations = LoadConfigurations();
            if (configurations.ContainsKey(serviceName))
            {
                configurations.Remove(serviceName);
                SaveConfigurations(configurations);
            }
        }
        
        /// <summary>
        /// Check if a service is managed by this application
        /// </summary>
        public bool IsManagedService(string serviceName)
        {
            var configurations = LoadConfigurations();
            return configurations.ContainsKey(serviceName);
        }
        
        /// <summary>
        /// Get all service configurations
        /// </summary>
        public Dictionary<string, ServiceConfiguration> GetAllConfigurations()
        {
            return LoadConfigurations();
        }
    }
}
