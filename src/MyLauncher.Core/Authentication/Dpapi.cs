using System;
using System.Runtime.InteropServices;
using System.Text;
using MyLauncher.Core;

namespace MyLauncher.Authentication
{
    public interface ISecretProtector
    {
        /// <summary>"" - на цій платформі секрет на диск не пишеться.</summary>
        string Seal(JObj secret);
        JObj Unseal(string blob);
    }

    /// <summary>Windows DPAPI (CurrentUser) без ентропії: читає й токени, збережені версією 2.x.</summary>
    public class DpapiProtector : ISecretProtector
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Blob { public int Size; public IntPtr Data; }

        [DllImport("crypt32.dll", SetLastError = true)]
        static extern bool CryptProtectData(ref Blob input, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, ref Blob output);
        [DllImport("crypt32.dll", SetLastError = true)]
        static extern bool CryptUnprotectData(ref Blob input, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, ref Blob output);
        [DllImport("kernel32.dll")]
        static extern IntPtr LocalFree(IntPtr handle);

        static byte[] Transform(byte[] data, bool protect)
        {
            var input = new Blob { Size = data.Length, Data = Marshal.AllocHGlobal(data.Length) };
            var output = new Blob();
            try
            {
                Marshal.Copy(data, 0, input.Data, data.Length);
                bool ok = protect
                    ? CryptProtectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, ref output)
                    : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, ref output);
                if (!ok) throw new InvalidOperationException("DPAPI " + Marshal.GetLastWin32Error());
                var result = new byte[output.Size];
                Marshal.Copy(output.Data, result, 0, output.Size);
                return result;
            }
            finally
            {
                Marshal.FreeHGlobal(input.Data);
                if (output.Data != IntPtr.Zero) LocalFree(output.Data);
            }
        }

        public string Seal(JObj secret)
        {
            return Platform.IsWindows ? Convert.ToBase64String(Transform(Encoding.UTF8.GetBytes(Json.Write(secret)), true)) : "";
        }

        public JObj Unseal(string blob)
        {
            if (string.IsNullOrEmpty(blob) || !Platform.IsWindows) return new JObj();
            try { return Json.ParseObject(Encoding.UTF8.GetString(Transform(Convert.FromBase64String(blob), false))); }
            catch (FormatException) { return new JObj(); }
            catch (InvalidOperationException) { return new JObj(); }
        }
    }
}
