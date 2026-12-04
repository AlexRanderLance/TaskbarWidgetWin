//------------------------------------------------------------------------------
// 文件名   : StartupRegistration.cs
// 所属项目 : TaskbarWidget.App
// 功能说明 : 开机自动启动的注册与查询。把「当前正在运行的程序」写入当前用户的启动项
//             （HKCU\Software\Microsoft\Windows\CurrentVersion\Run）。
//             程序每次启动时，如果开机自动启动已开启、而启动项指向的不是当前运行的 exe
//             （例如 exe 被复制或移动到了新位置），会自动改写为当前 exe 的路径。
// 备注     : * 只写当前用户的注册表，不需要管理员权限
//             * 启动项记录的是进程实际运行的 exe 路径，与开发目录下的 release 路径无关
// 创建日期 : 2026-12-02
// 修改日期 : 2026-12-04
//------------------------------------------------------------------------------

using System;
using System.Diagnostics;
using Microsoft.Win32;
using TaskbarWidget.App.Data;

namespace TaskbarWidget.App
{
    /// <summary>
    /// 开机自动启动的注册表操作：查询开关状态、写入 / 删除启动项，
    /// 并让启动项始终指向当前运行的程序。
    /// </summary>
    public static class StartupRegistration
    {
        /// <summary>当前用户启动项的注册表位置。</summary>
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        /// <summary>启动项的值名称。</summary>
        private const string ValueName = "TaskbarWidget";

        /// <summary>
        /// 是否已开启开机自动启动（启动项存在即视为开启）。
        /// </summary>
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

        /// <summary>
        /// 开启或关闭开机自动启动；开启时写入当前运行的 exe 路径。
        /// </summary>
        /// <param name="enabled">true 表示开启。</param>
        public static void SetEnabled(bool enabled)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (!enabled)
                {
                    key.DeleteValue(ValueName, false);
                    return;
                }

                var command = BuildCommand();
                if (!string.IsNullOrEmpty(command))
                {
                    key.SetValue(ValueName, command);
                }
            }
        }

        /// <summary>
        /// 让已开启的启动项跟随当前运行的程序：启动项存在且与当前 exe 的路径不一致时改写。
        /// 未开启开机自动启动时不做任何事；出错只记日志，不影响程序启动。
        /// </summary>
        /// <returns>启动项被改写时返回 true。</returns>
        public static bool SyncToRunningProcess()
        {
            try
            {
                var command = BuildCommand();
                if (string.IsNullOrEmpty(command))
                {
                    return false;
                }

                string current;
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey, false))
                {
                    current = key?.GetValue(ValueName) as string;
                }

                // 路径比较不区分大小写；没有启动项（未开启）或已经一致时都不处理
                if (current == null || string.Equals(current, command, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    key.SetValue(ValueName, command);
                }

                AppPaths.Log("startup entry: " + current + " -> " + command);
                return true;
            }
            catch (Exception ex)
            {
                AppPaths.Log("startup entry: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 生成当前运行 exe 的启动命令（路径两端加引号）；取不到路径时返回 null。
        /// </summary>
        /// <returns>带引号的 exe 路径，或 null。</returns>
        private static string BuildCommand()
        {
            using (var process = Process.GetCurrentProcess())
            {
                var exe = process.MainModule?.FileName;
                return string.IsNullOrEmpty(exe) ? null : "\"" + exe + "\"";
            }
        }
    }
}
