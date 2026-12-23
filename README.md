<p align="center"><img src="assets/ShyHorse.png" width="144" alt="马头输入法"></p>
<h1 align="center">马头输入法 · ShyHorse IME</h1>
<p align="center">马虽羞涩，言语犀利</p>

面向英雄联盟对局的 Windows 拼音输入法，基于小狼毫和 Rime。当前为 **0.6 测试版**。

## 候选与分段

![0.6 游戏候选窗](assets/候选窗预览.png)

在记事本或对局聊天框中，**1、2** 保留给正常输入，**3～6** 按优先级混排整句和分段替写。看右侧标签区分两种操作。整句直接上屏，分段只选当前词，后面的拼音留待继续选择。替写不足时，空位留给普通候选。

输入 `xialumeishan`，按 **5** 直接输入「下鹿没闪」，或按 **4 → 1** 选出「下鹿｜没闪」两段。按 Tab 先上屏「下鹿」，手动发送后重新打开聊天框，按空格取出「没闪」。详见[分段输入说明](分段输入说明.txt)。

## 安装、更新和移除

完整解压 `马头输入法-0.6.zip`，运行 **安装马头输入法.cmd**。需要安装宿主时，脚本从 [小狼毫官方 0.18.0 发行页](https://github.com/rime/weasel/releases/tag/0.18.0) 下载安装包、校验 SHA-256 后执行。小狼毫会注册为 Windows 输入法，并随登录启动。安装时需要管理员权限。已有小狼毫会直接复用，建议使用 0.18.0。

## 项目结构

| 目录 | 内容 |
| --- | --- |
| `lexicon/` | 人工维护的替写词表、保护词、游戏短语和拼音数据 |
| `src/rime/` | Rime 方案、候选过滤器和替写规则 |
| `src/candidates/` | Windows 游戏候选窗、托盘及本机通信 |
| `src/setup/`、`installer/` | C# 注册与卸载程序、安装和部署脚本 |
| `assets/` | 图标源文件、程序清单和候选窗预览 |
| `tools/`、`tests/` | 词库导出、编译、打包和分模块测试 |
| `legacy/clipboard/` | 旧版剪贴板工具及其测试，仅保留在开发仓库里 |
| `.build/`、`dist/` | 临时构建目录和发布包，Git 会忽略这两处产物 |

## 许可证

Copyright (C) 2026 ShyHorse IME contributors

马头输入法的自有代码按 [GNU 通用公共许可证第 3 版](LICENSE)（`GPL-3.0-only`）发布，不提供担保。发行包的 `source/` 目录包含本版本的对应源码、词表和构建脚本。

[小狼毫](https://github.com/rime/weasel)、[librime](https://github.com/rime/librime)、[librime-lua](https://github.com/hchunhui/librime-lua) 和 [朙月拼音](https://github.com/rime/rime-luna-pinyin) 各自适用上游许可证。安装脚本在需要时从官方发行页下载小狼毫。
