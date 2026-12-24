# MarkText Revive 使用说明

[English](README.md)

适用于 Windows 11 x64（ARM64 也有对应的包）。不需要另装 .NET。

## 安装

**安装版** `MarkText-Revive-Setup-x64.exe`：双击安装，不需要管理员权限。会创建开始菜单快捷方式，并把自己登记为 `.md`、`.markdown` 等文件的可选打开方式。再次运行新版安装程序即可升级，设置会保留。卸载时不会删除你的设置。

**便携版** `MarkText-Revive-Portable-x64.zip`：解压后运行 `MarkTextRevive.exe`。设置保存在旁边的 `marktext-user-data` 文件夹中，可放在 U 盘使用。

两个文件目前都没有代码签名，Windows SmartScreen 可能提示“未知发布者”。

构建产物在 GitHub 仓库的 **Actions → MarkText Revive (Windows) → 最近一次成功的运行 → Artifacts** 中下载。

## 从原版 MarkText 迁移

首次启动时会读取原版的设置、快捷键、图片文件夹与图床选择，不改动原版文件，两个版本可以同时安装。默认快捷键、菜单和 Markdown 选项与原版相同。

## 需要知道的不同

- **默认不联网。** 远程图片显示为占位图，点击后加载；要自动加载，请在“偏好设置 → 图片”中打开。PlantUML 图表同样需要点击，源码会发送到设置中的服务器。
- 保存时只改动你编辑过的地方。
- 导出其他格式（Word、EPUB 等）需要自行安装 [Pandoc](https://pandoc.org)。
- 还没有的功能见 [功能对照表](../FEATURE_PARITY.md)。

## 常用快捷键

| 操作 | 快捷键 |
| --- | --- |
| 命令面板 | `Ctrl+Shift+P` |
| 快速打开 | `Ctrl+P` |
| 源代码模式 | `Ctrl+E` |
| 专注模式 / 打字机模式 | `Ctrl+Shift+J` / `Ctrl+Shift+G` |
| 侧栏 / 大纲 / 标签栏 | `Ctrl+J` / `Ctrl+K` / `Ctrl+Shift+B` |
| 查找 / 替换 / 文件夹内搜索 | `Ctrl+F` / `Ctrl+R` / `Ctrl+Shift+F` |
| 粘贴为纯文本 | `Ctrl+Shift+V` |
| 表格 / 代码块 / 公式块 | `Ctrl+Shift+T` / `Ctrl+Shift+K` / `Ctrl+Alt+N` |
| 折叠当前标题 | `Ctrl+Shift+[` |

在空行输入 `/` 打开插入菜单。全部快捷键可在“偏好设置 → 快捷键”中修改。

## 恢复未保存的内容

编辑时会定期保存草稿。程序异常退出后，再次启动会恢复所有标签页和未保存的文字。

## 命令行

```
MarkTextRevive.exe [选项] [文件或文件夹…]

  -n, --new-window       打开新窗口
      --read-only        以只读方式打开
      --safe             忽略设置启动
      --disable-gpu      使用软件渲染
      --disable-spellcheck
      --user-data-dir <文件夹>
      --version, --help
```

## 测量性能

```
MarkTextReviveBenchmarks.exe --quick
```

约一分钟，结果写入 `benchmark-results`。去掉 `--quick` 为完整测试。说明见 [PERFORMANCE.md](../PERFORMANCE.md)。

## 从源代码构建

需要 .NET 10 SDK；安装程序另需 NSIS。

```powershell
dotnet test tests/MarkText.Revive.Tests
dotnet run --project src/MarkText.Revive
pwsh packaging/windows/build.ps1 -Arch x64     # 结果在 artifacts/
```
