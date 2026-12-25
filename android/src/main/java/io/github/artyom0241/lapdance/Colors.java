package io.github.artyom0241.lapdance;

final class Colors {
    static final Colors[] DARK = {
        new Colors("Янтарная","Amber",false,0x110e0e,0x201919,0x141111,0x392d2b,0xf7efeb,0xbbaaa3,0xffab41,0x241509),
        new Colors("GitHub Dark","GitHub Dark",false,0x0d1117,0x161b22,0x10151c,0x30363d,0xe9edf3,0xa6b0bf,0x58a6ff,0x0d1722),
        new Colors("Nord","Nord",false,0x252a34,0x2e3440,0x292f3b,0x414b5d,0xeceff4,0xbcc7d9,0x88c0d0,0x202733),
        new Colors("Dracula","Dracula",false,0x1f2029,0x282a36,0x222430,0x44475a,0xf8f8f2,0xbbbed0,0xbd93f9,0x221637),
        new Colors("Tokyo Night","Tokyo Night",false,0x16161e,0x24283b,0x1a1b26,0x363f5b,0xdce3ff,0xa5aece,0x7aa2f7,0x161c31)
    };
    static final Colors[] LIGHT = {
        new Colors("GitHub Light","GitHub Light",true,0xf0f4f8,0xffffff,0xfbfcfe,0xd7dfe7,0x1f2328,0x59636e,0x0969da,0xffffff),
        new Colors("Solarized Light","Solarized Light",true,0xeee8d5,0xfdf6e3,0xfff9eb,0xd5cdaf,0x153b48,0x53676b,0x126486,0xffffff),
        new Colors("Nord Snow","Nord Snow",true,0xe5e9f0,0xf4f6fa,0xeef2f8,0xcbd3e0,0x2e3440,0x4d596e,0x38698b,0xffffff),
        new Colors("Rosé Pine Dawn","Rosé Pine Dawn",true,0xfaf4ed,0xfffaf3,0xfcf6f2,0xe2d8db,0x40384f,0x62536d,0x8c4b65,0xffffff),
        new Colors("Catppuccin Latte","Catppuccin Latte",true,0xe6e9ef,0xeff1f5,0xf5f6f9,0xcbd0de,0x3e425d,0x565b73,0x7531c9,0xffffff)
    };
    final String ru,en;
    final boolean light;
    final int background,surface,plot,border,ink,muted,accent,accentInk,red,blue,raised,grid;

    private Colors(String ru,String en,boolean light,int background,int surface,int plot,int border,
                   int ink,int muted,int accent,int accentInk) {
        this.ru = ru; this.en = en; this.light = light;
        this.background=rgb(background); this.surface=rgb(surface); this.plot=rgb(plot); this.border=rgb(border);
        this.ink=rgb(ink); this.muted=rgb(muted); this.accent=rgb(accent); this.accentInk=rgb(accentInk);
        red=rgb(light ? 0xbc2941 : 0xff6579); blue=rgb(light ? 0x145cbb : 0x68aaff);
        raised=mix(this.surface,this.ink,.09); grid=mix(this.plot,this.muted,.23);
    }

    static int rgb(int value) { return 0xff000000 | value; }
    static int alpha(int value,int a) { return a<<24 | value&0xffffff; }
    static int mix(int a, int b, double f) {
        int result = 0xff000000;
        for (int bits : new int[]{0,8,16}) {
            int x = a>>>bits&255, y = b>>>bits&255;
            result |= ((int)Math.round(x+(y-x)*f))<<bits;
        }
        return result;
    }
}
