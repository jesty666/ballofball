# 房间 checkpoint 恢复

日期：2026-10-14。

2026-10-15 更新：源码已增加同 envelope 的准入元数据与两阶段入座屏障，旧票据和退役状态不再按下文的初版策略丢弃；迁移与验证范围见 [房间准入恢复](2026-10-15_room-admission-recovery.md)。后续本机部署与客户端证据见 [恢复汇总](2026-10-15_network-recovery-fencing.md)。

房间宿主现在会每 25 个权威 tick（约 1 秒）捕获一次 `MatchSimulationCheckpoint`，由后台写入 `BALL_CHECKPOINT_DIR`。写入使用临时文件加原子替换，文件名使用房间 ID 的 SHA-256，避免房间名影响路径。进程正常退出时会再捕获一次并等待写入完成。

checkpoint 只保存权威模拟：实体、彩豆、刺、玩家/队伍质量、分身与复活计时、AI/方向状态、tick、阶段、结果和随机操作流。网络会话、旧输入队列、ACK、增量窗口、观战目标和旧票据不保存。宿主启动时读取有效版本的 checkpoint，重建 `RoomActor` 并恢复模拟；客户端必须重新建立连接、拿新票据并完成新的完整基线，因此不会重放旧输入或旧分身动作。

`RoomRegistry.RemoveAsync` 会先停止房间而不写最终 checkpoint，再删除对应文件，避免已经关闭的房间在宿主重启后复活。局域网启动脚本默认将文件放在 `server/data/room-checkpoints`，也可以通过 `BALL_CHECKPOINT_DIR` 覆盖。

验证：`ROOM_CHECKPOINT_CHECKS PASS tick=4`。测试覆盖创建房间、固定 tick、flush、释放宿主、用同一目录新建宿主并恢复相同 tick。随后使用本机真实房间宿主做了进程级复测：`RESTARTCHECK` 在旧宿主停止前运行到 tick 35，生成 157775 字节 checkpoint；Node 服务保持运行，C# 宿主按标准启动脚本重启后重新列出该房间并继续推进，之后通过内部删除接口清理 checkpoint。该验证覆盖房间宿主和权威模拟，不代表 Node 业务进程的 lobby 内存状态会在独立重启后自动恢复；业务层持久化仍需单独接入。
