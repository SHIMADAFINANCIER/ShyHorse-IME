# 在腾讯云部署马头输入法词条广场

**普通用户只安装 Windows 输入法，无需安装数据库、Docker、WSL 或 .NET SDK。** 本文供维护广场的人使用。MongoDB、API 和 HTTPS 服务都运行在腾讯云的同一台服务器上。部署后制作安装包的电脑可以关机。客户端本地输入、个人词库与快速输入不依赖服务器。

| 要准备的东西 | 具体选择 |
| --- | --- |
| 腾讯云实例 | 轻量应用服务器 Lighthouse，2 核 2 GB，Docker CE 应用模板，Ubuntu Server 24.04 LTS，x86_64，符合 [MongoDB 的 CPU 要求](https://www.mongodb.com/docs/manual/administration/production-notes/)，支持 AVX。 |
| 公网域名 | 例如 `dict.example.com`。务必换成自己控制的域名。添加 A 记录指向实例公网 IPv4。没有可用的 IPv6 就不要添加 AAAA。先用直连解析。 |
| 入站防火墙 | 对外开放 TCP 80、443。SSH 的 TCP 22 仅允许管理电脑当前公网 IP。确认新 SSH 会话可登录后再收紧原规则。不要开放 8080、27017、2019 或 Docker 管理端口。 |
| 登录 | 准备实例的 SSH 私钥、登录名和公网 IP。不要公开密钥或把密钥放在项目内。 |

腾讯云的 [Docker CE 模板说明](https://cloud.tencent.com/document/product/1207/60423) 和 [防火墙说明](https://cloud.tencent.com/document/product/1207/44577/) 提供了控制台入口。选择中国内地地域时，请先按 [腾讯云 ICP 备案指引](https://cloud.tencent.com/document/product/1207/45756) 确认并办理适用的备案或接入手续，核实开放用户投稿所需的运营要求。**上传成功立即公开**，上线前请提供联系、举报和删除渠道，并安排处理下架请求。

### 2 核 2 GB 已内置的配置

使用含镜像的离线部署包，避免服务器编译时挤占内存。不要在同一台服务器另装 MongoDB、编译工具或占用大量内存的面板。三个容器共享两核，配置已在 `deploy/compose.yaml` 中，无需手动修改。

| 容器 | 内存上限 | 进程配置 |
| --- | ---: | --- |
| MongoDB | 704 MiB | WiredTiger 缓存参数 0.26 GB，索引构建内存预算 64 MB |
| ASP.NET Core API | 448 MiB | 工作站 GC，托管堆上限 256 MiB |
| Caddy | 96 MiB | Go 运行时软限制 64 MiB |

[容器内存上限](https://docs.docker.com/engine/containers/resource_constraints/)合计 1248 MiB，以 2048 MiB 计，留约 800 MiB 给 Ubuntu、Docker 和其他开销。实际可用内存看 `free -h`。[MongoDB 缓存](https://www.mongodb.com/docs/manual/reference/program/mongod/)、[索引构建](https://www.mongodb.com/docs/manual/reference/parameters/)、[.NET GC](https://learn.microsoft.com/en-us/dotnet/core/runtime-config/garbage-collector) 和 [Go 内存限制](https://pkg.go.dev/runtime) 各自覆盖进程内存的一部分。日常健康检查只用容器内 Bash 发起 TCP 或 HTTP 请求。备份和恢复在低峰期串行处理两个集合。

## 1. 在 Windows 准备部署包

如果拿到了 `shyhorse-cloud-offline.tar.gz` 和同名的 `.sha256` 文件，直接跳到第 2 步。需要重建时，在项目根目录打开 PowerShell 7，启动 Docker Desktop 的 Linux 容器模式后运行

```powershell
.\deploy\Bundle.ps1 -OfflineImages
```

输出在 `dist\cloud\`，包含 API、MongoDB 和 Caddy 的 Linux 镜像及对应项目代码。构建电脑首次需能读取 Docker 镜像仓库和 NuGet。服务器加载镜像时无需下载开发依赖，签发证书仍需联网。仅运行 `.\deploy\Bundle.ps1` 会生成源码包，请留作开发用。

## 2. 上传文件并登录

在 Windows PowerShell 执行。将私钥路径、登录名、IP 地址和文件所在目录替换为实际值。首次连接时先核对服务器主机指纹。

```powershell
$key = "$HOME\.ssh\lighthouse.pem"
$server = 'ubuntu@203.0.113.10'
Set-Location .\dist\cloud
scp -i $key .\shyhorse-cloud-offline.tar.gz .\shyhorse-cloud-offline.tar.gz.sha256 "${server}:"
ssh -i $key $server
```

## 3. 在服务器安装

以下命令只在新服务器上执行。先确认 `docker compose version` 能显示版本，`sha256sum` 显示 OK，`getent` 输出的地址是实例公网 IP，80 和 443 没有被其他程序占用。若任一步失败，先按文末排查。

```bash
cd ~
sudo docker compose version
free -h
df -h /opt
sha256sum -c shyhorse-cloud-offline.tar.gz.sha256
getent ahostsv4 dict.example.com
sudo ss -lnt '( sport = :80 or sport = :443 )'
```

将下面的 `dict.example.com` 换成实际域名。这里无需填写 `https://`。脚本拒绝示例域名。

```bash
sudo mkdir /opt/shyhorse-2.0
sudo tar --no-same-owner -xzf shyhorse-cloud-offline.tar.gz -C /opt/shyhorse-2.0
cd /opt/shyhorse-2.0
sudo bash deploy/cloud.sh install dict.example.com
sudo bash deploy/cloud.sh status
```

安装脚本在服务器生成 3 个独立随机密码或令牌，保存在仅拥有者可读写的 `deploy/.env`。**把这份文件加密备份到服务器以外，和数据备份分开放。** 请勿运行会打印密钥的 `docker compose config`，也不要分享容器完整配置或将 `.env` 发给客户端。MongoDB 的初始化用户仅在首次空卷启动时创建。修改 `.env` 里的数据库密码不会同步修改数据库中的密码。

Caddy 负责 HTTPS。MongoDB 和 API 均不映射到宿主机端口。Caddy 只转发健康检查、词条广场列表与上传、导入计数接口。管理命令在 API 容器内部访问回环地址并携带管理令牌。API 只使用当前数据库的读写账号，初始库名为 `shyhorse`。详见 [Caddy 自动 HTTPS 条件](https://caddyserver.com/docs/automatic-https)、[Compose 网络](https://docs.docker.com/compose/how-tos/networking/) 和 [MongoDB 官方镜像的初始化说明](https://github.com/docker-library/docs/blob/master/mongo/README.md)。

## 4. 从外网验收，再制作 Windows 安装包

在 Windows 上另开 PowerShell 7，回到项目根目录。将域名换成实际值，只填域名。

```powershell
.\tools\Build-CloudRelease.ps1 -Domain dict.example.com
```

脚本先核对 HTTPS 证书、`/healthz` 的数据库就绪状态、`/api/v1/entries` 的热门列表和 `/admin/entries` 的 404 响应，通过后才会制作并检查安装包。只想验证网络时，命令末尾加 `-CheckOnly`。若有证书错误或管理路径可从外网读取，先停止服务并排查。不要关掉证书校验。

客户端仅需 HTTPS 根地址。不要加 `/api`、数据库地址或密钥。请先在测试电脑升级，上传一条可公开的分段示例。在“最新”中确认原句和替写完整、拼音和分格保留、每个替写单列，分段不会变成多条。再用另一份测试配置单条或勾选批量导入，确认新增后次数变化，取消或重复导入不会加次数。最后验证断网时本地输入，按项目的 GitHub Releases 流程发布客户端。广场和客户端更新各自独立。

## 5. 查询与下架

以后每次 SSH 登录先执行 `cd /opt/shyhorse-2.0`。上传一本词库会按完整方案加入同一个广场，不公开本地库名，也不记录上传者。一个原词有多个完整替写时，每个替写是一个可单独导入和下架的方案。常用词和保护词即使没有替写也能独立存在。管理列表按最新排序，每页 10 条，第二行示范关键词搜索。

```bash
sudo bash deploy/cloud.sh list 1
sudo bash deploy/cloud.sh list 1 '关键词'
id='替换成列表里的24位方案ID'
sudo bash deploy/cloud.sh show "$id"
```

核对原词、替写、拼音、分格和分段后，如需下架，运行 `sudo bash deploy/cloud.sh delete "$id" --confirm`。删除只移除该方案的在线记录，其他人已导入的副本、导入事件和旧备份仍可能保留。同样的内容也可能被重新上传。

每次上传最多 2 MiB、2000 个原词，每个原词最多 32 个替写。默认每个来源 IP 每分钟限 10 次投稿、30 次计数上报和 120 次读取。公开列表默认按导入次数排序，同次数的最新在前。客户端仅对保存成功的新增方案上报事件 ID 和方案 ID。事件去重能避免同次上报重试重复加数，不能验证每次匿名请求是否来自真实用户。网络转发、限流和系统排障仍可能接触来源 IP 等请求信息。上线前应告知用户公开范围、保存和删除方式。

定期查看 `sudo docker stats --no-stream`、`free -h`、`df -h` 以及腾讯云流量和费用告警。上传整库占用客户端上行和服务器入站带宽，浏览列表占用服务器出站带宽。网络较慢时可把较大的词库拆成小批上传。导入事件会随使用增长。如果内存长期接近上限、容器频繁重启或接口持续限流，请检查异常流量和服务日志，必要时扩容。

## 6. 备份与恢复

以下命令在第 3 步的部署目录 `/opt/shyhorse-2.0` 执行，登录后先进入这个目录。请一直使用同一套 `deploy/.env` 和服务配置。归档包括公开方案、导入次数和用于防止重复计数的事件记录。还需单独保管配置和部署包。早期试验版的整库分享不会自动出现在广场上，旧格式备份也不能直接恢复到广场。

在低峰期运行 `sudo bash deploy/cloud.sh backup`。它暂停 API 避免写入，使用 [mongodump](https://www.mongodb.com/docs/database-tools/mongodump/) 导出当前库的 `entries` 和 `importEvents`，随后尝试恢复 API。用 `sudo bash deploy/cloud.sh check` 确认已恢复。定期把 `deploy/backups/` 下的归档和校验文件加密复制到异地。归档本身只有压缩，没有加密。不要把唯一备份留在同一台云服务器。以下命令可用来核对已有文件。

```bash
sudo ls -lh deploy/backups/
```

恢复时仅使用来自自己且可信的同版本备份。新机器先执行安装，确认空服务正常。把归档和校验文件放在一起，再运行下面的命令。路径相对于 `deploy/`，也可以使用绝对路径。

```bash
sudo bash deploy/cloud.sh restore backups/替换为备份名.archive.gz
```

脚本会校验摘要，暂停 API，在 MongoDB 内单独建立暂存库和该库的读写账号。然后使用 [mongorestore](https://www.mongodb.com/docs/database-tools/mongorestore/) 仅恢复上述两个集合，检查索引并打印方案和事件总数。结束后 API 仍使用原库。请核对数量，评估备份时间之后的新投稿、导入和下架记录。备份、恢复期间无法访问广场，耗时取决于数据量。

**切换会让广场和导入计数一起回到备份时点。** 先备份当前数据，再按脚本输出执行 `sudo bash deploy/cloud.sh activate shyhorse_restore_… --confirm`，记下输出的原库名和回退命令。脚本会在 `deploy/.env` 里更新数据库名，重建 API 容器，保留原库。新库启动检查失败会尝试切回原库。手动回退也用同一个 `activate` 命令，把数据库名换成记录的原库名。完成后运行 `check` 和 `list`，重新处理必要的下架请求，并更新配置备份。暂存库和原库不会自动删除，应结合留存政策与磁盘容量管理。

## 升级和常见故障

- **升级服务端**。保留旧部署包，先备份，再将同类型的新版归档解压至原部署目录，保留 `deploy/.env` 和 `deploy/backups/`。运行 `sudo bash deploy/cloud.sh up`。同机沿用固定项目名和数据卷。若数据库结构仍兼容，可重新解压旧包并执行 `up` 回退程序。若从离线包改用源码包，先把旧的 `deploy/images.tar` 移到部署目录外，否则会继续加载旧镜像。
- **服务下线**。运行 `sudo bash deploy/cloud.sh stop`。重新启动用 `sudo bash deploy/cloud.sh up`。不要使用 `down -v` 或清理数据卷。
- **找不到 Compose**。按 [Docker 官方插件说明](https://docs.docker.com/compose/install/linux/) 安装新版 Compose 插件，确认支持 `up --wait`。检查服务器有 Bash、OpenSSL、curl、flock 和标准 Ubuntu 工具。
- **签发证书失败**。检查 A 和 AAAA、备案与 DNS 生效情况、服务器时间、对外 TCP 80/443 和访问证书机构的出站网络。等待后运行 `sudo bash deploy/cloud.sh check`。
- **容器未就绪**。运行 `sudo bash deploy/cloud.sh status`、`sudo bash deploy/cloud.sh logs`、`df -h`。先查 MongoDB，再查 API 和 Caddy。日志可能含请求信息，分享前请脱敏。已有数据卷却缺少密码时请找回原配置，切勿清卷重装。
- **备份中断**。检查磁盘，确认 `status` 中 API 处于运行状态。必要时运行 `up` 再执行 `check`。只接受完整归档和匹配的校验文件。
