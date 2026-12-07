# WinPaste

**版本 1.0.0** ｜ Windows 10 / 11 ｜ 单文件免安装运行时

Windows 剪贴板历史工具：`Alt+V` 唤起底部面板，序号快选、收藏夹、图片支持，全程不打断当前输入。

## 安装

下载 `WinPaste-1.0.0-Setup.exe` 双击安装，默认装到 `%LOCALAPPDATA%\Programs\WinPaste`，
自动创建开始菜单与桌面快捷方式，并在系统「应用」里登记卸载入口。

不想安装也可以直接用 `dist\WinPaste.exe` 单文件运行。

## 构建

```bash
./build-release.sh      # 发布主程序 + 打包安装器，产物在 release/
```

改版本号只需改 `Directory.Build.props` 里的 `<Version>`。

## 一句话定位

常驻托盘，快捷键唤起，能搜、能固定。不做云同步，不做账号，不做富文本。

## 当前状态

| 项目 | 值 |
| --- | --- |
| 阶段 | **3 已实现**（收录 / 双页签 / 键盘选卡 / 回车粘贴） |
| 默认快捷键 | `Alt + V`，可在托盘菜单切换 |
| 已实现 | 托盘常驻、全局热键可切换、底部横架、双页签、剪贴板监听（文字 + 图片）、SQLite 去重、LRU 淘汰（200 条）、搜索、键盘选卡、回车/空格/点击自动粘贴、收藏夹、删除撤销、手写便签、开机自启 |
| 未实现 | 设置窗口、深色模式 |
| 实测 | 稳态唤起 3–12 ms ／ 私有内存 51.8 MB |
| 可直接运行 | `dist\WinPaste.exe`（双击，无需安装 .NET） |

## 新接手的人（或 AI）从这里开始

按顺序读，不要跳：

1. `docs/00-项目章程.md` — 搞清边界，尤其「明确不做」那一节
2. `docs/01-需求规格.md` — 要做什么，附录有需求方原话（勿改写）
3. `docs/02-技术方案.md` — 怎么实现，重点看「关键实现要点」
4. `docs/03-数据模型.md` — 存储结构，改代码前必读
5. `docs/05-开发路线图.md` — 现在走到哪、下一步做什么
6. `docs/06-AI协作指南.md` — **动手前必读**，里面有硬约束

## 文档目录

```
OnePaste/
├── README.md                 本文件：入口与现状
├── MEMORY.md                 长期记忆：跨会话的关键约定
├── docs/
│   ├── 00-项目章程.md         为什么做、做到哪、不做什么
│   ├── 01-需求规格.md         功能清单 + 验收标准 + 用户原话
│   ├── 02-技术方案.md         选型理由、架构、关键 API
│   ├── 03-数据模型.md         表结构、去重与淘汰规则
│   ├── 04-交互设计.md         面板布局、键位、状态机
│   ├── 05-开发路线图.md       七阶段与验收，含进度
│   ├── 06-AI协作指南.md       给后续 AI 的交接说明
│   └── 07-决策记录.md         ADR：每个选择为什么
└── src/                      代码（阶段 1 起创建）
```

## 快速启动

**直接用**：双击 `dist\WinPaste.exe`，托盘出现图标；在任意窗口按 `Ctrl+Shift+V`。

**从源码构建**（需要 .NET 8 SDK；本机已装在 `C:\Users\goodl\.dotnet`）：

```bash
export DOTNET_ROOT="C:\\Users\\goodl\\.dotnet"
export PATH="/c/Users/goodl/.dotnet:$PATH"

# 开发运行
dotnet build src/WinPaste.App/WinPaste.App.csproj -c Release

# 出单文件 exe（139 MB，双击即用，私有内存 52 MB）
dotnet publish src/WinPaste.App/WinPaste.App.csproj -c Release -r win-x64 \
  --self-contained true -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:EnableCompressionInSingleFile=false -p:DebugType=none -o dist
```

> 注意：**不要**打开 `EnableCompressionInSingleFile`。体积从 139 MB 降到 63 MB，但私有内存从 52 MB 涨到 120 MB（实测，见 ADR-009）。

日志在 `%LOCALAPPDATA%\WinPaste\logs\app.log`，每次唤起都会记一条耗时，方便持续盯性能。

## 使用方式

1. 双击 `WinPaste.exe`，托盘出现图标，面板会自动从屏幕底部升起一次
2. 按 **`Alt + V`** 随时唤起面板（可在托盘右键菜单里换成 `Alt + \`` / `Ctrl + \`` / `Ctrl + Shift + V`）
3. 面板底部占屏幕四分之一，搜索框左右是「剪贴板 / 固定」两个页签
4. `↓` 进入卡片行，`←` `→` 选卡片，`Enter` 直接粘到刚才那个窗口
5. `Esc` 或点击面板外收起

数据全部存在本地 `%LOCALAPPDATA%\WinPaste\`，不联网，不上传。
