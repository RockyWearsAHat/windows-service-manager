# Service Webhook API

A lightweight webhook service for receiving GitHub push notifications and providing real-time update information to desktop applications.

## 🎯 Purpose

This service acts as a bridge between GitHub webhooks and your desktop Service Manager app:

1. **GitHub pushes code** → Webhook fires to this service
2. **Service stores** latest commit info in memory
3. **Desktop app polls** this lightweight API (instead of GitHub directly)
4. **Near real-time updates** without constant GitHub API calls!

## 🚀 Quick Start

### 1. Run Locally

```bash
cd WebhookService
dotnet run
```

The API will start on `http://localhost:5000`

### 2. Test the API

```bash
# Health check
curl http://localhost:5000/api/updates/health

# Check for updates (will return false until webhook is configured)
curl "http://localhost:5000/api/updates/check?repo=username/repo&branch=main"
```

### 3. Configure GitHub Webhook (Local Testing with ngrok)

For local development, use ngrok to expose your local server:

```bash
# Install ngrok: https://ngrok.com/download
ngrok http 5000
```

Then in GitHub:

1. Go to your repo → Settings → Webhooks → Add webhook
2. Payload URL: `https://your-ngrok-url.ngrok.io/api/webhook/github`
3. Content type: `application/json`
4. Secret: (optional, set in appsettings.json)
5. Events: Select "Just the push event"
6. Click "Add webhook"

### 4. Test the Webhook

Push code to your repo and watch the webhook fire!

```bash
# Check if update was received
curl "http://localhost:5000/api/updates/check?repo=username/repo&branch=main"
```

## 📡 API Endpoints

### Webhook Receiver (for GitHub)

**POST** `/api/webhook/github`

- Receives GitHub push webhooks
- Validates signature (if secret is configured)
- Stores latest commit info

### Update Checker (for Desktop Apps)

**GET** `/api/updates/check`

- Query params:
  - `repo` (required): Repository full name (e.g., "username/repo")
  - `branch` (optional, default: "main"): Branch name
  - `lastKnownSha` (optional): Last known commit SHA
- Returns:
  ```json
  {
    "hasUpdate": true,
    "latestCommitSha": "abc123...",
    "commitMessage": "Fix bug in service manager",
    "commitAuthor": "John Doe",
    "commitDate": "2026-01-04T19:30:00Z"
  }
  ```

**GET** `/api/updates/all`

- Returns all tracked repositories and their latest commits

**GET** `/api/updates/{repo}/{branch}`

- Get detailed info for a specific repo/branch
- Example: `/api/updates/username%2Frepo/main`

**GET** `/api/updates/health`

- Health check endpoint
- Returns service status and number of tracked repos

## 🔒 Security

### Webhook Secret

Set a webhook secret in `appsettings.json`:

```json
{
  "GitHub": {
    "WebhookSecret": "your-random-secret-here"
  }
}
```

Then use the same secret when configuring the GitHub webhook. The service will verify the signature.

### Generate a Secret

```bash
# Generate a random secret
openssl rand -hex 32
```

## 🌐 Production Deployment

### Option 1: Deploy to Azure App Service

```bash
# Create App Service
az webapp create --resource-group mygroup --plan myplan --name mywebhookservice --runtime "DOTNET|6.0"

# Deploy
dotnet publish -c Release
cd bin/Release/net6.0/publish
zip -r app.zip .
az webapp deployment source config-zip --resource-group mygroup --name mywebhookservice --src app.zip
```

### Option 2: Deploy to AWS (Elastic Beanstalk)

```bash
# Install EB CLI
pip install awsebcli

# Initialize
eb init

# Create environment
eb create webhook-service-env

# Deploy
eb deploy
```

### Option 3: Deploy to Your Own Server

```bash
# Build for Linux
dotnet publish -c Release -r linux-x64 --self-contained

# Copy to server
scp -r bin/Release/net6.0/linux-x64/publish/* user@yourserver:/opt/webhook-service/

# Run with systemd
sudo systemctl start webhook-service
```

### Option 4: Docker

```dockerfile
# Create Dockerfile
FROM mcr.microsoft.com/dotnet/aspnet:6.0
WORKDIR /app
COPY bin/Release/net6.0/publish/ .
EXPOSE 5000
ENTRYPOINT ["dotnet", "WebhookService.dll"]
```

```bash
docker build -t webhook-service .
docker run -p 5000:5000 webhook-service
```

## 🔄 Desktop App Integration

Update the Service Manager desktop app to poll this service instead of GitHub:

```csharp
// Instead of calling GitHub API:
var response = await httpClient.GetAsync(
    $"{webhookServiceUrl}/api/updates/check?repo={repo}&branch={branch}&lastKnownSha={lastSha}");

var result = await response.Content.ReadFromJsonAsync<UpdateCheckResponse>();

if (result.HasUpdate)
{
    // New commit available!
    // Pull changes and restart service
}
```

## 📊 Storage Options

Currently uses **in-memory storage** (ConcurrentDictionary). For production, consider:

### Redis

```csharp
// Install: dotnet add package StackExchange.Redis
services.AddSingleton<IConnectionMultiplexer>(
    ConnectionMultiplexer.Connect("localhost:6379"));
```

### SQL Server

```csharp
// Install: dotnet add package Microsoft.EntityFrameworkCore.SqlServer
services.AddDbContext<WebhookDbContext>(options =>
    options.UseSqlServer(configuration.GetConnectionString("Default")));
```

### Azure Table Storage

```csharp
// Install: dotnet add package Azure.Data.Tables
services.AddSingleton<TableServiceClient>(
    new TableServiceClient(configuration["Azure:StorageConnectionString"]));
```

## 🧪 Testing

```bash
# Run tests
dotnet test

# Test webhook locally with curl
curl -X POST http://localhost:5000/api/webhook/github \
  -H "Content-Type: application/json" \
  -H "X-Hub-Signature-256: sha256=..." \
  -d '{
    "ref": "refs/heads/main",
    "repository": {
      "full_name": "username/repo"
    },
    "head_commit": {
      "id": "abc123",
      "message": "Test commit",
      "author": {
        "name": "Test User"
      },
      "timestamp": "2026-01-04T19:30:00Z"
    }
  }'
```

## 📝 Environment Variables

Set these in production:

```bash
# Required
ASPNETCORE_ENVIRONMENT=Production
ASPNETCORE_URLS=http://0.0.0.0:5000

# Optional
GitHub__WebhookSecret=your-secret
```

## 🚨 Monitoring

Add monitoring with Application Insights, Datadog, or similar:

```csharp
// appsettings.json
{
  "ApplicationInsights": {
    "InstrumentationKey": "your-key"
  }
}

// Program.cs
builder.Services.AddApplicationInsightsTelemetry();
```

## 💾 Rate Limits

This service eliminates GitHub API rate limit issues:

- Desktop apps poll YOUR service (unlimited)
- YOUR service receives webhooks (no limits)
- No more 60 requests/hour limit!

## 🔗 URLs

After deployment, your webhooks will use:

- **Webhook**: `https://yourserver.com/api/webhook/github`
- **Health check**: `https://yourserver.com/api/updates/health`
- **Update check**: `https://yourserver.com/api/updates/check?repo=user/repo&branch=main`
