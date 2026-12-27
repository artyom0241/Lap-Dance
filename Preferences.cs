using System;
using System.Globalization;
using System.IO;
using System.Text;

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
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(filename));
                temporary = filename + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllLines(temporary, new[] {
                    "language=" + (English ? "en" : "ru"), "theme=" + (Light ? "light" : "dark"),
                    "darkPalette=" + DarkPalette, "lightPalette=" + LightPalette, "map=" + Map,
                    SoundKeys[0] + "=" + PedalSounds[0], SoundKeys[1] + "=" + PedalSounds[1], SoundKeys[2] + "=" + PedalSounds[2]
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
