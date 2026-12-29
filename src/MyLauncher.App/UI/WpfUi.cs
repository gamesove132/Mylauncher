using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using MyLauncher.Presentation;

namespace MyLauncher.App.UI
{
    public class WpfUi : IUi
    {
        readonly Dispatcher dispatcher;
        public MainWindow Window;

        public WpfUi(Dispatcher dispatcher) { this.dispatcher = dispatcher; }

        public int Dialog(string title, string text, string[] buttons, IList<Field> fields)
        {
            return DialogWindow.Show(Window, title, text, buttons, fields);
        }

        public string PickFile(string title, string filter)
        {
            var dialog = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
            return dialog.ShowDialog(Window) == true ? dialog.FileName : null;
        }

        public string PickFolder(string title) { return FolderPicker.Show(Window, title); }

        public void Open(string target)
        {
            // Провідник / браузер / асоційована програма; нічого не запускається приховано
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
            catch (Win32Exception e) { Dialog("MyLauncher", e.Message + "\n" + target, new[] { "OK" }, null); }
            catch (FileNotFoundException e) { Dialog("MyLauncher", e.Message, new[] { "OK" }, null); }
        }

        public void CopyText(string text)
        {
            try { Clipboard.SetText(text); }
            catch (COMException) { } // буфер обміну зайнятий іншою програмою
        }

        public void Post(Action action) { dispatcher.BeginInvoke(action); }
        public void Close() { if (Window != null) Window.Close(); }
        public void ShowLog() { if (Window != null) Window.ShowLog(); }
    }

    /// <summary>Системний діалог вибору папки (COM IFileOpenDialog, є з Windows Vista).</summary>
    static class FolderPicker
    {
        [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
        class FileOpenDialog { }

        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr owner);
            void SetFileTypes(uint count, IntPtr types);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr events, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem item);
            void SetFolder(IShellItem item);
            void GetFolder(out IShellItem item);
            void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void GetResult(out IShellItem item);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler(IntPtr context, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint sigdn, [MarshalAs(UnmanagedType.LPWStr)] out string name);
        }

        public static string Show(Window owner, string title)
        {
            var dialog = (IFileDialog)new FileOpenDialog();
            try
            {
                uint options;
                dialog.GetOptions(out options);
                dialog.SetOptions(options | 0x20 /* PICKFOLDERS */ | 0x40 /* FORCEFILESYSTEM */);
                dialog.SetTitle(title);
                var handle = owner == null ? IntPtr.Zero : new System.Windows.Interop.WindowInteropHelper(owner).Handle;
                if (dialog.Show(handle) != 0) return null;
                IShellItem item;
                dialog.GetResult(out item);
                string path;
                item.GetDisplayName(0x80058000 /* FILESYSPATH */, out path);
                return path;
            }
            finally { Marshal.ReleaseComObject(dialog); }
        }
    }
}
