using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace TaskbarWidget.App
{
    public static class DeskbandRegistration
    {
        public const string Clsid = "{7E9C2B4A-5D31-4A8E-9B6F-2C1D8A7F3E01}";
        private const string Category = "{00021492-0000-0000-C000-000000000046}";
        private const string TrayDeskBandClsid = "E6442437-6C68-4F52-94DD-2CFED267EFB9";

        [ComImport]
        [Guid("6D67E846-5B9C-4DB8-9CBC-DDE12F4254F1")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ITrayDeskBand
        {
            [PreserveSig]
            int ShowDeskBand(ref Guid clsid);

            [PreserveSig]
            int HideDeskBand(ref Guid clsid);

            [PreserveSig]
            int IsDeskBandShown(ref Guid clsid);

            [PreserveSig]
            int DeskBandRegistrationChanged();
        }

        public static string Register()
        {
            var dll = EmbeddedAssets.DeskbandDllPath;
            if (!File.Exists(dll))
            {
                return "未找到内置的 TaskbarWidget.Deskband.dll，资源释放失败。";
            }

            var app = Process.GetCurrentProcess().MainModule?.FileName;
            if (string.IsNullOrWhiteSpace(app))
            {
                return "无法获取当前程序路径。";
            }

            try
            {
                var clsidKey = Registry.CurrentUser.CreateSubKey(@"Software\Classes\CLSID\" + Clsid);
                clsidKey.SetValue(null, "TaskbarWidget");

                var inprocKey = clsidKey.CreateSubKey("InprocServer32");
                inprocKey.SetValue(null, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "mscoree.dll"));
                inprocKey.SetValue("ThreadingModel", "Both");
                inprocKey.SetValue("Class", "TaskbarWidget.Deskband.DeskBand");
                inprocKey.SetValue("Assembly", "TaskbarWidget.Deskband, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null");
                inprocKey.SetValue("RuntimeVersion", "v4.0.30319");
                inprocKey.SetValue("CodeBase", new Uri(dll).AbsoluteUri);

                clsidKey.CreateSubKey(@"Implemented Categories\" + Category);

                var toolbarKey = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Internet Explorer\Toolbar");
                toolbarKey.SetValue(Clsid, "TaskbarWidget");

                var appKey = Registry.CurrentUser.CreateSubKey(@"Software\TaskbarWidget");
                appKey.SetValue("AppPath", app);

                return "任务栏栏已注册。\n\nDeskband：\n" + dll;
            }
            catch (Exception ex)
            {
                return "注册失败：" + ex.Message;
            }
        }

        public static string Unregister()
        {
            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\CLSID\" + Clsid, false);

                using (var toolbarKey = Registry.CurrentUser.OpenSubKey(
                           @"Software\Microsoft\Internet Explorer\Toolbar", true))
                {
                    toolbarKey?.DeleteValue(Clsid, false);
                }

                using (var appKey = Registry.CurrentUser.OpenSubKey(@"Software\TaskbarWidget", true))
                {
                    appKey?.DeleteValue("AppPath", false);
                }

                return "已卸载任务栏栏注册。\n如果任务栏上仍显示，请重启资源管理器。";
            }
            catch (Exception ex)
            {
                return "卸载失败：" + ex.Message;
            }
        }

        public static string ShowOnTaskbar()
        {
            if (GetWindowsBuild() >= 22000)
            {
                return "当前系统不支持任务栏工具栏（Windows 11 已移除该功能），请使用托盘面板。";
            }

            try
            {
                var type = Type.GetTypeFromCLSID(new Guid(TrayDeskBandClsid));
                if (type == null)
                {
                    return "当前系统不支持任务栏工具栏。";
                }

                var com = (ITrayDeskBand)Activator.CreateInstance(type);
                var clsid = new Guid(Clsid);
                com.DeskBandRegistrationChanged();
                var shown = com.IsDeskBandShown(ref clsid);
                var hr = shown == 0 ? 0 : com.ShowDeskBand(ref clsid);
                Marshal.ReleaseComObject(com);

                return hr >= 0 ? "已请求在任务栏显示。" : "任务栏显示请求失败：0x" + hr.ToString("X8");
            }
            catch (Exception ex)
            {
                return "任务栏显示失败：" + ex.Message;
            }
        }

        private static int GetWindowsBuild()
        {
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(
                           @"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    var value = key?.GetValue("CurrentBuildNumber");
                    if (value != null && int.TryParse(value.ToString(), out var build))
                    {
                        return build;
                    }
                }
            }
            catch
            {
                // ignored
            }

            return Environment.OSVersion.Version.Build;
        }

        public static string RestartExplorer()
        {
            try
            {
                foreach (var process in Process.GetProcessesByName("explorer"))
                {
                    try
                    {
                        process.Kill();
                    }
                    catch
                    {
                        // explorer may already be exiting
                    }
                }

                Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
                return "已重启资源管理器。";
            }
            catch (Exception ex)
            {
                return "重启资源管理器失败：" + ex.Message;
            }
        }
    }
}
