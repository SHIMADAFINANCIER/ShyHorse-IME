# 马头输入法更新与 GitHub 发布

## 使用更新

1.4 及更早版本没有自动检查功能。第一次请从[项目的正式发布页](https://github.com/SHIMADAFINANCIER/ShyHorse-IME/releases)下载 `Setup.exe`，保存设置、结束对局，按向导升级。请保留原小狼毫用户目录。升级前可以备份整个 Rime 用户目录，单独导出词库不会带上快捷键、快速输入或拼音学习记录。

从 2.0 开始，安装后的托盘程序默认在每次启动约一分钟后检查 GitHub 最新正式版。持续运行时每 24 小时再查一次。打开新手教程或英雄联盟对局在前台时会推迟自动检查。有新版时会显示 Windows 通知，右键菜单也会显示新版本号。Windows 开启免打扰时可直接看菜单。

- 右键马头托盘图标，取消勾选「自动检查更新」即可关闭后台检查。勾选状态保存在当前用户的 `HKCU\Software\MatouInput\Updates\AutoCheck`。
- 点「检查更新…」或新版本通知可主动检查。确认后才下载。下载时右键托盘可查看进度或取消。
- 校验成功后选择打开文件夹，双击其中的 `Setup.exe` 运行升级向导。程序不会自动启动安装包。文件保存在 `%LOCALAPPDATA%\MatouInput\Updates` 的独立子目录，升级完成后可删除对应的下载目录。
- 无网络、没有公开正式版或 GitHub 限流时，后台检查会静默结束，不影响输入和词库。主动检查会提示原因。可稍后重试，或到上方项目发布页手动下载。

这项功能由客户端定时查询 GitHub。腾讯云词库服务无权指定更新地址或安装包。关闭后台检查后，除非用户主动检查或确认下载，更新功能不会联网。更新请求不携带词库、输入内容、账号、登录凭据或设备编号。GitHub 和下载服务会像处理普通 HTTPS 请求一样接收网络地址及应用名。

## 首次发布 2.0

请先完成词库服务部署并准备能正常打开的 HTTPS 域名。在开发主仓库根目录运行 PowerShell，用自己的词库域名替换示例域名。

```powershell
.\tools\Build-CloudRelease.ps1 -Domain cloud.example.com
.\tools\Test-Release.ps1
```

`Build-CloudRelease.ps1` 先检查服务，再将对应地址打入客户端。只运行不带地址的 `Package.ps1` 可测试本地词库与更新功能，生成的包没有配置词条广场地址。正式发布前请重新执行带域名的构建，避免把未配置广场的同版本安装包分发出去。

1. `Test-Release.ps1` 会核对源码版本及安装包身份、版本和大小，并列出仓库、推荐标签、文件路径与 SHA-256。这里的本地检查不会发布任何内容。保留输出，整个发布过程使用同一次构建的文件。
2. 由维护者提交并推送已经验证的源码，再打开 [GitHub 新建发布页](https://github.com/SHIMADAFINANCIER/ShyHorse-IME/releases/new)。选择这次的提交，创建 `v2.0` 标签，填写标题和升级说明。后续版本同步修改 `src/rime/mafu.schema.yaml` 中的 `version`，标签例如 `v2.0.1`、`v2.1`。
3. 将主仓库根目录生成的 **`Setup.exe` 单独上传**，保持文件名及大小写。也可以加上 `dist\latest` 内对应版本的 ZIP。将这次发布标为 Latest，关闭预发布选项，确认附件上传完成后再发布。需要让匿名用户可以访问仓库的正式发布页。仅上传 ZIP、提交到 main 或只建标签，客户端都无法按此流程获取安装包。
4. 发布后在原目录运行以下只读核对命令。看到 `PublishedMatch` 为 `yes` 表示匿名接口的最新标签、文件地址、大小和摘要均与本机包相符。未通过时先排查，暂缓对外分发。

```powershell
.\tools\Test-Release.ps1 -Online
```

5. 在干净测试机上手动升级一份旧版，核对候选窗、原有词库、快捷键与词频学习。下一版发布时再用已安装的 2.0 实测托盘通知、下载和升级。相同版本不会弹出更新。修正已发出的版本请递增版本号重新发布，避免替换原文件后旧客户端无法察觉。

## 校验范围和故障处理

客户端只接受固定仓库的公开正式版。元数据上限 512 KiB，安装包上限 256 MiB，版本格式为两段或三段整数。不会下载同版本、低版本、草稿、预发布或缺少 SHA-256 的附件。下载仅接受预期的 GitHub HTTPS 地址和限定的资源域名，校验字节数、摘要、程序集名称 `MatouSetup` 及版本号，并交给 Windows 附件管理器检查。失败时不会启动文件。具体接口见 [GitHub 最新发布文档](https://docs.github.com/en/rest/releases/releases#get-the-latest-release)、[GitHub 发布附件文档](https://docs.github.com/en/rest/releases/assets#get-a-release-asset)和 [Microsoft 附件保存接口](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-iattachmentexecute-save)。

GitHub 返回的 SHA-256 可用于检查下载文件是否与发布资产一致。安装包和摘要均来自同一仓库，无法单独证明发布者身份。请保护维护者账号和发布权限，开启双重验证。此流程没有添加独立的代码签名证书。遇到系统拦截，请检查发布来源和系统安全提示，保留安全检查。

- 访问受限时，请稍后再试。不要把 GitHub 令牌打包给用户。
- 提示找不到正式版时，检查仓库是否公开、Latest 指向是否正确、附件名是否严格为 `Setup.exe`。
- 摘要或版本不匹配时，在发布所用的原始构建目录重新运行在线核对命令。检查是否上传了旧文件或在上传后又重新打包。
- 需要撤回问题版本时，先停止分发并更新 GitHub 的 Latest 指向，再发布更高版本的修复包。已经安装的客户端不会自动降级。
