# SimpleReader 简易阅读器

一个 Windows 桌面 TXT 小说阅读器（C# / WPF，.NET Framework 4.8），支持透明文字阅读、全局热键、章节识别、检索跳转、阅读进度记忆等功能。

## 功能特性

- 拖入 txt 即读，自动记住上次打开的书与阅读位置
- 透明文字阅读：默认只显示文字，可切换半透明深色底色
- 翻页：空格 / PgDn / → / 媒体键；Shift+空格 / PgUp / ← 回翻
- 章节识别与进度显示、Ctrl+F 检索跳转与高亮
- Ctrl+滚轮调字号，Ctrl+Alt+H 老板键，Ctrl+Alt+Q 退出
- 热键与字体、颜色、透明度可在设置中自定义

完整操作说明见 [使用说明.txt](使用说明.txt)。

## 构建

需要 .NET Framework 4.8 开发环境（Visual Studio 或 MSBuild）：

```powershell
msbuild SimpleReader.sln /p:Configuration=Release
```

产物为 `SimpleReader/bin/Release/SimpleReader.exe`，依赖系统自带的 .NET Framework 4.8。
