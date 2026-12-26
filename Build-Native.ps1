param(
    [Parameter(Mandatory)][string]$Engine,
    [Parameter(Mandatory)][string]$Ndk
)
$ErrorActionPreference='Stop'
$root=$PSScriptRoot
$enginePath=(Resolve-Path $Engine).ProviderPath
$llvm=(Resolve-Path (Join-Path $Ndk 'toolchains\llvm\prebuilt\windows-x86_64\bin')).ProviderPath
$revision='1d9a4781fe11cb8ef88e0ffc50bd3cc7c2ebc2f7'
$head=git -C $enginePath rev-parse HEAD
if ($LASTEXITCODE -or $head -ne $revision) { throw "Expected a clean siglus_rs checkout at $revision" }
if (git -C $enginePath status --porcelain) {throw 'Use a clean upstream checkout.'}
$work=Join-Path $root ('build\engine-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
foreach ($entry in 'Cargo.toml','Cargo.lock','crates','vendor') {
    Copy-Item -LiteralPath (Join-Path $enginePath $entry) -Destination $work -Recurse
}
python -X utf8 (Join-Path $root 'native\apply.py') $work
if($LASTEXITCODE){throw 'Unable to apply APK reader changes.'}
$env:Path="$llvm;$env:Path"
$env:CARGO_TARGET_DIR=Join-Path $root 'build\direct-target'
$env:CARGO_PROFILE_RELEASE_LTO='off'
$env:CARGO_PROFILE_RELEASE_CODEGEN_UNITS='16'
$env:CARGO_PROFILE_RELEASE_OPT_LEVEL='2'
$env:CARGO_PROFILE_RELEASE_STRIP='symbols'
Push-Location $work
try {
    foreach ($arch in 'aarch64','x86_64') {
        $target="$arch-linux-android"
        $abi=if($arch -eq 'aarch64'){'arm64-v8a'}else{'x86_64'}
        $prefix=$target.Replace('-','_')
        Set-Item "Env:CC_$prefix" "$($target)28-clang.cmd"
        Set-Item "Env:AR_$prefix" 'llvm-ar'
        Set-Item "Env:CARGO_TARGET_$($prefix.ToUpperInvariant())_LINKER" 'clang.exe'
        Set-Item "Env:CARGO_TARGET_$($prefix.ToUpperInvariant())_RUSTFLAGS" "-C link-arg=--target=$($target)28 -C link-arg=-Wl,-z,max-page-size=16384"
        cargo build --locked --release --target $target -p game_launcher --lib
        if($LASTEXITCODE){throw "Failed to build $target"}
        $dest=Join-Path $root "tools\direct\$abi"
        New-Item -ItemType Directory $dest -Force | Out-Null
        Copy-Item (Join-Path $env:CARGO_TARGET_DIR "$target\release\libgame_launcher.so") (Join-Path $dest 'libsiglus.so') -Force
    }
} finally { Pop-Location }
