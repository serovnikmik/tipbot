[CmdletBinding()]
param(
    [string]$InstallRoot = 'C:\TipStreamers.bot',
    [switch]$InstallUpdater,
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$TaskRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$InstallRoot = [System.IO.Path]::GetFullPath($InstallRoot)
$AppRoot = Join-Path $InstallRoot 'app'
$DeployRoot = Join-Path $AppRoot 'TipBot'
$Project = Join-Path $TaskRoot 'src\TipBot\TipBot.csproj'
$UpdaterProject = Join-Path $TaskRoot 'src\TipBotUpdater\TipBotUpdater.csproj'
$BuildOutput = Join-Path $TaskRoot 'src\TipBot\bin\x64\Release\net48'
$UpdaterOutput = Join-Path $TaskRoot 'src\TipBotUpdater\bin\x64\Release\net48'
$StagedBuildOutput = Join-Path $TaskRoot 'bin'
$StagedUpdaterOutput = Join-Path $TaskRoot 'updater'

function Assert-HostClosedGlobally {
    if (Get-Process -Name 'Streamer.bot' -ErrorAction SilentlyContinue) {
        throw 'Streamer.bot is running. Close it yourself before deployment; this script will not stop it.'
    }
}

# Never stop or alter a running host. This check is global, including fixture deployments.
Assert-HostClosedGlobally

if (-not $SkipBuild) {
    if (-not (Test-Path -LiteralPath $Project -PathType Leaf)) {
        throw 'TipBot source project is absent. In the friend release, rerun with -SkipBuild to deploy the staged binaries.'
    }
    & dotnet build $Project --configuration Release --nologo -p:Platform=x64
    if ($LASTEXITCODE -ne 0) { throw "TipBot build failed with exit code $LASTEXITCODE." }
    if ($InstallUpdater) {
        & dotnet build $UpdaterProject --configuration Release --nologo -p:Platform=x64
        if ($LASTEXITCODE -ne 0) { throw "TipBotUpdater build failed with exit code $LASTEXITCODE." }
    }
}
elseif (Test-Path -LiteralPath (Join-Path $StagedBuildOutput 'TipBot.dll') -PathType Leaf) {
    # A friend release has prebuilt runtime binaries at its root instead of source output.
    $BuildOutput = $StagedBuildOutput
}
if ($InstallUpdater -and
    (Test-Path -LiteralPath (Join-Path $StagedUpdaterOutput 'TipBotUpdater.exe') -PathType Leaf)) {
    $UpdaterOutput = $StagedUpdaterOutput
}

$required = @('TipBot.dll', 'System.Data.SQLite.dll', 'e_sqlite3.dll',
    'System.Net.WebSockets.Client.dll', 'System.Net.WebSockets.dll', 'System.Runtime.Serialization.dll',
    'System.Runtime.Serialization.Formatters.dll', 'System.Runtime.Serialization.Json.dll',
    'System.Runtime.Serialization.Primitives.dll', 'System.Runtime.Serialization.Xml.dll')
foreach ($name in $required) {
    $path = Join-Path $BuildOutput $name
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "Required build artifact is missing: $path"
    }
}

$extensionExampleSource = Join-Path $TaskRoot 'config\extension.local.example.json'
if (-not (Test-Path -LiteralPath $extensionExampleSource -PathType Leaf)) {
    throw "Required public extension config example is missing: $extensionExampleSource"
}

$updaterRequired = @('TipBotUpdater.exe', 'TipBotUpdater.exe.config')
if ($InstallUpdater) {
    foreach ($name in $updaterRequired) {
        $path = Join-Path $UpdaterOutput $name
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            throw "Required updater artifact is missing: $path"
        }
    }
}

