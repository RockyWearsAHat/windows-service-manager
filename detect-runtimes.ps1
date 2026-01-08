[CmdletBinding()]
param(
    # Write the merged settings to ProgramData (requires admin in most setups)
    [switch] $WriteProgramData,

    # Alternative output path for the merged JSON (does not require admin if you choose a writable location)
    [string] $WritePath,

    # If set, only prints JSON to stdout (default behavior)
    [switch] $OutputOnly
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Normalize-PathString([string] $p) {
    if ([string]::IsNullOrWhiteSpace($p)) { return $null }
    $p = $p.Trim().Trim('"')
    if ([string]::IsNullOrWhiteSpace($p)) { return $null }
    try { return [Environment]::ExpandEnvironmentVariables($p) } catch { return $p }
}

function First-ExistingFile([string[]] $candidates) {
    foreach ($c in $candidates) {
        $p = Normalize-PathString $c
        if ($p -and (Test-Path -LiteralPath $p -PathType Leaf)) { return $p }
    }
    return $null
}

function First-ExistingDir([string[]] $candidates) {
    foreach ($c in $candidates) {
        $p = Normalize-PathString $c
        if ($p -and (Test-Path -LiteralPath $p -PathType Container)) { return $p }
    }
    return $null
}

function Try-GetAppPath([string] $exeName) {
    $sub = "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\App Paths\\$exeName"

    foreach ($root in @('HKCU:', 'HKLM:')) {
        try {
            $key = Get-ItemProperty -Path (Join-Path $root $sub) -ErrorAction Stop
            $raw = $key.'(default)'
            if (-not $raw) { $raw = $key.'Default' }
            if (-not $raw) { $raw = $key.'""' }
            if (-not $raw) { $raw = $key.$null }
            $p = Normalize-PathString ([string]$raw)
            if ($p -and (Test-Path -LiteralPath $p -PathType Leaf)) { return $p }
        } catch {
            # ignore
        }
    }

    return $null
}

function Try-GetCommandPath([string] $name) {
    try {
        $cmd = Get-Command $name -ErrorAction Stop | Select-Object -First 1
        if ($cmd -and $cmd.Path -and (Test-Path -LiteralPath $cmd.Path -PathType Leaf)) { return $cmd.Path }
    } catch {
        # ignore
    }
    return $null
}

function Try-GetRegistryValue([string] $path, [string] $name) {
    try {
        $v = (Get-ItemProperty -Path $path -ErrorAction Stop).$name
        if ($v) { return [string]$v }
    } catch {
        # ignore
    }
    return $null
}

function Detect-Git() {
    # Prefer current-user resolution first (fast & matches user's environment)
    $cmd = Try-GetCommandPath 'git.exe'
    if ($cmd) { return $cmd }
    $cmd = Try-GetCommandPath 'git'
    if ($cmd) { return $cmd }

    $app = Try-GetAppPath 'git.exe'
    if ($app) { return $app }

    $reg = Try-GetRegistryValue 'HKLM:\\SOFTWARE\\GitForWindows' 'InstallPath'
    if ($reg) {
        $root = Normalize-PathString $reg
        return First-ExistingFile @(
            (Join-Path $root 'cmd\\git.exe'),
            (Join-Path $root 'bin\\git.exe')
        )
    }

    return $null
}

function Detect-Node() {
    # Prefer current-user resolution first (fast & matches user's environment)
    $cmd = Try-GetCommandPath 'node.exe'
    if ($cmd) { return $cmd }
    $cmd = Try-GetCommandPath 'node'
    if ($cmd) { return $cmd }

    $app = Try-GetAppPath 'node.exe'
    if ($app) { return $app }

    $reg = Try-GetRegistryValue 'HKLM:\\SOFTWARE\\Node.js' 'InstallPath'
    if (-not $reg) { $reg = Try-GetRegistryValue 'HKLM:\\SOFTWARE\\WOW6432Node\\Node.js' 'InstallPath' }
    if ($reg) {
        $root = Normalize-PathString $reg
        $cand = Join-Path $root 'node.exe'
        if (Test-Path -LiteralPath $cand -PathType Leaf) { return $cand }
    }

    $pf = ${env:ProgramFiles}
    $pfx86 = ${env:ProgramFiles(x86)}

    return First-ExistingFile @(
        (Join-Path $pf 'nodejs\\node.exe'),
        (Join-Path $pfx86 'nodejs\\node.exe')
    )
}

function Detect-Npm() {
    # Prefer current-user resolution first
    $cmd = Try-GetCommandPath 'npm.cmd'
    if ($cmd) { return $cmd }
    $cmd = Try-GetCommandPath 'npm'
    if ($cmd) { return $cmd }

    $app = Try-GetAppPath 'npm.cmd'
    if ($app) { return $app }

    $node = Detect-Node
    if ($node) {
        $dir = Split-Path -Parent $node
        $cand = Join-Path $dir 'npm.cmd'
        if (Test-Path -LiteralPath $cand -PathType Leaf) { return $cand }
    }

    $pf = ${env:ProgramFiles}
    $pfx86 = ${env:ProgramFiles(x86)}

    return First-ExistingFile @(
        (Join-Path $pf 'nodejs\\npm.cmd'),
        (Join-Path $pfx86 'nodejs\\npm.cmd')
    )
}

function Detect-Python() {
    # Prefer current-user resolution first
    $cmd = Try-GetCommandPath 'python.exe'
    if ($cmd) { return $cmd }
    $cmd = Try-GetCommandPath 'python'
    if ($cmd) { return $cmd }

    $app = Try-GetAppPath 'python.exe'
    if ($app) { return $app }

    # Prefer explicit PythonCore installs (HKLM + HKCU)
    foreach ($root in @('HKLM:', 'HKCU:')) {
        foreach ($base in @(
            "$root\\SOFTWARE\\Python\\PythonCore",
            "$root\\SOFTWARE\\WOW6432Node\\Python\\PythonCore"
        )) {
            try {
                $versions = Get-ChildItem -Path $base -ErrorAction Stop | Select-Object -ExpandProperty PSChildName
                foreach ($v in ($versions | Sort-Object -Descending)) {
                    $ipKey = Join-Path (Join-Path $base $v) 'InstallPath'
                    $installDir = Try-GetRegistryValue $ipKey '(default)'
                    if (-not $installDir) { $installDir = Try-GetRegistryValue $ipKey '' }
                    $installDir = Normalize-PathString $installDir
                    if ($installDir) {
                        $exe = Join-Path $installDir 'python.exe'
                        if (Test-Path -LiteralPath $exe -PathType Leaf) { return $exe }
                    }
                }
            } catch {
                # ignore
            }
        }
    }

    # Python Launcher (py.exe) is often present even when python.exe isn't on PATH.
    $py = First-ExistingFile @(
        (Try-GetAppPath 'py.exe'),
        (Join-Path $env:WINDIR 'System32\\py.exe'),
        (Try-GetCommandPath 'py.exe'),
        (Try-GetCommandPath 'py')
    )

    if ($py) {
        # If py.exe exists, still try to locate a python.exe near it (rare) or fall back to python on PATH.
        $maybe = Join-Path (Split-Path -Parent $py) 'python.exe'
        if (Test-Path -LiteralPath $maybe -PathType Leaf) { return $maybe }
    }

    return $null
}

function Detect-DotNetDir() {
    $dotnet = First-ExistingFile @(
        (Try-GetAppPath 'dotnet.exe'),
        (Join-Path ${env:ProgramFiles} 'dotnet\\dotnet.exe'),
        (Try-GetCommandPath 'dotnet.exe'),
        (Try-GetCommandPath 'dotnet')
    )

    if ($dotnet) { return (Split-Path -Parent $dotnet) }
    return $null
}

function Detect-JavaBinDir() {
    $javaHome = Normalize-PathString $env:JAVA_HOME
    if ($javaHome) {
        $bin = Join-Path $javaHome 'bin'
        if (Test-Path -LiteralPath (Join-Path $bin 'java.exe') -PathType Leaf) { return $bin }
    }

    $java = First-ExistingFile @(
        (Try-GetAppPath 'java.exe'),
        (Try-GetCommandPath 'java.exe'),
        (Try-GetCommandPath 'java')
    )

    if ($java) { return (Split-Path -Parent $java) }

    $pf = ${env:ProgramFiles}
    return First-ExistingDir @(
        (Join-Path $pf 'Java\\bin')
    )
}

function Detect-GoBinDir() {
    $goroot = Normalize-PathString $env:GOROOT
    if ($goroot) {
        $bin = Join-Path $goroot 'bin'
        if (Test-Path -LiteralPath (Join-Path $bin 'go.exe') -PathType Leaf) { return $bin }
    }

    $go = First-ExistingFile @(
        (Try-GetAppPath 'go.exe'),
        'C:\\Go\\bin\\go.exe',
        (Try-GetCommandPath 'go.exe'),
        (Try-GetCommandPath 'go')
    )

    if ($go) { return (Split-Path -Parent $go) }
    return $null
}

function Detect-RustCargoBinDir() {
    $home = Normalize-PathString $env:USERPROFILE
    if ($home) {
        $bin = Join-Path $home '.cargo\\bin'
        if (Test-Path -LiteralPath (Join-Path $bin 'cargo.exe') -PathType Leaf) { return $bin }
    }

    $cargo = First-ExistingFile @(
        (Try-GetAppPath 'cargo.exe'),
        (Try-GetCommandPath 'cargo.exe'),
        (Try-GetCommandPath 'cargo')
    )

    if ($cargo) { return (Split-Path -Parent $cargo) }
    return $null
}

function Detect-CMakeBinDir() {
    $cmake = First-ExistingFile @(
        (Try-GetAppPath 'cmake.exe'),
        (Join-Path ${env:ProgramFiles} 'CMake\\bin\\cmake.exe'),
        (Try-GetCommandPath 'cmake.exe'),
        (Try-GetCommandPath 'cmake')
    )

    if ($cmake) { return (Split-Path -Parent $cmake) }
    return $null
}

function Detect-MavenBinDir() {
    foreach ($envName in @('MAVEN_HOME', 'M2_HOME')) {
        $home = Normalize-PathString (Get-Item -Path "Env:$envName" -ErrorAction SilentlyContinue).Value
        if ($home) {
            $bin = Join-Path $home 'bin'
            if (Test-Path -LiteralPath (Join-Path $bin 'mvn.cmd') -PathType Leaf) { return $bin }
        }
    }

    $mvn = First-ExistingFile @(
        (Try-GetAppPath 'mvn.cmd'),
        (Try-GetCommandPath 'mvn.cmd'),
        (Try-GetCommandPath 'mvn')
    )

    if ($mvn) { return (Split-Path -Parent $mvn) }
    return $null
}

function Detect-GradleBinDir() {
    $home = Normalize-PathString $env:GRADLE_HOME
    if ($home) {
        $bin = Join-Path $home 'bin'
        if (Test-Path -LiteralPath (Join-Path $bin 'gradle.bat') -PathType Leaf) { return $bin }
    }

    $gradle = First-ExistingFile @(
        (Try-GetAppPath 'gradle.bat'),
        (Try-GetCommandPath 'gradle.bat'),
        (Try-GetCommandPath 'gradle')
    )

    if ($gradle) { return (Split-Path -Parent $gradle) }
    return $null
}

function Detect-PHPBinDir() {
    $php = First-ExistingFile @(
        (Try-GetAppPath 'php.exe'),
        (Try-GetCommandPath 'php.exe'),
        (Try-GetCommandPath 'php'),
        'C:\\xampp\\php\\php.exe'
    )
    if ($php) { return (Split-Path -Parent $php) }

    # Common stacks: WAMP/Laragon (avoid recursion)
    foreach ($pattern in @(
        'C:\\wamp64\\bin\\php\\*\\php.exe',
        'C:\\wamp\\bin\\php\\*\\php.exe',
        'C:\\laragon\\bin\\php\\*\\php.exe'
    )) {
        try {
            $match = Get-ChildItem -Path $pattern -ErrorAction SilentlyContinue | Select-Object -First 1
            if ($match) { return (Split-Path -Parent $match.FullName) }
        } catch { }
    }

    return $null
}

function Detect-RubyBinDir() {
    $ruby = First-ExistingFile @(
        (Try-GetAppPath 'ruby.exe'),
        (Try-GetCommandPath 'ruby.exe'),
        (Try-GetCommandPath 'ruby')
    )
    if ($ruby) { return (Split-Path -Parent $ruby) }

    foreach ($cand in @('C:\\Ruby*\\bin\\ruby.exe', "$env:ProgramFiles\\Ruby*\\bin\\ruby.exe", "$env:ProgramFiles(x86)\\Ruby*\\bin\\ruby.exe")) {
        try {
            $match = Get-ChildItem -Path $cand -ErrorAction SilentlyContinue | Select-Object -First 1
            if ($match -and (Test-Path -LiteralPath $match.FullName -PathType Leaf)) { return (Split-Path -Parent $match.FullName) }
        } catch { }
    }

    return $null
}

function Detect-PerlBinDir() {
    $perl = First-ExistingFile @(
        (Try-GetAppPath 'perl.exe'),
        (Try-GetCommandPath 'perl.exe'),
        (Try-GetCommandPath 'perl'),
        'C:\\Strawberry\\perl\\bin\\perl.exe'
    )
    if ($perl) { return (Split-Path -Parent $perl) }
    return $null
}

function Detect-RBinDir() {
    $r = First-ExistingFile @(
        (Try-GetAppPath 'R.exe'),
        (Try-GetAppPath 'Rscript.exe'),
        (Try-GetCommandPath 'R.exe'),
        (Try-GetCommandPath 'Rscript.exe'),
        (Try-GetCommandPath 'R'),
        (Try-GetCommandPath 'Rscript')
    )
    if ($r) { return (Split-Path -Parent $r) }

    try {
        $match = Get-ChildItem -Path "$env:ProgramFiles\\R\\R-*\\bin\\R.exe" -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($match) { return (Split-Path -Parent $match.FullName) }
    } catch { }

    return $null
}

function Detect-JuliaBinDir() {
    $julia = First-ExistingFile @(
        (Try-GetAppPath 'julia.exe'),
        (Try-GetCommandPath 'julia.exe'),
        (Try-GetCommandPath 'julia')
    )
    if ($julia) { return (Split-Path -Parent $julia) }

    # Avoid deep recursion: check common patterns
    try {
        $match = Get-ChildItem -Path "$env:ProgramFiles\\Julia*\\bin\\julia.exe" -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($match) { return (Split-Path -Parent $match.FullName) }
    } catch { }

    try {
        $match = Get-ChildItem -Path "$env:LOCALAPPDATA\\Programs\\Julia*\\bin\\julia.exe" -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($match) { return (Split-Path -Parent $match.FullName) }
    } catch { }

    return $null
}

function Detect-DenoBinDir() {
    $deno = First-ExistingFile @(
        (Try-GetAppPath 'deno.exe'),
        (Try-GetCommandPath 'deno.exe'),
        (Try-GetCommandPath 'deno'),
        (Join-Path $env:USERPROFILE '.deno\\bin\\deno.exe'),
        (Join-Path $env:LOCALAPPDATA 'deno\\deno.exe')
    )
    if ($deno) { return (Split-Path -Parent $deno) }
    return $null
}

function Detect-BunBinDir() {
    $bun = First-ExistingFile @(
        (Try-GetAppPath 'bun.exe'),
        (Try-GetCommandPath 'bun.exe'),
        (Try-GetCommandPath 'bun'),
        (Join-Path $env:USERPROFILE '.bun\\bin\\bun.exe')
    )
    if ($bun) { return (Split-Path -Parent $bun) }
    return $null
}

function Detect-FlutterBinDir() {
    foreach ($envName in @('FLUTTER_HOME','FLUTTER_ROOT')) {
        $home = Normalize-PathString (Get-Item -Path "Env:$envName" -ErrorAction SilentlyContinue).Value
        if ($home) {
            $bin = Join-Path $home 'bin'
            if (Test-Path -LiteralPath (Join-Path $bin 'flutter.bat') -PathType Leaf) { return $bin }
            if (Test-Path -LiteralPath (Join-Path $bin 'flutter') -PathType Leaf) { return $bin }
        }
    }

    $flutter = First-ExistingFile @(
        (Try-GetAppPath 'flutter.bat'),
        (Try-GetCommandPath 'flutter.bat'),
        (Try-GetCommandPath 'flutter')
    )
    if ($flutter) { return (Split-Path -Parent $flutter) }

    # Common manual install location
    $cand = 'C:\\src\\flutter\\bin'
    if (Test-Path -LiteralPath (Join-Path $cand 'flutter.bat') -PathType Leaf) { return $cand }
    return $null
}

function Detect-DartSdkBinDir([string] $flutterBinDir) {
    # If Flutter is installed, Dart SDK is typically under flutter\bin\cache\dart-sdk\bin
    if ($flutterBinDir) {
        try {
            $flutterRoot = Split-Path -Parent $flutterBinDir
            $dartBin = Join-Path $flutterRoot 'bin\\cache\\dart-sdk\\bin'
            if (Test-Path -LiteralPath (Join-Path $dartBin 'dart.exe') -PathType Leaf) { return $dartBin }
        } catch { }
    }

    $dart = First-ExistingFile @(
        (Try-GetAppPath 'dart.exe'),
        (Try-GetCommandPath 'dart.exe'),
        (Try-GetCommandPath 'dart')
    )
    if ($dart) { return (Split-Path -Parent $dart) }
    return $null
}

function Detect-NodeUserGlobalBinDir() {
    # npm global bins on Windows often end up in %AppData%\npm
    try {
        $appData = [Environment]::GetFolderPath('ApplicationData')
        if ($appData) {
            $npmBin = Join-Path $appData 'npm'
            if (Test-Path -LiteralPath $npmBin -PathType Container) { return $npmBin }
        }
    } catch { }
    return $null
}

function Detect-ComposerBinDir() {
    # Composer installs vendor bins to %AppData%\Composer\vendor\bin
    try {
        $appData = [Environment]::GetFolderPath('ApplicationData')
        if ($appData) {
            $bin = Join-Path $appData 'Composer\\vendor\\bin'
            if (Test-Path -LiteralPath $bin -PathType Container) { return $bin }
        }
    } catch { }
    return $null
}

function Detect-VsWhereExe() {
    $vswhere = First-ExistingFile @(
        (Try-GetAppPath 'vswhere.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\\Installer\\vswhere.exe')
    )
    return $vswhere
}

function Detect-MSBuildBinDir() {
    # Try known locations first
    foreach ($p in @(
        "$env:ProgramFiles\\Microsoft Visual Studio\\2022\\BuildTools\\MSBuild\\Current\\Bin\\MSBuild.exe",
        "$env:ProgramFiles\\Microsoft Visual Studio\\2022\\Community\\MSBuild\\Current\\Bin\\MSBuild.exe",
        "$env:ProgramFiles(x86)\\Microsoft Visual Studio\\2019\\BuildTools\\MSBuild\\Current\\Bin\\MSBuild.exe",
        "$env:ProgramFiles(x86)\\Microsoft Visual Studio\\2019\\Community\\MSBuild\\Current\\Bin\\MSBuild.exe"
    )) {
        $exe = Normalize-PathString $p
        if ($exe -and (Test-Path -LiteralPath $exe -PathType Leaf)) { return (Split-Path -Parent $exe) }
    }

    # Use vswhere if available (avoid recursive scanning)
    $vswhere = Detect-VsWhereExe
    if ($vswhere) {
        try {
            $installPath = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -property installationPath 2>$null
            $installPath = Normalize-PathString ([string]$installPath)
            if ($installPath) {
                $msbuild = First-ExistingFile @(
                    (Join-Path $installPath 'MSBuild\\Current\\Bin\\MSBuild.exe'),
                    (Join-Path $installPath 'MSBuild\\15.0\\Bin\\MSBuild.exe')
                )
                if ($msbuild) { return (Split-Path -Parent $msbuild) }
            }
        } catch { }
    }

    return $null
}

function Detect-ClangBinDir() {
    $clang = First-ExistingFile @(
        (Try-GetCommandPath 'clang.exe'),
        (Try-GetCommandPath 'clang'),
        (Try-GetAppPath 'clang.exe'),
        (Join-Path ${env:ProgramFiles} 'LLVM\\bin\\clang.exe')
    )
    if ($clang) { return (Split-Path -Parent $clang) }

    # VS clang tools
    $vswhere = Detect-VsWhereExe
    if ($vswhere) {
        try {
            $installPath = & $vswhere -latest -products * -property installationPath 2>$null
            $installPath = Normalize-PathString ([string]$installPath)
            if ($installPath) {
                $c = First-ExistingFile @(
                    (Join-Path $installPath 'VC\\Tools\\Llvm\\bin\\clang.exe'),
                    (Join-Path $installPath 'VC\\Tools\\Llvm\\x64\\bin\\clang.exe')
                )
                if ($c) { return (Split-Path -Parent $c) }
            }
        } catch { }
    }

    return $null
}

function Detect-GccBinDir() {
    $gcc = First-ExistingFile @(
        (Try-GetCommandPath 'gcc.exe'),
        (Try-GetCommandPath 'gcc'),
        (Try-GetAppPath 'gcc.exe'),
        'C:\\msys64\\mingw64\\bin\\gcc.exe',
        'C:\\msys64\\ucrt64\\bin\\gcc.exe',
        'C:\\msys64\\clang64\\bin\\gcc.exe',
        'C:\\mingw64\\bin\\gcc.exe',
        'C:\\MinGW\\bin\\gcc.exe'
    )
    if ($gcc) { return (Split-Path -Parent $gcc) }
    return $null
}

function Detect-MsvcClBinDir() {
    # If cl.exe is already resolvable in this session
    $cl = First-ExistingFile @(
        (Try-GetCommandPath 'cl.exe'),
        (Try-GetCommandPath 'cl')
    )
    if ($cl) { return (Split-Path -Parent $cl) }

    $vswhere = Detect-VsWhereExe
    if (-not $vswhere) { return $null }

    try {
        $installPath = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath 2>$null
        $installPath = Normalize-PathString ([string]$installPath)
        if (-not $installPath) { return $null }

        # Use wildcard patterns (fast) rather than recursion
        foreach ($pattern in @(
            "$installPath\\VC\\Tools\\MSVC\\*\\bin\\Hostx64\\x64\\cl.exe",
            "$installPath\\VC\\Tools\\MSVC\\*\\bin\\Hostx86\\x86\\cl.exe",
            "$installPath\\VC\\Tools\\MSVC\\*\\bin\\Hostx64\\x86\\cl.exe",
            "$installPath\\VC\\Tools\\MSVC\\*\\bin\\Hostx86\\x64\\cl.exe"
        )) {
            $match = Get-ChildItem -Path $pattern -ErrorAction SilentlyContinue | Select-Object -First 1
            if ($match) { return (Split-Path -Parent $match.FullName) }
        }
    } catch { }

    return $null
}

function Add-PathEntry([System.Collections.Generic.List[string]] $list, [string] $dir) {
    $dir = Normalize-PathString $dir
    if (-not $dir) { return }
    if (-not (Test-Path -LiteralPath $dir -PathType Container)) { return }

    foreach ($existing in $list) {
        if ($existing -and ($existing.Trim().Trim('"') -ieq $dir)) { return }
    }

    [void]$list.Add($dir)
}

function Load-Existing([string] $path) {
    if (-not $path) { return $null }
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return $null }

    try {
        $raw = Get-Content -LiteralPath $path -Raw
        if ([string]::IsNullOrWhiteSpace($raw)) { return $null }
        return $raw | ConvertFrom-Json
    } catch {
        return $null
    }
}

