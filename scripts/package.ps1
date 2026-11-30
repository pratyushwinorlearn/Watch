$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
[xml]$buildProperties = Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw
$version = $buildProperties.Project.PropertyGroup.Version
$work = Join-Path $root ".work/package-$([Guid]::NewGuid().ToString('N'))"
$stage = Join-Path $work 'WATCH'
$artifacts = Join-Path $root 'artifacts'
$portable = Join-Path $artifacts "WATCH-$version-win-x64"
$wix = Join-Path $root '.work/wix/wix.exe'
New-Item -ItemType Directory -Force $stage, $artifacts, $portable | Out-Null

function Verify-Command([string]$description) {
    if ($LASTEXITCODE -ne 0) { throw "$description failed with exit code $LASTEXITCODE." }
}

dotnet publish (Join-Path $root 'src/Watch.Desktop') -c Release -r win-x64 --self-contained true -o $stage `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:DebugType=embedded -p:DebugSymbols=false
Verify-Command 'WATCH publish'

Copy-Item (Join-Path $root 'LICENSE.txt') $stage
Copy-Item (Join-Path $root 'THIRD-PARTY-NOTICES.txt') $stage
Copy-Item (Join-Path $root 'packaging/START-HERE.txt') $stage
foreach ($file in 'Watch.exe', 'LICENSE.txt', 'THIRD-PARTY-NOTICES.txt', 'START-HERE.txt') {
    if (!(Test-Path (Join-Path $stage $file) -PathType Leaf)) { throw "Missing release file $file." }
    Copy-Item (Join-Path $stage $file) $portable -Force
}
$extension = Join-Path $stage 'browser-extension'
if (!(Test-Path (Join-Path $extension 'manifest.json') -PathType Leaf)) { throw 'Missing the WATCH browser extension.' }
Copy-Item -LiteralPath $extension -Destination $portable -Recurse -Force
$zip = Join-Path $artifacts "WATCH-$version-win-x64-portable.zip"
Compress-Archive -LiteralPath $portable -DestinationPath $zip -Force

$msi = Join-Path $artifacts "WATCH-$version-win-x64.msi"
if (!(Test-Path $wix -PathType Leaf)) {
    dotnet tool install wix --version 5.0.2 --tool-path (Split-Path $wix -Parent)
    Verify-Command 'WiX tool installation'
}
$tempMsi = Join-Path $work "WATCH-$version-win-x64.msi"
& $wix build (Join-Path $root 'packaging/WATCH.wxs') -arch x64 `
    -bindpath "release=$stage" -bindpath "assets=$(Join-Path $root 'src/Watch.Desktop/Assets')" `
    -intermediateFolder (Join-Path $work 'obj') -out $tempMsi
Verify-Command 'WiX package build'
Copy-Item $tempMsi $msi -Force

$targets = @((Join-Path $portable 'Watch.exe'), $zip, $msi)
$hashes = foreach ($path in $targets) {
    $relative = if ($path.EndsWith('.exe')) { "WATCH-$version-win-x64/Watch.exe" } else { Split-Path $path -Leaf }
    "$((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant())  $relative"
}
Set-Content -LiteralPath (Join-Path $artifacts 'SHA256SUMS.txt') -Value $hashes -Encoding ASCII
$targets

