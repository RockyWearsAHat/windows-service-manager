# GitHub OAuth Setup Instructions

This application uses **genuine OAuth 2.0 authentication** with GitHub, just like a website!

## How It Works

1. **Click "Login with GitHub"** in the Git Configuration dialog
2. **Your browser opens** to GitHub's official authorization page
3. **Authorize the application** - GitHub handles all security
4. **Automatic redirect** back to the application
5. **Done!** - You're securely authenticated

## For Developers: Setting Up Your Own OAuth App

To use this application, you need to register a GitHub OAuth App:

### Step 1: Create GitHub OAuth App

1. Go to: https://github.com/settings/developers
2. Click **"New OAuth App"**
3. Fill in the details:
   - **Application name**: Windows Service Manager (or your choice)
   - **Homepage URL**: `https://github.com/yourusername/service-manager` (or any valid URL)
   - **Authorization callback URL**: `http://localhost:8754/callback`
4. Click **"Register application"**

### Step 2: Get Your Client ID

1. After creating the app, you'll see your **Client ID**
2. Copy this Client ID

### Step 3: Update the Code

Open `Services/GitHubAuthService.cs` and update line 13:

```csharp
private const string ClientId = "YOUR_CLIENT_ID_HERE";
```

Replace `YOUR_CLIENT_ID_HERE` with your actual Client ID from GitHub.

### Step 4: Client Secret (Optional for Desktop Apps)

For desktop applications, you typically **don't need a client secret**. GitHub allows public OAuth apps for desktop/mobile applications. The current implementation works without a client secret by leaving it empty:

```csharp
private const string ClientSecret = ""; // Leave empty for public desktop app
```

If you want extra security and GitHub requires it, you can generate a client secret and add it, but this is **not recommended** for desktop apps as the secret would be visible in the compiled code.

### Step 5: Rebuild

```bash
dotnet build -c Release
```

## Security Features

✅ **State Parameter**: CSRF protection using random state tokens  
✅ **Localhost Callback**: No external server needed, runs locally  
✅ **HTTPS to GitHub**: All communication with GitHub uses HTTPS  
✅ **Token Exchange**: Authorization code is exchanged for access token  
✅ **No Token Storage**: Tokens are only kept in memory during the session  
✅ **Beautiful UI**: Professional success/error pages in the browser

## User Experience

When users authenticate:

1. Application explains what will happen
2. Browser opens to GitHub's official site
3. User sees exactly what permissions are requested (repo + user)
4. User authorizes with their GitHub credentials
5. Beautiful success page confirms authentication
6. Window can be closed, user returns to app
7. App confirms authentication with user's GitHub username

This is **exactly how OAuth works on websites** - secure, professional, and user-friendly!

## Permissions Requested

The app requests these scopes:

- **`repo`** - Access to repositories (read, list branches, etc.)
- **`user`** - Read user profile information (username, email)

Users can review these on the GitHub authorization page before approving.
