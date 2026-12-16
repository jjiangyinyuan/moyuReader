using System;
using System.Drawing;
using System.Threading;
using System.Windows;

namespace SimpleReader
{
    /// <summary>
    /// 程序入口：单实例检查、主窗体创建、系统托盘。
    /// 托盘使用 WinForms 的 NotifyIcon（WPF 可直接引用，无需第三方库）。
    /// </summary>
    public partial class App : Application
    {
        internal const string Version = "v1.3.4";
        const string MutexName = "SimpleReader.SingleInstance";
        const string ShowEventName = "SimpleReader.ShowExisting";

        Mutex _mutex;
        EventWaitHandle _showEvent;
        System.Windows.Forms.NotifyIcon _tray;
        MainWindow _main;

        protected override void OnStartup(StartupEventArgs e)
        {
            // 单实例（Local 会话范围即可，避免 Global\ 前缀的权限问题）。
            // 已运行时绝不能静默退出——旧实例隐藏运行时，双击新 exe 无声消失，
            // 用户会一直操作旧进程，误以为"新代码没效果"。
            bool createdNew;
            _mutex = new Mutex(true, MutexName, out createdNew);
            if (!createdNew)
            {
                SignalExistingAndQuit();
                return;
            }

            base.OnStartup(e);
            ShutdownMode = ShutdownMode.OnExplicitShutdown;

            // 全局异常护栏：未处理异常弹提示并保住程序，不再无声闪退
            DispatcherUnhandledException += OnDispatcherUnhandledException;

            DebugLog.Clear();
            DebugLog.Write("==== 启动 " + Version + " ====");

            _main = new MainWindow();
            _main.Show();
            CreateTray();
            ListenShowEvent();
        }

        // 第二实例：发信号唤出已运行实例（v1.0.7+ 能听懂），并弹临时托盘气泡
        // 明确告知——即使运行中的是旧版本（听不懂信号），用户也能看到提示
        void SignalExistingAndQuit()
        {
            try { EventWaitHandle.OpenExisting(ShowEventName).Set(); } catch { }

            var tip = new System.Windows.Forms.NotifyIcon
            {
                Text = "SimpleReader " + Version,
                Icon = BuildIcon(),
                Visible = true
            };
            tip.ShowBalloonTip(3200, "SimpleReader " + Version,
                "程序已在运行（窗口可能被老板键隐藏或缩在托盘）。\r\n" +
                "若你刚双击的是新版本：请先在托盘旧图标上右键→退出，再启动新版本。",
                System.Windows.Forms.ToolTipIcon.Info);
            // 进程需存活片刻，气球才能显示完整
            new Timer(_ => Dispatcher.Invoke(() =>
            {
                tip.Visible = false;
                tip.Dispose();
                Shutdown();
            }), null, 3500, Timeout.Infinite);
        }

        // 第一实例：监听第二实例发来的"唤出"信号，收到则显示主窗体并自报版本
        void ListenShowEvent()
        {
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            ThreadPool.RegisterWaitForSingleObject(_showEvent, (s, t) =>
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_main != null)
                    {
                        _main.Show();
                        _main.WindowState = WindowState.Normal;
                        // 与热键显示走同一条焦点保障路径（Show 后立刻 Activate 太早，系统会忽略）
                        _main.EnsureKeyboardFocus();
                    }
                    Notify("程序已在运行（当前 " + Version + "）。\r\n" +
                           "若要换新版本：请先托盘右键→退出本实例，再启动新 exe。");
                })), null, -1, false);
        }

        void CreateTray()
        {
            _tray = new System.Windows.Forms.NotifyIcon
            {
                Text = "SimpleReader " + Version,
                Icon = BuildIcon(),
                Visible = true
            };

            var menu = new System.Windows.Forms.ContextMenuStrip();
            menu.Items.Add("显示 / 隐藏", null, (s, a) => _main.ToggleVisibility());
            menu.Items.Add("打开文件…", null, (s, a) => { _main.Show(); _main.Activate(); _main.PromptOpenFile(); });
            menu.Items.Add("设置…", null, (s, a) => { _main.Show(); _main.OpenSettings(); });
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            menu.Items.Add("退出", null, (s, a) => _main.ExitApp());
            _tray.ContextMenuStrip = menu;
            _tray.DoubleClick += (s, a) => _main.ToggleVisibility();
        }

        /// <summary>托盘气泡提示（热键切换穿透、热键注册失败等场景）。</summary>
        public void Notify(string msg)
        {
            if (_tray != null)
                _tray.ShowBalloonTip(2500, "SimpleReader", msg, System.Windows.Forms.ToolTipIcon.Info);
        }

        // 未处理异常兜底：弹完整错误信息（单确认按钮），Handled=true 保住进程不闪退
        void OnDispatcherUnhandledException(object sender,
            System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
        {
            e.Handled = true;
            MessageBox.Show("SimpleReader 发生未处理错误（程序将继续运行）：\r\n\r\n" + e.Exception,
                "SimpleReader 错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        /// <summary>代码画一个 32x32 托盘图标，避免依赖外部 ico 文件。</summary>
        static Icon BuildIcon()
        {
            var bmp = new Bitmap(32, 32);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(12, 68, 124));
                using (var font = new Font("Segoe UI", 16f, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel))
                using (var brush = new SolidBrush(Color.White))
                    g.DrawString("R", font, brush, 8f, 6f);
            }
            return Icon.FromHandle(bmp.GetHicon());
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (_tray != null)
            {
                _tray.Visible = false;
                _tray.Dispose();
            }
            try { if (_showEvent != null) _showEvent.Dispose(); } catch { }
            base.OnExit(e);
        }
    }
}
