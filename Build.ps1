$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
$tools = Join-Path $root 'tools'
$jdk = Get-ChildItem -LiteralPath $tools -Directory | Where-Object {
    Test-Path -LiteralPath (Join-Path $_.FullName 'bin\javac.exe')
} | Select-Object -First 1
$sdk = Get-ChildItem -LiteralPath $tools -Directory | Where-Object {
    Test-Path -LiteralPath (Join-Path $_.FullName 'aapt2.exe')
} | Select-Object -First 1
if (!$jdk -or !$sdk) { throw 'Put OpenJDK 21 and Android Build Tools 35 in tools.' }

$androidJar = Join-Path $tools 'android-35\android.jar'
$nativeArchive = Join-Path $tools 'siglus-runtime-1d9a478.zip'
$runtimeHash = 'BED164BF86F8DFABC26273879FFFADF15A8EB8EB6FD08226BE58169652FD7B46'
if (!(Test-Path -LiteralPath $nativeArchive)) {
    $nativeArchive = Join-Path $tools 'siglus-upstream.apk'
    $runtimeHash = 'E3161C42679785D2705741D6EA42297F10D2C6B4D12DE767C87DE5099CDCB1E5'
}
if (!(Test-Path -LiteralPath $nativeArchive) -or
        (Get-FileHash -LiteralPath $nativeArchive -Algorithm SHA256).Hash -ne $runtimeHash) {
    throw 'Run Setup-Dependencies.ps1 with the pinned siglus_rs native runtime archive.'
}
$nativeJava = Join-Path $root 'android\NativeSiglus.java'
$build = Join-Path $root ('build\' + [Guid]::NewGuid().ToString('N'))
$classes = Join-Path $build 'classes'
$dex = Join-Path $build 'dex'
$runtime = Join-Path $root 'runtime'
New-Item -ItemType Directory -Path $classes,$dex,$runtime -Force | Out-Null

function Run-Checked($program, [string[]]$arguments) {
    & $program @arguments
    if ($LASTEXITCODE -ne 0) { throw "$(Split-Path -Leaf $program) exited with code $LASTEXITCODE" }
}

$javaSources = @((Join-Path $root 'android\RewriteBootstrap.java'), (Join-Path $root 'android\SiglusGameActivity.java'), $nativeJava)
Run-Checked (Join-Path $jdk.FullName 'bin\javac.exe') (@('-encoding','UTF-8','--release','8',
        '-classpath',$androidJar,'-d',$classes) + $javaSources)
$classFiles = @(Get-ChildItem -LiteralPath $classes -Recurse -Filter '*.class' | ForEach-Object FullName)
Run-Checked (Join-Path $jdk.FullName 'bin\java.exe') (@('-cp',(Join-Path $sdk.FullName 'lib\d8.jar'),
        'com.android.tools.r8.D8','--release','--min-api','28','--lib',$androidJar,'--output',$dex) + $classFiles)

$template = Join-Path $build 'base-template.apk'
Run-Checked (Join-Path $sdk.FullName 'aapt2.exe') @('link','-I',$androidJar,
    '--manifest',(Join-Path $root 'android\AndroidManifest.xml'),'-o',$template)

Add-Type -AssemblyName System.IO.Compression.FileSystem
$templateZip = [IO.Compression.ZipFile]::Open($template, [IO.Compression.ZipArchiveMode]::Update)
try {
    [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($templateZip, (Join-Path $dex 'classes.dex'), 'classes.dex') | Out-Null
    [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($templateZip, (Join-Path $root 'LICENSES\MPL-2.0.txt'),
        'assets/licenses/siglus-MPL-2.0.txt') | Out-Null
    [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($templateZip, (Join-Path $root 'android\NOTICE.txt'),
        'assets/licenses/siglus-NOTICE.txt') | Out-Null
    $upstreamZip = [IO.Compression.ZipFile]::OpenRead($nativeArchive)
    try {
        foreach ($abi in 'arm64-v8a','x86_64') {
            foreach ($library in 'libsiglus.so','libsiglus_jni.so','libsiglus_scene_vm.so','libwmv_decoder.so') {
                $name = "lib/$abi/$library"
                $libraryEntry = $upstreamZip.GetEntry($name)
                if (!$libraryEntry) { throw "Missing upstream library: $name" }
                if ($library -eq 'libsiglus.so') {
                    $custom = Join-Path $tools "direct/$abi/libsiglus.so"
                    $inputStream = [IO.File]::OpenRead($custom)
                } else { $inputStream = $libraryEntry.Open() }
                try {
                    $outputStream = $templateZip.CreateEntry($name, [IO.Compression.CompressionLevel]::NoCompression).Open()
                    try { $inputStream.CopyTo($outputStream) } finally { $outputStream.Dispose() }
                } finally { $inputStream.Dispose() }
            }
        }
    } finally { $upstreamZip.Dispose() }
} finally { $templateZip.Dispose() }

$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$converter = Join-Path $build 'RewritePlusConverter.exe'
Run-Checked (Join-Path $framework 'csc.exe') @('/nologo','/optimize+','/platform:x64','/target:winexe','/r:System.Windows.Forms.dll','/r:System.Drawing.dll',
    "/resource:$template,player.apk","/resource:$root\android\AndroidManifest.xml,player.xml","/resource:$root\LICENSES\MPL-2.0.txt,MPL.txt","/resource:$root\THIRD_PARTY_NOTICES.md,notices.md",
    '/r:System.IO.Compression.dll',
    '/r:System.IO.Compression.FileSystem.dll',"/out:$converter",(Join-Path $root 'Program.cs'),(Join-Path $root 'Wizard.cs'))
Copy-Item -LiteralPath $template -Destination (Join-Path $runtime 'base-template.apk') -Force
Copy-Item -LiteralPath $converter -Destination (Join-Path $root 'RewritePlusConverter.exe') -Force

