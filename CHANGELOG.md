# 更新日志

本文件记录 MarkText Revive（Windows 原生版）的变化。原 Electron 版本的历史见 Git 记录。

## 未发布

### 新增

- 原生编辑引擎：rope 文本、增量 Markdown 解析、可取消的后台解析、只排版可见内容的 WPF 编辑控件。
- 所见即所得编辑、源代码模式、专注模式、打字机模式、表格、公式、图表、图片、代码高亮。
- 标签页、文件夹侧栏、大纲、文件夹搜索、命令面板、偏好设置、33 个主题、14 种界面语言。
- HTML 与 PDF 导出、打印、Pandoc 转换。
- 自动保存、崩溃恢复、外部修改检测、原版设置迁移。
- 彩色表情、标题折叠、UI Automation 支持。
- x64 与 ARM64 的安装程序和便携版，GitHub Actions 构建与测试。
- 性能基准，以及用相同文本测量 Electron 版本的脚本。

### 与 Electron 版本的差异

- 未编辑的内容保存后逐字节不变。
- 默认不联网：远程图片与 PlantUML 需要点击才加载。
- 未包含的功能见 [FEATURE_PARITY.md](FEATURE_PARITY.md)。
