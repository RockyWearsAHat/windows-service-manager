# Complete Setup Guide

## Understanding How This Works

### For Developers (You - Setting Up the App)

You need to create **ONE** GitHub OAuth App that will be used by **ALL** users of your application.

**What you're setting up:**

- A GitHub OAuth App (created once on your GitHub account)
- The app's Client ID goes in your `.env` file
- This Client ID is **public** - it's safe to distribute with your app

**What happens:**

- You create the OAuth app once
- You configure the `.env` file with your Client ID
- You build and distribute the application
- Every user who runs the app can login with **their own** GitHub account
- They'll see **their own** repositories and branches

### For End Users (People Using Your App)

**They don't need to set up anything!** They just:

1. Run the ServiceManager.exe
2. Click "Login with GitHub"
3. Authorize the app on GitHub's website
4. Select their repositories and branches visually

---

## Developer Setup (One-Time)

### Step 1: Create GitHub OAuth App

1. Go to: https://github.com/settings/developers
2. Click **"New OAuth App"**
3. Fill in:
   ```
   Application name: Windows Service Manager
   Homepage URL: https://github.com/yourusername/service-manager
   Authorization callback URL: http://localhost:8754/callback
   ```
4. Click **"Register application"**

### Step 2: Get Your Client ID

After creating the app, GitHub shows you:

- **Client ID** - Copy this (looks like: `Ov23liABCD1234567890`)
- **Client Secret** - **NOT NEEDED!** Leave this empty - the app uses PKCE for security

> **🔒 Security Note**: This app uses **PKCE (Proof Key for Code Exchange)**, which is the industry-standard secure OAuth flow for desktop applications. PKCE eliminates the need for a client secret, which would be insecure to embed in a desktop app anyway!

### Step 3: Configure Environment Variables

**Option A: Using .env file (Recommended)**

1. Open the `.env` file in the project root
2. Replace the placeholder with **only your Client ID**:
   ```
   GITHUB_CLIENT_ID=Ov23liABCD1234567890
   GITHUB_CLIENT_SECRET=
   ```
3. Save the file

> **Important**: Leave `GITHUB_CLIENT_SECRET` empty! The app doesn't need it thanks to PKCE.

**Option B: Using System Environment Variables**

On Windows:

1. Press `Win + X` → System → Advanced system settings
2. Click "Environment Variables"
3. Under "User variables", click "New"
4. Variable name: `GITHUB_CLIENT_ID`
5. Variable value: Your Client ID
6. Click OK

### Step 4: Build the Application

```bash
dotnet build -c Release
```

The executable will be in: `bin\Release\net6.0-windows\ServiceManager.exe`

### Step 5: Distribute

When you distribute the app, you have two options:

**Option A: Include .env file (Simpler)**

- Copy the `.env` file alongside `ServiceManager.exe`
- Users can run the app immediately

**Option B: Compiled-in (More secure)**

- Set environment variables before building
- The settings will be baked into the build
- Users don't need any configuration

---

## User Experience Flow

### What Users See:

1. **Open the App**

   - Run ServiceManager.exe as Administrator
   - Navigate to "Install Service" → "Git Monitoring" tab

2. **Enable Git Monitoring**

   - Check "Enable Git Monitoring"
   - Click "Configure Git Monitoring..."

3. **Login with GitHub**

   - Click "Login with GitHub" button
   - Browser opens to GitHub's official authorization page
   - GitHub asks: "Windows Service Manager wants to access your repositories"
   - User clicks "Authorize"

4. **Visual Configuration**

   - Dropdown shows **their** repositories
   - Select a repository → dropdown shows **that repo's** branches
   - Select a branch
   - Choose local path (or use detected git path)
   - Click Save

5. **Service Monitoring**
   - Service is created with git monitoring
   - App checks for new commits on the selected branch
   - Restarts service automatically when updates detected

---

## Security & Privacy

### What You Store:

- GitHub Client ID (public, safe to share)
- No passwords or tokens in code

### What GitHub Stores:

- Users authorize **your app** to access **their repos**
- They can revoke access anytime at: https://github.com/settings/applications

### What Users Control:

- They see exactly what permissions are requested
- They authorize with their GitHub password (never shared with your app)
- They can revoke access to your app at any time
- OAuth tokens are in memory only during the session

---

## Troubleshooting

### "GitHub Client ID is not configured"

**Problem:** The `.env` file is missing or empty

**Solution:**

1. Check that `.env` file exists next to ServiceManager.exe
2. Verify it contains: `GITHUB_CLIENT_ID=your_actual_id`
3. Restart the application

### "Failed to start callback listener"

**Problem:** Port 8754 is already in use

**Solution:**

1. Close any other apps using port 8754
2. Or change the port in `GitHubAuthService.cs` (line with CallbackUrl)

### Users Can't See Their Private Repos

**Problem:** The `repo` scope wasn't granted

**Solution:**

1. User needs to re-authorize the app
2. On GitHub's authorization page, ensure they see "Repositories: Read and write access"

### "Invalid redirect_uri"

**Problem:** The callback URL in GitHub OAuth App doesn't match

**Solution:**

1. Go to https://github.com/settings/developers
2. Edit your OAuth App
3. Ensure "Authorization callback URL" is exactly: `http://localhost:8754/callback`

---

## Example .env File

```env
# Your GitHub OAuth App Client ID
GITHUB_CLIENT_ID=Ov23liABCD1234567890

# Client Secret (optional, can be left empty for desktop apps)
GITHUB_CLIENT_SECRET=

# Add more settings as needed
# DISCORD_CLIENT_ID=your_discord_id_here
```

---

## Benefits of This Approach

✅ **One-Time Setup** - You configure once, all users benefit  
✅ **User-Friendly** - Users just click "Login with GitHub"  
✅ **Secure** - No passwords stored, uses GitHub's OAuth  
✅ **Visual** - Users see their repos/branches in dropdowns  
✅ **Standard** - Works exactly like website OAuth  
✅ **Revocable** - Users can revoke access anytime  
✅ **No Manual Config** - No copying tokens or paths

---

## What Each User Sees When They Login

1. **Before Login:** Empty repository and branch dropdowns
2. **Clicks "Login with GitHub"**
3. **Browser Opens:** GitHub's authorization page
4. **GitHub Shows:**
   - "Windows Service Manager by [YourGitHubUsername]"
   - "This application will be able to:"
   - "✓ Read and write access to code"
   - "✓ Read access to profile"
5. **User Clicks "Authorize"**
6. **Browser Shows:** "✓ Authentication Successful! You can close this window."
7. **Back in App:**
   - Status shows: "Logged in as: [their username]"
   - Repository dropdown fills with **their** repos
   - They select a repo → branches dropdown fills
   - They select a branch → monitoring configured!

**Every user sees their own data. Your OAuth app is just the bridge that makes it work!**
