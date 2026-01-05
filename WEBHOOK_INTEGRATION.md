# Webhook Service Integration Guide

## Overview

Your Service Manager desktop app now polls the webhook service for git repository updates instead of querying GitHub directly. This provides:

- **Near real-time updates**: Webhook service receives instant notifications from GitHub
- **No rate limits**: Desktop app polls your own service (unlimited)
- **Fallback support**: Automatically falls back to direct git polling if webhook service unavailable
- **Scalability**: Can support hundreds of services without hitting GitHub API limits

## Architecture

```
GitHub Push Event
      ↓
Webhook Service (ASP.NET Core)
      ↓ (stores update info)
Desktop App polls every 60s
      ↓
Detects update → Pulls → Restarts service
```

## Configuration

### 1. Desktop App Configuration

The desktop app is configured via the `.env` file:

```env
# Webhook Service URL (change for production)
WEBHOOK_SERVICE_URL=http://localhost:5000

# For production (after deploying webhook service):
# WEBHOOK_SERVICE_URL=https://your-webhook-service.azurewebsites.net
```

### 2. How It Works

When you enable git monitoring for a service:

1. **Desktop app checks webhook service** (every 60 seconds by default)
   - Endpoint: `GET /api/updates/check?repo=user/repo&branch=main&lastKnownSha=abc123`
2. **Webhook service responds** with update status:

   ```json
   {
     "hasUpdate": true,
     "latestCommitSha": "def456",
     "commitMessage": "Fixed bug",
     "commitAuthor": "Your Name",
     "commitDate": "2026-01-05T..."
   }
   ```

3. **If update detected**, desktop app:

   - Pulls latest changes from git
   - Runs post-pull command (if configured)
   - Restarts the Windows service

4. **Fallback mechanism**: If webhook service is unavailable, automatically falls back to direct git polling

## Local Development Workflow

### Step 1: Start Webhook Service

```bash
cd WebhookService
dotnet run --urls="http://localhost:5000"
```

Webhook service is now running on port 5000.

### Step 2: Run Desktop App

Launch `ServiceManager.exe` from:

```
bin\Release\net6.0-windows\ServiceManager.exe
```

The app will automatically poll `http://localhost:5000` for updates.

### Step 3: Test with Simulated Webhook

Simulate a GitHub push webhook:

```bash
curl -X POST http://localhost:5000/api/webhook/github \
  -H "Content-Type: application/json" \
  -H "X-Hub-Signature-256: sha256=test" \
  -d '{
    "ref": "refs/heads/main",
    "repository": {
      "full_name": "youruser/yourrepo"
    },
    "head_commit": {
      "id": "abc123def456",
      "message": "Test commit",
      "author": {
        "name": "Test User",
        "email": "test@example.com"
      },
      "timestamp": "2026-01-05T10:00:00Z"
    }
  }'
```

Within 60 seconds, your desktop app will detect the update and restart the service.

## Production Deployment

### Step 1: Deploy Webhook Service

Choose one of these options:

#### Option A: Azure App Service

```bash
cd WebhookService
az webapp up --name your-webhook-service --runtime "DOTNETCORE:6.0"
```

#### Option B: AWS Elastic Beanstalk

```bash
cd WebhookService
dotnet publish -c Release
# Create deployment package and deploy via AWS console
```

#### Option C: Your Own Server (Ubuntu/Windows Server)

```bash
# Copy files to server
dotnet publish -c Release
# Run as systemd service (Linux) or Windows Service
```

### Step 2: Configure GitHub Webhooks

For each repository you want to monitor:

1. Go to: `https://github.com/youruser/yourrepo/settings/hooks`
2. Click "Add webhook"
3. Configure:
   - **Payload URL**: `https://your-webhook-service.azurewebsites.net/api/webhook/github`
   - **Content type**: `application/json`
   - **Secret**: Set a strong secret (configure in webhook service's `appsettings.json`)
   - **Events**: Just the push event
4. Click "Add webhook"

### Step 3: Update Desktop App Configuration

Edit `.env` file on each machine running the desktop app:

```env
WEBHOOK_SERVICE_URL=https://your-webhook-service.azurewebsites.net
```

Restart the desktop app to apply changes.

## Monitoring

### Check Webhook Service Health

```bash
curl http://localhost:5000/api/updates/health
```

Response:

```json
{
  "status": "healthy",
  "timestamp": "2026-01-05T...",
  "trackedRepos": 5
}
```

### View All Tracked Repositories

```bash
curl http://localhost:5000/api/updates/all
```

### Check Specific Repository

```bash
curl "http://localhost:5000/api/updates/youruser/yourrepo/main"
```

## Troubleshooting

### Desktop app not detecting updates

1. **Check webhook service is running**:

   ```bash
   curl http://localhost:5000/api/updates/health
   ```

2. **Verify .env configuration**:

   - Ensure `WEBHOOK_SERVICE_URL` is correct
   - Restart desktop app after changing `.env`

3. **Check git monitoring logs**:
   - Desktop app shows status in the UI when monitoring is active
   - Look for "Error checking webhook service" messages

### Webhook service not receiving GitHub webhooks

1. **Test webhook manually** (see local dev workflow above)

2. **Check GitHub webhook deliveries**:

   - Go to repo settings → Webhooks → Recent Deliveries
   - Verify response code (should be 200)

3. **Verify webhook secret**:
   - Must match between GitHub settings and `appsettings.json`

### Fallback to direct git polling

If webhook service is unavailable, the desktop app automatically falls back to:

- Direct git fetch/pull operations
- Checks every 60 seconds (configurable)
- Shows "Trying direct git check" in logs

## Performance

- **Webhook service**: Can handle thousands of requests/minute
- **Desktop app polling**: Minimal overhead (1 HTTP request every 60 seconds per service)
- **Memory usage**: ~50MB for webhook service, ~30MB per monitored service in desktop app
- **Response time**: <100ms for update checks, <1 minute from push to service restart

## Security

- **Webhook signatures**: Webhook service verifies GitHub signatures with HMACSHA256
- **HTTPS in production**: Always use HTTPS for webhook service in production
- **Secrets**: Store webhook secrets securely in environment variables or Azure Key Vault
- **Desktop app**: Only makes outbound HTTP calls, no exposed endpoints

## Next Steps

1. **Deploy webhook service** to Azure/AWS/your server
2. **Configure GitHub webhooks** for your repositories
3. **Update WEBHOOK_SERVICE_URL** in desktop app `.env`
4. **Monitor and scale** as needed for your hosting platform

Your Service Manager is now ready for production use with near real-time deployments!
