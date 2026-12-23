using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace MyLauncher.App.Themes
{
    /// <summary>Палітри шести тем (значення перенесені з MyLauncher 2.3).</summary>
    public class Palette
    {
        public string Key;
        public Color Fg, Muted, Accent, AccentFg, Field, Ok, Warn, Err;
        public Color Card, CardBorder, Track, NavActive, NavBorder, Logo1, Logo2;
        public Color Tint, PanelBorder, Primary1, Primary2, Secondary, SecondaryBorder;
        public double Blur, Gloss, Shadow, Radius;

        static Color C(string hex) { return (Color)ColorConverter.ConvertFromString(hex); }
        static Color A(int r, int g, int b, int a) { return Color.FromArgb((byte)a, (byte)r, (byte)g, (byte)b); }

        public static readonly Dictionary<string, Palette> All = new Dictionary<string, Palette>
        {
            { "winter", new Palette {
                Fg = C("#eaf6ff"), Muted = C("#9dc2e0"), Accent = C("#62c8ff"), AccentFg = C("#04203a"), Field = C("#15305a"),
                Ok = C("#6ee7b7"), Warn = C("#fcd34d"), Err = C("#fca5a5"),
                Card = A(255,255,255,20), CardBorder = A(170,215,255,60), Track = A(255,255,255,40),
                NavActive = A(98,200,255,58), NavBorder = A(140,210,255,160), Logo1 = C("#62c8ff"), Logo2 = C("#3484f0"),
                Tint = A(6,18,40,153), PanelBorder = A(160,214,255,150), Blur = 8, Gloss = 0.08, Shadow = 0.5, Radius = 12,
                Primary1 = A(98,200,255,255), Primary2 = A(52,132,240,255), Secondary = A(255,255,255,30), SecondaryBorder = A(170,215,255,95) } },
            { "glass", new Palette {
                Fg = C("#ffffff"), Muted = C("#e2d9ff"), Accent = C("#ffffff"), AccentFg = C("#2b1d70"), Field = C("#5a4bb0"),
                Ok = C("#86efac"), Warn = C("#fde68a"), Err = C("#fecaca"),
                Card = A(255,255,255,26), CardBorder = A(255,255,255,80), Track = A(255,255,255,55),
                NavActive = A(255,255,255,55), NavBorder = A(255,255,255,150), Logo1 = C("#c4b5fd"), Logo2 = C("#8b5cf6"),
                Tint = A(110,90,210,77), PanelBorder = A(255,255,255,160), Blur = 26, Gloss = 0.2, Shadow = 0.4, Radius = 14,
                Primary1 = A(255,255,255,245), Primary2 = A(214,200,255,245), Secondary = A(255,255,255,38), SecondaryBorder = A(255,255,255,120) } },
            { "classic", new Palette {
                Fg = C("#f1ecde"), Muted = C("#b3a98f"), Accent = C("#5fb83a"), AccentFg = C("#0d1a06"), Field = C("#1c1812"),
                Ok = C("#86d65a"), Warn = C("#f2c14e"), Err = C("#f08a7a"),
                Card = A(0,0,0,70), CardBorder = A(0,0,0,100), Track = A(0,0,0,110),
                NavActive = A(95,184,58,70), NavBorder = A(95,184,58,190), Logo1 = C("#5fb83a"), Logo2 = C("#3e8a28"),
                Tint = A(26,21,14,224), PanelBorder = A(78,60,38,255), Blur = 0, Gloss = 0, Shadow = 0.25, Radius = 4,
                Primary1 = A(95,184,58,255), Primary2 = A(62,138,40,255), Secondary = A(92,70,46,255), SecondaryBorder = A(36,28,18,255) } },
            { "aero", new Palette {
                Fg = C("#ffffff"), Muted = C("#cfe6fa"), Accent = C("#56b8ff"), AccentFg = C("#ffffff"), Field = C("#1b5390"),
                Ok = C("#9af0b8"), Warn = C("#ffe08a"), Err = C("#ffb4b4"),
                Card = A(255,255,255,30), CardBorder = A(255,255,255,95), Track = A(255,255,255,60),
                NavActive = A(120,200,255,72), NavBorder = A(200,235,255,210), Logo1 = C("#7fd0ff"), Logo2 = C("#2a8be0"),
                Tint = A(24,86,150,102), PanelBorder = A(255,255,255,200), Blur = 22, Gloss = 0.34, Shadow = 0.45, Radius = 10,
                Primary1 = A(86,184,255,255), Primary2 = A(28,120,210,255), Secondary = A(255,255,255,44), SecondaryBorder = A(255,255,255,135) } },
            { "autumn", new Palette {
                Fg = C("#fff4e6"), Muted = C("#e0c3a3"), Accent = C("#ff9a3c"), AccentFg = C("#2a1204"), Field = C("#3a2212"),
                Ok = C("#b4e68a"), Warn = C("#ffd166"), Err = C("#ffb0a8"),
                Card = A(255,220,180,24), CardBorder = A(255,190,120,75), Track = A(255,220,180,48),
                NavActive = A(255,150,60,62), NavBorder = A(255,175,100,175), Logo1 = C("#ff9a3c"), Logo2 = C("#d9531e"),
                Tint = A(44,22,10,158), PanelBorder = A(255,170,90,150), Blur = 10, Gloss = 0.06, Shadow = 0.5, Radius = 12,
                Primary1 = A(255,154,60,255), Primary2 = A(217,83,30,255), Secondary = A(255,220,180,32), SecondaryBorder = A(255,190,120,105) } },
            { "minecraft", new Palette {
                Fg = C("#ffffff"), Muted = C("#c4c4c4"), Accent = C("#7ccf4b"), AccentFg = C("#10200a"), Field = C("#2b2b2b"),
                Ok = C("#86d65a"), Warn = C("#ffd54a"), Err = C("#ff8a80"),
                Card = A(0,0,0,100), CardBorder = A(255,255,255,50), Track = A(0,0,0,125),
                NavActive = A(124,207,75,72), NavBorder = A(124,207,75,195), Logo1 = C("#7ccf4b"), Logo2 = C("#4a9a2e"),
                Tint = A(14,14,18,158), PanelBorder = A(255,255,255,80), Blur = 12, Gloss = 0, Shadow = 0.5, Radius = 4,
                Primary1 = A(124,207,75,255), Primary2 = A(74,154,46,255), Secondary = A(112,112,112,255), SecondaryBorder = A(34,34,34,255) } },
        };

        public static Palette Current { get; private set; }

        /// <summary>Кладе пензлі теми в ресурси програми; стилі посилаються на них через DynamicResource.</summary>
        public static void Apply(ResourceDictionary r, string key)
        {
            Palette p;
            if (!All.TryGetValue(key, out p)) p = All[key = "winter"];
            p.Key = key;
            Current = p;
            r["Fg"] = Solid(p.Fg);
            r["Muted"] = Solid(p.Muted);
            r["Accent"] = Solid(p.Accent);
            r["AccentFg"] = Solid(p.AccentFg);
            r["Field"] = Solid(p.Field);
            r["Ok"] = Solid(p.Ok);
            r["Warn"] = Solid(p.Warn);
            r["Err"] = Solid(p.Err);
            r["CardFill"] = Solid(p.Card);
            r["CardBorder"] = Solid(p.CardBorder);
            r["Track"] = Solid(p.Track);
            r["NavActive"] = Solid(p.NavActive);
            r["NavBorder"] = Solid(p.NavBorder);
            r["PanelTint"] = Solid(p.Tint);
            r["PanelBorder"] = Solid(p.PanelBorder);
            r["PrimaryFill"] = Gradient(p.Primary1, p.Primary2);
            r["Logo"] = Gradient(p.Logo1, p.Logo2);
            r["SecondaryFill"] = Solid(p.Secondary);
            r["SecondaryBorder"] = Solid(p.SecondaryBorder);
            r["DialogBack"] = Solid(Color.FromRgb((byte)(p.Tint.R + 14), (byte)(p.Tint.G + 14), (byte)(p.Tint.B + 18)));
            r["Gloss"] = Gradient(Color.FromArgb((byte)(p.Gloss * 255), 255, 255, 255), Color.FromArgb(0, 255, 255, 255));
            r["Radius"] = new CornerRadius(p.Radius);
        }

        static SolidColorBrush Solid(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        static LinearGradientBrush Gradient(Color a, Color b)
        {
            var g = new LinearGradientBrush(a, b, 90);
            g.Freeze();
            return g;
        }
    }
}
