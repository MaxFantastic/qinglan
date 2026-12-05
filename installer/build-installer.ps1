$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $repoRoot

$publishDir = Join-Path $repoRoot 'artifacts\publish'
$samplesDir = Join-Path $repoRoot 'artifacts\samples'
$releaseDir = Join-Path $repoRoot 'artifacts\release'
$portableStage = Join-Path $repoRoot 'artifacts\portable-stage'

Write-Host '==> Publishing Qinglan (Release, win-x64, self-contained)...'
dotnet publish Qinglan.csproj -c Release -r win-x64 --self-contained true -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

$exe = Join-Path $publishDir 'Qinglan.exe'
if (-not (Test-Path $exe)) { throw "Published executable missing: $exe" }

Write-Host '==> Generating bundled sample images...'
if (Test-Path $samplesDir) { Remove-Item -Path $samplesDir -Recurse -Force }
New-Item -ItemType Directory -Path $samplesDir | Out-Null

$staticSamples = Join-Path $samplesDir '示例图片'
$animSamples = Join-Path $samplesDir '动图示例'
$p1 = Start-Process -FilePath $exe -ArgumentList @('--make-samples', "`"$staticSamples`"") -WindowStyle Hidden -Wait -PassThru
if ($p1.ExitCode -ne 0) { throw "--make-samples failed with exit code $($p1.ExitCode)" }
$p2 = Start-Process -FilePath $exe -ArgumentList @('--make-animation-samples', "`"$animSamples`"") -WindowStyle Hidden -Wait -PassThru
if ($p2.ExitCode -ne 0) { throw "--make-animation-samples failed with exit code $($p2.ExitCode)" }

Write-Host '==> Locating Inno Setup 6 (ISCC.exe)...'
$iscc = @(
    (Get-Command iscc -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source),
    'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
    'C:\Program Files\Inno Setup 6\ISCC.exe',
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1

if (-not $iscc) { throw 'Inno Setup 6 (ISCC.exe) was not found.' }
Write-Host "Using ISCC: $iscc"

if (Test-Path $releaseDir) { Remove-Item -Path $releaseDir -Recurse -Force }
New-Item -ItemType Directory -Path $releaseDir | Out-Null

Write-Host '==> Compiling Inno Setup installer...'
& $iscc (Join-Path $PSScriptRoot 'Qinglan.iss')
if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE" }

Write-Host '==> Building portable ZIP package...'
if (Test-Path $portableStage) { Remove-Item -Path $portableStage -Recurse -Force }
New-Item -ItemType Directory -Path $portableStage | Out-Null

Copy-Item -Path $exe -Destination $portableStage
Copy-Item -Path (Join-Path $repoRoot 'README.md') -Destination $portableStage
Copy-Item -Path (Join-Path $repoRoot 'CHANGELOG.md') -Destination $portableStage
Copy-Item -Path (Join-Path $repoRoot '源码说明.md') -Destination $portableStage
Copy-Item -Path (Join-Path $repoRoot 'docs') -Destination (Join-Path $portableStage 'docs') -Recurse
Copy-Item -Path (Join-Path $repoRoot 'third-party-licenses') -Destination (Join-Path $portableStage 'third-party-licenses') -Recurse
Copy-Item -Path $staticSamples -Destination (Join-Path $portableStage '示例图片') -Recurse
Copy-Item -Path $animSamples -Destination (Join-Path $portableStage '动图示例') -Recurse

$zipPath = Join-Path $releaseDir 'Qinglan-0.7.0-Win11-x64.zip'
Compress-Archive -Path (Join-Path $portableStage '*') -DestinationPath $zipPath -CompressionLevel Optimal -Force
Remove-Item -Path $portableStage -Recurse -Force

Write-Host '==> Writing SHA256SUMS.txt...'
$setupPath = Join-Path $releaseDir 'Qinglan-0.7.0-Win11-x64-Setup.exe'
$sumsPath = Join-Path $releaseDir 'SHA256SUMS.txt'
$hashes = @(
    "$((Get-FileHash $setupPath -Algorithm SHA256).Hash)  Qinglan-0.7.0-Win11-x64-Setup.exe",
    "$((Get-FileHash $zipPath -Algorithm SHA256).Hash)  Qinglan-0.7.0-Win11-x64.zip",
    "$((Get-FileHash $exe -Algorithm SHA256).Hash)  Qinglan.exe"
)
Set-Content -Path $sumsPath -Value $hashes -Encoding UTF8

Write-Host '==> Release artifacts ready:'
Get-ChildItem $releaseDir | Select-Object Name, Length | Format-Table -AutoSize
Get-Content $sumsPath
