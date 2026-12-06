# リリース用 publish スクリプト (自己完結型: .NET ランタイム同梱)
#
# 使い方:
#   powershell -ExecutionPolicy Bypass -File scripts\publish-release.ps1
#   powershell -ExecutionPolicy Bypass -File scripts\publish-release.ps1 -Version 0.2.0-beta.2
#
# 出力:
#   dist\Mz1500Emulator\                       ... publish 展開済みフォルダ (動作確認用)
#   dist\Mz1500Emulator-vX.Y.Z-win-x64.zip     ... 配布アーカイブ (GitHub Releases に添付)
param(
    [string]$Version = ""
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$propsPath = Join-Path $repoRoot "Directory.Build.props"
if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$propsXml = Get-Content $propsPath -Encoding UTF8
    $Version = $propsXml.Project.PropertyGroup.Version.Trim()
}

$project = Join-Path $repoRoot "src\Mz1500.Gui\Mz1500.Gui.csproj"
$distDir = Join-Path $repoRoot "dist"
$publishDir = Join-Path $distDir "Mz1500Emulator"
$zipPath = Join-Path $distDir ("Mz1500Emulator-v{0}-win-x64.zip" -f $Version)

Write-Host "=== Publishing Mz1500.Gui (self-contained, win-x64) ==="

# 古い publish 出力を削除してから出力する (残骸混入防止)
if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }

dotnet publish $project `
    -c Release -r win-x64 --self-contained true `
    -p:PublishReadyToRun=true `
    -p:Version=$Version `
    -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

# ライセンスと使い方を同梱
Copy-Item (Join-Path $repoRoot "LICENSE") $publishDir -Force
Copy-Item (Join-Path $repoRoot "THIRD_PARTY_NOTICES.md") $publishDir -Force
Copy-Item (Join-Path $PSScriptRoot "release-readme.txt") (Join-Path $publishDir "README.txt") -Force

# ROM イメージ置き場 (ユーザーがここへ IPL.ROM / FONT.ROM / EXT.ROM を入れる)
$romDir = Join-Path $publishDir "rom"
New-Item -ItemType Directory -Force -Path $romDir | Out-Null
$romReadme = @(
    "このフォルダに MZ-1500 実機から吸い出した ROM イメージを置いてください:"
    "  IPL.ROM   (10,240 バイト)"
    "  FONT.ROM  ( 4,096 バイト)"
    "  EXT.ROM   ( 6,144 バイト)"
)
Set-Content -Path (Join-Path $romDir "README.txt") -Encoding UTF8 -Value $romReadme

# 配布 zip を作成 (フォルダごと圧縮: 解凍すると Mz1500Emulator フォルダが現れる)
# ※ Compress-Archive は大容量 publish で失敗することがあるため .NET API を直接使う
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $publishDir,
    $zipPath,
    [System.IO.Compression.CompressionLevel]::Optimal,
    $true)  # includeBaseDirectory: 解凍時に Mz1500Emulator\ フォルダ配下になる

$sizeMb = "{0:N1}" -f ((Get-Item $zipPath).Length / 1MB)
Write-Host ""
Write-Host "=== Done ==="
Write-Host "Publish folder : $publishDir"
Write-Host "Distribution   : $zipPath ($sizeMb MB)"
Write-Host "動作確認: dist\Mz1500Emulator\Mz1500.Gui.exe を起動してください"
