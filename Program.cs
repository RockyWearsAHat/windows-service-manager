using ServiceManager.Forms;
using ServiceManager.Services;

namespace ServiceManager;

static class Program
{
    private static LocalWebhookService? _webhookService;

    /// <summary>
    ///  The main entry point for the application.
    /// </summary>
    [STAThread]
    static void Main()
    {
        // Load application settings from .env file and environment variables
        AppSettings.Load();

        // Start local webhook service if in development mode
        if (AppSettings.DevelopmentMode)
        {
            _webhookService = new LocalWebhookService();
            var startTask = _webhookService.StartIfDevelopmentModeAsync();
            startTask.Wait(); // Block until webhook service is ready

            if (!startTask.Result)
            {
                // Failed to start webhook service
                return;
            }
        }

        // Handle application exit to clean up webhook service
        Application.ApplicationExit += (sender, e) =>
        {
            _webhookService?.Dispose();
        };

        // To customize application configuration such as set high DPI settings or default font,
        // see https://aka.ms/applicationconfiguration.
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }    
}