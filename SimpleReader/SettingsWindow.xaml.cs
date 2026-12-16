using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SimpleReader
{
    /// <summary>
    /// 设置面板：字体/颜色/透明度/热键。确定后通过回调把新配置交还主窗体应用并保存。
    /// </summary>
    public partial class SettingsWindow : Window
    {
        readonly AppConfig _cfg;
        readonly Action<AppConfig> _onApply;

        public SettingsWindow(AppConfig cfg, Action<AppConfig> onApply)
        {
            InitializeComponent();
            _cfg = cfg;
            _onApply = onApply;
            Loaded += OnLoaded;
        }

        void OnLoaded(object sender, RoutedEventArgs e)
        {
            FontBox.ItemsSource = Fonts.SystemFontFamilies.OrderBy(f => f.Source);
            FontBox.Text = _cfg.FontFamily;
            FontSizeBox.Text = _cfg.FontSize.ToString("0.#");
            FontColorBox.Text = _cfg.FontColor;
            BgColorBox.Text = _cfg.BackgroundColor;
            TextOpacitySlider.Value = _cfg.TextOpacity;
            BgOpacitySlider.Value = _cfg.BackgroundOpacity;
            HotkeyVisibilityBox.Text = _cfg.HotkeyToggleVisibility;
            HotkeyExitBox.Text = _cfg.HotkeyExit;
            HotkeyTransparentBox.Text = _cfg.HotkeyToggleTransparent;
        }

        // 录入热键：忽略单独修饰键，无修饰键则清空
        void HotkeyBox_KeyDown(object sender, KeyEventArgs e)
        {
            e.Handled = true;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.LeftCtrl || key == Key.RightCtrl ||
                key == Key.LeftAlt || key == Key.RightAlt ||
                key == Key.LeftShift || key == Key.RightShift ||
                key == Key.LWin || key == Key.RWin)
                return;

            var tb = (TextBox)sender;
            if (Keyboard.Modifiers == ModifierKeys.None)
            {
                tb.Text = "";
                return;
            }
            tb.Text = HotkeyManager.Format(Keyboard.Modifiers, key);
        }

        void Ok_Click(object sender, RoutedEventArgs e)
        {
            double fontSize;
            if (!double.TryParse(FontSizeBox.Text, out fontSize) || fontSize < 8 || fontSize > 72)
            {
                MessageBox.Show(this, "字号请输入 8 ~ 72 之间的数字。", "SimpleReader 设置",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (!IsValidColor(FontColorBox.Text))
            {
                MessageBox.Show(this, "字体颜色格式不正确，示例：#FFFFFFFF 或 #FFFFFF99。", "SimpleReader 设置",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (!IsValidColor(BgColorBox.Text))
            {
                MessageBox.Show(this, "背景颜色格式不正确，示例：#FF202020。", "SimpleReader 设置",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string[] hotkeys =
            {
                HotkeyVisibilityBox.Text.Trim(),
                HotkeyExitBox.Text.Trim(),
                HotkeyTransparentBox.Text.Trim()
            };
            foreach (string hk in hotkeys)
            {
                uint mods, vk;
                if (!HotkeyManager.TryParse(hk, out mods, out vk))
                {
                    MessageBox.Show(this, "热键「" + hk + "」无效。请点击输入框后按下含 Ctrl/Alt/Shift/Win 的组合键。",
                        "SimpleReader 设置", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
            }
            if (hotkeys.Distinct().Count() != hotkeys.Length)
            {
                MessageBox.Show(this, "三个热键不能重复，请分别设置。", "SimpleReader 设置",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            _cfg.FontFamily = FontBox.Text.Trim();
            if (_cfg.FontFamily.Length == 0) _cfg.FontFamily = "微软雅黑";
            _cfg.FontSize = fontSize;
            _cfg.FontColor = FontColorBox.Text.Trim();
            _cfg.BackgroundColor = BgColorBox.Text.Trim();
            _cfg.TextOpacity = TextOpacitySlider.Value;
            _cfg.BackgroundOpacity = BgOpacitySlider.Value;
            _cfg.HotkeyToggleVisibility = hotkeys[0];
            _cfg.HotkeyExit = hotkeys[1];
            _cfg.HotkeyToggleTransparent = hotkeys[2];

            if (_onApply != null) _onApply(_cfg);
            Close();
        }

        void Cancel_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        static bool IsValidColor(string text)
        {
            try { ColorConverter.ConvertFromString(text); return true; }
            catch { return false; }
        }
    }
}
