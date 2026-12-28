using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using MyLauncher.Core;
using MyLauncher.Settings;
using MyLauncher.Versions;

namespace MyLauncher.Launch
{
    public static class SkinPack
    {
        public const string Name = "launcher_skin.zip";
        static readonly string[] DefaultSkins = { "alex", "ari", "efe", "kai", "makena", "noor", "steve", "sunny", "zuri" };

        /// <summary>null - файл схожий на скін; інакше текст помилки.</summary>
        public static string Validate(string path)
        {
            var head = new byte[24];
            try { using (var s = File.OpenRead(path)) if (s.Read(head, 0, 24) < 24) return I18n.T("Це не PNG-файл."); }
            catch (IOException) { return I18n.T("Не вдалося відкрити файл."); }
            catch (UnauthorizedAccessException) { return I18n.T("Не вдалося відкрити файл."); }
            var sig = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
            for (int i = 0; i < 8; i++) if (head[i] != sig[i]) return I18n.T("Це не PNG-файл.");
            int w = head[16] << 24 | head[17] << 16 | head[18] << 8 | head[19];
            int h = head[20] << 24 | head[21] << 16 | head[22] << 8 | head[23];
            return w == 64 && (h == 64 || h == 32) ? null : I18n.T("Скін має бути 64x64 (або 64x32), а тут {width}x{height}.", "width", w, "height", h);
        }

        public static void Build(string skinPng, string version, string gameDir)
        {
            var data = File.ReadAllBytes(skinPng);
            var dir = Path.Combine(gameDir, "resourcepacks");
            Directory.CreateDirectory(dir);
            int format = VersionCatalog.PackFormat(version, gameDir);
            var pack = JObj.Of("pack_format", format, "description", "Launcher skin");
            if (format >= 65) { pack["min_format"] = format; pack["max_format"] = format; }
            var target = Path.Combine(dir, Name);
            File.Delete(target);
            using (var zip = ZipFile.Open(target, ZipArchiveMode.Create))
            {
                Action<string, byte[]> add = (name, bytes) => { using (var s = zip.CreateEntry(name).Open()) s.Write(bytes, 0, bytes.Length); };
                add("pack.mcmeta", Encoding.UTF8.GetBytes(Json.Write(JObj.Of("pack", pack))));
                foreach (var n in new[] { "steve", "alex" }) add("assets/minecraft/textures/entity/" + n + ".png", data);
                foreach (var n in DefaultSkins)
                    foreach (var kind in new[] { "wide", "slim" })
                        add("assets/minecraft/textures/entity/player/" + kind + "/" + n + ".png", data);
            }
        }

        public static void SetEnabled(string version, string gameDir, bool enable)
        {
            if (!File.Exists(Path.Combine(gameDir, "options.txt")) && !enable) return;
            var lines = GameOptions.Read(gameDir);
            bool newStyle = VersionCatalog.MinorVersion(VersionCatalog.BaseVersion(version, gameDir)) >= 13;
            var entry = newStyle ? "file/" + Name : Name;
            bool found = false;
            for (int i = 0; i < lines.Count; i++)
            {
                if (!lines[i].StartsWith("resourcePacks:")) continue;
                List<object> packs;
                try { packs = Json.Parse(lines[i].Substring("resourcePacks:".Length)) as List<object> ?? new List<object>(); }
                catch (FormatException) { packs = new List<object>(); }
                packs.RemoveAll(p => (p as string) == Name || (p as string) == "file/" + Name);
                if (enable) packs.Add(entry);
                lines[i] = "resourcePacks:" + Compact(packs);
                found = true;
            }
            if (!found && enable)
            {
                var packs = new List<object>();
                if (newStyle) packs.Add("vanilla");
                packs.Add(entry);
                lines.Add("resourcePacks:" + Compact(packs));
            }
            GameOptions.Save(gameDir, lines);
        }

        static string Compact(List<object> packs) { return "[" + string.Join(",", packs.Select(Json.Write)) + "]"; }
    }

    public class SkinQuad
    {
        public double Depth;
        public double[] X = new double[4], Y = new double[4];
        public byte R, G, B;
    }

