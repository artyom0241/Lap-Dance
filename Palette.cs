using System.Drawing;

namespace LapDance
{
    internal sealed class Palette
    {
        internal static readonly Palette[] Dark = {
            new Palette("ember", "Amber", "Янтарная", 0x110e0e, 0x201919, 0x141111, 0x392d2b, 0xf7efeb, 0xbbaaa3, 0xffab41, 0x241509),
            new Palette("github-dark", "GitHub Dark", "GitHub Dark", 0x0d1117, 0x161b22, 0x10151c, 0x30363d, 0xe9edf3, 0xa6b0bf, 0x58a6ff, 0x0d1722),
            new Palette("nord", "Nord", "Nord", 0x252a34, 0x2e3440, 0x292f3b, 0x414b5d, 0xeceff4, 0xbcc7d9, 0x88c0d0, 0x202733),
            new Palette("dracula", "Dracula", "Dracula", 0x1f2029, 0x282a36, 0x222430, 0x44475a, 0xf8f8f2, 0xbbbed0, 0xbd93f9, 0x221637),
            new Palette("tokyo-night", "Tokyo Night", "Tokyo Night", 0x16161e, 0x24283b, 0x1a1b26, 0x363f5b, 0xdce3ff, 0xa5aece, 0x7aa2f7, 0x161c31)
        };

        internal static readonly Palette[] Light = {
            new Palette("github-light", "GitHub Light", "GitHub Light", 0xf0f4f8, 0xffffff, 0xfbfcfe, 0xd7dfe7, 0x1f2328, 0x59636e, 0x0969da, 0xffffff),
            new Palette("solarized", "Solarized Light", "Solarized Light", 0xeee8d5, 0xfdf6e3, 0xfff9eb, 0xd5cdaf, 0x153b48, 0x53676b, 0x126486, 0xffffff),
            new Palette("nord-snow", "Nord Snow", "Nord Snow", 0xe5e9f0, 0xf4f6fa, 0xeef2f8, 0xcbd3e0, 0x2e3440, 0x4d596e, 0x38698b, 0xffffff),
            new Palette("rose-pine", "Rosé Pine Dawn", "Rosé Pine Dawn", 0xfaf4ed, 0xfffaf3, 0xfcf6f2, 0xe2d8db, 0x40384f, 0x62536d, 0x8c4b65, 0xffffff),
            new Palette("latte", "Catppuccin Latte", "Catppuccin Latte", 0xe6e9ef, 0xeff1f5, 0xf5f6f9, 0xcbd0de, 0x3e425d, 0x565b73, 0x7531c9, 0xffffff)
        };

        internal readonly string Id, English, Russian;
        internal readonly Color Background, Surface, Plot, Border, Text, Muted, Accent, AccentInk;

        private Palette(string id, string english, string russian, int background, int surface, int plot, int border, int text, int muted, int accent, int accentInk)
        {
            Id = id; English = english; Russian = russian;
            Background = Rgb(background); Surface = Rgb(surface); Plot = Rgb(plot); Border = Rgb(border);
            Text = Rgb(text); Muted = Rgb(muted); Accent = Rgb(accent); AccentInk = Rgb(accentInk);
        }

        internal static Palette Find(bool light, string id)
        {
            Palette[] options = light ? Light : Dark;
            foreach (Palette palette in options)
                if (palette.Id == id) return palette;
            return options[0];
        }

        internal static Color Rgb(int value)
        {
            return Color.FromArgb(unchecked((int)0xff000000) | value);
        }
    }
}
