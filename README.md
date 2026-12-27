<p align="center"><img src="docs/images/logo.png" width="86" height="86" alt="Lap Dance logo"></p>

# Lap Dance

Lap Dance compares racing lines and telemetry on Windows and Android. Open a single run to review it, or compare two runs on the same layout. Follow both cars in a synchronized replay and see where the time went.

**[Windows releases](https://github.com/artyom0241/Lap-Dance/releases/latest) · [Android releases](https://github.com/artyom0241/Lap-Dance/releases?q=android-v) · [Build from source](#build-from-source)**

<p align="center">
  <a href="docs/images/lap-dance-windows.png"><img src="docs/images/lap-dance-windows.png" width="74%" alt="Lap Dance on Windows comparing Driver 1 and Driver 2 at Navarra, with the full circuit map and telemetry focused on a braking section"></a>
  <a href="docs/images/lap-dance-android.png"><img src="docs/images/lap-dance-android.png" width="24.4%" alt="Lap Dance on an Android phone showing a two-lap replay at Navarra with the track map, playback controls, and pedal traces for Driver 1 and Driver 2"></a>
</p>

## Supported inputs

| Simulator | Open in Lap Dance | Available data |
| --- | --- | --- |
| iRacing | `.blap`, `.olap` (version 3) | Racing line, time delta, throttle, brake and gear. Attach a matching `.ibt` for RPM and steering. |
| iRacing on Windows | `.ibt` | Fastest complete lap in a telemetry recording, with GPS line, recorded speed, pedals, gear, RPM and steering when available. Compare an IBT with another IBT or a BLAP/OLAP from the same layout in 2D and 3D. |
| Richard Burns Rally / RallySimFans | `.rpl` (version 8) | Racing line and replay with estimated timing. Attach a text NGP log for recorded inputs and other channels. |
| Assetto Corsa (2014) | `.acreplay` (classic version 16) | Racing line, speed, throttle, brake, gear, steering and RPM. Opens the first car’s fastest complete lap when available, or its recorded run. |
| Live for Speed | `.raf` (version 2) | Racing line, speed, throttle, brake, handbrake, steering, gear and RPM from an exported lap. |

These formats reflect the current source tree. Published downloads have their own release notes.

Lap Dance selects the official iRacing diagram from the configuration recorded in the lap file. The bundled map set works offline. On Windows, the Race tab also offers an experimental 3D view built from the same schematic and racing lines. [Map sources and coverage](maps/ATTRIBUTION.md)

Live for Speed creates a `.raf` from a single-player replay. While the preceding lap is playing, press **Esc → Output lap data**. Find the export under `data/raf`. [Live for Speed replay analysis guide](https://www.lfs.net/replay-analysers)

Assetto Corsa supports the classic recording format. Save a classic replay if your CSP installation uses its newer recording format by default. [CSP replay documentation](https://docs.acstuff.club/general/replays/)

## Using Lap Dance

1. Select **Open** and choose one or two matching files. Add a reference later from slot B.
2. Hover over the map or a chart to inspect the same point across both runs. Drag along the map or chart to select and zoom into a section.
3. Open **Race** and press **Play**. Turn on **Follow** to keep the moving markers in view. Scrub the timeline, skip by 1 or 5 seconds, or choose a rate between 0.25× and 4× in the speed menu. On a keyboard, use **Space** for play/pause, **← / →** for 1 second, **↓ / ↑** for 5 seconds, and **Home / End** for the start or finish.

On Windows, opening or attaching an iRacing .ibt applies its elevation automatically in 3D. Lap Dance saves a profile for future replays of the layout. Use **Race → Elevation** to select a profile from another recording. The **FAQ** tab explains the supported files and controls on both platforms.

Use **Open** on Windows to view an `.ibt` directly or compare it with a ghost. A mixed pair aligns by lap distance and estimates lateral separation on the aligned track diagram. Use **IBT add-on** to add RPM and steering to a matching ghost.

On Windows, scroll to zoom, drag with the middle button to pan, and drag with the right button to rotate. Click to pin a point and press **Esc** to release it. [Android controls](android/README.md)

Record RSF telemetry during the run to add inputs later. Under **NGP log**, attach the matching `.tsv`, `.txt` or `.csv` to A or B. Windows also reads the replay’s companion `.ini` for stage and official result information when available.

The app processes recordings locally. Settings include light and dark palettes and automatic update checks.

## Live telemetry

On Windows, open **Live**, choose a simulator and start driving. The dashboard shows available speed, gear, engine RPM, steering and pedal history. No replay file is needed.

- **iRacing** and the **original Assetto Corsa** connect through each game's shared-memory interface.
- In **Live for Speed**, configure OutGauge for `127.0.0.1:30000`, with Mode 1 and Delay 4, and use the cockpit view. [OutGauge setup](https://en.lfsmanual.net/wiki/OutGauge)
- In **RallySimFans**, enable UDP telemetry, send it to `127.0.0.1:6776` and set the game's speed units to km/h. The Windows Live tab can match a different UDP port in either game. [RSF telemetry setup](https://docs.simucube.com/TunerSoftware/games/RBR.html)

For live iRacing pedal cues on Windows, choose a reference BLAP for the current layout. Enable **Brake onset**, **Brake release**, or **Throttle onset** independently, then select and preview a sound for each. **Lead time** applies to all enabled cues. Set it to zero to hear cues at the reference pedal points. Keep **Live** open while driving.

To use an Android phone or tablet as a dashboard, put both devices on the same local network. In Windows **Live**, choose **Connect a device**. In Android **Live**, enter the PC address and six-digit code shown on Windows. The PC continues sharing when you switch tabs.

For iRacing on Windows, **Live → Overlay** can show selected telemetry on the monitor or in a Pimax OpenXR headset. Enable **In headset (Pimax OpenXR)** before starting iRacing in OpenXR. In **VR panels**, choose one open Windows app to mirror it alongside telemetry. In the headset, hold **Ctrl** and drag the center of a panel to move it or pull an edge or corner to resize it. Use **Ctrl + F8** to center the visible panels, or change the key in **VR panels**.

Live front and rear slip-angle estimates are available for the iRacing Global Mazda MX-5 Cup, including on the paired Android dashboard. **Slip angle colors** sets the two color thresholds for the Windows overlays.

## Build from source

- **Windows** · Run `./build.ps1` in PowerShell with .NET Framework 4.5 or later, Visual Studio x64 C++ Build Tools and the Windows SDK installed. The script builds the EXE with the bundled OpenXR layer and writes its update checksum. Use `./build.ps1 -WithoutOpenXR` for a desktop-only build that only needs the .NET Framework compiler.
- **Android** · Open `android` in Android Studio, or use the PowerShell build script with JDK 17 and Android SDK 35. [Android build instructions](android/README.md#build-from-source)

## Format references and map credits

- [iRacing BLAP v3 format](https://github.com/BoYanZh/GhostCarGenerator/blob/master/docs/iracing-v3-lap-format.md)
- [Assetto Corsa replay format research](https://github.com/abchouhan/acreplay-parser)
- [Live for Speed RAF specification](https://www.lfs.net/programmer/raf)
- [Official iRacing map geometry and attribution](maps/ATTRIBUTION.md)
