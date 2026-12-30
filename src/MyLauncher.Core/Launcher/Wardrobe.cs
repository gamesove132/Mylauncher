using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MyLauncher.Core;

namespace MyLauncher.Launch
{
    public class SkinEntry
    {
        public string FilePath;
        public string Name;
        public string Model;
    }

    /// <summary>Гардероб: усі PNG у папці skins гри; назви та моделі рук у wardrobe.json.</summary>
    public static class Wardrobe
    {
        public static string Folder(string gameDir) { return Path.Combine(gameDir, "skins"); }
        static string Index(string gameDir) { return Path.Combine(Folder(gameDir), "wardrobe.json"); }

        static JObj Load(string gameDir)
        {
            try { if (File.Exists(Index(gameDir))) return Json.ReadFile(Index(gameDir)); }
            catch (FormatException) { }
            catch (IOException) { }
            return new JObj();
        }

        static void Save(string gameDir, JObj data) { Files.WriteText(Index(gameDir), Json.Write(data)); }

        public static List<SkinEntry> List(string gameDir)
        {
            var result = new List<SkinEntry>();
            if (!Directory.Exists(Folder(gameDir))) return result;
            var data = Load(gameDir);
            foreach (var path in Directory.GetFiles(Folder(gameDir), "*.png").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                if (SkinPack.Validate(path) != null) continue;
                var meta = data.Obj(Path.GetFileName(path)) ?? new JObj();
                result.Add(new SkinEntry
                {
                    FilePath = path,
                    Name = meta.Str("name", Path.GetFileNameWithoutExtension(path)),
                    Model = meta.Str("model", "classic") == "slim" ? "slim" : "classic"
                });
            }
            return result;
        }

        /// <summary>Копіює скін у гардероб, не перезаписуючи старі; однаковий файл не дублюється.</summary>
        public static string Add(string gameDir, byte[] png, string fileName, string model)
        {
            Directory.CreateDirectory(Folder(gameDir));
            foreach (var old in Directory.GetFiles(Folder(gameDir), "*.png"))
                if (new FileInfo(old).Length == png.Length && File.ReadAllBytes(old).SequenceEqual(png)) return old;
            var stem = Path.GetFileNameWithoutExtension(fileName);
            if (string.IsNullOrEmpty(stem)) stem = "skin";
            var target = Path.Combine(Folder(gameDir), stem + ".png");
            for (int n = 2; File.Exists(target); n++) target = Path.Combine(Folder(gameDir), stem + "-" + n + ".png");
            Files.WriteAtomic(target, png);
            Update(gameDir, target, stem, model);
            return target;
        }

        public static void Update(string gameDir, string path, string name, string model)
        {
            var data = Load(gameDir);
            var file = Path.GetFileName(path);
            var title = (name ?? "").Trim();
            if (title.Length == 0) title = Path.GetFileNameWithoutExtension(file);
            data[file] = JObj.Of("name", title, "model", model == "slim" ? "slim" : "classic");
            Save(gameDir, data);
        }

        public static void Delete(string gameDir, string path)
        {
            var file = Path.GetFileName(path);
            File.Delete(Path.Combine(Folder(gameDir), file));
            var data = Load(gameDir);
            if (data.Remove(file)) Save(gameDir, data);
        }
    }
}
