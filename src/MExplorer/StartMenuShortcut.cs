using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace MExplorer
{
    /// Giữ shortcut của app trong Start Menu.
    internal static class StartMenuShortcut
    {
        /// Mất shortcut (hoặc shortcut trỏ tới file không còn) thì tạo lại, để gõ tên trong Start là tìm ra.
        public static void Ensure(string name, string exe)
        {
            try
            {
                string file = name + ".lnk";
                string mine = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                string all = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
                if (string.IsNullOrEmpty(mine)) return;
                if (new[] { mine, all }.Any(d => Has(d, file))) return;

                Directory.CreateDirectory(mine);
                var link = (IShellLinkW)new ShellLink();
                link.SetPath(exe);
                link.SetWorkingDirectory(Path.GetDirectoryName(exe));
                ((IPersistFile)link).Save(Path.Combine(mine, file), true);
            }
            catch (Exception) { /* không tạo được thì thôi, app vẫn chạy bình thường */ }
        }

        private static bool Has(string dir, string file)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return false;
            if (Alive(Path.Combine(dir, file))) return true;
            try { return Directory.GetDirectories(dir).Any(d => Alive(Path.Combine(d, file))); }
            catch (Exception) { return false; }
        }

        private static bool Alive(string lnk)
        {
            if (!File.Exists(lnk)) return false;
            try
            {
                var link = (IShellLinkW)new ShellLink();
                ((IPersistFile)link).Load(lnk, 0);
                var sb = new StringBuilder(1024);
                link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                return sb.Length == 0 || File.Exists(sb.ToString());
            }
            catch (Exception) { return true; }
        }

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLink { }

        // Thứ tự hàm phải đúng như của Windows
        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, IntPtr findData, uint flags);
            void GetIDList(out IntPtr pidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int max);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int max);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int max);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
            void GetHotkey(out short key);
            void SetHotkey(short key);
            void GetShowCmd(out int cmd);
            void SetShowCmd(int cmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int max, out int index);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
            void Resolve(IntPtr hwnd, uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
        }
    }
}
