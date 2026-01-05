using System;
using System.Diagnostics;
using System.ServiceProcess;
using System.Security.Principal;

namespace ServiceManager
{
    /// <summary>
    /// Diagnostic utility to check system status
    /// </summary>
    public class DiagnosticHelper
    {
        public static void RunDiagnostics()
        {
            Console.WriteLine("=== Service Manager Diagnostics ===\n");
            
            // Check Windows version
            Console.WriteLine($"OS: {Environment.OSVersion}");
            Console.WriteLine($"64-bit OS: {Environment.Is64BitOperatingSystem}");
            Console.WriteLine($"64-bit Process: {Environment.Is64BitProcess}");
            Console.WriteLine($".NET Version: {Environment.Version}");
            Console.WriteLine($"Runtime: {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");
            
            // Platform checks
            Console.WriteLine($"\nPlatform Detection:");
            Console.WriteLine($"  OperatingSystem.IsWindows(): {OperatingSystem.IsWindows()}");
            Console.WriteLine($"  IsOSPlatform(Windows): {System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows)}");
            
            // Check admin privileges
            var isAdmin = IsAdministrator();
            Console.WriteLine($"\nRunning as Administrator: {isAdmin}");
            if (!isAdmin)
            {
                Console.WriteLine("  ⚠️  WARNING: Administrator privileges required!");
            }
            
            // Try to enumerate services
            Console.WriteLine("\nAttempting to enumerate services...");
            try
            {
                var services = ServiceController.GetServices();
                Console.WriteLine($"✓ Successfully enumerated {services.Length} services");
                
                if (services.Length > 0)
                {
                    Console.WriteLine($"\nFirst 5 services:");
                    for (int i = 0; i < Math.Min(5, services.Length); i++)
                    {
                        try
                        {
                            var svc = services[i];
                            Console.WriteLine($"  - {svc.ServiceName}: {svc.Status}");
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"  - Error reading service {i}: {ex.Message}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"✗ FAILED: {ex.GetType().Name}");
                Console.WriteLine($"  Message: {ex.Message}");
                if (ex.InnerException != null)
                {
                    Console.WriteLine($"  Inner: {ex.InnerException.Message}");
                }
            }
            
            // Check config directory
            Console.WriteLine("\nChecking configuration directory...");
            var configPath = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "ServiceManager"
            );
            Console.WriteLine($"Config path: {configPath}");
            Console.WriteLine($"Exists: {System.IO.Directory.Exists(configPath)}");
            
            Console.WriteLine("\n=== Diagnostics Complete ===");
        }
        
        private static bool IsAdministrator()
        {
            try
            {
                var identity = WindowsIdentity.GetCurrent();
                var principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }
    }
}
