using System.Windows;
using System.Windows.Input;

namespace SimpleReader
{
    /// <summary>
    /// 检索跳转窗口：输入关键词全书查找，上一个/下一个在命中间循环跳转。
    /// 主窗体负责建索引、切页、黄色高亮与滚动定位；关闭本窗口即清除高亮。
    /// </summary>
    public partial class SearchWindow : Window
    {
        readonly MainWindow _main;
        string _searchedKeyword;  // 已建索引的关键词：未变化时翻命中不重复全书扫描

        public SearchWindow(MainWindow main)
        {
            InitializeComponent();
            _main = main;
        }

        public void FocusKeyword()
        {
            KeywordBox.Focus();
            KeywordBox.SelectAll();
        }

        void KeywordBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                Jump(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1);
                e.Handled = true;
            }
        }

        void Next_Click(object sender, RoutedEventArgs e) { Jump(1); }
        void Prev_Click(object sender, RoutedEventArgs e) { Jump(-1); }
        void Close_Click(object sender, RoutedEventArgs e) { Close(); }

        void Jump(int direction)
        {
            string kw = KeywordBox.Text;
            if (string.IsNullOrEmpty(kw))
            {
                StatusText.Text = "请输入关键词";
                return;
            }
            if (kw != _searchedKeyword)
            {
                _searchedKeyword = kw;
                if (_main.Search(kw) == 0)
                {
                    StatusText.Text = "未找到「" + kw + "」";
                    return;
                }
            }
            if (_main.StepMatch(direction))
                StatusText.Text = "第 " + _main.MatchCurrent + " / " + _main.MatchTotal + " 个";
            else
                StatusText.Text = "未找到「" + kw + "」";
        }
    }
}
