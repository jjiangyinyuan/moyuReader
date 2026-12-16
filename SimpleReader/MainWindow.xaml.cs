using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace SimpleReader
{
    /// <summary>
    /// 阅读主窗体：无边框、置顶、真透明背景；负责外观应用、阅读操作、
    /// 全局热键动作与配置保存。
    /// 交互约定：左键按住 = 拖动窗体；右键 = 功能菜单。
    /// 文本使用 TextBlock 显示：无自带右键菜单（不拦截窗体菜单）、
    /// 不捕获鼠标（拖动窗体不会被"选择文字"抢走）。
    /// </summary>
    public partial class MainWindow : Window
    {
        // 每页字数：WPF 文本控件无虚拟化，整本小说一次性排版会卡死 UI，必须分页渲染
        const int PageSize = 5000;

        // 无边框窗口调整大小：把手按住后由系统接管（同 DragMove 原理）
        const int WM_NCLBUTTONDOWN = 0x00A1;
        const int HTBOTTOMRIGHT = 17;
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

        // 键盘上的多媒体键（⏮ ⏭ ⏯ ■）翻页：这类键存在两条投递路径——
        // ① 标准路径 VK_MEDIA_*（B0~B3）以 WM_KEYDOWN 进来，WPF 转成 Key.MediaXxx；
        // ② 键盘/驱动直接发 WM_APPCOMMAND（0x0319），WPF 不会转成按键事件。
        // 两条都接，才能保证不同键盘上都能翻页。
        const int WM_APPCOMMAND = 0x0319;
        const int APPCOMMAND_MEDIA_NEXTTRACK = 11;
        const int APPCOMMAND_MEDIA_PREVIOUSTRACK = 12;
        const int APPCOMMAND_MEDIA_STOP = 13;
        const int APPCOMMAND_MEDIA_PLAY_PAUSE = 14;
        // 同一次按键若两条路径都到达，避免翻两屏：短时间内的第二次调用直接忽略
        DateTime _lastMediaTurn = DateTime.MinValue;

        AppConfig _cfg;
        HotkeyManager _hotkeys;
        MouseOutsideWatcher _outsideWatcher;
        SettingsWindow _settingsWin;
        readonly bool _firstRun;
        List<string> _pages;
        int _currentPage;
        double _lastExtent = -1, _lastViewport = -1;   // 诊断用：上一次已知的滚动范围

        // 章节定位：全文的章节标题索引 + 每块在全文中的起始字符偏移。
        // 翻页是按块+行号走的，要知道"当前第几章"必须换算回全文字符位置。
        List<TextLoader.Chapter> _chapters;
        int[] _pageStarts;

        public MainWindow()
        {
            InitializeComponent();
            Focusable = true;   // 本窗口自身可持有键盘焦点（翻页按键依赖它）
            _firstRun = !File.Exists(ConfigService.ConfigPath);
            _cfg = ConfigService.Load();
            ApplyConfigToUi();
            RestoreWindowBounds();
            Loaded += OnLoaded;
            Closing += OnClosing;
        }

        void OnLoaded(object sender, RoutedEventArgs e)
        {
            RegisterAllHotkeys();

            // 多媒体键：挂窗口消息钩子，兜住以 WM_APPCOMMAND 形式到达的媒体键
            var src = HwndSource.FromHwnd(new WindowInteropHelper(this).EnsureHandle());
            if (src != null) src.AddHook(AppCommandHook);

            // 阅读区高度吸附到「行高的整数倍」：窗口被拖动缩放时重新计算，
            // 保证屏幕上始终只有完整行，翻页一次正好一屏。
            var host = Scroller.Parent as FrameworkElement;
            if (host != null) host.SizeChanged += (s, a) => FitViewportToLines();
            ApplyLineHeight();

            // 诊断：只要滚动范围/可视区发生实质变化就记一笔（验证"排版到底结算没结算"）
            Scroller.ScrollChanged += (s, a) =>
            {
                if (Math.Abs(a.ExtentHeight - _lastExtent) > 0.5 ||
                    Math.Abs(a.ViewportHeight - _lastViewport) > 0.5)
                {
                    _lastExtent = a.ExtentHeight;
                    _lastViewport = a.ViewportHeight;
                    DebugLog.Write("[范围变化] extentH=" + DebugLog.N(a.ExtentHeight) +
                        " viewportH=" + DebugLog.N(a.ViewportHeight) +
                        " contentH=" + DebugLog.N(ContentText.ActualHeight) +
                        " offset=" + DebugLog.N(a.VerticalOffset));
                }
            };

            // 点击窗体外部自动隐藏（全局鼠标钩子，右键菜单可开关）
            _outsideWatcher = new MouseOutsideWatcher(HideFromOutsideClick, Dispatcher);
            _outsideWatcher.Enabled = _cfg.HideOnOutsideClick;
            _outsideWatcher.Start();

            if (!string.IsNullOrEmpty(_cfg.LastFilePath) && File.Exists(_cfg.LastFilePath))
            {
                OpenFile(_cfg.LastFilePath, false);
            }
            else
            {
                ContentText.Text =
                    "把 .txt 文件拖进来，或右键选择「打开文件」。\r\n\r\n" +
                    "左键按住文字：拖动窗体\r\n" +
                    "Ctrl+滚轮：调整字号\r\n" +
                    "空格 / PgUp / PgDn：翻页\r\n" +
                    "多媒体键 ⏮ / ⏭ / ⏯：翻页\r\n" +
                    "Esc：隐藏到托盘\r\n" +
                    "Ctrl+Alt+H：全局隐藏/显示\r\n" +
                    "Ctrl+Alt+Q：退出程序";
            }

            // 右下角把手：按住发起系统级窗口调整
            ResizeGrip.MouseLeftButtonDown += (s, a) =>
            {
                a.Handled = true;  // 阻止冒泡触发窗体拖动
                ReleaseCapture();
                SendMessage(new WindowInteropHelper(this).Handle,
                    WM_NCLBUTTONDOWN, (IntPtr)HTBOTTOMRIGHT, IntPtr.Zero);
            };

            // 鼠标移到窗体上即夺回键盘焦点：置顶且不显示任务栏的窗口在切换过其他
            // 程序之后往往不再持有键盘焦点，此时翻页键会被系统送给别的窗口，表现
            // 出来就是"按了没反应、要按第二下"。悬停即聚焦，翻页键随时可用。
            MouseEnter += (s, a) => EnsureKeyboardFocus();
            EnsureKeyboardFocus();

            // 首次运行用托盘气泡提示关键操作（非模态，不阻塞消息循环，
            // 模态 MessageBox 会触发 VS 调试器 ContextSwitchDeadlock 误报）
            if (_firstRun)
                Notify("首次使用：左键拖动=移动窗体，右键=功能菜单，Ctrl+Alt+H=隐藏/显示，详见 exe 旁的 使用说明.txt");
        }

        // ------------------------------ 外观 ------------------------------

        void ApplyConfigToUi()
        {
            try { ContentText.FontFamily = new FontFamily(_cfg.FontFamily); } catch { }
            ContentText.FontSize = _cfg.FontSize;
            ApplyLineHeight();   // 行高随字体/字号固定下来（翻页精确对齐的前提）
            ContentText.Foreground = new SolidColorBrush(ParseColor(_cfg.FontColor, Colors.White));
            ContentText.Opacity = _cfg.TextOpacity;
            BgBorder.Background = new SolidColorBrush(
                ParseColor(_cfg.BackgroundColor, Color.FromRgb(0x20, 0x20, 0x20)))
            { Opacity = _cfg.BackgroundOpacity };
            ApplyTransparentMode();
        }

        static Color ParseColor(string hex, Color fallback)
        {
            try { return (Color)ColorConverter.ConvertFromString(hex); }
            catch { return fallback; }
        }

        void ApplyTransparentMode()
        {
            BgBorder.Visibility = _cfg.TransparentMode ? Visibility.Collapsed : Visibility.Visible;
        }

        void RestoreWindowBounds()
        {
            Width = _cfg.WindowWidth;
            Height = _cfg.WindowHeight;
            if (_cfg.WindowLeft >= 0 && _cfg.WindowTop >= 0)
            {
                Left = _cfg.WindowLeft;
                Top = _cfg.WindowTop;
                // 防止窗口被移出屏幕后找不回来
                if (Left > SystemParameters.VirtualScreenWidth - 50) Left = 100;
                if (Top > SystemParameters.VirtualScreenHeight - 50) Top = 100;
            }
            else
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
        }

        // ------------------------------ 热键 ------------------------------

        void RegisterAllHotkeys()
        {
            if (_hotkeys == null)
            {
                _hotkeys = new HotkeyManager();
                _hotkeys.Attach(this);
            }
            _hotkeys.UnregisterAll();

            var failed = new StringBuilder();
            if (!_hotkeys.Register(_cfg.HotkeyToggleVisibility, ToggleVisibility)) failed.AppendLine(_cfg.HotkeyToggleVisibility);
            if (!_hotkeys.Register(_cfg.HotkeyExit, ExitApp)) failed.AppendLine(_cfg.HotkeyExit);
            if (!_hotkeys.Register(_cfg.HotkeyToggleTransparent, ToggleTransparentMode)) failed.AppendLine(_cfg.HotkeyToggleTransparent);

            if (failed.Length > 0)
                Notify("以下热键注册失败（可能被其他程序占用）：\r\n" + failed);
        }

        // ------------------------------ 对外动作（托盘/菜单/热键） ------------------------------

        public void ToggleVisibility()
        {
            if (IsVisible)
            {
                SaveState();
                if (_settingsWin != null) _settingsWin.Hide();
                if (_searchWin != null) _searchWin.Hide();
                Hide();
            }
            else
            {
                Show();
                WindowState = WindowState.Normal;
                EnsureKeyboardFocus();
            }
        }

        // ------------------------------ 键盘焦点 ------------------------------
        // 翻页按键（空格/方向键/PgUp/PgDn）的前提是「本窗口真的是前台窗口」。
        // ShowInTaskbar=False 的置顶窗口在隐藏/显示切换时很容易丢掉前台身份。

        // 当前真正处于前台的窗口是否属于本进程。**不看 WPF 的 IsActive**：隐藏/显示
        // 刚切换的那一拍它可能还停留在旧值（明明已经不在前台却报 true），据此判断会
        // 直接早退、一次激活都不做 —— 这正是"按快捷键显示窗体后空格翻页失效、
        // 要再隐藏显示一次才好使（两次显示）"的根因。
        static bool IsReallyForeground()
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            uint pid;
            GetWindowThreadProcessId(fg, out pid);
            return pid == (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        }

        // 强行把本窗口推到前台并拿到键盘焦点
        void ForceForeground(string tag)
        {
            try
            {
                if (!IsVisible) return;
                IntPtr h = new WindowInteropHelper(this).Handle;
                if (h == IntPtr.Zero) return;
                Topmost = false; Topmost = true;   // 置顶窗口有时需重新声明置顶才能被激活
                Activate();
                SetForegroundWindow(h);
                if (!IsKeyboardFocusWithin) Keyboard.Focus(this);
                DebugLog.Write("【焦点】夺回前台(" + tag + ") → 前台是本进程=" + IsReallyForeground() +
                    " IsActive=" + IsActive + " focusIn=" + IsKeyboardFocusWithin);
            }
            catch { }
        }

        // 让本窗口稳稳拿到键盘焦点。立刻夺一次之后，再在「布局完成」「渲染完成」各补一次：
        // Window.Show() 返回时 Win32 层的 HWND 往往还没完成可见化（WPF 把真正的
        // ShowWindow 放在渲染那一趟做），此刻 Activate/SetForegroundWindow 会被系统
        // 静默忽略 —— 这就是"按快捷键显示窗体后翻页键失效、要两次显示"的第二个原因。
        public void EnsureKeyboardFocus()
        {
            try
            {
                if (IsReallyForeground() && IsKeyboardFocusWithin) return;   // 已在前台且焦点在手
                DebugLog.Write("【焦点】聚焦请求：前台是本进程=" + IsReallyForeground() +
                    " IsActive=" + IsActive + " focusIn=" + IsKeyboardFocusWithin +
                    " IsVisible=" + IsVisible);
                ForceForeground("立即");
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!IsReallyForeground()) ForceForeground("布局后");
                }), System.Windows.Threading.DispatcherPriority.Loaded);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!IsReallyForeground()) ForceForeground("渲染后");
                }), System.Windows.Threading.DispatcherPriority.Background);
            }
            catch { }
        }

        public void ExitApp()
        {
            SaveState();
            Application.Current.Shutdown();
        }

        public void ToggleTransparentMode()
        {
            _cfg.TransparentMode = !_cfg.TransparentMode;
            ApplyTransparentMode();
            ConfigService.Save(_cfg);
        }

        public void OpenSettings()
        {
            if (_settingsWin == null)
            {
                _settingsWin = new SettingsWindow(_cfg.Clone(), OnSettingsApplied);
                _settingsWin.Closed += (s, a) => { _settingsWin = null; EnsureKeyboardFocus(); };
            }
            _settingsWin.Show();
            _settingsWin.Activate();
        }

        void OnSettingsApplied(AppConfig newCfg)
        {
            _cfg = newCfg;
            DebugLog.Write("【设置应用】fontSize=" + DebugLog.N(newCfg.FontSize) +
                " font=" + newCfg.FontFamily);
            ApplyConfigToUi();
            RegisterAllHotkeys();
            ConfigService.Save(_cfg);
            EnsureKeyboardFocus();   // 设置窗口刚关闭，把焦点收回来，避免第一次翻页键落空
        }

        // ------------------------------ 章节定位 ------------------------------

        // 建章节索引，并记下每块在全文中的起始字符偏移。
        // SplitPages 会在换行处回退切分，各块长度不等，必须逐块累加才是真实偏移。
        void BuildChapterIndex(string text)
        {
            _chapters = TextLoader.FindChapters(text);
            _pageStarts = new int[_pages.Count];
            int acc = 0;
            for (int i = 0; i < _pages.Count; i++)
            {
                _pageStarts[i] = acc;
                acc += _pages[i].Length;
            }
            DebugLog.Write("【章节】识别 " + _chapters.Count + " 章 / 全文 " + text.Length +
                " 字 / 分 " + _pages.Count + " 块");
        }

        int TotalChars()
        {
            if (_pages == null || _pages.Count == 0 || _pageStarts == null) return 0;
            return _pageStarts[_pages.Count - 1] + _pages[_pages.Count - 1].Length;
        }

        // 当前屏幕"中部"对应的全文字符偏移。
        // 块内用「行号比例 × 块长度」折算字符位置（与检索跳转同样的近似法）：
        // TextBlock 自动换行，每行字数不固定，无法精确反推字符下标；但章节之间
        // 通常隔数千字，几十~几百字的误差不影响判断第几章。用屏幕中部而非顶部，
        // 是因为顶部可能刚好停在上一章末尾，中部更贴近"眼睛正在读的位置"。
        int CurrentGlobalOffset()
        {
            if (_pages == null || _pageStarts == null || _currentPage < 0 ||
                _currentPage >= _pages.Count) return 0;
            SettleStable();
            string page = _pages[_currentPage];
            int total = TotalLines();
            int midLine = TopLine() + VisibleLines() / 2;
            double frac = total > 0 ? (double)midLine / total : 0;
            if (frac < 0) frac = 0;
            if (frac > 1) frac = 1;
            return _pageStarts[_currentPage] + (int)(frac * page.Length);
        }

        // 当前章节：取标题偏移不超过当前位置的最后一个（即"已进入的最后一章"）。
        // 开头尚无章节标题时返回 null，由调用方提示"尚未进入正文"。
        TextLoader.Chapter CurrentChapter()
        {
            if (_chapters == null || _chapters.Count == 0) return null;
            int off = CurrentGlobalOffset();
            TextLoader.Chapter found = null;
            for (int i = 0; i < _chapters.Count; i++)
            {
                if (_chapters[i].Offset <= off) found = _chapters[i];
                else break;
            }
            return found;
        }

        // 右键菜单里即时显示当前章节标题（无需点击即可看到第几章）
        void RefreshChapterMenu()
        {
            bool hasBook = _pages != null && _pages.Count > 0;
            bool hasChapter = _chapters != null && _chapters.Count > 0;
            MenuChapter.Visibility = hasBook ? Visibility.Visible : Visibility.Collapsed;
            MenuChapterSep.Visibility = MenuChapter.Visibility;
            if (!hasBook) return;
            var ch = CurrentChapter();
            if (ch == null)
                MenuChapter.Header = hasChapter ? "当前章节：正文前（目录/序章）" : "当前章节：未识别到章节标题";
            else
                MenuChapter.Header = "当前章节：" + ch.Title;
        }

        // ------------------------------ 文件 ------------------------------

        public void PromptOpenFile()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*"
            };
            if (dlg.ShowDialog(this) == true)
                OpenFile(dlg.FileName, true);
        }

        public void OpenFile(string path, bool resetProgress)
        {
            try
            {
                ClearSearch();  // 换书时清掉旧的检索状态与高亮
                string text = TextLoader.Load(path);
                _pages = TextLoader.SplitPages(text, PageSize);
                BuildChapterIndex(text);
                ShowPage(resetProgress ? 0 : _cfg.LastPage);
                _cfg.LastFilePath = path;
                ConfigService.Save(_cfg);
            }
            catch (Exception ex)
            {
                Notify("打开文件失败：" + ex.Message);
            }
        }

        // ------------------------------ 分页 ------------------------------

        void ShowPage(int page, bool toEnd = false)
        {
            if (_pages == null || _pages.Count == 0) return;
            _currentPage = Math.Max(0, Math.Min(page, _pages.Count - 1));
            _pendingTarget = double.NaN;   // 换块了，旧的待落实滚动目标作废
            RenderPage();
            DebugLog.Write("【换块】第 " + (_currentPage + 1) + "/" + _pages.Count +
                " 块 toEnd=" + toEnd + " | " + MeasureText());
            if (toEnd)
                // 等排版结算后再定位到块底（向上连续翻页用）。用行号定位而不是
                // ScrollToEnd：保证底部也是整行对齐，顶部不会露出半行。
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    SettleStable();
                    ScrollToLine(int.MaxValue);   // 内部夹到「总行数 - 一屏行数」＝最后一屏
                }), System.Windows.Threading.DispatcherPriority.Background);
            else
                Scroller.ScrollToHome();
            _cfg.LastPage = _currentPage;
        }

        // 渲染当前页：有检索词时用 Inlines 把全部命中标黄，否则纯文本
        void RenderPage()
        {
            if (_pages == null || _currentPage >= _pages.Count) return;
            string text = _pages[_currentPage];
            ContentText.Inlines.Clear();
            if (string.IsNullOrEmpty(_searchKeyword))
            {
                // 纯文本走 Text 属性（验证过的稳定路径），仅检索高亮时才用 Inlines
                ContentText.Text = text;
                return;
            }
            int pos = 0;
            while (true)
            {
                int hit = text.IndexOf(_searchKeyword, pos, StringComparison.OrdinalIgnoreCase);
                if (hit < 0)
                {
                    if (pos < text.Length) ContentText.Inlines.Add(new Run(text.Substring(pos)));
                    break;
                }
                if (hit > pos) ContentText.Inlines.Add(new Run(text.Substring(pos, hit - pos)));
                ContentText.Inlines.Add(new Run(text.Substring(hit, _searchKeyword.Length))
                {
                    Background = Brushes.Yellow,
                    Foreground = Brushes.Black
                });
                pos = hit + _searchKeyword.Length;
            }
        }

        // ------------------------------ 检索跳转 ------------------------------

        SearchWindow _searchWin;
        string _searchKeyword;
        List<int[]> _matches;   // 每项：[页码, 页内字符位置]
        int _matchIndex = -1;

        public void OpenSearch()
        {
            if (_pages == null || _pages.Count == 0)
            {
                Notify("请先打开一本书再检索");
                return;
            }
            if (_searchWin == null)
            {
                _searchWin = new SearchWindow(this);
                _searchWin.Owner = this;
                _searchWin.Closed += (s, a) => { _searchWin = null; ClearSearch(); EnsureKeyboardFocus(); };
            }
            _searchWin.Show();
            _searchWin.Activate();
            _searchWin.FocusKeyword();
        }

        // 全书扫描建命中索引，返回命中数（关键词变化时由检索窗口调用）
        public int Search(string keyword)
        {
            _searchKeyword = keyword;
            _matchIndex = -1;
            _matches = new List<int[]>();
            if (_pages != null && !string.IsNullOrEmpty(keyword))
            {
                for (int p = 0; p < _pages.Count; p++)
                {
                    string t = _pages[p];
                    int i = 0;
                    while ((i = t.IndexOf(keyword, i, StringComparison.OrdinalIgnoreCase)) >= 0)
                    {
                        _matches.Add(new int[] { p, i });
                        i += keyword.Length;
                    }
                }
            }
            RenderPage();
            return _matches.Count;
        }

        // 在命中间循环跳转：切到命中所在页、高亮并滚动到命中附近
        public bool StepMatch(int direction)
        {
            if (_matches == null || _matches.Count == 0) return false;
            _matchIndex = (_matchIndex + direction + _matches.Count) % _matches.Count;
            int page = _matches[_matchIndex][0];
            int charIndex = _matches[_matchIndex][1];
            if (page != _currentPage)
            {
                ShowPage(page);
                ConfigService.Save(_cfg);
            }
            else
            {
                RenderPage();
            }
            // 页内滚动位置按字符比例近似定位，黄色高亮兜底保证找得到
            Dispatcher.BeginInvoke(new Action(() =>
            {
                string t = ContentText.Text;
                if (t.Length > 0 && Scroller.ScrollableHeight > 0)
                    Scroller.ScrollToVerticalOffset(
                        (double)charIndex / t.Length * Scroller.ScrollableHeight);
            }), System.Windows.Threading.DispatcherPriority.Background);
            return true;
        }

        public int MatchCurrent { get { return _matchIndex + 1; } }
        public int MatchTotal { get { return _matches == null ? 0 : _matches.Count; } }

        public void ClearSearch()
        {
            if (_searchKeyword == null && _matches == null) return;
            _searchKeyword = null;
            _matches = null;
            _matchIndex = -1;
            if (_pages != null && _pages.Count > 0) RenderPage();
        }

        void NextPage()
        {
            if (_pages != null && _currentPage < _pages.Count - 1)
                ShowPage(_currentPage + 1);
        }

        void PrevPage()
        {
            if (_pages != null && _currentPage > 0)
                ShowPage(_currentPage - 1);
        }

        // ------------------------------ 按视口翻页 ------------------------------
        // 每次翻动量 = 当前窗口实际可见的整行数（窗口显示 2 行就翻 2 行），
        // 并以「行号」为基准折算偏移（顶部始终落在整行上，不会积累半行误差）；
        // 滚到块底/块顶再自动衔接相邻块，保证阅读连续、不跳过内容。
        //
        // 「改字号后要按两下才翻一页」的根治办法：行数一律由本程序自己的量算出，
        // 不再读 ScrollViewer 的 ExtentHeight/ViewportHeight —— 这两个值在字号或
        // 窗口尺寸刚变化时会滞后一拍：容量缩小（字号调小）时读到的是变动前的旧值，
        // 算出来的目标位置落在文字末尾之外，第一下就滚到空白处（看起来"白按一下"），
        // 第二下排版刷新后才正常。现在改为：
        //   可见行数 = 内容区实高（Grid.ActualHeight，窗口不变它就不变）÷ 行高
        //   总行数   = 文本块实测高（ContentText.ActualHeight）÷ 行高
        // 读取前先强制结算排版（UpdateLayout 走两遍，处理"改自身高度 → 子元素重新
        // 测量"这种二级依赖），字号/尺寸一变就顺手把偏移吸附到整行边界。

        // 强制结算排版：读 ActualHeight 之前必须先把 layout 跑完。
        // 连做两遍以处理二级依赖（先改 Scroller.Height，再重新测量文本块）。
        void SettleLayout()
        {
            if (!IsLoaded) return;
            try
            {
                UpdateLayout();
                ContentText.UpdateLayout();
                UpdateLayout();
            }
            catch { }
        }

        // 结算到「稳定」为止：反复结算，直到内容实测高度连续两次一致（最多 4 轮）。
        // 改字号 / 改窗体大小之后，"内容高 → 滚动范围"的二级依赖不是一轮就能跑完的，
        // 只结算一遍仍可能读到变化前的旧高度（这正是旧版"第一次按键白按"的根源）。
        void SettleStable()
        {
            double last = -1;
            for (int i = 0; i < 4; i++)
            {
                SettleLayout();
                double h = ContentText.ActualHeight;
                if (Math.Abs(h - last) < 0.5) break;
                last = h;
            }
        }

        // 固定行高。行高必须是一个「常量」才能做精确行对齐：
        // TextBlock 默认按每行文字的自然高度排布（MaxHeight 策略），行与行并非严格等高，
        // 因此改为 BlockLineHeight + 显式 LineHeight，行高由我们指定且各行完全一致。
        void ApplyLineHeight()
        {
            double lh = ContentText.FontSize * ContentText.FontFamily.LineSpacing;
            if (double.IsNaN(lh) || lh < ContentText.FontSize * 1.2)
                lh = ContentText.FontSize * 1.2;          // 字体行距拿不到时兜底
            ContentText.LineHeight = Math.Round(lh, 2);
            FitViewportToLines();
            DebugLog.Write("【行高变更】fontSize=" + DebugLog.N(ContentText.FontSize) +
                " → lineH=" + DebugLog.N(ContentText.LineHeight) + " | 前：" + MeasureText());

            // 行高/可视区刚变，排版是"脏"的：立即结算并把偏移吸附到整行边界，
            // 这样下一次按键的起点就是干净的（不会读到变动前的旧高度）。
            SettleLayout();
            DebugLog.Write("【行高变更】结算后：" + MeasureText() +
                " per=" + VisibleLines() + " total=" + TotalLines());
            SnapScrollToLine();

            // 再补一次异步结算：字号变化会牵动"内容高 → 滚动范围"的二级依赖，
            // 同步那一次未必全跑完（拖拽缩放窗口后尤其明显）。
            Dispatcher.BeginInvoke(new Action(() =>
            {
                SettleLayout();
                SnapScrollToLine();
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        double LineHeightPx()
        {
            double lh = ContentText.LineHeight;
            if (double.IsNaN(lh) || lh <= 1) lh = ContentText.FontSize * 1.4;
            return lh;
        }

        // 内容区可用高度（窗口不变它就不变，比 ScrollViewer.ViewportHeight 稳定）
        double HostHeight()
        {
            var host = Scroller.Parent as FrameworkElement;
            if (host != null && host.ActualHeight > 1) return host.ActualHeight;
            return Scroller.ViewportHeight;
        }

        // 当前视口能完整显示的行数（至少 1 行）。
        // 以 ScrollViewer 的「实际操作高度」为准：FitViewportToLines 已把它裁成行高的
        // 整数倍，因此 它 ÷ 行高 就是屏幕上真正看得见的整行数 —— 一页就是一屏，不多不少。
        int VisibleLines()
        {
            double h = Scroller.ActualHeight;
            if (h <= 1) h = HostHeight();          // 尚未布局时的兜底
            return Math.Max(1, (int)Math.Floor(h / LineHeightPx() + 0.0001));
        }

        // 当前块的总行数（文本块实测高度 ÷ 行高）
        int TotalLines()
        {
            double h = ContentText.ActualHeight;
            if (h <= 1) h = Scroller.ExtentHeight;      // 尚未测量时兜底
            return Math.Max(1, (int)Math.Ceiling(h / LineHeightPx() - 0.0001));
        }

        // 当前屏顶部的行号
        int TopLine()
        {
            double lh = LineHeightPx();
            return (int)Math.Max(0, Math.Round(Scroller.VerticalOffset / lh));
        }

        // ---------------------- 滚动「落实」机制：一次按键必定前进一次 ----------------------
        // 字号 / 窗体尺寸刚变化时，ScrollViewer 的滚动范围会滞后一拍，此刻调用
        // ScrollToVerticalOffset 会被静默忽略（偏移纹丝不动）—— 用户看到的就是
        // "第一下白按、第二下才对"。这里把「目标偏移」记下来，若本轮没能真正滚到，
        // 就挂到布局完成（Loaded 优先级）之后再补，直到滚到位为止，按键绝不落空。
        double _pendingTarget = double.NaN;   // 待落实的目标偏移（NaN = 无）
        int _pendingTries;

        void RequestScroll(double target)
        {
            _pendingTarget = target;
            _pendingTries = 0;
            CommitPendingScroll();
        }

        void CommitPendingScroll()
        {
            if (double.IsNaN(_pendingTarget)) return;
            SettleStable();

            double lh = LineHeightPx();
            double max = Scroller.ScrollableHeight;                   // ScrollViewer 自己的可滚动范围
            double expected = Math.Max(0, TotalLines() - VisibleLines()) * lh;
            // 排版是否已结算：ScrollViewer 的可滚动范围应当与我们的行模型一致。
            // 不一致就说明滚动范围还没算好，这一轮滚过去也会被静默忽略。
            bool ready = Math.Abs(max - expected) <= 1.5;
            double want = ready ? Math.Min(_pendingTarget, max) : _pendingTarget;

            Scroller.ScrollToVerticalOffset(want);
            Scroller.UpdateLayout();
            double after = Scroller.VerticalOffset;

            _pendingTries++;
            bool reached = Math.Abs(after - want) <= 0.6;

            if ((reached && ready) || _pendingTries > 5)
            {
                DebugLog.Write("    [滚动落实] want=" + DebugLog.N(want) + " 实际=" + DebugLog.N(after) +
                    " max=" + DebugLog.N(max) + "/期望" + DebugLog.N(expected) +
                    " try=" + _pendingTries + (reached && ready ? "" : "（放弃：排版始终未就绪）"));
                _pendingTarget = double.NaN;
                return;
            }
            DebugLog.Write("    [滚动延迟] want=" + DebugLog.N(want) + " 实际=" + DebugLog.N(after) +
                " max=" + DebugLog.N(max) + "/期望" + DebugLog.N(expected) +
                " try=" + _pendingTries + " → 布局完成后重试");
            Dispatcher.BeginInvoke(new Action(CommitPendingScroll),
                System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 滚到指定行（自动夹在合法范围内：0 ~ 总行数-一屏行数）
        void ScrollToLine(int line)
        {
            double lh = LineHeightPx();
            int maxTop = Math.Max(0, TotalLines() - VisibleLines());
            int want = line;
            line = Math.Max(0, Math.Min(line, maxTop));
            DebugLog.Write("    ScrollToLine(请求" + want + " 夹到" + line + "/maxTop=" + maxTop +
                ") target=" + DebugLog.N(line * lh) + " 当前=" + DebugLog.N(Scroller.VerticalOffset));
            RequestScroll(line * lh);      // 交给落实机制，保证一定滚到位
        }

        // 把滚动位置吸附到整行边界（字号/窗口尺寸变化后调用，消除半行错位）
        void SnapScrollToLine()
        {
            if (_pages == null || _pages.Count == 0) return;
            ScrollToLine(TopLine());
        }

        // 把阅读区高度裁成行高的整数倍：屏幕上永远只出现完整行、没有半截行，
        // 这样"可见行数"就等于眼睛看到的行数，翻页一次正好一屏、不多不少。
        void FitViewportToLines()
        {
            var host = Scroller.Parent as FrameworkElement;
            if (host == null || host.ActualHeight <= 1) return;   // 尚未布局，等 SizeChanged
            double lh = LineHeightPx();
            int lines = Math.Max(1, (int)Math.Floor(host.ActualHeight / lh + 0.0001));
            double h = Math.Min(lines * lh, host.ActualHeight);
            Scroller.VerticalAlignment = VerticalAlignment.Top;   // 靠上摆放（否则 Grid 会把固定高度居中）
            if (double.IsNaN(Scroller.Height) || Math.Abs(Scroller.Height - h) > 0.5)
                Scroller.Height = h;
        }


        // 诊断用：把一次翻页涉及的所有量拼成一行（修完随日志一起删）
        string MeasureText()
        {
            return "fontSize=" + DebugLog.N(ContentText.FontSize) +
                   " lineH=" + DebugLog.N(LineHeightPx()) +
                   " hostH=" + DebugLog.N(HostHeight()) +
                   " contentH=" + DebugLog.N(ContentText.ActualHeight) +
                   " extentH=" + DebugLog.N(Scroller.ExtentHeight) +
                   " viewportH=" + DebugLog.N(Scroller.ViewportHeight) +
                   " offset=" + DebugLog.N(Scroller.VerticalOffset);
        }

        void ScrollDownViewport()
        {
            if (_pages == null || _pages.Count == 0) return;

            SettleStable();                       // 结算到稳定，量出来的高度才是真的

            int per = VisibleLines();             // 一屏能放下的整行数
            int total = TotalLines();             // 本块总行数
            int top = TopLine();                  // 当前屏顶行号

            DebugLog.Write("【下翻】" + MeasureText() +
                " | per=" + per + " total=" + total + " top=" + top +
                " → " + (top + per < total ? "滚到第" + (top + per) + "行" : "本块到底→下一块"));

            if (top + per < total)
                ScrollToLine(top + per);     // 落实机制保证真正滚到位，不会白按
            else
                NextPage();                  // 已到本块最后一屏，接下一块开头

            DebugLog.Write("  [/下翻] " + MeasureText());
        }

        void ScrollUpViewport()
        {
            if (_pages == null || _pages.Count == 0) return;

            SettleStable();

            int per = VisibleLines();
            int top = TopLine();

            DebugLog.Write("【上翻】" + MeasureText() +
                " | per=" + per + " top=" + top +
                " → " + (top > 0 ? "退到第" + Math.Max(top - per, 0) + "行" : "本块顶→上一块末尾"));

            if (top > 0)
                ScrollToLine(top - per);
            else if (_currentPage > 0)
                ShowPage(_currentPage - 1, true);   // 已到块顶 → 回到上一块的末尾

            DebugLog.Write("  [/上翻] " + MeasureText());
        }

        // ------------------------------ 配置保存 ------------------------------

        public void SaveState()
        {
            if (WindowState == WindowState.Normal)
            {
                _cfg.WindowLeft = Left;
                _cfg.WindowTop = Top;
                _cfg.WindowWidth = Width;
                _cfg.WindowHeight = Height;
            }
            _cfg.LastPage = _currentPage;
            ConfigService.Save(_cfg);
        }

        void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            SaveState();
            if (_hotkeys != null) _hotkeys.Dispose();
            if (_outsideWatcher != null) _outsideWatcher.Dispose();
        }

        // 鼠标钩子回调：点击（按下+抬起都在）本程序窗口之外时隐藏
        void HideFromOutsideClick()
        {
            if (IsVisible) ToggleVisibility();
        }

        void Notify(string msg)
        {
            var app = Application.Current as App;
            if (app != null) app.Notify(msg);
        }

        // ------------------------------ 输入事件 ------------------------------

        // 手动拖动窗体，不用 DragMove：DragMove 走系统移动循环，在系统设置
        // 「拖动时显示窗口内容」关闭的机器上只显示虚线框、窗体不实时跟随；
        // 手动改 Left/Top 始终实时跟随，与该设置无关。
        // 启动点在 Preview（隧道）阶段：最先触发，任何子控件都抢不走事件。
        bool _dragging;
        Point _dragLastScreen;

        void Root_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (IsDragExcluded(e.OriginalSource as DependencyObject)) return;
            _dragging = true;
            _dragLastScreen = PointToScreen(e.GetPosition(this));
            CaptureMouse();
        }

        // 命中缩放把手 / 滚动条时不启动窗体拖动，让它们各自工作
        bool IsDragExcluded(DependencyObject d)
        {
            while (d != null)
            {
                if (ReferenceEquals(d, ResizeGrip)) return true;
                if (d is System.Windows.Controls.Primitives.ScrollBar) return true;
                // 关键：检索高亮后文字是 Run 等文本元素（非 Visual），
                // VisualTreeHelper.GetParent 对它会抛 InvalidOperationException，
                // 必须对非 Visual 对象走逻辑树（此异常曾导致按住文字即闪退）
                d = (d is Visual) ? VisualTreeHelper.GetParent(d)
                                  : LogicalTreeHelper.GetParent(d);
            }
            return false;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_dragging) return;
            if (e.LeftButton != MouseButtonState.Pressed) { StopDrag(); return; }
            Point p = PointToScreen(e.GetPosition(this));
            Left += p.X - _dragLastScreen.X;
            Top += p.Y - _dragLastScreen.Y;
            _dragLastScreen = p;
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            StopDrag();
        }

        void StopDrag()
        {
            if (!_dragging) return;
            _dragging = false;
            if (IsMouseCaptured) ReleaseMouseCapture();
        }

        // Ctrl+滚轮调字号，普通滚轮交给 ScrollViewer
        protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                _cfg.FontSize = Math.Max(8, Math.Min(72, _cfg.FontSize + (e.Delta > 0 ? 1 : -1)));
                ContentText.FontSize = _cfg.FontSize;
                DebugLog.Write("【Ctrl+滚轮】字号改为 " + DebugLog.N(_cfg.FontSize));
                ApplyLineHeight();   // 字号变了，重算固定行高与"整行"可视区
                e.Handled = true;
            }
            base.OnPreviewMouseWheel(e);
        }

        // 键盘翻页：空格/PgDn/↓/→ 按当前窗口可见行数向下翻（到块底自动进下一块），
        // Shift+空格/PgUp/↑/← 向上翻（到块顶自动回上一块底部）；Home/End 跳首末块
        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            // Alt+某键在 WPF 里以 Key.System 送达（真实键在 SystemKey）。设置里的显示热键
            // 常是 Alt+组合（如 Alt+W），用过之后系统可能仍带着 Alt 状态把随后的空格/
            // 方向键送进来；若只判断 e.Key 就会整键漏掉。统一折算成真实键再分发。
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;

            // 诊断：任何到达本窗口的按键都记一笔。若"按了没反应"而日志里查不到这一行，
            // 即可断定按键根本没送到窗口（键盘焦点不在本窗口），而不是翻页逻辑的问题。
            DebugLog.Write("【按键到达】" + key + " (raw=" + e.Key + ") mods=" + Keyboard.Modifiers +
                " active=" + IsActive + " focusIn=" + IsKeyboardFocusWithin +
                " offset=" + DebugLog.N(Scroller.VerticalOffset));

            switch (key)
            {
                case Key.Escape:
                    ToggleVisibility(); e.Handled = true; break;
                case Key.PageDown:
                case Key.Right:
                case Key.Down:
                    ScrollDownViewport(); e.Handled = true; break;
                case Key.PageUp:
                case Key.Left:
                case Key.Up:
                    ScrollUpViewport(); e.Handled = true; break;
                case Key.Home:
                    ShowPage(0); e.Handled = true; break;
                case Key.End:
                    if (_pages != null) ShowPage(_pages.Count - 1);
                    e.Handled = true; break;
                case Key.Space:
                    if (Keyboard.Modifiers == ModifierKeys.Shift) ScrollUpViewport();
                    else ScrollDownViewport();
                    e.Handled = true; break;
                // ---- 键盘多媒体键翻页：⏮ 上一屏，⏭ / ⏯ 下一屏 ----
                case Key.MediaPreviousTrack:
                    MediaTurn(-1); e.Handled = true; break;
                case Key.MediaNextTrack:
                case Key.MediaPlayPause:
                    MediaTurn(+1); e.Handled = true; break;
                case Key.F:
                    if (Keyboard.Modifiers == ModifierKeys.Control)
                    {
                        OpenSearch(); e.Handled = true;
                    }
                    break;
            }
            base.OnPreviewKeyDown(e);
        }

        // ---- 多媒体键翻页：两条投递路径共用同一个动作，并做去重 ----
        // dir = -1 上一屏，+1 下一屏
        void MediaTurn(int dir)
        {
            // 同一次按键既可能作为按键事件到达、又可能伴随一条 WM_APPCOMMAND，
            // 150ms 内的第二次调用忽略，避免一次按键翻两屏。
            if ((DateTime.Now - _lastMediaTurn).TotalMilliseconds < 150) return;
            _lastMediaTurn = DateTime.Now;

            DebugLog.Write("【媒体键】" + (dir < 0 ? "上一屏" : "下一屏"));
            if (dir < 0) ScrollUpViewport();
            else ScrollDownViewport();
        }

        // WM_APPCOMMAND 形式的媒体键（部分键盘/驱动不发 VK_MEDIA_*，直接发这个）
        IntPtr AppCommandHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WM_APPCOMMAND) return IntPtr.Zero;

            int cmd = (int)((lParam.ToInt64() >> 16) & 0x0FFF);
            switch (cmd)
            {
                case APPCOMMAND_MEDIA_PREVIOUSTRACK:
                    MediaTurn(-1); handled = true; break;
                case APPCOMMAND_MEDIA_NEXTTRACK:
                case APPCOMMAND_MEDIA_PLAY_PAUSE:
                    MediaTurn(+1); handled = true; break;
                default:
                    // ■停止 / 音量 / 浏览器键等一律放行给系统
                    DebugLog.Write("【媒体键】未接管的 appcommand=" + cmd);
                    break;
            }
            return IntPtr.Zero;
        }

        // ------------------------------ 拖放与菜单 ------------------------------

        void OnDragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
                ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        void OnDrop(object sender, DragEventArgs e)
        {
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files != null && files.Length > 0)
                OpenFile(files[0], true);
        }

        void OnMenuOpened(object sender, RoutedEventArgs e)
        {
            MenuTransparent.IsChecked = _cfg.TransparentMode;
            MenuHideOnOutside.IsChecked = _cfg.HideOnOutsideClick;
            bool hasBook = _pages != null && _pages.Count > 0;
            MenuProgress.Visibility = hasBook ? Visibility.Visible : Visibility.Collapsed;
            MenuProgressSep.Visibility = MenuProgress.Visibility;
            if (hasBook)
                MenuProgress.Header = string.Format("第 {0} / {1} 页（{2:0.#}%）",
                    _currentPage + 1, _pages.Count, 100.0 * (_currentPage + 1) / _pages.Count);
            RefreshChapterMenu();
        }

        void MenuOpen_Click(object sender, RoutedEventArgs e) { PromptOpenFile(); }
        void MenuChapter_Click(object sender, RoutedEventArgs e)
        {
            var ch = CurrentChapter();
            if (ch == null)
            {
                Notify(_chapters != null && _chapters.Count > 0
                    ? "当前还在正文之前（目录/序章）"
                    : "未识别到章节标题（需形如「第一章 标题」且独占一行）");
                return;
            }
            int total = TotalChars();
            double pct = total > 0 ? 100.0 * CurrentGlobalOffset() / total : 0;
            Notify(ch.Title + "（全书约 " + pct.ToString("0.#") + "%）");
        }
        void MenuCopy_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(ContentText.Text))
            {
                Clipboard.SetText(ContentText.Text);
                Notify("已复制全部文字到剪贴板");
            }
        }
        void MenuSearch_Click(object sender, RoutedEventArgs e) { OpenSearch(); }
        void MenuSettings_Click(object sender, RoutedEventArgs e) { OpenSettings(); }
        void MenuTransparent_Click(object sender, RoutedEventArgs e) { ToggleTransparentMode(); }
        void MenuHideOnOutside_Click(object sender, RoutedEventArgs e)
        {
            _cfg.HideOnOutsideClick = !_cfg.HideOnOutsideClick;
            if (_outsideWatcher != null) _outsideWatcher.Enabled = _cfg.HideOnOutsideClick;
            ConfigService.Save(_cfg);
        }
        void MenuHide_Click(object sender, RoutedEventArgs e) { ToggleVisibility(); }
        void MenuExit_Click(object sender, RoutedEventArgs e) { ExitApp(); }
    }
}
