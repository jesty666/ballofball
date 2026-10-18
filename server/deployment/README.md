# Docker 后端部署

正式入口：`http://ball.714217.xyz:7080`。WebSocket 为
`ws://ball.714217.xyz:7081`，UDP 为 `udp://ball.714217.xyz:7082`。
域名由用户维护 DDNS；客户端和业务服务返回的票据使用域名。

主机为 `root@ball.714217.xyz`，iStoreOS/OpenWrt x86_64。使用 Docker CLI，
无需安装 Compose。游戏目录 `/mnt/sata2-4/ballofball` 位于持久化磁盘：

- `data/business`：账号、会话、好友、组队、段位、战绩、业务大厅状态。
- `data/room-checkpoints`：房间权威状态、入场记录、结果 outbox。
- `secrets.env`：原有签名/内部访问密钥和服务配置，权限 600。
- `releases/<版本>`：构建内容、文件哈希、部署脚本、健康检查结果。
- `backups`：切换版本前停止游戏服务后生成的冷备份。
- `current`：当前通过健康检查的版本。

容器为 `ball-room` 和 `ball-business`，标签
`ball.owner=xyz.714217.ball`，配置 `unless-stopped` 自动重启、日志轮转、内存
和 CPU 限额。使用 host 网络以保留原生 IPv6/UDP。7080/7081 为 TCP，7082
为 UDP；`/internal` 路由必须携带内部密钥。两服务只共享本游戏的数据目录。

## 后续更新

先运行与改动对应的 .NET、Node 测试。示例命令使用本机已安装的运行时：

```sh
python3 tools/deploy-backend.py \
  --node /Users/orange/.local/share/ballofball/node-v24.21.0-darwin-arm64/bin/node \
  --stage-only
```

有 SSH ControlMaster 时增加 `--control-path <socket路径>`。脚本遵守普通
SSH 主机校验，不保存 SSH 密码。构建输出在 `work/backend-releases/<版本>`，
Node 原生依赖在 Linux 镜像内通过 lockfile 安装，不能复制 Mac node_modules。

查看隔离测试和镜像构建证据后，在服务器执行该版本中的脚本：

```sh
BALL_DEPLOY_ROOT=/mnt/sata2-4/ballofball \
  sh /mnt/sata2-4/ballofball/releases/<版本>/deployment/run-release.sh <版本>
```

不加 `--stage-only` 会在构建、上传、校验文件后直接切换。切换先停止业务服务、
再停房间服务，备份数据与密钥，然后启动房间、等待就绪、启动业务、检查完整健康。
每次更新保留持久化目录与密钥。脚本有部署锁并拒绝替换未标记的同名容器。
升级失败时保留备份和现场；不要在已经接受新写入后直接覆盖数据库或启动旧 Mac
副本。若需切换旧镜像，应先确认数据库向后兼容，并使用同一持久化目录。

## 验证范围

检查 `/health` 中 `roomHostReady`、`playerHistorySyncReady`、
`lobbyPersistenceReady` 均为 true，再用真实客户端验证登录、场景提交和操作回包。
HTTP 成功不能替代 UDP/WS 检查。同网段的全局 IPv6 测试不能作为跨公网测试。
无线 ADB 断开不影响后端部署和 APK 交付。

语音按服务端权威队伍划分频道：自由模式全局广播；团战仅本队玩家及正在观战该队
玩家的人收听，观战者不能发言。发言权和缓存按频道独立；读取音频必须同时满足
原始接收连接和当前频道权限，不依赖客户端隐藏通知。

初次迁移保留了原有 161 个账号及会话/社交/战绩，Linux 冷副本的全部表行数和
摘要与 Mac 冷备份相同，原密钥不变。初次正式版本为
`20261016T040726Z-1f3620`。原始迁移与测试证据在
`work/remote-gameplay-20261016`，其中 private/migration-private 不应发布。
