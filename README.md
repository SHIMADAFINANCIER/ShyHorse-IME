<p align="center"><img src="assets/ShyHorse.png" width="144" alt="马头输入法"></p>
<h1 align="center">马头输入法 · ShyHorse IME</h1>
<p align="center">马虽羞涩，言语犀利</p>

面向英雄联盟对局的 Windows 拼音输入法，基于小狼毫和 Rime。当前为 **0.7 测试版**。

## 安装与升级

运行 `马头输入法-0.7-Setup.exe`。如果下载了完整 ZIP，先解压并双击根目录下的同名程序。请在游戏外安装，使用原安装账户完成 Windows 管理员授权。

- 首次安装可以选择导入推荐词库和登录时启动对局候选窗。若未检测到小狼毫，向导会从 [小狼毫官方发行页](https://github.com/rime/weasel/releases/tag/0.18.0) 下载 0.18.0、核对 SHA-256 后安装。已有小狼毫会直接复用。
- 检测到 0.6 时可原地升级，第一次生成可编辑的推荐词库。升级早期 0.7 预览版时，完整未改动的 536 条推荐词会换成一条示例。自建词条、额外词库、已修改或清空过的推荐库都会保留。
- 设置窗口使用 Microsoft Edge WebView2 运行时。若系统缺少该组件，请安装 [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) 后重新打开设置。

## 个性化设置

右键系统托盘的马头图标，选择 **设置**。未启动托盘时，可从开始菜单打开「马头输入法游戏候选窗」。

- **词库管理**　可按原词、拼音、替写搜索。推荐词库和自建词库都可以改名、编辑或删除。填入完整拼音能让原词在相应输入下优先出现。保护词会阻止对应文字被替写。
- **替写与分段**　选中原词后添加替写，用上下箭头调整顺序并保存。点击字间位置设定上屏顺序，或将原词和替写分别拖进上下两行的格子。完整的同列配对会成为独立词条。仅设置分段不会自动创建单字词条。
- **候选窗位置**　拖动候选窗、点击画面或使用滑杆调整，点击「保存位置」。坐标按游戏窗口内可移动范围的百分比保存。
- **快捷键与综合**　可以更改分段、撤回、取消和提取等按键，控制对局候选、分段进度、替写标色和剩余拼音。设置内的对局试打只作本地模拟。

词库编辑器依据国服 16.24.8485056 对局聊天字体的字形范围检查缺字。缺字会显示为橙色方框并阻止保存。字体范围是该版本的快照，无法保证服务器接收或其他玩家的显示效果。

## 候选与分段

![0.7 游戏候选窗](assets/候选窗预览.png)

在 **设置 → 综合 → 候选比例** 中拖动滑杆，选择 1～6 个普通候选并保存。每页最多六项，默认 2 个普通候选，最多 4 个替写。整句与分段替写按优先级混排，实际不足时由普通候选补位。设为 6 个普通候选时，词库仍保留，输入时隐藏替写。

推荐词库只含「你家里人身体健康 → 你加里仁身体健康」。在记事本输入 `nijialirenshentijiankang`，默认按 **1** 选原句，按 **3** 选替写。也可以为替写设置分段，再按 Tab 先上屏首段。详见[分段输入说明](分段输入说明.txt)。

## 个人数据与卸载

个人配置存放在小狼毫用户目录，默认位置为 `%APPDATA%\Rime`。主文件为 `matou-profile.json`，上一版备份为 `matou-profile.json.bak`。输入引擎在下一次开始输入时读取生成的 `matou-user.tsv`。请通过设置修改词库，避免直接编辑生成文件。

从 Windows 已安装的应用或开始菜单启动卸载向导。默认保留个人数据。选择「同时删除个人词库和设置」会一并移除备份。只有确认小狼毫为本安装程序专用且未被其他方案使用，才可单独勾选卸载小狼毫。

## 本地构建

在 64 位 Windows 和 .NET Framework 4.8 环境下，从仓库根目录运行 `tools\Package.ps1`。首次构建从 NuGet 获取固定版本的 WebView2 SDK 并校验文件，后续复用本地缓存。安装程序与包含对应源码的 ZIP 输出到 `dist`。构建不会部署输入法。

在已安装小狼毫 0.18.0 的测试机上，可以运行 `tests\rime\RunRimeTest.ps1 -SingleOnly` 和 `tests\candidates\Test-GamePipe.ps1` 验证实际引擎与候选通信。构建后可在 `.build\tests` 下运行 `SettingsTest.exe`、`GameWindowTest.exe --offscreen` 和 `WizardTest.exe` 做独立界面测试。

## 项目结构

| 目录 | 内容 |
| --- | --- |
| `lexicon/` | `recommended.tsv` 是推荐库的唯一来源。旧版词表仅供 0.6 回归测试和历史工具使用 |
| `src/rime/` | Rime 方案、候选过滤器和替写规则 |
| `src/candidates/` | Windows 游戏候选窗、托盘及本机通信 |
| `src/settings/` | 设置窗口、个人配置、词库编辑与对局试打 |
| `src/setup/`、`installer/` | 图形安装、升级和卸载向导，系统注册与部署 |
| `assets/` | 图标源文件、程序清单和候选窗预览 |
| `tools/`、`tests/` | 词库导出、编译、打包和分模块测试 |
| `legacy/clipboard/` | 旧版剪贴板工具及其测试，仅保留在开发仓库里 |
| `.build/`、`dist/` | 临时构建目录和发布包，Git 会忽略这两处产物 |

## 许可证

Copyright (C) 2026 ShyHorse IME contributors

马头输入法的自有代码按 [GNU 通用公共许可证第 3 版](LICENSE)（`GPL-3.0-only`）发布，不提供担保。发行包的 `source/` 目录包含本版本的对应源码、词表和构建脚本。

[小狼毫](https://github.com/rime/weasel)、[librime](https://github.com/rime/librime)、[librime-lua](https://github.com/hchunhui/librime-lua) 和 [朙月拼音](https://github.com/rime/rime-luna-pinyin) 各自适用上游许可证。安装脚本在需要时从官方发行页下载小狼毫。
