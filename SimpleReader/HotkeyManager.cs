using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace SimpleReader
{
    /// <summary>
    /// 全局热键封装：user32.dll RegisterHotKey / UnregisterHotKey，
    /// 通过 HwndSource 钩子接收 WM_HOTKEY，程序失焦或隐藏时依然有效。
    /// 热键文本格式示例："Ctrl+Alt+H"、"Win+Shift+F1"。
    /// </summary>
    public class HotkeyManager : IDisposable
    {
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll")]
        static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        const int WM_HOTKEY = 0x0312;
        const uint MOD_ALT = 0x0001;
        const uint MOD_CONTROL = 0x0002;
        const uint MOD_SHIFT = 0x0004;
        const uint MOD_WIN = 0x0008;
        const uint MOD_NOREPEAT = 0x4000;

        HwndSource _source;
        IntPtr _hwnd;
        readonly Dictionary<int, Action> _actions = new Dictionary<int, Action>();
        int _nextId = 1;

        public void Attach(Window window)
        {
            _hwnd = new WindowInteropHelper(window).EnsureHandle();
            _source = HwndSource.FromHwnd(_hwnd);
            if (_source != null) _source.AddHook(WndProc);
        }

        /// <summary>注册一个全局热键；失败（格式错误或被占用）返回 false。</summary>
        public bool Register(string hotkeyText, Action action)
        {
            uint mods, vk;
            if (!TryParse(hotkeyText, out mods, out vk)) return false;
            int id = _nextId++;
            if (!RegisterHotKey(_hwnd, id, mods | MOD_NOREPEAT, vk)) return false;
            _actions[id] = action;
            return true;
        }

        public void UnregisterAll()
        {
            foreach (int id in _actions.Keys)
                UnregisterHotKey(_hwnd, id);
            _actions.Clear();
            _nextId = 1;
        }

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_HOTKEY)
            {
                Action act;
                if (_actions.TryGetValue(wParam.ToInt32(), out act) && act != null)
                {
                    act();
                    handled = true;
                }
            }
            return IntPtr.Zero;
        }

        public void Dispose()
        {
            if (_hwnd != IntPtr.Zero) UnregisterAll();
        }

        // -------------------- 热键文本解析 / 格式化 --------------------

        public static bool TryParse(string text, out uint modifiers, out uint vk)
        {
            modifiers = 0;
            vk = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;

            foreach (string raw in text.Split('+'))
            {
                string part = raw.Trim();
                if (part.Length == 0) continue;
                string lower = part.ToLowerInvariant();

                if (lower == "ctrl" || lower == "control") modifiers |= MOD_CONTROL;
                else if (lower == "alt") modifiers |= MOD_ALT;
                else if (lower == "shift") modifiers |= MOD_SHIFT;
                else if (lower == "win") modifiers |= MOD_WIN;
                else
                {
                    // 主键盘数字键 0-9 对应枚举名 D0-D9
                    if (part.Length == 1 && char.IsDigit(part[0])) part = "D" + part;
                    Key key;
                    try { key = (Key)Enum.Parse(typeof(Key), part, true); }
                    catch { return false; }
                    vk = (uint)KeyInterop.VirtualKeyFromKey(key);
                    if (vk == 0) return false;
                }
            }
            return vk != 0;
        }

        public static string Format(ModifierKeys mods, Key key)
        {
            var sb = new StringBuilder();
            if ((mods & ModifierKeys.Control) != 0) sb.Append("Ctrl+");
            if ((mods & ModifierKeys.Alt) != 0) sb.Append("Alt+");
            if ((mods & ModifierKeys.Shift) != 0) sb.Append("Shift+");
            if ((mods & ModifierKeys.Windows) != 0) sb.Append("Win+");

            string name = key.ToString();
            if (name.Length == 2 && name[0] == 'D' && char.IsDigit(name[1]))
                name = name.Substring(1);
            sb.Append(name);
            return sb.ToString();
        }
    }
}
