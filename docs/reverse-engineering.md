# 豆包浏览器插件逆向记录

## 目标版本

- 插件名称：豆包，浏览器 AI 助手
- Chrome 扩展 ID：`dbjibobgilijgolhjdcbdebjhejelffo`
- 已安装版本：`1.38.0`
- 当前安装目录：

```text
~/Library/Application Support/Google/Chrome/Default/Extensions/dbjibobgilijgolhjdcbdebjhejelffo/1.38.0_0
```

该目录是 Chrome 安装后的扩展分发产物，不是豆包插件原始工程仓库。目录中的 JavaScript 均为压缩、打包后的 bundle，且当前版本未附带可用的 `.map` source map。

本文记录的是对已安装产物的行为分析，以及在此基础上完成的原生重写；不等同于恢复了厂商的原始 TypeScript/React 源码。

## 关键文件索引

| 文件 | 作用 |
| --- | --- |
| `manifest.json` | MV3 清单、权限、content script、service worker 和侧栏入口 |
| `static/js/background.js` | 登录态、Cookie、公共请求参数、服务端 API 和请求代理 |
| `static/js/content.js` | 网页内容脚本入口、页面选区与功能调度 |
| `static/js/async/select-bar.js` | 划词工具栏，以及翻译、提问等操作入口 |
| `static/js/async/chat-box.js` | 翻译结果卡片、服务切换和流式结果渲染 |
| `static/js/async/select-box-popover.js` | 选区弹层、目标语言和翻译服务设置 |
| `static/js/async/hover-text-translate.js` | 鼠标悬停翻译的触发逻辑 |
| `static/js/33402.js` | 共享 service/API 定义，包含翻译、语言列表等接口签名 |
| `side_panel.html`、`static/js/side_panel.js` | 侧栏入口和应用级状态 |

常用搜索起点：

```bash
EXT_DIR="$HOME/Library/Application Support/Google/Chrome/Default/Extensions/dbjibobgilijgolhjdcbdebjhejelffo/1.38.0_0"

rg -n "stream_article_translate|translation/language_list|plugin/translate" "$EXT_DIR"
rg -n "Hi.*继续提问|划词|select-bar|TranslateResult" "$EXT_DIR/static/js"
```

## 已验证的接口结论

### 登录与身份

- 登录页：

```text
https://www.doubao.com/browser-extension/login?onboarding=false
```

- 登录态检查：

```text
GET /passport/account/info/v2/
```

- 登录 Cookie 由应用内 `WKWebsiteDataStore.default().httpCookieStore` 持有，原生 API 请求从该 Cookie Store 读取 `doubao.com` 域 Cookie。
- WebKit 启动初期 Cookie 可能尚未从磁盘加载到内存，因此应用会先等待 Cookie 数据记录加载，再检查登录态。

### 翻译服务编号

插件接口中的 `translate_service` 使用数字字符串：

| 枚举 | 接口值 | 应用显示名 |
| --- | --- | --- |
| `huoshan` | `"0"` | 火山翻译 |
| `doubao` | `"1"` | 豆包翻译 |
| `microsoft` | `"3"` | 微软翻译 |

传其他值可能导致服务端静默回退或返回未知错误。

### 翻译接口

直接接口：

```text
POST /samantha/plugin/translate
```

实测在登录有效的情况下仍会返回：

```json
{
  "code": 710020202,
  "msg": "系统错误"
}
```

因此当前应用不使用该接口，而采用插件用于正文翻译的非对话流式接口：

```text
POST /samantha/plugin/stream_article_translate
```

请求体核心字段：

```json
{
  "raw_text": ["待翻译文本"],
  "target_lang": "en",
  "translate_service": "1",
  "scene": 0
}
```

请求还需要携带插件公共查询参数，例如：

```text
aid=586864
real_aid=586864
device_platform=web
device_id=...
tea_uuid=...
web_id=...
web_tab_id=...
samantha_web=1
use-olympus-account=1
version=1.38.0
version_code=20800
```

### 流式响应格式

响应为 SSE 风格文本：

```text
id:0
event:json
data:{"code":0,"msg":"success","data":{"items":[{"res":"Hello","detect_lang":"zh","index":0}]}}

event:done
data:
```

解析要点：

- 每个 `event:json` 的 `data` 是独立 JSON。
- 译文位于 `data.items[].res`。
- 检测语言位于 `detect_lang`。
- `index` 用于恢复多个文本片段的顺序。
- 登录过期错误码为 `710012001`。

### 语言列表

```text
GET /samantha/plugin/translation/language_list
```

