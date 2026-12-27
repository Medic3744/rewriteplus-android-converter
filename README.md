# Rewrite+ Android Converter

This is entirely vibe-coded, I'm not a programmer and I'm new to this whole GitHub thing so please bear with me if this seems unpolished.

A Windows wizard that builds a signed, touchscreen-playable Android app from a local English Steam installation of the visual novel Rewrite+ by Key/Visual Arts. The Android player runs on [siglus_rs](https://github.com/xmoezzz/siglus_rs/tree/1d9a4781fe11cb8ef88e0ffc50bd3cc7c2ebc2f7).

## Install from Windows

[Download RewritePlusConverter.exe](https://github.com/Medic3744/rewriteplus-android-converter/releases/latest/download/RewritePlusConverter.exe) and place it in its own writable folder outside Steam. No compiler, Android Studio, or separate player download is required. The EXE is unsigned. Check its SHA-256 against the [release](https://github.com/Medic3744/rewriteplus-android-converter/releases/latest) before running it.

1. Double-click the EXE. Browse to the English **Rewrite+** folder containing `GameexeEN.dat` and `SceneEN.pck`. In Steam, use **Manage → Browse local files** to locate it.
2. Choose an empty output folder or enter a new path. Click **Build APKs**. The first build downloads Temurin 21 and Android tools from GitHub and Google, checks SHA-256 hashes, and caches them in `tools/` beside the EXE.
3. When prompted, enable **USB debugging** under **Developer options** on the phone. Connect one unlocked phone using a USB data cable. Approve the computer on the phone.
4. Check the displayed model and serial, then click **Install via USB**. Keep the phone connected until installation finishes. Open **Rewrite+** on Android and allow several minutes for setup. You can turn USB debugging off afterward.

To retry installation later, choose **Install existing** and select the folder containing the whole APK set. Keep `signing/` private and backed up with the converter. Android requires the same key for updates. Uninstalling to change keys can erase local saves.

## Updating from 1.0

Keep the same signing folder, rebuild all APKs into a new folder, and install them together. On first launch the player replaces matching extracted media files with small references to the installed splits. Save files are separate. Android needs temporary space for both APK versions during the update. Keep the old build until you have verified your saves.

## Requirements

| Component | Requirement |
| --- | --- |
| PC | Windows 10/11 x64 with .NET Framework 4.8 and internet on first build |
| Game | English Steam edition of Rewrite+ installed locally |
| Phone | Android 9 or newer, ARM64 or x86-64, and USB debugging for PC installation |
| Storage | About 10 GiB free on the phone for initial setup and about 14 GiB free on the PC (more for larger installations) |

## Build from source (optional, PowerShell 7)

Building the native reader requires Git, Python 3, stable Rust with the MSVC build tools, and Android NDK r26d. The prebuilt Windows application already includes this reader.

Download [siglus-runtime-1d9a478.zip](https://github.com/Medic3744/rewriteplus-android-converter/releases/download/siglus-runtime-1d9a478/siglus-runtime-1d9a478.zip) and leave it zipped. The archive contains the pinned native siglus_rs libraries and their license. [Runtime downloads](https://github.com/Medic3744/rewriteplus-android-converter/releases)

```powershell
pwsh -File .\Setup-Dependencies.ps1 -RuntimeArchive .\siglus-runtime-1d9a478.zip
git clone https://github.com/xmoezzz/siglus_rs.git upstream
git -C upstream checkout 1d9a4781fe11cb8ef88e0ffc50bd3cc7c2ebc2f7
rustup target add aarch64-linux-android x86_64-linux-android
pwsh -File .\Build-Native.ps1 -Engine .\upstream -Ndk C:\Android\android-ndk-r26d
pwsh -File .\Build.ps1
```

Setup keeps OpenJDK, the Android SDK, and ADB in `tools/`. The build produces `RewritePlusConverter.exe` and `runtime/base-template.apk`. The EXE embeds the player template, license and notices. Keep the tool cache and signing directory beside it.

## Optional automation

The GUI executable also accepts arguments. Use Start-Process with -Wait when scripting successive operations. Choose an output directory that does not already exist. If your game is under the default Steam folder, you can run `convert` with no path arguments. You can also set `REWRITEPLUS_STEAM_DIR` for a custom default.

```powershell
.\RewritePlusConverter.exe convert 'D:\SteamLibrary\steamapps\common\Rewrite+' .\RewritePlus-Android
```

Connect the phone by USB and authorize ADB on the phone. Install the full set and launch **Rewrite+** from the Android launcher.

```powershell
.\RewritePlusConverter.exe install .\RewritePlus-Android
```

Pass the device serial after the output folder if several devices are connected. 

## Playing on Android

The player reads graphics, movies, voices and music directly from the installed APKs. On first launch it indexes those assets and copies only the small engine and support files. The launcher icon comes from your own Rewrite_Plus.ico when present. Android saves start fresh in app-private storage.

| Touch control | Action |
| --- | --- |
| Tap | Advance text or select an on-screen button |
| Two-finger touch or Android Back | Send Escape to the game |
| Two Back actions within two seconds | Exit the player |

## Why multiple APKs?

A typical Steam installation supplies about 7.9 GiB of assets. Android’s signed APK format uses standard ZIP offsets, so the converter builds a base APK and several bounded asset APKs. ADB installs them together as one Android app. [Android package verifier](https://android.googlesource.com/platform/frameworks/base/+/ee699a6/core/java/android/util/apk/ApkSignatureSchemeV2Verifier.java)

## Development

- [Build details, validation, and troubleshooting](docs/development.md)
- [Release checklist and file inventory](docs/releasing.md)
- [Third-party notices](THIRD_PARTY_NOTICES.md)

This repository contains converter and player source. Each user supplies their own Steam installation, and the converter packages the game locally.

## Credits

**xmoezzz** created **siglus_rs**, the open-source engine that runs the game on Android. This converter uses the project’s native runtime and adapts its Android player. Thanks to xmoezzz and the siglus_rs contributors. [xmoezzz](https://github.com/xmoezzz) · [siglus_rs](https://github.com/xmoezzz/siglus_rs)
