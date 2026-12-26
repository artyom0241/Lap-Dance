<p align="center"><img src="docs/images/logo.png" width="86" height="86" alt="Lap Dance logo"></p>

# Lap Dance

Lap Dance compares racing lines and telemetry on Windows and Android. Open a single run to review it, or compare two runs on the same layout. Follow both cars in a synchronized replay and see where the time went.

**[Windows releases](https://github.com/artyom0241/Lap-Dance/releases/latest) · [Android releases](https://github.com/artyom0241/Lap-Dance/releases?q=android-v) · [Build from source](#build-from-source)**

![Lap Dance comparing Driver 1 and Driver 2 at Navarra, with a track map and synchronized telemetry charts](docs/images/lap-dance-windows.png)

## Supported inputs

| Simulator | Open in Lap Dance | Available data |
| --- | --- | --- |
| iRacing | `.blap`, `.olap` (version 3) | Racing line, time delta, throttle, brake and gear. Attach a matching `.ibt` for RPM and steering. |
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
3. Open **Race** and press **Play**. Turn on **Follow** to keep the moving markers in view. Scrub the timeline or change playback speed to revisit a corner.

On Windows, use **Track diagram → Import elevation from .ibt** or **Race → Elevation** after recording a complete iRacing lap. Lap Dance saves the elevation profile for the corresponding layout and applies it in future 3D replays. The **FAQ** tab explains the supported files and controls on both platforms.

On Windows, scroll to zoom, drag with the middle button to pan, and drag with the right button to rotate. Click to pin a point and press **Esc** to release it. [Android controls](android/README.md)

Record RSF telemetry during the run to add inputs later. Under **NGP log**, attach the matching `.tsv`, `.txt` or `.csv` to A or B. Windows also reads the replay’s companion `.ini` for stage and official result information when available.

The app processes recordings locally. Settings include light and dark palettes and automatic update checks.

## Live telemetry

On Windows, open **Live**, choose a simulator and start driving. The dashboard shows available speed, gear, engine RPM, steering and pedal history. No replay file is needed.

- **iRacing** and the **original Assetto Corsa** connect through each game's shared-memory interface.
- In **Live for Speed**, configure OutGauge for `127.0.0.1:30000`, with Mode 1 and Delay 4, and use the cockpit view. [OutGauge setup](https://en.lfsmanual.net/wiki/OutGauge)
- In **RallySimFans**, enable UDP telemetry, send it to `127.0.0.1:6776` and set the game's speed units to km/h. The Windows Live tab can match a different UDP port in either game. [RSF telemetry setup](https://docs.simucube.com/TunerSoftware/games/RBR.html)

To use an Android phone or tablet as a dashboard, put both devices on the same local network. In Windows **Live**, choose **Connect a device**. In Android **Live**, enter the PC address and six-digit code shown on Windows. The PC continues sharing when you switch tabs.

## Build from source

- **Windows** · Run `./build.ps1` in PowerShell with .NET Framework 4.5 or later installed. The script builds the EXE and its update checksum.
- **Android** · Open `android` in Android Studio, or use the PowerShell build script with JDK 17 and Android SDK 35. [Android build instructions](android/README.md#build-from-source)

## Format references and map credits

- [iRacing BLAP v3 format](https://github.com/BoYanZh/GhostCarGenerator/blob/master/docs/iracing-v3-lap-format.md)
- [Assetto Corsa replay format research](https://github.com/abchouhan/acreplay-parser)
- [Live for Speed RAF specification](https://www.lfs.net/programmer/raf)
- [Official iRacing map geometry and attribution](maps/ATTRIBUTION.md)
