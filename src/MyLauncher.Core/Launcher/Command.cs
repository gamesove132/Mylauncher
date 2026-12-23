using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using MyLauncher.Core;
using MyLauncher.Versions;

namespace MyLauncher.Launch
{
    public class LaunchIdentity
    {
        public string Username, Uuid, Token = "0";
        public List<string> Jvm = new List<string>();
    }

    public class ServerTarget
    {
        public string Host;
        public int Port;
    }

    public class LaunchOptions
    {
        public LaunchIdentity Identity;
        public string JavaPath;
        public List<string> Jvm = new List<string>();
        public ServerTarget Server;
    }

    public static class GameCommand
    {
        public const string LauncherName = "MyLauncher";
        /// <summary>Версія збірки: з Directory.Build.props або з тегу релізу.</summary>
        public static readonly string LauncherVersion = typeof(GameCommand).Assembly.GetName().Version.ToString(3);

        public static List<string> JvmArguments(int ramGb, string profile, string extra)
        {
            var args = new List<string> { "-Xmx" + ramGb + "G", "-Xms" + (profile == "max" ? "1G" : "512M") };
            if (profile == "low") args.AddRange(new[] { "-XX:+UseSerialGC", "-XX:-UsePerfData" });
            if (profile == "max") args.AddRange(new[] { "-XX:+UseParallelGC", "-XX:-UsePerfData", "-XX:+DisableExplicitGC" });
            var more = CommandLine.Split(extra);
            // власний вибір GC чи пам'яті гравця має пріоритет над профілем
            if (more.Any(a => a.StartsWith("-XX:+Use") && a.EndsWith("GC"))) args.RemoveAll(a => a.StartsWith("-XX:+Use") && a.EndsWith("GC"));
            foreach (var prefix in new[] { "-Xmx", "-Xms" })
                if (more.Any(a => a.StartsWith(prefix))) args.RemoveAll(a => a.StartsWith(prefix));
            args.AddRange(more);
            return args;
        }

        /// <summary>quickPlay з 1.20, раніше --server/--port.</summary>
        public static List<string> JoinArguments(ServerTarget server, string baseVersion)
        {
            var n = VersionCatalog.McNumbers(baseVersion);
            return n != null && n[0] == 1 && n[1] < 20
                ? new List<string> { "--server", server.Host, "--port", server.Port.ToString() }
                : new List<string> { "--quickPlayMultiplayer", server.Host + ":" + server.Port };
        }

        static string Classpath(string gameDir, JObj data, string id)
        {
            var list = new List<string>();
            foreach (var lib in data.Objs("libraries"))
            {
                if (!Rules.Allowed(lib.Arr("rules")) || lib.Str("name").Split(':').Length < 3) continue;
                var downloads = lib.Obj("downloads");
                if (downloads == null || downloads.Obj("artifact") != null) list.Add(Library.ArtifactPath(gameDir, lib));
                var native = Library.NativeClassifier(lib);
                if (native.Length > 0) list.Add(Library.NativePath(gameDir, lib, native));
            }
            var jar = GameInstaller.JarPath(gameDir, data.Str("jar", id));
            list.Add(jar);
            return string.Join(Platform.PathSeparator, list.Distinct());
        }

        /// <returns>[0] - java, далі аргументи</returns>
        public static List<string> Build(string gameDir, string id, VersionCatalog catalog, LaunchOptions options)
        {
            var data = catalog.Load(gameDir, id, false);
            var root = Path.GetFullPath(gameDir);
            var assets = Path.Combine(root, "assets");
            var natives = Path.Combine(Path.GetDirectoryName(VersionCatalog.JsonPath(root, id)), "natives");
            var values = new Dictionary<string, string>
            {
                { "natives_directory", natives }, { "launcher_name", LauncherName }, { "launcher_version", LauncherVersion },
                { "classpath", Classpath(root, data, id) }, { "auth_player_name", options.Identity.Username }, { "version_name", id },
                { "game_directory", root }, { "assets_root", assets }, { "assets_index_name", data.Str("assets", id) },
                { "auth_uuid", options.Identity.Uuid }, { "auth_access_token", options.Identity.Token }, { "auth_session", options.Identity.Token },
                { "user_type", "msa" }, { "version_type", data.Str("type", "release") }, { "user_properties", "{}" },
                { "resolution_width", "854" }, { "resolution_height", "480" },
                { "game_assets", Path.Combine(Path.Combine(assets, "virtual"), "legacy") },
                { "library_directory", Path.Combine(root, "libraries") }, { "classpath_separator", Platform.PathSeparator },
                { "clientid", "" }, { "auth_xuid", "" },
            };
            Func<string, string> replace = text =>
            {
                foreach (var kv in values) text = text.Replace("${" + kv.Key + "}", kv.Value);
                return text;
            };
            Func<List<object>, IEnumerable<string>> expand = list =>
            {
                var result = new List<string>();
                foreach (var item in list)
                {
                    var text = item as string;
                    var rule = item as JObj;
                    if (text != null) result.Add(replace(text));
                    else if (rule != null && Rules.Allowed(rule.Arr("compatibilityRules")) && Rules.Allowed(rule.Arr("rules")))
                    {
                        var value = rule.Get("value");
                        if (value is string) result.Add(replace((string)value));
                        else result.AddRange(rule.Arr("value").OfType<string>().Select(replace));
                    }
                }
                return result;
            };

            var command = new List<string> { options.JavaPath };
            command.AddRange(options.Jvm);
            command.AddRange(options.Identity.Jvm);
            var arguments = data.Obj("arguments");
            var legacy = data.Str("minecraftArguments", null);
            if (arguments != null && arguments.ContainsKey("jvm")) command.AddRange(expand(arguments.Arr("jvm")));
            else command.AddRange(new[] { "-Djava.library.path=" + natives, "-cp", values["classpath"] });

            var logging = data.Obj("logging");
            var client = logging == null ? null : logging.Obj("client");
            if (client != null && client.Obj("file") != null)
            {
                var config = Path.Combine(Path.Combine(assets, "log_configs"), client.Obj("file").Str("id"));
                // конфіг Mojang пише XML; для статусу друзів нам потрібен звичайний текст, тому лише для старих log4j-захищень
                var n = VersionCatalog.McNumbers(VersionCatalog.BaseVersion(id, root));
                if (n != null && n[0] == 1 && n[1] >= 7 && n[1] <= 18 && File.Exists(config))
                    command.Add(client.Str("argument").Replace("${path}", config));
            }
            command.Add(data.Str("mainClass"));
            if (legacy != null) command.AddRange(legacy.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(replace));
            else if (arguments != null) command.AddRange(expand(arguments.Arr("game")));
            if (options.Server != null) command.AddRange(JoinArguments(options.Server, VersionCatalog.BaseVersion(id, root)));
            return command;
        }

        public static ProcessStartInfo StartInfo(IList<string> command, string gameDir, bool capture)
        {
            return new ProcessStartInfo(command[0], CommandLine.Join(command.Skip(1)))
            {
                WorkingDirectory = gameDir, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = capture, RedirectStandardError = capture
            };
        }
    }
}
