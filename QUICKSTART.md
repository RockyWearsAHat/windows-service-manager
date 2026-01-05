# Quick Start Guide - Windows Service Manager

## Fixed Issues ✓

1. **Folder structure flattened** - All source files are now at `/Service Manager/` level
2. **Administrator elevation improved** - App now offers to restart with admin rights automatically
3. **Better error handling** - Service enumeration errors now show helpful messages

## Running the Application

### Option 1: From Build Output

```bash
cd "bin\Release\net6.0-windows"
.\ServiceManager.exe
```

### Option 2: Using dotnet run

```bash
cd "C:\Users\Alex\Desktop\Service Manager"
dotnet run
```

⚠️ **IMPORTANT**: The application MUST run with administrator privileges!

When you launch the app:

1. If not running as admin, you'll see a prompt asking to restart as administrator
2. Click "Yes" to automatically restart with elevated privileges
3. Click "No" to continue (but most features will fail without admin rights)

## Current Build Locations

- **Debug Build**: `bin\Debug\net6.0-windows\ServiceManager.exe`
- **Release Build**: `bin\Release\net6.0-windows\ServiceManager.exe`

## Testing the Application

1. **Run as Administrator**:

   - Right-click `ServiceManager.exe`
   - Select "Run as administrator"
   - OR click "Yes" when the app prompts for elevation

2. **View Services**:

   - The main window should load showing all Windows services
   - Services managed by this app will have a light blue background
   - Check "Show only managed services" to filter

3. **Install a Test Service**:
   - Click "Install Service" button
   - Fill in the form (try a simple .bat or .exe file)
   - Click "Install"
   - The service should appear in the list

## Troubleshooting

### "Failed to enumerate Windows services"

- **Cause**: Not running as administrator
- **Solution**: Restart the application as administrator (right-click → Run as administrator)

### "App meant for windows & not applicable to other operating systems"

- **Cause**: .NET detected you're not running with sufficient privileges
- **Solution**: This error should now be caught and show a better message asking for admin rights

### Empty Service List

- Click the "Refresh" button
- Make sure you're running as administrator
- Check Windows Event Viewer for any service-related errors

### Can't Install Services

- Verify the executable path exists
- Make sure you're running as administrator
- Check that the service name is unique (alphanumeric and underscores only)

## Project Structure

```
Service Manager/
├── Models/                    # Data models
│   ├── ServiceConfiguration.cs
│   └── ServiceInfo.cs
├── Services/                  # Business logic
│   ├── WindowsServiceManager.cs
│   └── ConfigurationManager.cs
├── Forms/                     # UI
│   ├── MainForm.cs
│   └── InstallServiceForm.cs
├── Program.cs                 # Entry point
├── app.manifest              # Admin elevation config
├── ServiceManager.csproj     # Project file
└── README.md                 # Full documentation

Configuration Storage:
C:\ProgramData\ServiceManager\services.json
```

## Next Steps

1. Test installing a simple service (e.g., a batch file)
2. Try starting/stopping the service
3. Check the service appears in Windows Services (services.msc)
4. Try uninstalling the service

## Building for Distribution

To create a standalone executable:

```bash
cd "C:\Users\Alex\Desktop\Service Manager"
dotnet publish -c Release -r win-x64 --self-contained true /p:PublishSingleFile=true
```

The executable will be in: `bin\Release\net6.0-windows\win-x64\publish\ServiceManager.exe`

This creates a single .exe file that includes the .NET runtime - no need for users to install .NET separately!

## Need Help?

- Check [README.md](README.md) for full documentation
- Review Windows Event Viewer for service errors
- Ensure administrator privileges are granted
