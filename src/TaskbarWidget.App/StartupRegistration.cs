using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace TaskbarWidget.App
{
    public static class StartupRegistration
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "TaskbarWidget";

        public static bool IsEnabled
        {
            get
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey, false))
                {
                    return key?.GetValue(ValueName) != null;
                }
            }
        }

        public static void SetEnabled(bool enabled)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (!enabled)
                {
                    key.DeleteValue(ValueName, false);
                    return;
                }

                var exe = Process.GetCurrentProcess().MainModule?.FileName;
                if (!string.IsNullOrEmpty(exe))
                {
                    key.SetValue(ValueName, "\"" + exe + "\"");
                }
            }
        }
    }
}