# ---- detect
$git = Detect-Git
$node = Detect-Node
$npm = Detect-Npm
$python = Detect-Python

$flutterBin = Detect-FlutterBinDir
$dartBin = Detect-DartSdkBinDir $flutterBin

$extra = New-Object 'System.Collections.Generic.List[string]'

# Add dirs for the main four
foreach ($p in @($git, $node, $npm, $python)) {
    if ($p) { Add-PathEntry $extra (Split-Path -Parent $p) }
}

# Add common toolchains used by RepoBootstrapper
Add-PathEntry $extra (Detect-DotNetDir)
Add-PathEntry $extra (Detect-JavaBinDir)
Add-PathEntry $extra (Detect-GoBinDir)
Add-PathEntry $extra (Detect-RustCargoBinDir)
Add-PathEntry $extra (Detect-CMakeBinDir)
Add-PathEntry $extra (Detect-MavenBinDir)
Add-PathEntry $extra (Detect-GradleBinDir)

# Additional common runtimes (for running apps and for install scripts)
Add-PathEntry $extra (Detect-PHPBinDir)
Add-PathEntry $extra (Detect-RubyBinDir)
Add-PathEntry $extra (Detect-PerlBinDir)
Add-PathEntry $extra (Detect-RBinDir)
Add-PathEntry $extra (Detect-JuliaBinDir)
Add-PathEntry $extra (Detect-DenoBinDir)
Add-PathEntry $extra (Detect-BunBinDir)
Add-PathEntry $extra $flutterBin
Add-PathEntry $extra $dartBin

