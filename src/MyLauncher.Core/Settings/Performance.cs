using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using MyLauncher.Core;
using Microsoft.Win32;

namespace MyLauncher.Settings
{
    /// <summary>Відомості про комп'ютер. Нуль (або -1 для відеоадаптера) означає «невідомо».</summary>
    public class HardwareInfo
    {
        public int Cores;
        public int CpuMhz;
        public double RamGb, FreeRamGb;
        /// <summary>Рівень апаратного прискорення WPF: 0 - немає, 1 - часткове, 2 - повне.</summary>
        public int GpuTier = -1;
        public bool Is64Bit = true;
        public bool RemoteSession;

        /// <summary>Незмінна частина заліза: якщо вона та сама, оцінку не повторюємо.</summary>
        public string Fingerprint
        {
            get { return string.Join("/", Cores, CpuMhz / 100, (int)Math.Round(RamGb), GpuTier, Is64Bit ? 64 : 32, RemoteSession ? 1 : 0); }
        }
    }

    public class PerfRating
    {
        public const string Full = "full", Light = "light";
        public string Level = Light;
        /// <summary>Коротка причина: unknown, software, remote, cores, ram, os32, weak, strong.</summary>
        public string Reason = "unknown";
    }

    /// <summary>Оцінка за характеристиками, без тестів швидкодії.</summary>
    public static class Performance
    {
        public static PerfRating Rate(HardwareInfo h)
        {
            // безпечний режим, якщо головне невідоме
            if (h == null || h.Cores <= 0 || h.RamGb <= 0) return Weak("unknown");
            if (h.GpuTier == 0) return Weak("software");
            if (h.RemoteSession) return Weak("remote");
            if (h.Cores <= 2) return Weak("cores");
            if (h.RamGb < 5.5) return Weak("ram");
            if (!h.Is64Bit) return Weak("os32");

            int score = h.Cores >= 8 ? 3 : h.Cores >= 4 ? 2 : 1;
            score += h.CpuMhz >= 3000 ? 2 : h.CpuMhz >= 2200 ? 1 : 0;
            score += h.RamGb >= 15 ? 2 : h.RamGb >= 7 ? 1 : 0;
            score += h.GpuTier >= 2 ? 2 : 0;
            if (h.FreeRamGb > 0 && h.FreeRamGb < 1) score--;
            // часткове прискорення не тягне розмиття разом з анімаціями
            return score >= 5 && h.GpuTier != 1 ? new PerfRating { Level = PerfRating.Full, Reason = "strong" } : Weak("weak");
        }

        static PerfRating Weak(string reason) { return new PerfRating { Level = PerfRating.Light, Reason = reason }; }

        /// <summary>Швидкий збір характеристик (реєстр і системні виклики).</summary>
        public static HardwareInfo Probe(double totalRamGb, double freeRamGb, int gpuTier, bool remoteSession)
        {
            return new HardwareInfo
            {
                Cores = Environment.ProcessorCount,
                CpuMhz = CpuMhz(),
                RamGb = totalRamGb,
                FreeRamGb = freeRamGb,
                GpuTier = gpuTier,
                Is64Bit = Platform.Is64Bit,
                RemoteSession = remoteSession,
            };
        }

        const string CpuKey = @"HARDWARE\DESCRIPTION\System\CentralProcessor\0";

        static object ReadCpu(string name)
        {
            if (!Platform.IsWindows) return null;
            try
            {
#pragma warning disable CA1416
                using (var key = Registry.LocalMachine.OpenSubKey(CpuKey))
                    return key == null ? null : key.GetValue(name);
#pragma warning restore CA1416
            }
            catch (SecurityException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (IOException) { return null; }
        }

        static int CpuMhz() { var v = ReadCpu("~MHz"); return v is int ? (int)v : 0; }

        public static string CpuName() { return (ReadCpu("ProcessorNameString") as string ?? "").Trim(); }
    }
}
