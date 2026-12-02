<#
.SYNOPSIS
    Tests, publishes and optionally installs Quota Rings.

.DESCRIPTION
    Runs the unit tests, then publishes a single-file QuotaRings.exe to build\publish.
    By default the build is self-contained (no .NET runtime needed). With -Install it replaces
    %LOCALAPPDATA%\Programs\QuotaRings, keeping the previous copy until the new one is in place,
    adds a Start menu shortcut and starts the app.

.EXAMPLE
    .\build.ps1                 # test and publish
    .\build.ps1 -Install        # test, publish, install and start
    .\build.ps1 -SkipTests -FrameworkDependent
#>
param(
    [switch]$Install,
    [switch]$SkipTests,
    # Smaller download that needs the .NET 9 Desktop Runtime installed.
    [switch]$FrameworkDependent,
    [string]$Runtime = "win-x64"
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$publish = Join-Path $root "build\publish"

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw "The .NET 9 SDK is required: https://dotnet.microsoft.com/download/dotnet/9.0"
}

if (-not $SkipTests) {
    dotnet test (Join-Path $root "QuotaRings.sln") --configuration Release
    if ($LASTEXITCODE -ne 0) { throw "Tests failed." }
}

if (Test-Path $publish) { Remove-Item -Recurse -Force $publish }
$selfContained = if ($FrameworkDependent) { "false" } else { "true" }
dotnet publish (Join-Path $root "src\QuotaRings\QuotaRings.csproj") --configuration Release --runtime $Runtime `
    --self-contained $selfContained --output $publish `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=$selfContained `
    -p:DebugType=none
if ($LASTEXITCODE -ne 0) { throw "Publish failed." }
$exe = Join-Path $publish "QuotaRings.exe"
if (-not (Test-Path $exe)) { throw "Publish did not produce QuotaRings.exe." }
Write-Host "Built $exe"

if (-not $Install) { return }

$target = Join-Path $env:LOCALAPPDATA "Programs\QuotaRings"
$staging = "$target.new"
$previous = "$target.old"

# Stage the new copy first, so a failed copy leaves the installed app untouched.
if (Test-Path $staging) { Remove-Item -Recurse -Force $staging }
Copy-Item -Recurse $publish $staging

Get-Process QuotaRings -ErrorAction SilentlyContinue | ForEach-Object {
    $_.CloseMainWindow() | Out-Null
    if (-not $_.WaitForExit(3000)) { $_.Kill(); $_.WaitForExit() }
}

if (Test-Path $previous) { Remove-Item -Recurse -Force $previous }
if (Test-Path $target) { Rename-Item $target $previous }
try {
    Rename-Item $staging $target
} catch {
    if (Test-Path $previous) { Rename-Item $previous $target }
    throw
}
if (Test-Path $previous) { Remove-Item -Recurse -Force $previous }

$shortcut = Join-Path ([Environment]::GetFolderPath("Programs")) "Quota Rings.lnk"
$shell = New-Object -ComObject WScript.Shell
$link = $shell.CreateShortcut($shortcut)
$link.TargetPath = Join-Path $target "QuotaRings.exe"
$link.WorkingDirectory = $target
$link.Description = "Quota Rings"
$link.Save()

Start-Process (Join-Path $target "QuotaRings.exe")
Write-Host "Installed to $target and started. Start menu: Quota Rings."
