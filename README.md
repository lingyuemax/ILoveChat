# ILoveChat / 我爱聊天

A lightweight, portable Windows WPF desktop AI chat client supporting **OpenAI**, **Gemini**, and **Claude** compatible APIs. Available in both **English (`ILoveChat.exe`)** and **Chinese (`我爱聊天.exe`)** editions from a single codebase.

一款轻量、便携的 Windows WPF 桌面 AI 聊天客户端，兼容 **OpenAI / Gemini / Claude** 协议，同一套源码支持编译**英文版（`ILoveChat.exe`）**与**中文版（`我爱聊天.exe`）**。

---

## Download / 下载

Grab the latest release binaries from [Releases](https://github.com/lingyuemax/ILoveChat/releases):

- **English edition**: `ILoveChat.exe`
- **中文版**: `ILoveChat-zh-CN.exe`（显示名称：`我爱聊天.exe`）

> **Requirement / 运行环境**: Windows with [.NET Core 3.1 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/3.1).

---

## Features / 主要功能

- **Multi-protocol & Presets / 多协议与接口预设**: Works with OpenAI, Gemini, and Claude compatible endpoints (official or relay). Save, switch, update, and delete multiple presets.
- **Deep Thinking / 深度思考**: Toggle reasoning output and view collapsible thinking traces on supported models.
- **Markdown & LaTeX Math / Markdown 与数学公式**: Rich message rendering including tables, blockquotes, inline code, fenced code blocks with one-click copy, and LaTeX math formulas (via WpfMath).
- **Attachments / 附件支持**: Attach images (up to 10 MB) and plain text / code files (up to 1 MB).
- **Themes & Zoom / 深浅皮肤与整窗缩放**: Light and Dark themes, browser-style zoom (`Ctrl` + scroll, `Ctrl` + `+`/`−`, `Ctrl` + `0`).
- **Multi-window Concurrency / 多窗口并发**: Open additional windows to run concurrent conversations.
- **Local Portable Storage / 本地便携存储**: All settings and chat history are stored locally as JSON in `data/` next to the executable (customizable in Settings). Bring your own API key — nothing is hardcoded or sent elsewhere.

---

## Privacy & Security / 隐私说明

- No API keys, relay endpoints, or personal data are included in this repository or its releases.
- Configure your own API endpoint, model name, and key in **Settings** on first launch; credentials are saved strictly on your local machine (`data/settings.json`).

- 本仓库及发行版不包含任何 API 密钥、中转地址或个人数据。
- 首次启动请在「设置」中填写接口地址、模型名称与密钥，所有数据仅保存在本地 `data/` 目录。

---

## Build from Source / 从源码编译

Requires **.NET Core 3.1 SDK** on Windows.

```powershell
# Chinese edition (我爱聊天.exe)
dotnet publish LiteAIChat.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -p:DebugSymbols=false -o publish-zh

# English edition (ILoveChat.exe)
Remove-Item -Recurse -Force obj\Release -ErrorAction SilentlyContinue
dotnet publish LiteAIChat.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -p:DebugSymbols=false -p:AppLang=en -o publish-en
```

---

## License / 开源协议

[MIT License](LICENSE)