响应中的 `data.service_languages` 提供各服务支持的语言；当前应用同时保留了一份离线回退语言表。

## 原生实现映射（Windows 版）

| 逆向结果 | 原生实现 |
| --- | --- |
| 登录、Cookie、公共参数和请求 | `Sources/DoubaoTranslate/TranslationAPI.cs` |
| 三类翻译服务及接口编号 | `Sources/DoubaoTranslateCore/Models.cs` |
| SSE 流式响应解析 | `Sources/DoubaoTranslateCore/ArticleStreamTranslationParser.cs` |
| 服务端错误和登录过期解析 | `Sources/DoubaoTranslateCore/ResponseDecoding.cs` |
| 语言列表与离线回退 | `Sources/DoubaoTranslateCore/LanguageCatalog.cs` |
| 应用内登录窗口与 Cookie 共享 | `Sources/DoubaoTranslate/LoginWindow.xaml`、`WebView2CookieStore.cs` |
| 跨应用划词读取 | `Sources/DoubaoTranslate/SelectionReader.cs` |
| 划词气泡和结果浮窗 | `Sources/DoubaoTranslate/SelectionPanels.cs`、`Views/SelectionBubbleWindow.xaml`、`Views/SelectionResultWindow.xaml` |
| 全局快捷键 | `Sources/DoubaoTranslate/GlobalHotKeyManager.cs` |
| 托盘菜单 | `Sources/DoubaoTranslate/TrayIconController.cs` |
| 富文本 ↔ Markdown | `Sources/DoubaoTranslate/SelectionRichText.cs`、`HtmlRichText.cs`、`MarkdownTextRenderer.cs` |

## 划词实现结论（Windows 版）

插件 1.38.0 的 `static/js/async/select-bar.js` 中，网页划词路径可以直接克隆选区的 DOM 节点，遍历节点并将标题、列表、链接、代码及强调等标签编码为带编号的占位标记，同时保留标签元数据和链接的 `href`，供结果还原；代码片段使用原内容还原。这是浏览器内的实现；Windows 应用跨进程读取其他程序时不能直接使用网页 DOM，目前通过 UI Automation 获取文字，并在支持的程序中通过剪贴板补充格式。两者的选区来源和格式处理方式不同，也不能仅凭该路径推断插件正文翻译接口的处理细节。

### 正文接口的占位标记探测

2026-12-09 使用当前 `stream_article_translate` 接口、合成短句和两层嵌套的 `<b0>`、`<b1>` 标记，对三个服务分别测试英译中和中译英，每种组合重复两次：

- 火山：英译中两次保留，中译英两次均没有原样保留四个标记。
- 豆包、微软：两个方向的四次请求均按原顺序原样保留四个标记。

本次探测仅检查标记的原样数量和顺序，并未证明译文语义、所有格式或其他输入可靠。正文接口和插件的消息翻译链路不同，因此结果不能推断插件消息链路的表现。由于至少一种服务和语言组合未保留标记，不能将该方案作为所有服务的通用实现。探测代码位于 `Tests/DoubaoTranslateWindowsTests/PlaceholderProbeTests.cs`；只有显式设置 `DOUBAO_RUN_MARKER_PROBE=1` 才会使用当前登录态发送合成文本。

- 首选 UI Automation 读取 `TextPattern` 的选区：`AutomationElement.FocusedElement` → `TextPattern.GetSelection()`，选区矩形取自 `GetBoundingRectangles()`（物理像素），用作浮层锚点。
- 浏览器、Electron 等应用可能延迟构建无障碍树，因此查询不到时会间隔 150ms 重试两次。
- 对仍无法读取选区的白名单应用，可使用恢复剪贴板的 `Ctrl+C` 兜底；只允许拖选 / 双击手势触发。
- 密码框（`AutomationElement.IsPassword`）不读取。
- 浮层使用 `WS_EX_NOACTIVATE` 无边框窗口，避免抢走原应用焦点。

## 构建产物

- 应用源码：`Sources/`
- 应用包：`dist\Release\DoubaoTranslate.exe`（另含 WebView2 加载器等依赖文件）
- 打包脚本：`Packaging/build.ps1`、`Packaging/make-icon.ps1`

## 维护边界

- 插件升级后，安装目录版本号和 bundle 文件名可能变化。
- 豆包网页端接口未公开，字段和错误码可能随时调整。
- 若翻译失败，先检查 `/passport/account/info/v2/` 的登录态，再抓取 `stream_article_translate` 的完整 SSE 响应。
- 不应把插件的图片、字体或其他受版权保护的静态资源直接打包进应用；当前应用仅重写了所需功能逻辑。
