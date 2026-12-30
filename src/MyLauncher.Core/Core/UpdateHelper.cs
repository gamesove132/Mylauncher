using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace MyLauncher.Core
{
    /// <summary>Що саме має зробити помічник оновлення.</summary>
    public class UpdatePlan
    {
        public string Installer, Sha256, InstallDir, Exe, Version, FromVersion, StateFile;
        public int WaitPid;

        public void Save(string path)
        {
            Files.WriteText(path, Json.Write(JObj.Of("installer", Installer, "sha256", Sha256, "install_dir", InstallDir, "exe", Exe,
                "version", Version, "from_version", FromVersion, "state_file", StateFile, "wait_pid", WaitPid)));
        }

        public static UpdatePlan Load(string path)
        {
            var o = Json.ReadFile(path);
            return new UpdatePlan
            {
                Installer = o.Str("installer"), Sha256 = o.Str("sha256"), InstallDir = o.Str("install_dir"), Exe = o.Str("exe"),
                Version = o.Str("version"), FromVersion = o.Str("from_version"), StateFile = o.Str("state_file"), WaitPid = (int)o.Long("wait_pid"),
            };
        }
    }

    /// <summary>Пам'ять про спроби оновлення: захист від нескінченного циклу.</summary>
    public static class UpdateHistory
    {
        public static void Record(string stateFile, string version, bool ok, string error)
        {
            Files.WriteText(stateFile, Json.Write(JObj.Of("version", version, "ok", ok, "error", error ?? "", "reported", false)));
        }

        static JObj Read(string stateFile)
        {
            try { return File.Exists(stateFile) ? Json.ReadFile(stateFile) : new JObj(); }
            catch (FormatException) { return new JObj(); }
            catch (IOException) { return new JObj(); }
        }

        /// <summary>Версію вже пробували поставити, а лаунчер досі старий: самі більше не пропонуємо.</summary>
        public static bool Blocked(string stateFile, string offered, string current)
        {
            var s = Read(stateFile);
            return s.Str("version") == offered && Versioning.Compare(current, offered) < 0;
        }

        /// <returns>текст помилки останнього оновлення (один раз) або null</returns>
        public static string TakeFailure(string stateFile, string current)
        {
            var s = Read(stateFile);
            var version = s.Str("version");
            if (version.Length == 0 || s.Bool("reported")) return null;
            s["reported"] = true;
            try { Files.WriteText(stateFile, Json.Write(s)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (s.Bool("ok") && Versioning.Compare(current, version) >= 0) return null;
            return version + (s.Str("error").Length > 0 ? ": " + s.Str("error") : "");
        }
    }

    /// <summary>
    /// Помічник оновлення (копія лаунчера під назвою UpdateHelper.exe у тимчасовій папці): чекає закриття лаунчера,
    /// перевіряє інсталятор, робить копію файлів програми, запускає інсталятор і за невдачі повертає стару версію.
    /// </summary>
    public static class UpdateHelper
    {
        public const string ApplyArgument = "--apply-update";
        public const string ElevatedArgument = "--apply-update-elevated";
        public const string HelperName = "UpdateHelper.exe";

        /// <summary>Дані гри portable-версії лежать поруч із програмою: їх не копіюємо й не чіпаємо.</summary>
        static readonly string[] SkipFolders = { "data" };

        public static IEnumerable<string> ProgramFiles(string root)
        {
            foreach (var file in Directory.GetFiles(root)) yield return Path.GetFileName(file);
            foreach (var dir in Directory.GetDirectories(root))
            {
                var name = Path.GetFileName(dir);
                if (SkipFolders.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                foreach (var file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                    yield return file.Substring(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar).Length + 1);
            }
        }

        static void CopyAll(string from, string to, IEnumerable<string> files)
        {
            foreach (var relative in files)
            {
                var target = Path.Combine(to, relative);
                Files.EnsureParent(target);
                var source = Path.Combine(from, relative);
                // незмінені файли не перезаписуємо: їх може тримати антивірус
                if (File.Exists(target) && new FileInfo(target).Length == new FileInfo(source).Length && Files.Sha256(target) == Files.Sha256(source)) continue;
                File.Copy(source, target, true);
            }
        }

        /// <param name="runInstaller">повертає код завершення інсталятора</param>
        /// <param name="installedVersion">версія exe після встановлення</param>
        /// <returns>null - успіх, інакше опис помилки (стару версію відновлено)</returns>
        public static string Apply(UpdatePlan plan, Func<UpdatePlan, int> runInstaller, Func<string, string> installedVersion, string backupDir)
        {
            if (!File.Exists(plan.Installer)) return "installer is missing";
            if (!string.Equals(Files.Sha256(plan.Installer), plan.Sha256, StringComparison.OrdinalIgnoreCase)) return "SHA-256 mismatch";
            var files = ProgramFiles(plan.InstallDir).ToList();
            try { CopyAll(plan.InstallDir, backupDir, files); }
            catch (IOException e) { return "backup failed: " + e.Message; }
            catch (UnauthorizedAccessException e) { return "backup failed: " + e.Message; }

            string error;
            try
            {
                var code = runInstaller(plan);
                var exe = Path.Combine(plan.InstallDir, plan.Exe);
                if (code != 0) error = "installer exit code " + code;
                else if (!File.Exists(exe)) error = "program file is missing after update";
                else
                {
                    var actual = installedVersion(exe);
                    error = Versioning.Compare(actual, plan.Version) >= 0 ? null : "installed version is " + actual;
                }
            }
            catch (Exception e) { error = e.Message; }
            if (error == null) return null;

            try { CopyAll(backupDir, plan.InstallDir, files); }
            catch (Exception e) { return error + "; restore failed: " + e.Message + " (backup: " + backupDir + ")"; }
            return error;
        }

        public static bool CanWrite(string dir)
        {
            try
            {
                var probe = Path.Combine(dir, ".write-test-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        /// <summary>"2.7.0.0" з ресурсів exe -> "2.7.0".</summary>
        public static string FileVersion(string exe)
        {
            var v = FileVersionInfo.GetVersionInfo(exe);
            return v.FileMajorPart + "." + v.FileMinorPart + "." + v.FileBuildPart;
        }

        static int RunSetup(UpdatePlan plan)
        {
            // режим встановлення: якщо в папку можна писати без прав адміністратора, це встановлення «лише для мене»
            var scope = CanWriteWithoutElevation ? "/CURRENTUSER" : "/ALLUSERS";
            var args = new[] { "/SILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/CLOSEAPPLICATIONS", scope, "/DIR=" + plan.InstallDir };
            using (var p = Process.Start(new ProcessStartInfo(plan.Installer, CommandLine.Join(args)) { UseShellExecute = false }))
            {
                if (!p.WaitForExit(20 * 60 * 1000)) return -1;
                return p.ExitCode;
            }
        }

        static bool CanWriteWithoutElevation = true;

        static bool WaitForExit(int pid)
        {
            if (pid <= 0) return true;
            try { using (var p = Process.GetProcessById(pid)) return p.WaitForExit(90000); }
            catch (ArgumentException) { return true; } // вже закрито
            catch (InvalidOperationException) { return true; }
        }

        static string ApplyHere(UpdatePlan plan)
        {
            var backup = Path.Combine(Path.GetTempPath(), "MyLauncher-backup-" + plan.FromVersion);
            if (Directory.Exists(backup)) Directory.Delete(backup, true);
            return Apply(plan, RunSetup, FileVersion, backup);
        }

        /// <summary>Точка входу помічника. 0 - оновлено.</summary>
        public static int Run(string[] args, Action<string> report)
        {
            UpdatePlan plan = null;
            try
            {
                plan = UpdatePlan.Load(args[1]);
                if (args[0] == ElevatedArgument)
                {
                    CanWriteWithoutElevation = false;
                    var result = ApplyHere(plan);
                    Files.WriteText(args[1] + ".result", result ?? "");
                    return result == null ? 0 : 1;
                }

                string error;
                if (!WaitForExit(plan.WaitPid)) error = "launcher did not close";
                else if (CanWrite(plan.InstallDir)) error = ApplyHere(plan);
                else error = Elevated(args[1]);
                UpdateHistory.Record(plan.StateFile, plan.Version, error == null, error);
                // запускає саме неелевований помічник, тому лаунчер не отримує прав адміністратора
                var exe = Path.Combine(plan.InstallDir, plan.Exe);
                // про невдачу повідомить сам лаунчер після перезапуску; якщо його не запустити - помічник
                if (File.Exists(exe) && error != "launcher did not close")
                    Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = plan.InstallDir });
                else if (error != null) report(error);
                return error == null ? 0 : 1;
            }
            catch (Exception e)
            {
                if (plan != null)
                    try { UpdateHistory.Record(plan.StateFile, plan.Version, false, e.Message); }
                    catch (IOException) { }
                report(e.Message);
                return 1;
            }
        }

        static string Elevated(string planPath)
        {
            var self = Process.GetCurrentProcess().MainModule.FileName;
            var result = planPath + ".result";
            if (File.Exists(result)) File.Delete(result);
            try
            {
                using (var p = Process.Start(new ProcessStartInfo(self, CommandLine.Join(new[] { ElevatedArgument, planPath })) { UseShellExecute = true, Verb = "runas" }))
                    p.WaitForExit();
            }
            catch (Win32Exception) { return "administrator permission was not granted"; }
            if (!File.Exists(result)) return "update helper stopped unexpectedly";
            var text = File.ReadAllText(result);
            return text.Length == 0 ? null : text;
        }

        /// <summary>Копіює програму в тимчасову папку під назвою UpdateHelper.exe і запускає її.</summary>
        public static void Start(UpdatePlan plan)
        {
            var folder = Path.Combine(Path.GetTempPath(), "MyLauncher-helper-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            // файли верхнього рівня: exe (single-file) або exe з бібліотеками
            foreach (var file in Directory.GetFiles(plan.InstallDir)) File.Copy(file, Path.Combine(folder, Path.GetFileName(file)), true);
            var helper = Path.Combine(folder, HelperName);
            File.Copy(Path.Combine(plan.InstallDir, plan.Exe), helper, true);
            var config = Path.Combine(plan.InstallDir, plan.Exe + ".config");
            if (File.Exists(config)) File.Copy(config, helper + ".config", true);
            var planPath = Path.Combine(folder, "update-plan.json");
            plan.Save(planPath);
            Process.Start(new ProcessStartInfo(helper, CommandLine.Join(new[] { ApplyArgument, planPath })) { UseShellExecute = false, WorkingDirectory = folder });
        }
    }
}
