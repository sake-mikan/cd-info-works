#requires -Version 5.1
# Builds the Windows setup from a package folder that Publish-Windows.ps1 made, next to its ZIP.
param(
    [Parameter(Mandatory)] [string] $PackageDirectory,
    [string] $Iscc,
    # Only for testing the wizard: read and write first-time settings under this folder instead of %LOCALAPPDATA%.
    [string] $TestUserRoot,
    [string] $OutputDirectory
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$package = (Resolve-Path -LiteralPath $PackageDirectory).Path
$name = Split-Path -Leaf $package
if ($name -notmatch '^CDInfoWorks-(\d+\.\d+\.\d+)-win-x64(-no-accuraterip)?$') { throw "Not a package folder: $package" }
$version = $Matches[1]
if (!(Test-Path -LiteralPath (Join-Path $package 'CD Info Works.exe') -PathType Leaf)) { throw 'The package has no CD Info Works.exe.' }

if (!$Iscc) {
    $Iscc = @(
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
    ) | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
}
if (!$Iscc) { throw 'Install Inno Setup 6 (winget install JRSoftware.InnoSetup) or pass -Iscc.' }

$output = if ($OutputDirectory) { $OutputDirectory } else { Split-Path -Parent $package }
$defines = @()
if ($TestUserRoot) { $defines += "/DTestUserRoot=$TestUserRoot" }
$baseName = "$name-setup"
& $Iscc /Q "/DAppVersion=$version" "/DPackageDir=$package" "/DOutputBaseName=$baseName" "/O$output" @defines (Join-Path $repo 'installer\CDInfoWorks.iss')
if ($LASTEXITCODE -ne 0) { throw "Building the setup failed (ISCC exit code $LASTEXITCODE)." }

$setup = Join-Path $output "$baseName.exe"
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $setup).Hash.ToLowerInvariant()
"$hash  $baseName.exe" | Set-Content -Encoding Ascii -LiteralPath "$setup.sha256"
Write-Output $setup
Write-Output "$setup.sha256"
