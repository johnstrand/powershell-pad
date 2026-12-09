[CmdletBinding()]
param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA "Programs\PsPad"),
    [switch]$SelfContained,
    [switch]$CreateShortcut,
    [switch]$AddToPath
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$webDir = Join-Path $repoRoot "web"
$appProj = Join-Path $repoRoot "src\PsPad.App\PsPad.App.csproj"
$monacoLoader = Join-Path $repoRoot "src\PsPad.App\Assets\Monaco\vs\loader.js"

if (-not (Test-Path -LiteralPath $monacoLoader)) {
    Write-Host "Building Monaco editor assets..." -ForegroundColor Cyan
    Push-Location $webDir
    try {
        if (-not (Test-Path -LiteralPath (Join-Path $webDir "node_modules"))) {
            npm install
            if ($LASTEXITCODE -ne 0) { throw "npm install failed." }
        }
        npm run copy-assets
        if ($LASTEXITCODE -ne 0) { throw "npm run copy-assets failed." }
    }
    finally {
        Pop-Location
    }
}

Write-Host "Publishing PsPad to '$InstallDir'..." -ForegroundColor Cyan
if (Test-Path -LiteralPath $InstallDir) {
    Remove-Item -LiteralPath $InstallDir -Recurse -Force
}
New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null

$scFlag = if ($SelfContained) { "true" } else { "false" }
dotnet publish $appProj `
    -c Release `
    -r win-x64 `
    --self-contained $scFlag `
    -o $InstallDir

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

$exePath = Join-Path $InstallDir "PsPad.exe"
if (-not (Test-Path -LiteralPath $exePath)) {
    throw "Expected PsPad.exe at '$exePath' after publish."
}

# Verify System.Management.Automation.dll was NOT copied by PowerShellStandard.Library
$badSma = Join-Path $InstallDir "System.Management.Automation.dll"
if (Test-Path -LiteralPath $badSma) {
    Write-Warning "Removing unexpected System.Management.Automation.dll from publish directory..."
    Remove-Item -LiteralPath $badSma -Force
}

if ($CreateShortcut) {
    $startMenuDir = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs"
    $shortcutPath = Join-Path $startMenuDir "PsPad.lnk"
    $wsh = New-Object -ComObject WScript.Shell
    $sc = $wsh.CreateShortcut($shortcutPath)
    $sc.TargetPath = $exePath
    $sc.WorkingDirectory = $env:USERPROFILE
    $sc.Description = "PsPad - Modern PowerShell Scratchpad"
    $sc.Save()
    Write-Host "Created Start Menu shortcut: $shortcutPath" -ForegroundColor Green
}

if ($AddToPath) {
    $userPath = [Environment]::GetEnvironmentVariable("Path", "User")
    $segments = @()
    if (-not [string]::IsNullOrWhiteSpace($userPath)) {
        $segments = $userPath.Split(';') | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
    }
    $alreadyPresent = $segments | Where-Object { $_.TrimEnd('\') -ieq $InstallDir.TrimEnd('\') }
    if (-not $alreadyPresent) {
        $newPath = ($segments + $InstallDir) -join ';'
        [Environment]::SetEnvironmentVariable("Path", $newPath, "User")
        Write-Host "Added '$InstallDir' to User PATH (restart terminal to pick up)." -ForegroundColor Green
    }
    else {
        Write-Host "'$InstallDir' is already on User PATH." -ForegroundColor Yellow
    }
}

Write-Host ""
Write-Host "PsPad installed successfully!" -ForegroundColor Green
Write-Host "Launch with: $exePath" -ForegroundColor Gray
