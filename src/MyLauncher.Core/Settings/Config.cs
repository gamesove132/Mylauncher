using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MyLauncher.Catalog;
using MyLauncher.Core;

namespace MyLauncher.Settings
{
    /// <summary>launcher_config.json з тими самими ключами, що й у 2.3; невідомі ключі зберігаються.</summary>
    public class Config
    {
        readonly JObj data;
        readonly string path;

        public static readonly string[] Themes = { "autumn", "winter", "glass", "classic", "aero" };
        public const string DefaultTheme = "autumn";
        public static readonly string[] MotionModes = { "auto", "on", "off" };
        public static readonly string[] JvmProfiles = { "auto", "standard", "low", "max" };

        Config(string path, JObj data) { this.path = path; this.data = data; }

        public static Config Load(string path)
        {
            var saved = new JObj();
            try
            {
                if (File.Exists(path)) saved = Json.ReadFile(path);
            }
            catch (FormatException)
            {
                try { File.Copy(path, Path.ChangeExtension(path, ".broken.json"), true); File.Delete(path); }
                catch (IOException) { }
            }
            catch (IOException) { }
            if (saved.Count > 0 && saved.Get("jvm_profile") == null) saved["jvm_profile"] = saved.Bool("low_end", true) ? "low" : "standard";
            if (saved.Count > 0 && !saved.Bool("ui_v2"))
            {
                var theme = saved.Str("theme", DefaultTheme);
                saved["theme"] = theme == "aero" ? "glass" : theme == "summer" ? "classic" : theme;
                saved["animations"] = true;
            }
            saved["ui_v2"] = true;
            // 2.9: перемикач анімацій став режимом; хто вимикав - лишається без анімацій
            if (saved.Get("motion") == null) saved["motion"] = saved.Bool("animations", true) ? "auto" : "off";
            return new Config(path, saved);
        }

        public void Save() { Files.WriteText(path, Json.Write(data)); }

        string S(string k, string d = "") { return data.Str(k, d); }
        bool B(string k, bool d) { return data.Bool(k, d); }

        public string Username { get { return S("username", "Player"); } set { data["username"] = value; } }
        public string Version { get { return S("version"); } set { data["version"] = value; } }
        public int RamGb { get { return (int)data.Long("ram_gb", 2); } set { data["ram_gb"] = value; } }
        public bool ShowSnapshots { get { return B("show_snapshots", false); } set { data["show_snapshots"] = value; } }
        public string JavaPath { get { return S("java_path"); } set { data["java_path"] = value; } }
        public string JvmExtra { get { return S("jvm_extra"); } set { data["jvm_extra"] = value; } }
        public bool CloseOnLaunch { get { return B("close_on_launch", true); } set { data["close_on_launch"] = value; } }
        public string SkinPath { get { return S("skin_path"); } set { data["skin_path"] = value; } }
        public string SkinModel { get { return S("skin_model", "classic") == "slim" ? "slim" : "classic"; } set { data["skin_model"] = value; } }
        // прибрана тема «Майнкрафт» та невідомі значення стають «Осінню»
        public string Theme { get { var t = S("theme", DefaultTheme); return Themes.Contains(t) ? t : DefaultTheme; } set { data["theme"] = value; } }
        /// <summary>Плавні переходи та анімації: auto, on або off.</summary>
        public string Motion
        {
            get { var m = S("motion", "auto"); return MotionModes.Contains(m) ? m : "auto"; }
            set { data["motion"] = value; data["animations"] = value != "off"; } // animations читають версії до 2.9
        }
        /// <summary>Результат автоматичної оцінки та залізо, для якого її зроблено.</summary>
        public string PerfLevel { get { return S("perf_level"); } set { data["perf_level"] = value; } }
        public string PerfHardware { get { return S("perf_hardware"); } set { data["perf_hardware"] = value; } }
        public string PerfReason { get { return S("perf_reason", "unknown"); } set { data["perf_reason"] = value; } }
        public bool DeveloperMode { get { return B("developer_mode", false); } set { data["developer_mode"] = value; } }
        public bool DevParticles { get { return B("dev_particles", true); } set { data["dev_particles"] = value; } }
        public bool DevBlur { get { return B("dev_blur", true); } set { data["dev_blur"] = value; } }
        public int UiScale { get { var s = (int)data.Long("ui_scale", 100); return s == 90 || s == 110 ? s : 100; } set { data["ui_scale"] = value; } }
        public bool HideImportBanner { get { return B("hide_import_banner", false); } set { data["hide_import_banner"] = value; } }
        public string CustomBackground { get { return S("custom_bg"); } set { data["custom_bg"] = value; } }
        public string JvmProfile { get { var p = S("jvm_profile", "auto"); return JvmProfiles.Contains(p) ? p : "auto"; } set { data["jvm_profile"] = value; } }
        /// <summary>Хто вже вибирав пам'ять вручну, той лишається з ручним режимом.</summary>
        public bool AutoRam { get { return B("auto_ram", data.Get("ram_gb") == null); } set { data["auto_ram"] = value; } }
        public bool HighPriority { get { return B("high_priority", false); } set { data["high_priority"] = value; } }
        public string OptLevel { get { return S("opt_level"); } set { data["opt_level"] = value; } }
        public bool AutoOptDone { get { return B("auto_opt_done", false); } set { data["auto_opt_done"] = value; } }
        public string Language { get { var l = S("language", "uk"); return I18n.Languages.Any(x => x.Key == l) ? l : "uk"; } set { data["language"] = value; } }
        public string Edition { get { return S("edition", "java") == "bedrock" ? "bedrock" : "java"; } set { data["edition"] = value; } }
        public string MsClientId { get { return S("ms_client_id"); } set { data["ms_client_id"] = value; } }
        public string BedrockEdition { get { return S("bedrock_edition", "release"); } set { data["bedrock_edition"] = value; } }
        public bool BedrockClose { get { return B("bedrock_close", false); } set { data["bedrock_close"] = value; } }
        public bool ServersSynced { get { return B("servers_synced", false); } set { data["servers_synced"] = value; } }
        public bool FpsBoostMods { get { return B("fps_boost_mods", false); } set { data["fps_boost_mods"] = value; } }
        // джерела каталогів: окремо для модів і ресурс-паків
        public bool SourceEnabled(ProjectKind kind, string source) { return B(SourceKey(kind, source), true); }
        public void EnableSource(ProjectKind kind, string source, bool value) { data[SourceKey(kind, source)] = value; }
        static string SourceKey(ProjectKind kind, string source) { return (kind == ProjectKind.Mod ? "mods_" : "packs_") + source; }
        /// <summary>Ключ CurseForge, зашифрований Windows DPAPI.</summary>
        public string CurseForgeKey { get { return S("cf_key"); } set { data["cf_key"] = value; } }
        public bool CheckUpdates { get { return B("check_updates", true); } set { data["check_updates"] = value; } }
    }
}
