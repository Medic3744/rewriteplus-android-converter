# Release checklist

1. Build the converter with the pinned siglus_rs runtime and Android Build Tools 35.
2. Make a local test conversion using your own Steam installation. Verify the APK signatures and install the whole set on a test device.
3. Check the staged Git files before committing. The repository is intended to contain source, documentation, and third-party notices.
4. Attach `siglus-runtime-1d9a478.zip` to the runtime dependency release. This ZIP contains only the ARM64 and x86-64 siglus_rs native libraries and license material.
5. Keep your game installation, generated game APKs, Android saves, local tool caches, and the `signing/` directory in private local storage.

## Windows release

Run Build.ps1 and attach only RewritePlusConverter.exe to the Windows release. Publish its SHA-256. Inspect the embedded template for only the manifest, resources, DEX, native libraries and licenses. The separate runtime archive is for developers. Keep the Windows version marked latest so the README download link resolves correctly.

## Pinned runtime

| Item | Value |
| --- | --- |
| Source commit | `1d9a4781fe11cb8ef88e0ffc50bd3cc7c2ebc2f7` |
| Native library archive | `siglus-runtime-1d9a478.zip` |
| Archive SHA-256 | `bed164bf86f8dfabc26273879fffadf15a8eb8eb6fd08226be58169652fd7b46` |

The native archive was prepared from the upstream Android artifact for that commit. The exact source and license are available upstream. [siglus_rs source](https://github.com/xmoezzz/siglus_rs/tree/1d9a4781fe11cb8ef88e0ffc50bd3cc7c2ebc2f7)
