#requires -Version 5.1
# Test build for Linux (x64 or arm64): a self-contained folder and a .tar.gz with the executable bit set.
# Build it on Windows; the archive is made in WSL so that file modes survive.
param(
    [Parameter(Mandatory)] [string] $TagLibSourceZip,
    [ValidateSet('linux-x64', 'linux-arm64')] [string] $Runtime = 'linux-x64',
    [string] $OutputDirectory,
    [switch] $IncludeAccurateRip
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$desktopProject = 'src/CDInfoWorks.Desktop/CDInfoWorks.Desktop.csproj'
[xml] $desktop = Get-Content -LiteralPath (Join-Path $repo $desktopProject) -Raw
$version = $desktop.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
$name = "CDInfoWorks-$version-$Runtime"
if (!$IncludeAccurateRip) { $name += '-no-accuraterip' }
if (!$OutputDirectory) { $OutputDirectory = Join-Path $repo "artifacts/cd-info-works-$version-$Runtime" }
$archiveSource = Get-Item -LiteralPath $TagLibSourceZip
if ($archiveSource.PSIsContainer) { throw 'Specify the corresponding TagLibSharp source ZIP.' }
if (Test-Path -LiteralPath $OutputDirectory) { throw "Use a new output directory: $OutputDirectory" }

# A RID restore extends the lock files. Work on a copy, as Publish-Windows.ps1 does.
$sourceFiles = & git -C $repo -c core.quotePath=false ls-files --cached --others --exclude-standard -- src
if ($LASTEXITCODE -ne 0 -or !$sourceFiles) { throw 'Could not identify the source files.' }
$output = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$source = Join-Path $output 'publish-source'
foreach ($file in $sourceFiles + @('Directory.Build.props', 'NuGet.Config', 'global.json')) {
    $copy = Join-Path $source $file
    [void](New-Item -ItemType Directory -Force -Path (Split-Path -Parent $copy))
    Copy-Item -LiteralPath (Join-Path $repo $file) -Destination $copy
}

$package = Join-Path $output $name
$accurateRip = $IncludeAccurateRip.IsPresent.ToString().ToLowerInvariant()
Push-Location -LiteralPath $source
try {
    & dotnet publish $desktopProject -c Release -r $Runtime --self-contained true -o $package `
        -p:DebugType=None -p:DebugSymbols=false "-p:EnableAccurateRip=$accurateRip"
    if ($LASTEXITCODE -ne 0) { throw 'Publishing failed.' }
}
finally { Pop-Location }

Remove-Item -Recurse -Force -LiteralPath (Join-Path $package 'tools') -ErrorAction SilentlyContinue # Windows LAME hosts
Rename-Item -LiteralPath (Join-Path $package 'CDInfoWorks.Desktop') -NewName 'cd-info-works'
Copy-Item -LiteralPath (Join-Path $repo 'LICENSE'), (Join-Path $repo 'CHANGELOG.md') -Destination $package
$readme = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $repo 'README.md')
$readme = $readme.Replace('src/CDInfoWorks.Desktop/Language/README.md', 'Language/README.md').Replace('packaging/linux/README-Linux.md', 'README-Linux.md')
[System.IO.File]::WriteAllText((Join-Path $package 'README.md'), $readme) # UTF-8 without a BOM
Copy-Item -LiteralPath (Join-Path $repo 'packaging/linux/cd-info-works.desktop'), (Join-Path $repo 'packaging/linux/README-Linux.md') -Destination $package
Copy-Item -LiteralPath (Join-Path $repo 'packaging/linux/cd-info-works.png') -Destination $package

# License texts of everything in the package, including the bundled .NET runtime.
$packageDocs = (New-Item -ItemType Directory -Path (Join-Path $package 'docs')).FullName
foreach ($file in @('ARCHITECTURE.md', 'PRIVACY.md', 'QUALITY-VALIDATION.md', 'TAG-EDITOR.md', 'THIRD-PARTY-NOTICES.md', 'licenses')) {
    Copy-Item -LiteralPath (Join-Path $repo "docs/$file") -Recurse -Destination $packageDocs
}
Copy-Item -LiteralPath $archiveSource.FullName -Destination (Join-Path $packageDocs 'licenses/TagLibSharp-2.3.0/TagLibSharp-2.3.0-source.zip')
$config = Get-Content -Raw -LiteralPath (Join-Path $package 'CDInfoWorks.Desktop.runtimeconfig.json') | ConvertFrom-Json
$runtimeVersion = ($config.runtimeOptions.includedFrameworks | Where-Object { $_.name -eq 'Microsoft.NETCore.App' }).version
$packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget/packages' }
$runtimePack = Join-Path $packages "microsoft.netcore.app.runtime.$Runtime/$runtimeVersion"
$runtimeDocs = (New-Item -ItemType Directory -Path (Join-Path $packageDocs "licenses/dotnet-runtime-$runtimeVersion")).FullName
Copy-Item -LiteralPath (Join-Path $runtimePack 'LICENSE.TXT'), (Join-Path $runtimePack 'THIRD-PARTY-NOTICES.TXT') -Destination $runtimeDocs

# Owner 0 and no names: tar would otherwise record the packager's user name.
$archive = "$name.tar.gz"
$wslOutput = (& wsl.exe wslpath -a ($output -replace '\\', '/')).Trim()
if ($LASTEXITCODE -ne 0 -or !$wslOutput) { throw 'WSL is needed to make the archive.' }
& wsl.exe -e sh -c "cd '$wslOutput' && chmod +x '$name/cd-info-works' && tar --owner=0 --group=0 --numeric-owner --mode=u+rw,go-w -czf '$archive' '$name' && sha256sum '$archive' > '$archive.sha256'"
if ($LASTEXITCODE -ne 0) { throw 'Making the archive failed.' }
Write-Output (Join-Path $output $archive)
