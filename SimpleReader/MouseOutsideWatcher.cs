using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SimpleReader
{
    /// <summary>
    /// 「点击窗体外部自动隐藏」的全局鼠标监听。
    /// WH_MOUSE_LL 低级钩子监听全局鼠标按键，用 WindowFromPoint 判断点击目标
    /// 所属进程：非本进程即"窗体外部"——本程序的主窗体、设置窗、检索窗、
    /// 右键菜单、打开文件对话框都属本进程，点击它们不会误触发。
    /// 必须「按下 + 抬起」都在外部才触发：从文件管理器拖 txt 进窗体时
    /// 按下在外部、抬起在窗体上，不会误隐藏（保住拖放打开书的主流程）。
    /// 只认左/右/中键：鼠标侧键（拇指前进/后退）不参与，避免与浏览器等
    /// 程序自身的侧键功能互相干扰。
    /// </summary>
    class MouseOutsideWatcher : IDisposable
    {
        const int WH_MOUSE_LL = 14;
        const int WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202;
        const int WM_RBUTTONDOWN = 0x0204, WM_RBUTTONUP = 0x0205;
        const int WM_MBUTTONDOWN = 0x0207, WM_MBUTTONUP = 0x0208;

        [StructLayout(LayoutKind.Sequential)]
        struct POINT { public int x; public int y; }

        [StructLayout(LayoutKind.Sequential)]
        struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")]
        static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        static extern IntPtr WindowFromPoint(POINT pt);
        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr GetModuleHandle(string lpModuleName);

        readonly uint _ourPid;
        readonly Action _onOutsideClick;
        readonly System.Windows.Threading.Dispatcher _dispatcher;
        readonly HookProc _proc;   // 必须持有引用，防 GC 回收委托导致钩子崩溃
        IntPtr _hook;
        int _pendingMask;          // 记录哪个按键在外部按下：bit0=左 bit1=右 bit2=中

        /// <summary>「点击外部自动隐藏」是否生效。</summary>
        public bool Enabled = true;

        public MouseOutsideWatcher(Action onOutsideClick, System.Windows.Threading.Dispatcher dispatcher)
        {
            _ourPid = (uint)Process.GetCurrentProcess().Id;
            _onOutsideClick = onOutsideClick;
            _dispatcher = dispatcher;
            _proc = HookCallback;
        }

        public void Start()
        {
            if (_hook != IntPtr.Zero) return;
            IntPtr hMod;
            using (var p = Process.GetCurrentProcess())
            using (var m = p.MainModule)
                hMod = GetModuleHandle(m.ModuleName);
            _hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, hMod, 0);
        }

        // 点击目标是否在本程序窗口之外
        bool IsOutside(POINT pt)
        {
            IntPtr target = WindowFromPoint(pt);
            if (target == IntPtr.Zero) return false;
            uint pid;
            GetWindowThreadProcessId(target, out pid);
            return pid != _ourPid;
        }

        static int ButtonBit(int msg)
        {
            switch (msg)
            {
                case WM_LBUTTONDOWN: case WM_LBUTTONUP: return 0;
                case WM_RBUTTONDOWN: case WM_RBUTTONUP: return 1;
                case WM_MBUTTONDOWN: case WM_MBUTTONUP: return 2;
            }
            return -1;
        }

        static bool IsDownMsg(int msg)
        {
            return msg == WM_LBUTTONDOWN || msg == WM_RBUTTONDOWN ||
                   msg == WM_MBUTTONDOWN;
        }

        IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && Enabled)
            {
                int msg = wParam.ToInt32();
                int bit = ButtonBit(msg);
                if (bit >= 0)
                {
                    var data = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(
                        lParam, typeof(MSLLHOOKSTRUCT));
                    if (IsDownMsg(msg))
                    {
                        if (IsOutside(data.pt)) _pendingMask |= (1 << bit);
                        else _pendingMask &= ~(1 << bit);
                    }
                    else if ((_pendingMask & (1 << bit)) != 0)  // 抬起：仅当按下也在外部
                    {
                        _pendingMask &= ~(1 << bit);
                        if (IsOutside(data.pt))
                            _dispatcher.BeginInvoke(_onOutsideClick);
                    }
                }
            }
            return CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            if (_hook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }
        }
    }
}
