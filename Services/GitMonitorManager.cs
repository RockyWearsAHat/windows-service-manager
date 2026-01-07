using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR.Client;
using ServiceManager.Models;

namespace ServiceManager.Services
{
    /// <summary>
    /// Manages all git monitors for services and maintains SignalR connection
    /// </summary>
    public class GitMonitorManager : IDisposable
    {
        private readonly WindowsServiceManager _serviceManager;
        private readonly ConfigurationManager _configManager;
        private readonly Dictionary<string, GitMonitorService> _monitors = new();
        private readonly Dictionary<string, EventHandler<string>> _monitorStatusHandlers = new();
        private HubConnection? _hubConnection;
        
        public event EventHandler<string>? StatusChanged;
        
        public GitMonitorManager(WindowsServiceManager serviceManager, ConfigurationManager configManager)
        {
            _serviceManager = serviceManager;
            _configManager = configManager;
        }
        
        /// <summary>
        /// Connect to SignalR hub for real-time updates (persistent connection)
        /// </summary>
        public async Task ConnectToSignalRAsync()
        {
            try
            {
                var webhookServiceUrl = AppSettings.WebhookServiceUrl;
                var hubUrl = $"{webhookServiceUrl}/hubs/repoupdates";
                
                _hubConnection = new HubConnectionBuilder()
                    .WithUrl(hubUrl, options =>
                    {
                        options.AccessTokenProvider = () => Task.FromResult<string?>(null);
                    })
                    .WithAutomaticReconnect(new[] 
                    { 
                        TimeSpan.FromSeconds(0), 
                        TimeSpan.FromSeconds(2), 
                        TimeSpan.FromSeconds(5), 
                        TimeSpan.FromSeconds(10),
                        TimeSpan.FromSeconds(30)
                    })
                    .Build();
                
                // Much more lenient timeouts to maintain connection stability
                _hubConnection.HandshakeTimeout = TimeSpan.FromSeconds(15);
                _hubConnection.ServerTimeout = TimeSpan.FromSeconds(60); // Increased from 10s
                _hubConnection.KeepAliveInterval = TimeSpan.FromSeconds(15); // Increased from 5s
                
                _hubConnection.Reconnecting += error =>
                {
                    OnStatusChanged("Real-time updates reconnecting...");
                    return Task.CompletedTask;
                };
                
                _hubConnection.Reconnected += connectionId =>
                {
                    OnStatusChanged("✓ Real-time updates restored");
                    return Task.CompletedTask;
                };
                
                _hubConnection.Closed += async error =>
                {
                    OnStatusChanged("Real-time updates disconnected - will retry");
                    // Don't immediately reconnect, let automatic reconnect handle it
                };
                
                await _hubConnection.StartAsync();
                OnStatusChanged("✓ Real-time updates connected");
            }
            catch (Exception ex)
            {
                OnStatusChanged($"Real-time updates unavailable: {ex.Message}");
            }
        }
        
        public void LoadAndStartMonitors()
        {
            // Stop all existing monitors
            StopAll();
            
            // Load configurations and start monitors for services with git monitoring enabled
            var configs = _configManager.GetAllConfigurations();
            
            foreach (var kvp in configs)
            {
                var serviceName = kvp.Key;
                var config = kvp.Value;
                
                if (config.GitMonitor != null && config.GitMonitor.Enabled)
                {
                    // If the service doesn't exist anymore (deleted externally), don't start a monitor.
                    // This avoids confusing background activity and helps prevent repo folders from being held open.
                    if (!_serviceManager.ServiceExists(serviceName))
                    {
                        continue;
                    }

                    StartMonitor(serviceName, config.GitMonitor);
                }
            }
        }
        
        public void StartMonitor(string serviceName, GitMonitorConfig config)
        {
            // Stop existing monitor if any
            StopMonitor(serviceName);
            
            // Create and start new monitor
            var monitor = new GitMonitorService(serviceName, config, _serviceManager);
            
            // Create event handler that we can unsubscribe later
            EventHandler<string> statusHandler = (s, msg) => OnStatusChanged(msg);
            monitor.StatusChanged += statusHandler;

            _monitorStatusHandlers[serviceName] = statusHandler;
            
            _monitors[serviceName] = monitor;
            _ = monitor.StartAsync(); // Fire and forget - async startup
        }
        
        public void StopMonitor(string serviceName)
        {
            if (_monitors.TryGetValue(serviceName, out var monitor))
            {
                // Unsubscribe from events before disposing to prevent memory leaks
                if (_monitorStatusHandlers.TryGetValue(serviceName, out var statusHandler))
                {
                    monitor.StatusChanged -= statusHandler;
                    _monitorStatusHandlers.Remove(serviceName);
                }
                monitor.Dispose();
                _monitors.Remove(serviceName);
            }
        }
        
        public void StopAll()
        {
            foreach (var kvp in _monitors)
            {
                var serviceName = kvp.Key;
                var monitor = kvp.Value;

                if (_monitorStatusHandlers.TryGetValue(serviceName, out var statusHandler))
                {
                    monitor.StatusChanged -= statusHandler;
                }

                monitor.Dispose();
            }
            _monitors.Clear();
            _monitorStatusHandlers.Clear();
        }
        
        public bool IsMonitoring(string serviceName)
        {
            return _monitors.ContainsKey(serviceName);
        }
        
        private void OnStatusChanged(string message)
        {
            StatusChanged?.Invoke(this, message);
        }
        
        public void Dispose()
        {
            StopAll();
            
            if (_hubConnection != null)
            {
                try
                {
                    // Use Task.Run to avoid deadlock when called from UI thread
                    Task.Run(async () =>
                    {
                        await _hubConnection.StopAsync().ConfigureAwait(false);
                        await _hubConnection.DisposeAsync().ConfigureAwait(false);
                    }).GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    OnStatusChanged($"Warning during SignalR disposal: {ex.Message}");
                }
                finally
                {
                    _hubConnection = null;
                }
            }
        }
    }
}