$overlayFiles = @('overlay\index.html', 'admin\index.html', 'marker\index.html',
    'assets\tip-frame.png', 'assets\tip-frame-empty.png', 'assets\tip-button-inactive-112x50.png',
    'assets\rakiyana_avatar_icon.png', 'assets\twitch-profile-icon.png', 'assets\twitch-moderator-badge.png',
    'assets\fonts\radiance-light.otf', 'assets\Ui_coins.mp3')
foreach ($name in $overlayFiles) {
    $path = Join-Path $TaskRoot $name
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "Required local-overlay asset is missing: $path"
    }
}

Assert-HostClosedGlobally
$bin = Join-Path $DeployRoot 'bin'
$data = Join-Path $DeployRoot 'data'
$config = Join-Path $DeployRoot 'config'
$overlay = Join-Path $DeployRoot 'overlay'
$assets = Join-Path $DeployRoot 'assets'
$avatars = Join-Path $data 'avatars'
New-Item -ItemType Directory -Force -Path $bin, $data, $config, $overlay, $assets, $avatars | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $assets 'fonts') | Out-Null

# v2 keeps updater and backups outside the runtime payload. Preserve any old nested backup.
$nestedUpdater = Join-Path $DeployRoot 'updater'
if ([System.IO.Directory]::Exists($nestedUpdater)) {
    Remove-Item -LiteralPath $nestedUpdater -Recurse -Force
}
$nestedBackups = Join-Path $DeployRoot 'backups'
if ([System.IO.Directory]::Exists($nestedBackups)) {
    $nestedBackupArchive = Join-Path $InstallRoot 'backups\nested-TipBot'
    if ([System.IO.Directory]::Exists($nestedBackupArchive) -or [System.IO.File]::Exists($nestedBackupArchive)) {
        throw "Cannot preserve nested TipBot backups because $nestedBackupArchive already exists."
    }
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $nestedBackupArchive) | Out-Null
    Move-Item -LiteralPath $nestedBackups -Destination $nestedBackupArchive
}

foreach ($name in $overlayFiles) {
    $destination = Join-Path $DeployRoot $name
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $destination) | Out-Null
    Copy-Item -LiteralPath (Join-Path $TaskRoot $name) -Destination $destination -Force
}

foreach ($name in $required) {
    Copy-Item -LiteralPath (Join-Path $BuildOutput $name) -Destination (Join-Path $bin $name) -Force
}
if ($InstallUpdater) {
    $updater = Join-Path $InstallRoot 'updater'
    New-Item -ItemType Directory -Force -Path $updater | Out-Null
    foreach ($name in $updaterRequired) {
        Copy-Item -LiteralPath (Join-Path $UpdaterOutput $name) -Destination (Join-Path $updater $name) -Force
    }
}
$pdb = Join-Path $BuildOutput 'TipBot.pdb'
if (Test-Path -LiteralPath $pdb -PathType Leaf) {
    Copy-Item -LiteralPath $pdb -Destination (Join-Path $bin 'TipBot.pdb') -Force
}

$runtimeConfig = Join-Path $config 'settings.json'
if (-not (Test-Path -LiteralPath $runtimeConfig -PathType Leaf)) {
    Copy-Item -LiteralPath (Join-Path $TaskRoot 'config\settings.json') -Destination $runtimeConfig
}
Copy-Item -LiteralPath $extensionExampleSource -Destination (Join-Path $config 'extension.local.example.json') -Force

Write-Host "TipBot deployed to $DeployRoot"
if ($InstallUpdater) {
    Write-Host "Updater deployed to $(Join-Path $InstallRoot 'updater')"
}
Write-Host 'Local overlay after TipBot Startup: http://127.0.0.1:18765/overlay (next free port is logged if occupied).'
Write-Host 'Optional visual demo: http://127.0.0.1:18765/overlay?demo=1'
Write-Host 'Admin panel: http://127.0.0.1:18765/admin (browser or OBS Custom Browser Dock).'
Write-Host 'Import install.patched.sb first, then tipbot.sb. No host process was started or stopped.'
