/*------------------------------------------------------------------------------
  文件名   : PowerScheduler.cs
  所属项目 : TaskbarWidget.App
  功能说明 : 定时电源操作调度器：在设定的本地时刻执行锁屏 / 睡眠 / 休眠 / 关机。
             同一时间只保留一个任务，按秒检查是否到期；任务仅保存在内存中，
             程序退出后失效。所有成员必须在创建它的 UI 线程上使用。
  创建日期 : 2026-12-24
------------------------------------------------------------------------------*/

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using TaskbarWidget.App.Data;

namespace TaskbarWidget.App
{
    /// <summary>
    /// 定时电源操作类型。
    /// </summary>
    public enum PowerAction
    {
        /// <summary>锁屏：等同 Win+L。</summary>
        Lock,

        /// <summary>睡眠：保持内存供电的挂起状态。</summary>
        Sleep,

        /// <summary>休眠：内存写入磁盘后断电。</summary>
        Hibernate,

        /// <summary>关机：不强制结束程序，未保存的程序可以阻止关机。</summary>
        Shutdown
    }

    /// <summary>
    /// 定时电源调度器：保存一个待执行的电源操作，每秒检查一次，
    /// 到点后执行并通过事件通知调用方。任务执行或取消后自动清空。
    /// </summary>
    public sealed class PowerScheduler : IDisposable
    {
        /// <summary>按秒检查任务是否到期的定时器。</summary>
        private readonly DispatcherTimer _timer;

        /// <summary>当前任务的操作类型；为 null 表示没有任务。</summary>
        private PowerAction? _action;

        /// <summary>当前任务的执行时刻（本地时间）。</summary>
        private DateTime _dueAt;

        /// <summary>任务状态变化（设定、取消、执行完毕）时触发，供面板同步显示。</summary>
        public event Action StateChanged;

        /// <summary>任务执行成功时触发，参数为实际执行的操作类型。</summary>
        public event Action<PowerAction> Executed;

        /// <summary>任务执行失败时触发，参数为面向用户的提示文本。</summary>
        public event Action<string> Failed;

        /// <summary>
        /// 构造函数：创建每秒检查一次的 UI 定时器（不启动，设定任务时启动）。
        /// </summary>
        public PowerScheduler()
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (_, __) => Tick();
        }

        /// <summary>是否有待执行的任务。</summary>
        public bool HasTask
        {
            get { return _action.HasValue; }
        }

        /// <summary>待执行任务的操作类型；没有任务时为 null。</summary>
        public PowerAction? Action
        {
            get { return _action; }
        }

        /// <summary>待执行任务的执行时刻（本地时间）；没有任务时为 DateTime.MinValue。</summary>
        public DateTime DueAt
        {
            get { return _dueAt; }
        }

        /// <summary>
        /// 距离执行时刻的剩余秒数（向上取整，最小为 0）；没有任务时为 0。
        /// </summary>
        public int RemainingSeconds
        {
            get
            {
                if (!_action.HasValue)
                {
                    return 0;
                }

                var seconds = (_dueAt - DateTime.Now).TotalSeconds;
                return seconds <= 0 ? 0 : (int)Math.Ceiling(seconds);
            }
        }

        /// <summary>
        /// 取得操作类型的中文名称，用于面板文案与提示。
        /// </summary>
        /// <param name="action">操作类型。</param>
        /// <returns>中文名称（锁屏 / 睡眠 / 休眠 / 关机）。</returns>
        public static string LabelOf(PowerAction action)
        {
            switch (action)
            {
                case PowerAction.Lock:
                    return "锁屏";
                case PowerAction.Sleep:
                    return "睡眠";
                case PowerAction.Hibernate:
                    return "休眠";
                case PowerAction.Shutdown:
                    return "关机";
                default:
                    return "操作";
            }
        }

