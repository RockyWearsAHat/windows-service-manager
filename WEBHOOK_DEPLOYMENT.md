# Complete Webhook Setup Guide

## Architecture Overview

```
GitHub Repository
       ↓ (push event)
   [Webhook]
       ↓
Your Webhook Service (Cloud/Server)
   [Stores latest commit]
       ↑ (polls every 60s)
Desktop Service Manager App
```

## Benefits

✅ **Real-time updates** - Webhooks fire instantly when code is pushed  
✅ **No rate limits** - Desktop apps poll YOUR service, not GitHub  
✅ **Scalable** - One service handles webhooks for all users  
✅ **Simple** - Desktop apps just call a simple REST API  
✅ **Future-ready** - Foundation for your hosting platform

---

## Setup Instructions

### Part 1: Deploy the Webhook Service

#### Option A: Quick Test with ngrok (Local Development)

1. **Start the service locally:**

   ```bash
   cd WebhookService
   dotnet run
   ```

   Service runs on `http://localhost:5000`

2. **Expose with ngrok:**

   ```bash
   # Install ngrok from https://ngrok.com
   ngrok http 5000
   ```

   Note the HTTPS URL (e.g., `https://abc123.ngrok.io`)

3. **Test it:**
   ```bash
   curl https://your-ngrok-url.ngrok.io/api/updates/health
   ```

#### Option B: Deploy to Azure (Production)

```bash
# Login to Azure
az login

# Create resource group
az group create --name ServiceManagerRG --location eastus

# Create App Service plan
az appservice plan create --name ServiceManagerPlan --resource-group ServiceManagerRG --sku B1 --is-linux

# Create web app
az webapp create --resource-group ServiceManagerRG --plan ServiceManagerPlan --name your-webhook-service --runtime "DOTNET|6.0"

# Deploy
cd WebhookService
dotnet publish -c Release
cd bin/Release/net6.0/publish
zip -r ../app.zip .
az webapp deployment source config-zip --resource-group ServiceManagerRG --name your-webhook-service --src ../app.zip

# Your service is now at: https://your-webhook-service.azurewebsites.net
```

#### Option C: Deploy to Your Own Linux Server

```bash
# Build for Linux
dotnet publish -c Release -r linux-x64 --self-contained

# Copy to server
scp -r bin/Release/net6.0/linux-x64/publish/* user@yourserver:/opt/webhook-service/

# SSH to server
ssh user@yourserver

# Create systemd service
sudo nano /etc/systemd/system/webhook-service.service
```

```ini
[Unit]
Description=Service Manager Webhook API
After=network.target

[Service]
Type=simple
User=www-data
WorkingDirectory=/opt/webhook-service
ExecStart=/opt/webhook-service/WebhookService
Restart=always
Environment=ASPNETCORE_ENVIRONMENT=Production
Environment=ASPNETCORE_URLS=http://0.0.0.0:5000

[Install]
WantedBy=multi-user.target
```

```bash
# Start service
sudo systemctl daemon-reload
sudo systemctl enable webhook-service
sudo systemctl start webhook-service

# Check status
sudo systemctl status webhook-service

# Set up nginx reverse proxy
sudo nano /etc/nginx/sites-available/webhook
```

```nginx
server {
    listen 80;
    server_name your-domain.com;

    location / {
        proxy_pass http://localhost:5000;
        proxy_http_version 1.1;
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection keep-alive;
        proxy_set_header Host $host;
        proxy_cache_bypass $http_upgrade;
    }
}
```

```bash
sudo ln -s /etc/nginx/sites-available/webhook /etc/nginx/sites-enabled/
sudo nginx -t
sudo systemctl restart nginx

# Get SSL certificate
sudo certbot --nginx -d your-domain.com
```

---

### Part 2: Configure GitHub Webhook

