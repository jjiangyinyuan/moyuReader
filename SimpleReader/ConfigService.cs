using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace SimpleReader
{
    /// <summary>
    /// 应用配置（全部字段均可在设置面板或运行时被修改）。
    /// 序列化为 exe 同目录下的 settings.json。
    /// 注意：DataContractJsonSerializer 反序列化时不走构造函数，
    /// 因此默认值统一放在 SetDefaults，并由 OnDeserializing 回调补全缺失字段。
    /// </summary>
    [DataContract]
    public class AppConfig
    {
        [DataMember] public string FontFamily;
        [DataMember] public double FontSize;
        [DataMember] public string FontColor;
        [DataMember] public double TextOpacity;
        [DataMember] public string BackgroundColor;
        [DataMember] public double BackgroundOpacity;
        [DataMember] public double WindowLeft;
        [DataMember] public double WindowTop;
        [DataMember] public double WindowWidth;
        [DataMember] public double WindowHeight;
        [DataMember] public string LastFilePath;
        [DataMember] public double LastScrollOffset;   // 旧版滚动进度，已弃用（兼容旧配置保留）
        [DataMember] public int LastPage;              // 阅读进度：页码
        [DataMember] public bool TransparentMode;
        [DataMember] public bool HideOnOutsideClick;   // 点击（按下+抬起都在）窗体外部时自动隐藏
        [DataMember] public string HotkeyToggleVisibility;
        [DataMember] public string HotkeyExit;
        [DataMember] public string HotkeyToggleTransparent;

        public AppConfig()
        {
            SetDefaults();
        }

        [OnDeserializing]
        void OnDeserializing(StreamingContext context)
        {
            SetDefaults();
        }

        void SetDefaults()
        {
            FontFamily = "微软雅黑";
            FontSize = 18;
            FontColor = "#FFFFFFFF";
            TextOpacity = 1.0;
            BackgroundColor = "#FF202020";
            BackgroundOpacity = 0.6;
            WindowLeft = -1;      // -1 表示未保存过位置
            WindowTop = -1;
            WindowWidth = 480;
            WindowHeight = 600;
            LastFilePath = "";
            LastScrollOffset = 0;
            LastPage = 0;
            TransparentMode = true;   // 默认纯文字模式（隐藏背景），需要底色时 Ctrl+Alt+T 或右键切换
            HideOnOutsideClick = true;  // 默认开启点击外部自动隐藏（摸鱼场景核心功能）
            HotkeyToggleVisibility = "Ctrl+Alt+H";
            HotkeyExit = "Ctrl+Alt+Q";
            HotkeyToggleTransparent = "Ctrl+Alt+T";
        }

        public AppConfig Clone()
        {
            return (AppConfig)MemberwiseClone();
        }
    }

    public static class ConfigService
    {
        public static string ConfigPath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.json"); }
        }

        public static AppConfig Load()
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    var ser = new DataContractJsonSerializer(typeof(AppConfig));
                    using (var fs = File.OpenRead(ConfigPath))
                    {
                        var cfg = ser.ReadObject(fs) as AppConfig;
                        if (cfg != null) return cfg;
                    }
                }
            }
            catch { }
            return new AppConfig();
        }

        public static void Save(AppConfig cfg)
        {
            try
            {
                var ser = new DataContractJsonSerializer(typeof(AppConfig));
                using (var ms = new MemoryStream())
                {
                    ser.WriteObject(ms, cfg);
                    File.WriteAllBytes(ConfigPath, ms.ToArray());
                }
            }
            catch { }
        }
    }
}
