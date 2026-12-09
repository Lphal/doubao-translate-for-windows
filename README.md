# 豆包翻译（Windows）

macOS 版 [豆包翻译](../doubao-translate-for-mac) 的 Windows 原生移植，使用 .NET Framework 4.7.2 和 WPF 重写。保留豆包浏览器插件中的划词翻译和输入翻译，不包含提问、对话历史或建议追问。

## 功能

- 跨应用划词：选中文字后显示“翻译”气泡，点击后复用豆包账号翻译。
- 翻译默认使用纯文本；可在设置中启用“保留富文本格式”，尽量保留标题、链接等结构。
- 输入翻译：在主窗口输入或粘贴文字，停止输入后自动翻译，或按 `Ctrl+Enter`。
- 中文默认译英文，其他文字默认译中文，之后记住上次目标语言；目标语言与源语言相同时自动切换方向。
- 支持豆包、火山、微软三家翻译服务。
- 复制（富文本同时写入 RTF）、朗读、重新翻译。
- 应用内豆包登录（WebView2），不读取浏览器 Cookie；原文和译文不保存历史。
- 托盘常驻：关闭主窗口只是收进托盘，可从托盘菜单翻译当前选区 / 剪贴板。

## 系统要求

- Windows 10 1809 及以上（Windows 11 上图标与圆角效果更完整）。
- Microsoft Edge WebView2 运行时（Windows 11 已预装；Windows 10 需[单独安装](https://developer.microsoft.com/microsoft-edge/webview2/)）。
- .NET Framework 4.7.2 或更高版本（Windows 10 1809 及更高版本通常自带）。

## 生成安装包

用 [NSIS](https://nsis.sourceforge.io/) 生成 exe 安装包：

```powershell
.\Packaging\build-installer.ps1
# 输出：dist\DoubaoTranslate-Setup-<版本号>-x64.exe
```

安装包的行为：

- **用户级安装**，不弹 UAC；默认装到 `%LOCALAPPDATA%\Programs\豆包翻译`，安装向导里可以改到任意可写目录。
- 简体中文界面，含许可与免责声明页、组件页、目录页。
- 创建开始菜单快捷方式；桌面快捷方式在组件页可选（默认勾选）。
- 在「应用和功能」中可正常卸载；**卸载不会删除** `%LOCALAPPDATA%\DoubaoTranslate` 下的登录态与设置，重新安装后仍保持登录。
- 安装/卸载前若检测到应用正在运行会提示先退出（静默安装 `/S` 时跳过该提示）。

构建脚本会自动查找 `makensis.exe`：`%LOCALAPPDATA%\Programs\nsis-3.11`、`C:\Program Files (x86)\NSIS`、`PATH`；也可以用 `-NsisDir` 指定。没有 NSIS 时可下载便携版 zip 解压到上述目录，无需安装。

## 本地构建

要求 .NET SDK（包含支持 .NET Framework 的构建工具）、.NET Framework 4.7.2 开发者包，以及 PowerShell 5.1 及以上。

```powershell
.\Packaging\build.ps1              # 发布到 dist\Release，使用系统的 .NET Framework
.\dist\Release\DoubaoTranslate.exe
```

Windows 图标由 `Packaging\make-icon.ps1` 从 `Packaging\icons` 下的 PNG 生成（会先裁掉 macOS 图标规范的透明边距，让图形铺满 Windows 图标画布）；`build.ps1` 在缺少 `app.ico` 时会自动调用。

> Windows 11 默认把新的托盘图标收进任务栏的「显示隐藏的图标」面板；需要常驻显示时，把它拖到任务栏上即可（与 macOS 菜单栏图标等价）。关闭主窗口只会收进托盘，退出请用托盘菜单的「退出豆包翻译」。

运行测试：

```powershell
dotnet test
```

首次启动需要登录豆包账号（扫码或账号密码）。应用使用豆包网页端未公开接口，接口变更时需要更新 `Sources/DoubaoTranslate/TranslationAPI.cs` 中的适配层。

## 与 macOS 版的差异

| 项目 | macOS | Windows |
| --- | --- | --- |
| 权限 | 需要“辅助功能”授权 | 无需授权，直接使用 UI Automation |
| 全局快捷键 | ⌥D / ⌃⌥T / ⇧⌘T / ⌘↩ | Alt+D / Ctrl+Alt+T / Ctrl+Shift+T / Ctrl+Enter |
| 菜单栏 | 菜单栏“译”图标 | 托盘图标（左键打开主窗口，右键弹菜单） |
| 划词黑名单 | 按 Bundle ID | 按进程可执行文件名（如 `code.exe`） |
| 登录 | WKWebView + Cookie Store | WebView2 + CookieManager |
| 朗读 | AVSpeechSynthesizer | System.Speech |

## 开发

```powershell
dotnet build
dotnet run --project Sources\DoubaoTranslate
```

划词读取依赖目标应用的 UI Automation 支持。浏览器、Electron 应用、Word / WPS 在 UI Automation 拿不到选区时会用 `Ctrl+C` 兜底读取（仅限拖选或双击手势，读取后恢复剪贴板）。以管理员身份运行的程序中的内容无法读取。

运行与错误日志位于 `%LOCALAPPDATA%\DoubaoTranslate\app.log`；当前文件和最多 3 个历史文件各不超过 512 KiB。旧版 `error.log` 不会自动删除。

## 技术文档

- [豆包浏览器插件逆向记录](docs/reverse-engineering.md)