# Common package manager bin dirs
Add-PathEntry $extra (Detect-NodeUserGlobalBinDir)
Add-PathEntry $extra (Detect-ComposerBinDir)

# Build tools (helps CMake/.NET builds when present)
Add-PathEntry $extra (Detect-MSBuildBinDir)

# Compilers / native toolchains
Add-PathEntry $extra (Detect-ClangBinDir)
Add-PathEntry $extra (Detect-GccBinDir)
Add-PathEntry $extra (Detect-MsvcClBinDir)

$detected = [ordered]@{
    GitExePath = $git
    NodeExePath = $node
    NpmCmdPath = $npm
    PythonExePath = $python
    AdditionalPathEntries = $extra
}

function Merge-Settings($existing, $detected) {
    # Preserve explicit user overrides if they exist and still point to a file.
    $out = [ordered]@{}

    foreach ($k in @('GitExePath','NodeExePath','NpmCmdPath','PythonExePath')) {
        $ex = $null
        try { $ex = $existing.$k } catch { }
        $ex = Normalize-PathString $ex

        if ($ex -and (Test-Path -LiteralPath $ex -PathType Leaf)) {
            $out[$k] = $ex
        } else {
            $out[$k] = $detected[$k]
        }
    }

    $mergedPaths = New-Object 'System.Collections.Generic.List[string]'

    try {
        foreach ($p in @($existing.AdditionalPathEntries)) { Add-PathEntry $mergedPaths $p }
    } catch {
        # ignore
    }

    foreach ($p in @($detected.AdditionalPathEntries)) { Add-PathEntry $mergedPaths $p }

    $out['AdditionalPathEntries'] = $mergedPaths
    return $out
}

$programDataDir = Join-Path $env:ProgramData 'ServiceManager'
$programDataFile = Join-Path $programDataDir 'runtimes.json'

$existing = Load-Existing $programDataFile
$merged = Merge-Settings $existing $detected

$json = $merged | ConvertTo-Json -Depth 6

if ($OutputOnly -or (-not $WriteProgramData -and -not $WritePath)) {
    $json
    exit 0
}

if ($WriteProgramData) {
    New-Item -ItemType Directory -Path $programDataDir -Force | Out-Null
    Set-Content -LiteralPath $programDataFile -Value $json -Encoding UTF8
}

if ($WritePath) {
    $dir = Split-Path -Parent $WritePath
    if ($dir -and -not (Test-Path -LiteralPath $dir -PathType Container)) {
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
    }
    Set-Content -LiteralPath $WritePath -Value $json -Encoding UTF8
}

# Always print JSON (useful for logs/piping)
$json
