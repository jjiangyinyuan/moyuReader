using System;
using System.IO;
using System.Text;

namespace SimpleReader
{
    /// <summary>
    /// 临时诊断日志：写入 exe 旁的 debug.log（启动时清空）。
    /// 用途：定位"调字号后翻页不精确"的问题，把每一步的测量值与决策记下来。
    /// 问题修复后本文件连同全部调用一并删除。
    /// </summary>
    static class DebugLog
    {
        static readonly object _lock = new object();

        static string LogPath
        {
            get
            {
                string dir = Path.GetDirectoryName(typeof(DebugLog).Assembly.Location);
                return Path.Combine(dir, "debug.log");
            }
        }

        public static void Clear()
        {
            try { lock (_lock) File.WriteAllText(LogPath, ""); }
            catch { }
        }

        public static void Write(string msg)
        {
            try
            {
                lock (_lock)
                    File.AppendAllText(LogPath,
                        DateTime.Now.ToString("HH:mm:ss.fff") + "  " + msg + "\r\n",
                        Encoding.UTF8);
            }
            catch { }
        }

        public static string N(double v)
        {
            return v.ToString("0.##");
        }
    }
}