        /// <summary>
        /// 把面板传来的操作名（lock / sleep / hibernate / shutdown）解析为枚举。
        /// </summary>
        /// <param name="text">操作名字符串。</param>
        /// <param name="action">解析结果；失败时为 Lock。</param>
        /// <returns>解析成功返回 true。</returns>
        public static bool TryParseAction(string text, out PowerAction action)
        {
            switch ((text ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "lock":
                    action = PowerAction.Lock;
                    return true;
                case "sleep":
                    action = PowerAction.Sleep;
                    return true;
                case "hibernate":
                    action = PowerAction.Hibernate;
                    return true;
                case "shutdown":
                    action = PowerAction.Shutdown;
                    return true;
                default:
                    action = PowerAction.Lock;
                    return false;
            }
        }

        /// <summary>
        /// 设定定时任务：替换已有任务并启动检查计时器。
        /// </summary>
        /// <param name="action">到点执行的操作。</param>
        /// <param name="dueAt">执行时刻（本地时间）。</param>
        public void Schedule(PowerAction action, DateTime dueAt)
        {
            _action = action;
            _dueAt = dueAt;
            _timer.Start();
            var handlers = StateChanged;
            if (handlers != null)
            {
                handlers();
            }
        }

        /// <summary>
        /// 取消当前任务；没有任务时不做任何事。
        /// </summary>
        public void Cancel()
        {
            if (!_action.HasValue)
            {
                return;
            }

            _timer.Stop();
            _action = null;
            _dueAt = DateTime.MinValue;
            var handlers = StateChanged;
            if (handlers != null)
            {
                handlers();
            }
        }

        /// <summary>
        /// 定时器回调：未到点则等待，到点后清空任务并执行电源操作。
        /// </summary>
        private void Tick()
        {
            if (!_action.HasValue)
            {
                _timer.Stop();
                return;
            }

            if (DateTime.Now < _dueAt)
            {
                return;
            }

            var action = _action.Value;
            _timer.Stop();
            _action = null;
            _dueAt = DateTime.MinValue;

            var stateHandlers = StateChanged;
            if (stateHandlers != null)
            {
                stateHandlers();
            }

            Execute(action);
        }

        /// <summary>
        /// 执行电源操作：失败时通过 Failed 事件给出可读提示。
        /// </summary>
        /// <param name="action">要执行的操作。</param>
        private void Execute(PowerAction action)
        {
            try
            {
                switch (action)
                {
                    case PowerAction.Lock:
                        if (!LockWorkStation())
                        {
                            RaiseFailed("锁屏失败，请稍后重试");
                            return;
                        }

                        break;

                    case PowerAction.Sleep:
                        // 参数：不休眠、不强制、不禁用唤醒事件
                        if (!SetSuspendState(false, false, false))
                        {
                            RaiseFailed("睡眠失败，请检查系统电源设置");
                            return;
                        }

                        break;

                    case PowerAction.Hibernate:
                        // 参数：休眠、不强制、不禁用唤醒事件；系统未启用休眠时会失败
                        if (!SetSuspendState(true, false, false))
                        {
                            RaiseFailed("休眠失败，系统可能未启用休眠功能");
                            return;
                        }

                        break;

                    case PowerAction.Shutdown:
                        // 不强制结束程序：未保存的程序可以阻止关机或弹出保存提示
                        Process.Start(new ProcessStartInfo("shutdown.exe", "/s /t 0")
                        {
                            CreateNoWindow = true,
                            UseShellExecute = false
                        });
                        break;
                }

                var handlers = Executed;
                if (handlers != null)
                {
                    handlers(action);
                }
            }
            catch (Exception ex)
            {
                AppPaths.Log("power execute: " + ex.Message);
                RaiseFailed(LabelOf(action) + "失败：" + ex.Message);
            }
        }

        /// <summary>
        /// 触发失败事件（没有订阅者时忽略）。
        /// </summary>
        /// <param name="text">提示文本。</param>
        private void RaiseFailed(string text)
        {
            var handlers = Failed;
            if (handlers != null)
            {
                handlers(text);
            }
        }

        /// <summary>
        /// 释放调度器：停止计时器，未执行的任务随之丢弃。
        /// </summary>
        public void Dispose()
        {
            _timer.Stop();
        }

        [DllImport("user32.dll")]
        private static extern bool LockWorkStation();

        [DllImport("powrprof.dll", SetLastError = true)]
        private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);
    }
}
