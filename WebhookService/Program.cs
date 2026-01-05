using WebhookService.Hubs;
using WebhookService.Services;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// Add SignalR for real-time push notifications
builder.Services.AddSignalR();

// Add our custom services
builder.Services.AddSingleton<RepoUpdateStore>();

// Configure CORS for desktop app access
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowDesktopApp", policy =>
    {
        policy.WithOrigins("http://localhost:5000", "http://localhost", "https://localhost")
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials(); // Required for SignalR
    });
});

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseCors("AllowDesktopApp");
app.UseAuthorization();
app.MapControllers();

// Map SignalR hub endpoint
app.MapHub<RepoUpdateHub>("/hubs/repoupdates");

app.Run();