    /// <summary>3D-перегляд: грані пікселів скіна, відсортовані від дальніх до ближніх.</summary>
    public static class SkinModel
    {
        /// <param name="rgba">64x64x4; старі скіни 64x32 добудовуються через Upgrade</param>
        public static List<SkinQuad> Quads(byte[] rgba, double yaw, bool slim, double height)
        {
            int arm = slim ? 3 : 4;
            var parts = new[]
            {
                new[] { -4, 24, -4, 8, 8, 8, 0, 0, 32, 0 }, new[] { -4, 12, -2, 8, 12, 4, 16, 16, 16, 32 },
                new[] { -4 - arm, 12, -2, arm, 12, 4, 40, 16, 40, 32 }, new[] { 4, 12, -2, arm, 12, 4, 32, 48, 48, 48 },
                new[] { -4, 0, -2, 4, 12, 4, 0, 16, 0, 32 }, new[] { 0, 0, -2, 4, 12, 4, 16, 48, 0, 48 },
            };
            double unit = height / 36.0, width = height * 0.7;
            double a = yaw * Math.PI / 180, tilt = 12 * Math.PI / 180;
            var quads = new List<SkinQuad>();
            foreach (var p in parts)
                for (int layer = 0; layer < 2; layer++)
                {
                    int u = p[6 + layer * 2], v = p[7 + layer * 2], w = p[3], h = p[4], d = p[5];
                    double grow = layer * 0.28;
                    double x0 = p[0] - grow, y0 = p[1] - grow, z0 = p[2] - grow, w2 = w + 2 * grow, h2 = h + 2 * grow, d2 = d + 2 * grow;
                    // tu, tv, tw, th, нормаль x,y,z, початок x,y,z, вектор стовпців, вектор рядків, яскравість
                    var faces = new[]
                    {
                        new double[] { u + d, v + d, w, h, 0, 0, 1, x0, y0 + h2, z0 + d2, w2, 0, 0, 0, -h2, 0, 1.0 },
                        new double[] { u + 2 * d + w, v + d, w, h, 0, 0, -1, x0 + w2, y0 + h2, z0, -w2, 0, 0, 0, -h2, 0, 0.7 },
                        new double[] { u, v + d, d, h, -1, 0, 0, x0, y0 + h2, z0, 0, 0, d2, 0, -h2, 0, 0.8 },
                        new double[] { u + d + w, v + d, d, h, 1, 0, 0, x0 + w2, y0 + h2, z0 + d2, 0, 0, -d2, 0, -h2, 0, 0.8 },
                        new double[] { u + d, v, w, d, 0, 1, 0, x0, y0 + h2, z0, w2, 0, 0, 0, 0, d2, 1.1 },
                    };
                    foreach (var f in faces)
                    {
                        double nz = -f[4] * Math.Sin(a) + f[6] * Math.Cos(a);
                        if (f[5] * Math.Sin(tilt) + nz * Math.Cos(tilt) <= 0.001) continue;
                        int tw = (int)f[2], th = (int)f[3];
                        for (int i = 0; i < tw; i++)
                            for (int j = 0; j < th; j++)
                            {
                                int index = (((int)f[1] + j) * 64 + (int)f[0] + i) * 4;
                                if (rgba[index + 3] < 10 && layer == 1) continue;
                                var q = new SkinQuad
                                {
                                    R = (byte)Math.Min(255, rgba[index] * f[16]),
                                    G = (byte)Math.Min(255, rgba[index + 1] * f[16]),
                                    B = (byte)Math.Min(255, rgba[index + 2] * f[16]),
                                };
                                double depth = 0;
                                for (int c = 0; c < 4; c++)
                                {
                                    int di = c == 1 || c == 2 ? 1 : 0, dj = c >= 2 ? 1 : 0;
                                    double x = f[7] + f[10] * (i + di) / tw + f[13] * (j + dj) / th;
                                    double y = f[8] + f[11] * (i + di) / tw + f[14] * (j + dj) / th;
                                    double z = f[9] + f[12] * (i + di) / tw + f[15] * (j + dj) / th;
                                    double xr = x * Math.Cos(a) + z * Math.Sin(a), zr = -x * Math.Sin(a) + z * Math.Cos(a);
                                    q.X[c] = width / 2 + xr * unit;
                                    q.Y[c] = height / 2 - ((y - 16) * Math.Cos(tilt) - zr * Math.Sin(tilt)) * unit;
                                    depth += (y - 16) * Math.Sin(tilt) + zr * Math.Cos(tilt);
                                }
                                q.Depth = depth / 4 + layer * 0.01;
                                quads.Add(q);
                            }
                    }
                }
            return quads.OrderBy(q => q.Depth).ToList();
        }

        static void Fill(byte[] px, int x0, int y0, int x1, int y1, byte r, byte g, byte b)
        {
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    int i = (y * 64 + x) * 4;
                    px[i] = r; px[i + 1] = g; px[i + 2] = b; px[i + 3] = 255;
                }
        }

        /// <summary>Власний простий скін для перегляду (не текстура гри).</summary>
        public static byte[] DefaultSkin()
        {
            var px = new byte[64 * 64 * 4];
            Fill(px, 0, 0, 31, 15, 198, 150, 110);
            Fill(px, 8, 0, 23, 7, 90, 60, 40);
            Fill(px, 10, 11, 11, 11, 50, 80, 160);
            Fill(px, 13, 11, 14, 11, 50, 80, 160);
            Fill(px, 16, 16, 39, 31, 70, 150, 90);
            Fill(px, 40, 16, 55, 31, 198, 150, 110);
            Fill(px, 32, 48, 47, 63, 198, 150, 110);
            Fill(px, 0, 16, 15, 31, 60, 70, 110);
            Fill(px, 16, 48, 31, 63, 60, 70, 110);
            return px;
        }

        /// <summary>64x32 -> 64x64: ліві кінцівки копіюють праві.</summary>
        public static byte[] Upgrade(byte[] rgba, int height)
        {
            if (height == 64) return rgba;
            var full = new byte[64 * 64 * 4];
            Array.Copy(rgba, full, 64 * 32 * 4);
            for (int y = 0; y < 16; y++)
            {
                Array.Copy(rgba, (16 + y) * 64 * 4, full, ((48 + y) * 64 + 16) * 4, 16 * 4);
                Array.Copy(rgba, ((16 + y) * 64 + 40) * 4, full, ((48 + y) * 64 + 32) * 4, 16 * 4);
            }
            return full;
        }
    }
}
