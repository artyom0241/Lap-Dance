# Lap Dance for Android

Compare racing telemetry, zoom into driving lines, follow cars in a replay, or use your phone or tablet as a live telemetry dashboard. [Android releases](https://github.com/artyom0241/Lap-Dance/releases?q=android-v)

For live telemetry, open **Live** in Lap Dance on Windows and select **Connect a device**. Open **Live** on Android and enter the PC address and pairing code. Both devices must be on the same local network.

## Controls

- Tap **Open** to load one run or compare two compatible files. Slot B adds a reference to an open run. [Supported inputs](../README.md#supported-inputs)
- Drag with one finger to pan. Pinch to zoom or twist with two fingers to rotate. Tap a driving line to pin a position, and tap the distance readout to release it.
- Turn on **Select** and drag along a driving line or chart to zoom into a section.
- Select **Race → Play** for a replay. **Follow** keeps the cars in view. Scrub the timeline or pick a speed between 0.5× and 4×.
- Use **IBT** to attach a matching iRacing recording, or **NGP** to attach a text telemetry log to an RSF replay.
- Use **Settings** to change the theme, palette or language and to check for updates.

## Build from source

Open this directory in Android Studio. The project uses JDK 17, Android SDK 35 and Gradle 8.9 or later. The map resources are loaded from `../maps`.

The PowerShell build also produces a signed APK. Set `LAPDANCE_SIGNING_PASSWORD` in the environment, then pass your signing keystore and the Android build tools.

```powershell
.\build.ps1 -Jdk C:\path\jdk-17 -AndroidJar C:\path\sdk\platforms\android-35\android.jar -BuildTools C:\path\sdk\build-tools\35.0.0 -KeyStore C:\path\lapdance-release.p12
```

The application ID is `io.github.artyom0241.lapdance`. Android updates must be signed with the same key as the installed app.
