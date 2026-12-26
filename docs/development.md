# Development and troubleshooting

## Project layout

| Path | Role |
| --- | --- |
| `Wizard.cs` | Windows Forms wizard, verified tool downloads and USB detection |
| `Program.cs` | Optional command arguments, Steam asset discovery, APK packaging, alignment, signing, and ADB installation |
| `android/RewriteBootstrap.java` | Verifies the installed asset splits and prepares the game in private Android storage |
| `android/SiglusGameActivity.java` | Landscape rendering, frame scheduling, and touchscreen input |
| `android/NativeSiglus.java` | JNI interface to the pinned siglus_rs libraries |
| `Setup-Dependencies.ps1` | Downloads or stages the build toolchain under `tools/` |
| `Build.ps1` | Builds the player template and Windows executable |

## Conversion pipeline

The converter recognizes `GameexeEN.dat` and `SceneEN.pck` and uses the resource names expected by siglus_rs inside the APK set. It packages the local `bgm`, `dat`, `g00`, `koe`, `mov`, and `wav` directories and writes the output through a staging directory. Source files are opened read-only. `zipalign` aligns each APK after the Android resource table is stored uncompressed, and `apksigner` verifies the generated signature before publication of the output folder.

The base APK records the expected split IDs, file count, byte total, and SHA-256 of the ordered payload. Each signed split contains a stored binary pack and an ordered index of byte lengths and Base64-encoded UTF-8 paths. Android verifies the package signatures. On startup the bootstrap validates the split set, file counts, byte totals, paths and ranges. The payload hash identifies the build. Startup avoids rehashing 8 GiB of media.

Android AssetManager supplies each pack's absolute offset in the installed split. The bootstrap writes small range descriptors for G00, OMV, OVK, OGG and NWA files. The patched Rust library exposes bounded reads, lengths and seeks. Directory enumeration and writable saves use the normal filesystem. A changed split path invalidates cached descriptors. Only engine files and support assets are copied in full.

To check real packs on the build PC, compile native/verify.rs with rustc --edition 2024 -O and run native/verify.py with the APK directory, Steam directory and verifier executable as arguments. It compares every byte and tests seek boundaries.

## Device and build checks

The English Steam edition was smoke-tested on an ARM64 Android 15 phone. The full APK set installed, the title screen rendered, and tapping **Start** opened the intro.

- Check ADB authorization with `adb devices`.
- Check available internal storage with `adb shell df -h /data`.
- Check an installed set with `adb shell pm path local.rewriteplus.player`.
- Check the Android builds with `zipalign -c -P 16 4 <apk>` and `apksigner verify <apk>` from Android Build Tools 35.

If the converter rejects the input, pass the directory containing the English Steam archives. If installation reports missing splits, use the converter’s `install` command on the entire output directory. If Android reports a signing conflict with a previous build, use the original local signing key for that app. Keep the PKCS#12 key and its password together in `signing/`.

If first-run preparation reports a storage error, check free internal storage and retry from the app. An upgrade may need extra space while Android stages the new APK set.

## Windows release checks

Start with only the EXE in a writable directory. Test first-run downloads, conversion to an empty folder and a new path with spaces, and USB authorization. The wizard uses ADB's USB-only selector and checks the serial again before installing. If detection fails, check the data cable, Windows USB driver and authorization prompt. Disconnect other USB Android devices.

The Windows wizard was tested with a small local fixture through the connection prompt. The full game installation and touchscreen test above used the original converter on the same PC. Independent Windows machines remain untested.
