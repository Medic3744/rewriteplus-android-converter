#Requires -Version 7.0
param([string]$RuntimeArchive)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$tools = Join-Path $PSScriptRoot 'tools'
New-Item -ItemType Directory -Path $tools -Force | Out-Null

function Install-Archive($name, $url, $expectedHash, $readyFile) {
    if ($readyFile -and (Test-Path -LiteralPath (Join-Path $tools $readyFile))) { return }
    $file = Join-Path $tools $name
    Write-Output "Downloading $name"
    Invoke-WebRequest -Uri $url -OutFile $file
    if ($expectedHash -and (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $expectedHash) {
        throw "Checksum mismatch for $name"
    }
    Expand-Archive -LiteralPath $file -DestinationPath $tools -Force
}

if ($RuntimeArchive) {
    $pinned = (Resolve-Path -LiteralPath $RuntimeArchive).ProviderPath
    if ((Get-FileHash -LiteralPath $pinned -Algorithm SHA256).Hash -ne
        'BED164BF86F8DFABC26273879FFFADF15A8EB8EB6FD08226BE58169652FD7B46') {
        throw 'The runtime archive does not match siglus-runtime-1d9a478.zip.'
    }
    $runtimeDestination = Join-Path $tools 'siglus-runtime-1d9a478.zip'
    if ($pinned -ne $runtimeDestination) { Copy-Item -LiteralPath $pinned -Destination $runtimeDestination -Force }
} elseif (!(Test-Path -LiteralPath (Join-Path $tools 'siglus-runtime-1d9a478.zip')) -and
          !(Test-Path -LiteralPath (Join-Path $tools 'siglus-upstream.apk'))) {
    $upstreamApk = Join-Path $tools 'siglus-upstream.apk'
    Invoke-WebRequest -Uri 'https://github.com/xmoezzz/siglus_rs/releases/download/pre-release/app-release.apk' -OutFile $upstreamApk
    if ((Get-FileHash -LiteralPath $upstreamApk -Algorithm SHA256).Hash -ne
        'E3161C42679785D2705741D6EA42297F10D2C6B4D12DE767C87DE5099CDCB1E5') {
        Remove-Item -LiteralPath $upstreamApk
        throw 'The upstream rolling release has moved. Download siglus-runtime-1d9a478.zip from this project and pass -RuntimeArchive.'
    }
}

$jdk = Get-ChildItem -LiteralPath $tools -Directory | Where-Object {
    Test-Path -LiteralPath (Join-Path $_.FullName 'bin\javac.exe')
} | Select-Object -First 1
if (!$jdk) {
    Install-Archive 'openjdk.zip' 'https://api.adoptium.net/v3/binary/latest/21/ga/windows/x64/jdk/hotspot/normal/eclipse' $null $null
}
Install-Archive 'build-tools.zip' 'https://dl.google.com/android/repository/build-tools_r35_windows.zip' `
    '5753C679A1B90BCF6FBC9945A2CE39DFB9E74F1DF0831A1E1866AE5B594326F0' 'android-15\aapt2.exe'
Install-Archive 'platform.zip' 'https://dl.google.com/android/repository/platform-35_r02.zip' `
    '0988CACAD01B38A18A47BAC14A0695F246BC76C1B06C0EEB8EB0DC825AB0C8E0' 'android-35\android.jar'
Install-Archive 'platform-tools.zip' 'https://dl.google.com/android/repository/platform-tools-latest-windows.zip' `
    $null 'platform-tools\adb.exe'