1. **Go to your GitHub repository**
2. **Settings** → **Webhooks** → **Add webhook**
3. **Fill in:**
   - **Payload URL**:
     - ngrok: `https://your-ngrok-url.ngrok.io/api/webhook/github`
     - Azure: `https://your-webhook-service.azurewebsites.net/api/webhook/github`
     - Own server: `https://your-domain.com/api/webhook/github`
   - **Content type**: `application/json`
   - **Secret**: Generate with `openssl rand -hex 32` and add to `appsettings.json`
   - **Which events**: Select "Just the push event"
   - **Active**: ✓ Checked
4. **Click "Add webhook"**

5. **Test it:**
   - Push a commit to your repo
   - Check webhook deliveries in GitHub settings
   - Should see green checkmark with 200 response

---

### Part 3: Update Desktop App

Add the webhook service URL to `.env`:

```env
GITHUB_CLIENT_ID=your_github_client_id
GITHUB_CLIENT_SECRET=
WEBHOOK_SERVICE_URL=https://your-webhook-service.azurewebsites.net
```

The desktop app will now poll your webhook service instead of GitHub directly.

---

## Testing

### Test Webhook Receiving

```bash
# Push code to your repo
git commit -m "Test webhook" --allow-empty
git push

# Check if webhook was received
curl "https://your-service.com/api/updates/check?repo=username/repo&branch=main"

# Should return:
# {
#   "hasUpdate": true,
#   "latestCommitSha": "abc123...",
#   "commitMessage": "Test webhook",
#   "commitAuthor": "Your Name",
#   "commitDate": "2026-01-04T19:30:00Z"
# }
```

### Test Desktop App Polling

```bash
# Run Service Manager
# Enable git monitoring on a service
# Configure it with your repo/branch
# Push a commit
# Watch Service Manager detect the update and restart the service!
```

---

## Monitoring

### View Logs

**Azure:**

```bash
az webapp log tail --resource-group ServiceManagerRG --name your-webhook-service
```

**Own Server:**

```bash
sudo journalctl -u webhook-service -f
```

### Health Check

```bash
curl https://your-service.com/api/updates/health
```

---

## Scaling

### For Production Use:

1. **Add Redis for storage:**

   ```bash
   dotnet add package StackExchange.Redis
   ```

   Replace `RepoUpdateStore` with Redis implementation

2. **Add database for audit log:**
   Track all webhook events for debugging

3. **Add authentication:**
   Require API keys from desktop apps

4. **Add rate limiting:**
   Prevent abuse from desktop apps

5. **Add monitoring:**
   Application Insights, Datadog, etc.

---

## Multiple Repositories

The service automatically handles multiple repos:

- Each desktop app can monitor different repos
- Service stores updates for all of them
- Each gets independent webhook notifications

---

## Troubleshooting

### Webhook not firing:

- Check GitHub webhook deliveries tab
- Look for error responses
- Verify signature if using secret

### Desktop app not detecting updates:

- Check WEBHOOK_SERVICE_URL in `.env`
- Verify service is running: `curl https://your-service.com/api/updates/health`
- Check desktop app logs

### Service not receiving webhooks:

- Ensure firewall allows incoming connections
- Verify nginx/reverse proxy configuration
- Check SSL certificate is valid

---

## Cost Estimate

**Azure B1 Plan**: ~$13/month

- Handles 1000s of webhooks/day
- Supports 100+ desktop app clients
- 1.75GB RAM, 100GB storage

**AWS t2.micro**: ~$8/month

- Similar capabilities
- Free tier available

**Own Server**: $5-20/month

- VPS from Digital Ocean, Linode, etc.
- Full control

---

## Next Steps

1. ✅ Deploy webhook service to cloud
2. ✅ Configure GitHub webhooks
3. ✅ Update desktop app to use service
4. ✅ Test end-to-end
5. ⏭️ Add Redis for production
6. ⏭️ Add monitoring/alerts
7. ⏭️ Scale as needed
