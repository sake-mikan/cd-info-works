#requires -Version 5.1
param(
    [Parameter(Mandatory)] [string] $TagLibSourceZip,
    [string] $RuntimeVersion = '10.0.15',
    [string] $OutputDirectory,
    [switch] $IncludeAccurateRip,
    # Only for testing the updater: build the package as another version than the project's.
    [string] $PackageVersion
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$desktopProject = 'src/CDInfoWorks.Desktop/CDInfoWorks.Desktop.csproj'
[xml] $desktop = Get-Content -LiteralPath (Join-Path $repo $desktopProject) -Raw
$version = $desktop.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
$versionProperty = @()
if ($PackageVersion) {
    if ($PackageVersion -notmatch '^\d+\.\d+\.\d+$') { throw 'Use a version such as 1.3.0.' }
    $version = $PackageVersion
    $versionProperty = @("-p:Version=$PackageVersion")
}
$archiveSource = Get-Item -LiteralPath $TagLibSourceZip
if ($archiveSource.PSIsContainer) { throw 'Specify the corresponding TagLibSharp source ZIP.' }

$runtimeRoot = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'dotnet'
$dotnet = Join-Path $runtimeRoot 'dotnet.exe'
$runtimeFxr = Join-Path $runtimeRoot "host/fxr/$RuntimeVersion/hostfxr.dll"
$runtimeFramework = Join-Path $runtimeRoot "shared/Microsoft.NETCore.App/$RuntimeVersion"
if (!(Test-Path -LiteralPath $runtimeFxr -PathType Leaf) -or
    !(Test-Path -LiteralPath (Join-Path $runtimeFramework 'coreclr.dll') -PathType Leaf)) {
    throw "Install the Windows x64 .NET runtime $RuntimeVersion before packaging."
}

$name = "CDInfoWorks-$version-win-x64"
$outputName = "cd-info-works-$version"
if (!$IncludeAccurateRip) {
    $name += '-no-accuraterip'
    $outputName += '-local-verification'
}
if (!$OutputDirectory) { $OutputDirectory = Join-Path $repo "artifacts/$outputName" }
if (Test-Path -LiteralPath $OutputDirectory) {
    throw "Use a new output directory: $OutputDirectory"
}

# The Windows RID restore may extend the portable lock files. Work on a copy.
$sourceFiles = & git -C $repo -c core.quotePath=false ls-files --cached --others --exclude-standard -- src
if ($LASTEXITCODE -ne 0 -or !$sourceFiles) { throw 'Could not identify the source files.' }
$output = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$source = Join-Path $output 'publish-source'
foreach ($file in $sourceFiles + @('Directory.Build.props', 'NuGet.Config', 'global.json')) {
    $copy = Join-Path $source $file
    [void](New-Item -ItemType Directory -Force -Path (Split-Path -Parent $copy))
    Copy-Item -LiteralPath (Join-Path $repo $file) -Destination $copy
}

$published = Join-Path $output 'publish-output'
$accurateRip = $IncludeAccurateRip.IsPresent.ToString().ToLowerInvariant()
Push-Location -LiteralPath $source
try {
    & $dotnet publish $desktopProject -c Release -r win-x64 --self-contained false -o $published `
        -p:AppHostRelativeDotNet=runtime -p:DebugType=None -p:DebugSymbols=false "-p:EnableAccurateRip=$accurateRip" @versionProperty
    if ($LASTEXITCODE -ne 0) { throw 'Publishing failed.' }
}
finally { Pop-Location }

$package = (New-Item -ItemType Directory -Path (Join-Path $output $name)).FullName
Copy-Item -Path (Join-Path $published '*') -Destination $package -Recurse -Exclude '*.pdb'
Rename-Item -LiteralPath (Join-Path $package 'CDInfoWorks.Desktop.exe') -NewName 'CD Info Works.exe'

$packageFxr = (New-Item -ItemType Directory -Path (Join-Path $package "runtime/host/fxr/$RuntimeVersion")).FullName
$packageFramework = (New-Item -ItemType Directory -Path (Join-Path $package 'runtime/shared/Microsoft.NETCore.App')).FullName
Copy-Item -LiteralPath $runtimeFxr -Destination $packageFxr
Copy-Item -LiteralPath $runtimeFramework -Destination $packageFramework -Recurse
Copy-Item -LiteralPath (Join-Path $runtimeRoot 'LICENSE.txt'), (Join-Path $runtimeRoot 'ThirdPartyNotices.txt') `
    -Destination (Join-Path $package 'runtime')

$packageDocs = (New-Item -ItemType Directory -Path (Join-Path $package 'docs')).FullName
foreach ($file in @('ARCHITECTURE.md', 'PRIVACY.md', 'QUALITY-VALIDATION.md', 'TAG-EDITOR.md', 'THIRD-PARTY-NOTICES.md', 'licenses')) {
    Copy-Item -LiteralPath (Join-Path $repo "docs/$file") -Recurse -Destination $packageDocs
}
Copy-Item -LiteralPath $archiveSource.FullName -Destination (Join-Path $packageDocs 'licenses/TagLibSharp-2.3.0/TagLibSharp-2.3.0-source.zip')
Copy-Item -LiteralPath (Join-Path $repo 'LICENSE'), (Join-Path $repo 'CHANGELOG.md') -Destination $package
$readme = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $repo 'README.md')
$readme = $readme.Replace('src/CDInfoWorks.Desktop/Language/README.md', 'Language/README.md')
$readme.Replace("CDInfoWorks-$version-win-x64.zip", "$name.zip") |
    Set-Content -Encoding UTF8 -NoNewline -LiteralPath (Join-Path $package 'README.md')

# The in-app updater removes files that an older package installed but this one no longer ships.
$manifestName = 'package-files.txt'
$packageFiles = @(Get-ChildItem -LiteralPath $package -Recurse -File |
    ForEach-Object { $_.FullName.Substring($package.Length + 1).Replace('\', '/') }) + $manifestName
$packageFiles | Sort-Object -Unique | Set-Content -Encoding Ascii -LiteralPath (Join-Path $package $manifestName)

Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = Join-Path $output "$name.zip"
[System.IO.Compression.ZipFile]::CreateFromDirectory($package, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $zip).Hash.ToLowerInvariant()
"$hash  $name.zip" | Set-Content -Encoding Ascii -LiteralPath "$zip.sha256"
Write-Output $zip
Write-Output "$zip.sha256"
