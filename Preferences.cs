using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace LapDance
{
    internal enum TrackMode { Diagram = 0, Off = 2 }

    internal static class Ui
    {
        internal static bool English;
        internal static CultureInfo Culture { get { return CultureInfo.GetCultureInfo(English ? "en-US" : "ru-RU"); } }
        internal static string T(string russian, string english) { return English ? english : russian; }
    }

    internal sealed class Preferences
    {
        internal bool English;
        internal bool Light;
        internal string DarkPalette = Palette.Dark[0].Id;
        internal string LightPalette = Palette.Light[0].Id;
        internal Palette CurrentPalette { get { return Palette.Find(Light, Light ? LightPalette : DarkPalette); } }
        internal TrackMode Map = TrackMode.Diagram;
        internal OverlayMetric OverlayMetrics = OverlayMetric.Default;
        internal Point? OverlayPosition;
        internal int OverlayOpacity = 85;
        internal SlipBands OverlaySlipBands = SlipBands.Default;
        internal VrPanelPlacement VrHud = VrPanelPlacement.HudDefault;
        internal VrPanelPlacement VrWindow = VrPanelPlacement.WindowDefault;
        internal Keys VrCenterKey = Keys.F8;
        internal readonly CueTone[] PedalSounds = { CueTone.High, CueTone.Low, CueTone.Double };
        private static readonly string[] SoundKeys = { "brakeOnSound", "brakeOffSound", "throttleOnSound" };
        private readonly string filename;

        internal Preferences(bool persistent)
            : this(persistent ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LapDance", "preferences.ini") : null)
        {
        }

        internal Preferences(string path)
        {
            filename = path;
            if (path == null) return;
            try
            {
                if (!File.Exists(filename)) return;
                foreach (string input in File.ReadLines(filename, Encoding.UTF8))
                {
                    string[] pair = input.Split(new[] { '=' }, 2);
                    if (pair.Length != 2) continue;
                    string key = pair[0].Trim(), value = pair[1].Trim();
                    if (key == "language") English = value == "en";
                    if (key == "theme") Light = value == "light";
                    if (key == "darkPalette") DarkPalette = Palette.Find(false, value).Id;
                    if (key == "lightPalette") LightPalette = Palette.Find(true, value).Id;
                    TrackMode mode;
                    if (key == "map" && Enum.TryParse(value, true, out mode) && Enum.IsDefined(typeof(TrackMode), mode)) Map = mode;
                    int number;
                    if (key == "overlayMetrics" && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out number))
                    {
                        OverlayMetric metrics = (OverlayMetric)number & OverlayMetric.All;
                        if (metrics != 0) OverlayMetrics = metrics;
                    }
                    if (key == "overlayOpacity" && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out number))
                        OverlayOpacity = Math.Max(50, Math.Min(95, number));
                    SlipBands bands;
                    if (key == "overlaySlipBands" && SlipBands.TryParse(value, out bands)) OverlaySlipBands = bands;
                    Keys centerKey;
                    if (key == "vrCenterKey" && Enum.TryParse(value, out centerKey) && Array.IndexOf(VrMouseInput.CenterKeys, centerKey) >= 0)
                        VrCenterKey = centerKey;
                    VrPanelPlacement placement;
                    if ((key == "vrHud" || key == "vrWindow") && VrPanelPlacement.TryParse(value, out placement))
                    {
                        if (key == "vrHud") VrHud = placement;
                        else VrWindow = placement;
                    }
                    if (key == "overlayPosition")
                    {
                        string[] coordinates = value.Split(',');
                        int x, y;
                        if (coordinates.Length == 2 && int.TryParse(coordinates[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out x) &&
                            int.TryParse(coordinates[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out y))
                            OverlayPosition = new Point(x, y);
                    }
                    int signal = Array.IndexOf(SoundKeys, key);
                    CueTone tone;
                    if (signal >= 0 && Enum.TryParse(value, true, out tone) && Enum.IsDefined(typeof(CueTone), tone))
                        PedalSounds[signal] = tone;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        internal void Save()
        {
            if (filename == null) return;
            string temporary = null;
            Point? position = OverlayPosition;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(filename));
                temporary = filename + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllLines(temporary, new[] {
                    "language=" + (English ? "en" : "ru"), "theme=" + (Light ? "light" : "dark"),
                    "darkPalette=" + DarkPalette, "lightPalette=" + LightPalette, "map=" + Map,
                    SoundKeys[0] + "=" + PedalSounds[0], SoundKeys[1] + "=" + PedalSounds[1], SoundKeys[2] + "=" + PedalSounds[2],
                    "overlayMetrics=" + ((int)OverlayMetrics).ToString(CultureInfo.InvariantCulture),
                    "overlayOpacity=" + OverlayOpacity.ToString(CultureInfo.InvariantCulture),
                    "overlayPosition=" + (position.HasValue ? string.Format(CultureInfo.InvariantCulture, "{0},{1}", position.Value.X, position.Value.Y) : ""),
                    "overlaySlipBands=" + OverlaySlipBands.Serialize(),
                    "vrHud=" + VrHud.Serialize(), "vrWindow=" + VrWindow.Serialize(), "vrCenterKey=" + VrCenterKey
                }, Encoding.UTF8);
                if (File.Exists(filename)) File.Replace(temporary, filename, null);
                else File.Move(temporary, filename);
                temporary = null;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            finally
            {
                if (temporary != null)
                    try { File.Delete(temporary); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
            }
        }
    }
}
