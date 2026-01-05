# Windows Service Manager with GitHub Integration

A GUI application for managing Windows services with full GitHub OAuth integration - just like NSSM, but with visual git monitoring!

## 🎯 Key Features

✅ **Visual Service Management** - No command line needed!  
✅ **GitHub OAuth Integration** - Login with your GitHub account  
✅ **Visual Repository Selection** - See your repos and branches in dropdowns  
✅ **Git Monitoring** - Auto-restart services when new commits are pushed  
✅ **Script Support** - Run .bat, .cmd, .ps1, .py, .js, .vbs files as services  
✅ **Environment Variables** - Easy configuration via .env file

---

## 🚀 Quick Start for Developers

### 1. Create GitHub OAuth App

1. Go to: https://github.com/settings/developers
2. Click **"New OAuth App"**
3. Fill in:
   ```
   Application name: Windows Service Manager
   Homepage URL: https://github.com/yourusername/service-manager
   Authorization callback URL: http://localhost:8754/callback
   ```
4. Click **"Register application"**
5. Copy your **Client ID**

### 2. Configure Environment Variables

Edit the `.env` file in the project root:

```env
GITHUB_CLIENT_ID=Ov23liYourActualClientIdHere
GITHUB_CLIENT_SECRET=
```

> **Note**: Client Secret is optional for desktop applications

### 3. Build

```bash
dotnet build -c Release
```

The executable will be at: `bin\Release\net6.0-windows\ServiceManager.exe`

---

## 👥 How End Users Will Use This

### No Setup Required for Users!

1. **Run ServiceManager.exe** (as Administrator)
2. **Click "Install Service"**
3. **Configure Service**:

   - Enter service name, display name, description
   - Select executable or script file
   - Configure startup options

4. **Enable Git Monitoring** (Optional):

   - Check "Enable Git Monitoring"
   - Click "Configure Git Monitoring..."
   - Click "Login with GitHub"
   - Browser opens to GitHub → Authorize the app
   - Select your repository from dropdown
   - Select branch from dropdown
   - Choose local path
   - Click Save

5. **Install & Start** - Service monitors git and auto-restarts on updates!

## Requirements

- **Operating System**: Windows 7 or later
- **.NET Runtime**: .NET 6.0 or later
- **Permissions**: Must run as Administrator (UAC elevation required)

## Installation

1. Build the project:

   ```bash
   cd ServiceManager
   dotnet build -c Release
   ```

2. Run the application (requires administrator privileges):
   ```bash
   cd bin\Release\net6.0-windows
   ServiceManager.exe
   ```

The application will automatically prompt for administrator elevation if not already running with elevated privileges.

## Usage

### Installing a New Service

1. Click the **"Install Service"** button in the toolbar
2. Fill in the required information:
   - **Service Name**: Unique identifier (alphanumeric and underscores only)
   - **Display Name**: Friendly name shown in services list
   - **Description**: Brief description of what the service does
   - **Executable Path**: Browse to select your .exe, .bat, .cmd, .ps1, or other executable file
   - **Arguments**: (Optional) Command-line arguments for the executable
   - **Working Directory**: (Optional) Directory where the service will run
   - **Startup Type**: Choose when the service starts
3. Configure advanced options (optional):
   - Enable/disable restart on failure
   - Set restart delay in seconds
4. Click **"Install"** to create the service

### Managing Existing Services

- **Start**: Select a stopped service and click **"Start"**
- **Stop**: Select a running service and click **"Stop"**
- **Restart**: Select a running service and click **"Restart"**
- **Uninstall**: Select a managed service and click **"Uninstall"** (confirmation required)
- **Refresh**: Click **"Refresh"** to manually update the service list

### Filtering Services

Check the **"Show only managed services"** checkbox to view only services created with this application. Uncheck to see all Windows services on the system.

## Technical Details

### Architecture

```
ServiceManager/
├── Models/
│   ├── ServiceConfiguration.cs    # Service config data model
│   └── ServiceInfo.cs             # Service information display model
├── Services/
│   ├── WindowsServiceManager.cs   # Core service operations
│   └── ConfigurationManager.cs    # JSON config persistence
├── Forms/
│   ├── MainForm.cs                # Main application window
│   └── InstallServiceForm.cs      # Service installation dialog
└── Program.cs                     # Application entry point
```

### Service Installation

Services are installed using Windows `sc.exe` command-line utility, called programmatically via `Process.Start()`. This provides full control over service creation with all standard Windows service features.

### Service Control

Service start/stop/restart operations use the .NET `ServiceController` class, which provides a managed wrapper around Windows Service Control Manager APIs.

### Configuration Storage

Service metadata (descriptions, executable paths, arguments, environment variables) is stored in JSON format at:

```
C:\ProgramData\ServiceManager\services.json
```

This allows the application to track which services it manages and preserve additional configuration beyond what Windows stores natively.

### Administrator Privileges

The application requires administrator privileges because Windows service management operations require elevated permissions. The app manifest is configured with `requireAdministrator` to automatically request UAC elevation on startup.

## Supported Input Types

The application can create services from various types of executables:

- **.exe files**: Standard Windows executables
- **.bat/.cmd files**: Batch scripts
- **.ps1 files**: PowerShell scripts
- Any executable file with optional command-line arguments

## Examples

### Example 1: Simple Executable

- **Executable**: `C:\MyApp\server.exe`
- **Arguments**: (empty)
- **Working Directory**: `C:\MyApp`
- **Startup Type**: Automatic

### Example 2: Node.js Application

- **Executable**: `C:\Program Files\nodejs\node.exe`
- **Arguments**: `C:\MyApp\server.js`
- **Working Directory**: `C:\MyApp`
- **Startup Type**: Automatic

### Example 3: Python Script

- **Executable**: `C:\Python\python.exe`
- **Arguments**: `C:\Scripts\monitor.py --port 8080`
- **Working Directory**: `C:\Scripts`
- **Startup Type**: Automatic (Delayed)

### Example 4: Batch File

- **Executable**: `C:\Scripts\backup.bat`
- **Arguments**: (empty)
- **Working Directory**: `C:\Scripts`
- **Startup Type**: Manual

## Limitations

- Services must be uninstalled through this application or Windows Services Manager
- Environment variables configuration UI is planned for future releases
- Custom service accounts must be configured via Windows Services Manager
- Service dependencies are not yet supported in the UI

## Future Enhancements

- Environment variables editor
- Custom service account configuration
- Service dependencies management
- Log file viewer
- Service templates
- Import/export service configurations
- Scheduled service operations

## Troubleshooting

### "Administrator Required" Warning

The application needs administrator privileges to manage services. Right-click the executable and select "Run as administrator".

### Service Won't Start

- Verify the executable path is correct and the file exists
- Check that the working directory is valid
- Ensure the executable has proper permissions
- Check Windows Event Viewer for detailed error messages

### Service Not Showing Up

- Click the "Refresh" button to reload the service list
- Check if you have "Show only managed services" enabled
- Verify the service was installed successfully (check Windows Services Manager)

## License

This project is provided as-is for managing Windows services.

## Contributing

Contributions are welcome! Please ensure any pull requests maintain the existing code structure and include appropriate error handling.

## Support

For issues or questions, please check:

- Windows Event Viewer for service-specific errors
- Application status bar for operation feedback
- This README for usage guidelines
