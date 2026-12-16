using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace SimpleReader
{
    /// <summary>
    /// 文本文件载入：优先按 BOM 识别；无 BOM 时先尝试严格 UTF-8，
    /// 失败则回退 GBK（中文 Windows 下 ANSI 保存的 txt 多为 GBK）。
    /// </summary>
    public static class TextLoader
    {
        // 章节标题：整行以「第 X 章/回/节/卷/部」开头，后面可跟空格和标题文字。
        // 「第」与数字之间、数字与「章」之间都允许半角/全角空格或 Tab：
        // 番茄小说下载的 txt 常混用「第 20章」「第11 章」「第 3 章」等格式，
        // 旧正则不允许空格，整本书只认出无空格的少数几章，导致章节显示错位。
        // 行首锚定 + 行尾收束，避免正文里"第三章里他说……"这种句子被误判成标题。
        static readonly Regex ChapterLine = new Regex(
            @"^[ \t　]*第[ \t　]*[0-9０-９零〇一二三四五六七八九十百千两]{1,10}[ \t　]*[章节回卷部][^\r\n]{0,80}$",
            RegexOptions.Multiline | RegexOptions.Compiled);

        /// <summary>一本书里识别出的章节标题：全文字符偏移 + 标题整行文字。</summary>
        public class Chapter
        {
            public int Offset;      // 标题首字在全文中的字符下标
            public string Title;    // 标题整行（已 Trim）
        }

        /// <summary>
        /// 扫描全文，返回所有章节标题（按出现顺序）。用全文匹配而非分块后的页，
        /// 因为章节标题可能恰好落在两块交界处；全文扫描不受分页影响。
        /// </summary>
        public static List<Chapter> FindChapters(string text)
        {
            var list = new List<Chapter>();
            if (string.IsNullOrEmpty(text)) return list;
            foreach (Match m in ChapterLine.Matches(text))
            {
                string title = m.Value.Trim();
                if (title.Length == 0) continue;
                list.Add(new Chapter { Offset = m.Index, Title = title });
            }
            return list;
        }

        public static string Load(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length == 0) return "";

            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
                return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
                return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

            try
            {
                var strictUtf8 = new UTF8Encoding(false, true);
                return strictUtf8.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                return Encoding.GetEncoding("GB2312").GetString(bytes);
            }
        }

        /// <summary>
        /// 把全文切分为若干页。WPF 文本控件无虚拟化，整本小说一次性排版会卡死 UI，
        /// 必须分页渲染。切页时尽量在换行符处断开（断点不早于 pageSize 的一半，避免页面过短）。
        /// </summary>
        public static List<string> SplitPages(string text, int pageSize)
        {
            var pages = new List<string>();
            if (string.IsNullOrEmpty(text))
            {
                pages.Add("");
                return pages;
            }

            int pos = 0;
            while (pos < text.Length)
            {
                int len = System.Math.Min(pageSize, text.Length - pos);
                if (pos + len < text.Length)
                {
                    int nl = text.LastIndexOf('\n', pos + len - 1, len - pageSize / 2);
                    if (nl > pos) len = nl - pos + 1;
                }
                pages.Add(text.Substring(pos, len));
                pos += len;
            }
            return pages;
        }
    }
}
