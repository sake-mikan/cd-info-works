$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$noticePath = Join-Path $projectRoot 'docs/THIRD-PARTY-NOTICES.md'
$notice = Get-Content -LiteralPath $noticePath -Raw -Encoding utf8
$manualSections = [regex]::Match($notice, '(?ms)^## .+\z')
if (-not $manualSections.Success) { throw 'Missing the manually maintained distribution and service notes.' }
$packages = @{}
foreach ($area in @('src', 'tests', 'tools')) {
    foreach ($assetsFile in Get-ChildItem (Join-Path $projectRoot $area) -Recurse -Filter project.assets.json) {
        $assets = Get-Content $assetsFile.FullName -Raw | ConvertFrom-Json
        if ($assets.logs | Where-Object level -eq 'Error') { throw "Restore failed: $($assetsFile.FullName)" }
        foreach ($entry in $assets.libraries.PSObject.Properties) {
            if ($entry.Value.type -ne 'package') { continue }
            foreach ($folder in $assets.packageFolders.PSObject.Properties.Name) {
                $packagePath = Join-Path $folder $entry.Value.path
                if (Test-Path -LiteralPath $packagePath) {
                    $packages[$entry.Name] = $packagePath
                    break
                }
            }
            if (-not $packages.ContainsKey($entry.Name)) { throw "Missing package: $($entry.Name)" }
        }
    }
}
if ($packages.Count -eq 0) { throw 'Restore the solution first.' }
$lines = [System.Collections.Generic.List[string]]::new()
$lines.Add('# 外部依存ライセンス台帳')
$lines.Add('')
$lines.Add('復元済み project.assets.json と各パッケージの .nuspec を根拠に生成。直接・推移的依存と開発用依存を含みます。')
$lines.Add('ライセンス式はパッケージ申告値です。ネイティブ同梱物の追加通知と配布物全体の条件は公開前に確認してください。')
$lines.Add('更新: `powershell -File scripts/Update-LicenseInventory.ps1`（先にソリューションを復元）。')
$lines.Add('')
$lines.Add('| Package / version | License declaration | Package source |')
$lines.Add('| --- | --- | --- |')
foreach ($name in $packages.Keys | Sort-Object) {
    $packagePath = $packages[$name]
    $spec = Get-ChildItem -LiteralPath $packagePath -Filter *.nuspec | Select-Object -First 1
    [xml]$xml = Get-Content -LiteralPath $spec.FullName
    $metadata = $xml.SelectSingleNode("/*[local-name()='package']/*[local-name()='metadata']")
    $licenseNode = $metadata.SelectSingleNode("*[local-name()='license']")
    $license = if ($licenseNode) { $licenseNode.InnerText } else { '未宣言（要確認）' }
    if (-not $licenseNode) {
        $legacyUrl = $metadata.SelectSingleNode("*[local-name()='licenseUrl']")
        if ($legacyUrl) { $license = "[旧形式のライセンス参照]($($legacyUrl.InnerText))（式なし・配布前に確認）" }
    }
    if ($licenseNode -and $licenseNode.GetAttribute('type') -eq 'file') {
        $licenseSource = Join-Path $packagePath $license
        $safeName = $name.Replace('/', '-')
        $destDir = Join-Path $projectRoot "docs/licenses/$safeName"
        New-Item -ItemType Directory -Path $destDir -Force | Out-Null
        Copy-Item -LiteralPath $licenseSource -Destination (Join-Path $destDir 'LICENSE.txt')
        $license = "[同梱ライセンス](licenses/$safeName/LICENSE.txt)"
    }
    $lines.Add("| $name | $license | [NuGet](https://www.nuget.org/packages/$name) |")
}
$lines.Add('')
$lines.Add($manualSections.Value.TrimEnd())
$lines | Set-Content -LiteralPath $noticePath -Encoding utf8
Write-Output "Recorded $($packages.Count) packages."
