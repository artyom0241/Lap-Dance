# Official iRacing track maps

The bundled catalogue contains 449 configurations. Lap Dance uses the iRacing simulator path from an opened lap file to select the matching map. The [public catalogue index](https://github.com/meowmachine/racing-track-maps-vector/tree/main/from-iracing) supplied the original configuration IDs and CDN locations. The additional configurations were verified against the [2026 Season 3](https://support.iracing.com/support/solutions/articles/31000179016-2026-season-3-initial-release-notes-2026-06-09-01), [2026 Season 4](https://support.iracing.com/support/solutions/articles/31000179517) and [2027 Season 1](https://support.iracing.com/support/solutions/articles/31000180089-2027-season-1-initial-release-notes-2026-12-08-01) release information and iRacing's asset server. All map geometry comes from SVG layers served by iRacing.

The included source index records each configuration and its CDN folder. The map builder reads the active, start/finish and turn layers. It samples the active outline and uses the recorded distance and heading to synchronize playback. The diagrams contain schematic geometry. Overpasses in the Windows 3D preview share the same elevation.

## Circuito de Navarra · Speed Circuit

The track geometry comes from the official [iRacing track map](https://www.iracing.com/tracks/circuito-de-navarra/) for configuration 515, navarra\speedlong.

- [Active circuit outline](https://members-assets.iracing.com/public/track-maps/tracks_navarra/515-navarra-speedlong/active.svg)
- [Start and finish marker](https://members-assets.iracing.com/public/track-maps/tracks_navarra/515-navarra-speedlong/start-finish.svg)
- [Turn labels](https://members-assets.iracing.com/public/track-maps/tracks_navarra/515-navarra-speedlong/turns.svg)

The bundled geometry stores sampled cross sections from the two edges of the active circuit. Lap Dance uses the official start marker and headings from local iRacing lap recordings to align those cross sections to lap distance. Windows uses the same road and racing lines in its 2D and 3D views. The Android diagram resource uses the same axis and the median outline width. The SVG is a schematic with nearly uniform road width. It contains the outline and turn labels.
