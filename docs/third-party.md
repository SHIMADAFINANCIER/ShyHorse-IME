# 第三方组件与许可证

马头输入法的自有代码采用 [GPL-3.0-only](../LICENSE)。以下按组件的提供方式列出依赖。各组件的版权、许可条件和声明以所用版本的原文为准。

## 随安装程序分发

设置窗口使用 [Microsoft.Web.WebView2 1.0.2903.40](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.2903.40) 的三个文件。它们采用 [BSD 三条款许可证](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.2903.40/License)，版权归 Microsoft Corporation 所有。

| 文件 | 用途 |
| --- | --- |
| `Microsoft.Web.WebView2.Core.dll` | 连接 WebView2 运行时，处理设置页面与本地程序的通信 |
| `Microsoft.Web.WebView2.WinForms.dll` | 在 Windows 窗体中承载设置页面 |
| `WebView2Loader.dll` | 查找并加载本机的 WebView2 运行时 |

[依赖获取脚本](../tools/Restore-WebView.ps1) 从同一 SDK 包中提取许可和声明。安装目录内的 `WebView2-LICENSE.txt` 保留微软许可原文，`WebView2-NOTICE.txt` 保留上游第三方声明，其中列有 Antlr3.Runtime 3.5.2-rc1 和 StringTemplate4 4.0.9-rc1（均为 BSD 三条款）。这两项由 SDK 上游声明，马头输入法没有另行打包这两个库。

## 小狼毫与 Rime

`Setup.exe` 内置[小狼毫 0.18.0 官方发行版](https://github.com/rime/weasel/releases/tag/0.18.0)的原始安装包 `weasel-0.18.0.0-installer.exe`，未作修改。[安装脚本](../installer/Install-Mafu.ps1)优先使用已有的小狼毫。未检测到时，向导会在本地[校验安装包](../installer/Get-WeaselInstaller.ps1)并离线安装。文件缺失或校验失败时，向导会停止并提示重新获取完整的 `Setup.exe`。

- 官方文件的 SHA-256 为 `F2EEBDC008DF4516A3392FB581885974A1AF4A66AEF8609BBDC9F7910B9943A8`。
- 小狼毫的[对应版本源码与构建说明](https://github.com/rime/weasel/tree/0.18.0)、[子模块清单](https://github.com/rime/weasel/blob/0.18.0/.gitmodules)及[许可证](https://github.com/rime/weasel/blob/0.18.0/LICENSE.txt)由 Rime 项目提供。获取包含子模块的源码可运行 `git clone --recursive --branch 0.18.0 https://github.com/rime/weasel.git`。

以下列出马头输入方案使用的主要组件，具体版本及完整依赖以本机小狼毫发行包为准。

| 组件及上游项目 | 用途 | 上游许可 |
| --- | --- | --- |
| [小狼毫 Weasel](https://github.com/rime/weasel) | Windows 输入法前端和方案部署 | GPL-3.0 |
| [librime](https://github.com/rime/librime) | Rime 输入引擎 | BSD-3-Clause |
| [librime-lua](https://github.com/hchunhui/librime-lua) | 在 Rime 中运行 Lua 处理器、翻译器和过滤器 | BSD-3-Clause |
| [Lua](https://www.lua.org/license.html) | 执行替写匹配和分段规则 | MIT |
| [朙月拼音](https://github.com/rime/rime-luna-pinyin) | 提供基础拼音方案和词典 | LGPL-3.0 |
| [Rime 基础配置](https://github.com/rime/rime-prelude) | 提供默认配置、按键绑定和符号表 | LGPL-3.0 |
| [OpenCC](https://github.com/BYVoid/OpenCC) | 供 Rime 的简繁转换过滤器使用 | Apache-2.0 |

## Windows 运行环境

- [.NET Framework 4.8](https://dotnet.microsoft.com/en-us/download/dotnet-framework/net48) 提供 Windows 窗体、绘图等系统组件。图标制作工具及旧版剪贴板工具还使用 WPF。
- [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) 提供设置页面所需的浏览器运行环境。它单独安装和更新，适用微软的运行时许可。

## 可选的云端服务

Windows 安装程序只附带服务端项目源码，使用者无需在个人电脑上安装数据库或 Docker。运营者可单独制作带 Linux 镜像的离线部署包，供自己的服务器导入。请将含镜像的部署包与面向用户的客户端分开保管，保留镜像和组件原有声明。服务依赖包括以下项目。

- [ASP.NET Core 与 .NET 运行时镜像](https://github.com/dotnet/dotnet-docker) 运行服务和管理工具。
- [MongoDB .NET 驱动](https://github.com/mongodb/mongo-csharp-driver) 连接 [MongoDB Community](https://www.mongodb.com/legal/licensing/server-side-public-license) 数据库。
- [Caddy](https://github.com/caddyserver/caddy) 提供 HTTPS 和反向代理。

## 字体和词表

[对局字形范围表](../src/settings/ProfileGlyphs-16.24.8485056.json) 记录国服 16.24.8485056 版本聊天字体的 Unicode 码位范围，供编辑词条时提示缺字。安装程序不包含游戏字体文件。

[推荐词库](../lexicon/recommended.tsv) 提供初始示例，[拼音对照表](../lexicon/pinyin/拼音对照表.tsv) 用于生成输入规则。旧版短语和替写表仅供历史工具与回归测试使用。当前仓库没有为拼音对照表和旧版词表单独标注来源及许可，不能据此推定第三方授权。

[返回项目首页](../README.md)
