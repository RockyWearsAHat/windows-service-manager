using Microsoft.AspNetCore.SignalR;

namespace WebhookService.Hubs
{
    /// <summary>
    /// SignalR hub for pushing real-time repository updates to connected desktop apps
    /// </summary>
    public class RepoUpdateHub : Hub
    {
        /// <summary>
        /// Called when a client connects. Can subscribe to specific repositories here if needed.
        /// </summary>
        /// <returns></returns>
        public override async Task OnConnectedAsync()
        {
            await base.OnConnectedAsync();
            Console.WriteLine($"Client connected: {Context.ConnectionId}");
        }

        /// <summary>
        /// Called when a client disconnects
        /// </summary>
        /// <param name="exception"></param>
        /// <returns></returns>
        public override async Task OnDisconnectedAsync(Exception? exception)
        {
            Console.WriteLine($"Client disconnected: {Context.ConnectionId}");
            await base.OnDisconnectedAsync(exception);
        }
    }
}
