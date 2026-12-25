# MarkText Revive 路线图

MarkText Revive 是 MarkText 的 Windows 原生重写版：C#、.NET 10、WPF，不含 Electron、Chromium 或 WebView2。原 Electron 版本仍完整保留在 `packages/` 中。

状态标记：✅ 完成 · 🟡 进行中 · ⬜ 未开始。“完成”指代码已实现并有测试或实际运行结果支撑；只在 Wine 或 CI 上验证、尚未在真实 Windows 11 上验证的内容会单独注明。

## 阶段 1：分析 ✅

- ✅ 原项目功能清单，见 [FEATURE_PARITY.md](FEATURE_PARITY.md)
- ✅ 粘贴卡顿的根因分析，见 [ARCHITECTURE.md](ARCHITECTURE.md#原版的瓶颈)
- ✅ 新架构设计

## 阶段 2：核心引擎 ✅

- ✅ 不可变 rope 文本结构、按差异记录的撤销/重做
- ✅ CommonMark 0.31 与 GFM 0.29 解析，增量更新，大改动转入后台并可取消
- ✅ 随机编辑测试：增量结果必须与完整解析一致

## 阶段 3：所见即所得编辑器 ✅

- ✅ 只为可见内容排版的 WPF 编辑控件，光标处才显示标记
- ✅ 表格、公式、图表、代码高亮、图片、HTML 预览、标题折叠、彩色表情
- ✅ 输入法组字内联显示（IMM32）
- ✅ UI Automation 文本模式，供读屏软件使用
- 🟡 微软拼音、搜狗拼音在真实 Windows 11 上的手工验证，步骤见 [docs/IME_TEST_PLAN.md](docs/IME_TEST_PLAN.md)

## 阶段 4：界面与功能迁移 ✅

- ✅ 标签页、文件树、大纲、全局搜索、命令面板、偏好设置、主题、14 种界面语言、快捷键
- ✅ 导出 HTML、PDF、打印、Pandoc 导入导出
- ✅ 自动保存、崩溃恢复、原版设置迁移
- ✅ 与原版逐屏对比并调整视觉细节（在 Wine 中截图对比）

## 阶段 5：测试与性能 🟡

- ✅ 核心测试、整应用界面测试、独立性能基准、原版对比脚本
- ✅ Windows Server 2025 上的完整基准数据，以及同类机器上的原版对比，见 [PERFORMANCE.md](PERFORMANCE.md)
- 🟡 启动后第一次粘贴 1 万字符：较快的处理器上全部低于 50 ms，较慢的处理器上部分文本超出
- ✅ 空闲内存与启动时间优化（目标 150 MB、1 秒）
- ⬜ 在真实 Windows 11 桌面上重复测量，尤其是滚动帧率

## 阶段 6：发布 🟡

- ✅ GitHub Actions：构建、测试、安装包、便携包、性能测试
- ✅ 安装程序与便携版在 CI 的 Windows Server 2025 上构建；安装、启动、升级、卸载由 `packaging/windows/verify.ps1` 检查
- ✅ 使用说明
- ⬜ 代码签名（需要证书；没有签名时 SmartScreen 会提示）
- ⬜ 在真实 Windows 11 上完成验收后，再讨论合并到 `develop`

## 阶段 7：超出原版的功能 🟡

- ✅ Typora 主题、历史版本、正文目录、各级标题折叠、公式引用、长图、智能标点、导出预设、Mica 背景
- ✅ 新图标
- ⬜ 在真实 Windows 11 上验收

## 接下来

1. 在真实 Windows 11 上运行便携版：输入法、高 DPI、多显示器、触控板、讲述人、长文档。
2. 在同一台电脑上运行性能基准，补上帧率数据。
3. 补齐缺失项：把用户导出主题用于 PDF、Vega-Lite 的其余变换。
