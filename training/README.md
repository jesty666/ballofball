# 团战 AI 模型训练

本目录在本机训练 **纯人机队伍** 的协作策略。直接引用 `server/domain/Ball.Domain.csproj`，与游戏服务器使用同一份 `MatchSimulation`。不连接账号数据库、游戏服务器或真人对局，也不会自动部署模型。

当前是 **MA-POCA 战术选择模型**：网络选择发育、追击、撤退、炸刺、送球、合并；安全移动、瞄准和合法操作由训练专用执行器完成。它不是端到端动作模型，也尚未达到真人水平。固定两组搭档和一名游走补给者，真人队伍继续由现有规则负责送球，不参与本轮模型训练。

## 环境

- Apple Silicon Mac，独立 Python **3.10.12**，PyTorch **2.2.2**，CPU **2 线程**。
- [Unity ML-Agents Release 23](https://github.com/Unity-Technologies/ml-agents/releases/tag/release_23_tag)，固定提交 `a2777719560e4676be99e2ea128c5eb1fbeb3dbb`。该官方提交中的 Python 包版本实际报告为 `1.2.0.dev0`。
- 使用官方 `BaseEnv` 和 `SimpleEnvManager` 接口，把一个 C# 进程中的四个独立对局打包交给训练器。`SimpleEnvManager` 适合目前的小规模试训；大规模训练需要多进程环境管理。
- 无须打开 Unity Editor，也不向 Unity 客户端安装 ML-Agents 包。依赖安装在 `~/.local/share/ballofball/ml-training/`。

```sh
python3 training/setup_macos.py
# 网络较慢时可指定 PyPI 镜像：
python3 training/setup_macos.py --index-url https://pypi.tuna.tsinghua.edu.cn/simple

~/.dotnet/dotnet build training/simulator/Ball.Training.csproj -c Release
```

启动脚本校验 micromamba、PyTorch 下载的 SHA-256 和工具包提交；其余 Python 包版本固定在 `requirements-macos-arm64.txt`。当前 grpcio 1.53.2 官方 universal2 轮子内部的 WHEEL 错标为 x86_64，新 pip 的 `check` 会报兼容标签问题；实际二进制同时包含 arm64，已验证原生导入。脚本只对这一条已核实的问题记录例外，其余依赖错误仍失败。此处使用本地 stdio 环境，不使用 gRPC 传输。

## 训练、验证

以下命令均在仓库根目录执行，输出目录必须使用新的名称。`work/` 已在 Git 忽略列表中。

```sh
~/.local/share/ballofball/ml-training/python/bin/python training/python/test_environment.py \
  --output work/my-ai/environment-tests

~/.local/share/ballofball/ml-training/python/bin/python training/python/train.py \
  --output work/my-ai/pilot

~/.local/share/ballofball/ml-training/python/bin/python training/checks/verify_artifacts.py \
  --run work/my-ai/pilot --output work/my-ai/export-check

~/.local/share/ballofball/ml-training/python/bin/python training/python/evaluate.py \
  --model work/my-ai/pilot/TeamTacticsV1.onnx --output work/my-ai/evaluation
```

训练输出 PyTorch 检查点（含优化器）、ONNX 模型、TensorBoard、逐局统计、配置、源码哈希和依赖版本。默认首轮上限 102,400 个**单智能体决策步**；四局共 20 个智能体，不能把这个数当作完整游戏局数。训练器按轨迹边界结束，实际步数会略高于上限。

`--resume` 从同一目录的检查点继续，`--steps` 指定新的**累计**步数上限。环境和源码哈希不匹配会拒绝续训。环境对局重新开局，不恢复旧对局/RNG/未提交轨迹，因此不是逐位复现的续跑。更换训练种子或阶段长度要保留实际 `--config`；续训参数另存 `resume-*.json`，原始清单不覆盖。请勿续训时同步评估同一个会被覆盖的模型文件。

源码边界修复后，可以显式用 `--initialize-from <可信本地训练目录>` 开启新一轮：严格检查策略网络形状，加载策略、价值网络和优化器，重置本轮步数，保存父检查点的 SHA-256。该方式不宣称环境连续或旧模型已适配新规则；仍需重新评估。

```sh
# 新增经验；仍使用同一份环境契约。
~/.local/share/ballofball/ml-training/python/bin/python training/python/train.py \
  --output work/my-ai/pilot --resume --steps 512000

# 本次的第二阶段使用 team-poca-full.json：完整 720 秒对局、新训练种子。
# 此配置中的 parent_run/hash 是本次试训的溯源数据，不是通用的自动复制命令。

# 兼容的显式迁移示例：新目录、新清单，重新计算本轮步数。
~/.local/share/ballofball/ml-training/python/bin/python training/python/train.py \
  --config training/configs/team-poca-refine.json --initialize-from work/my-ai/pilot \
  --output work/my-ai/next
```

## 环境和奖励契约

- 40 人、8 队、每队 5 人；开局/复活 50 积分；菜豆 3,400、刺球 18；完整对局 720 秒，25 Hz。第一阶段在 120 秒截断，按 interrupted 回报并做价值引导，不伪造胜利；第二阶段训练完整对局。
- 每 10 个权威 tick 决策一次（0.4 秒），每个 tick 仍产生正常移动/分身/吐球命令；所有质量、冷却、保护和吞噬条件由原模拟器判定。
- 控制一队的五个成员，其他七队使用现有高级规则 AI。训练队五个槽位全部作为外部控制，避免队内规则 AI 误把模型当真人并额外送球。训练不触及生产匹配中的真人标志。
- 64 维有界观测：自身、固定角色、搭档、局部敌人/危险、刺、菜豆密度、上次战术和公开队伍积分。敌方球的感知限制为 55 个世界单位；队友方向和排行榜积分属于可见游戏信息。
- 单球上限与玩家/队伍合计不同，合计积分超过 30,000 时特征也会归一化截断；额外测试覆盖该边界。
- 六个战术动作带合法性掩码；发育动作始终可用。搭档关系固定，只有补给角色可送球，送球到动作质量下限后回去发育，最大分身体积到 180 再回来。禁止向敌人或无关队伍送球。
- 队伍奖励为 `(队伍积分变化 − 本次复活赠送积分) / 500 + 敌方整人淘汰数 × 0.1`；没有队友转移/互吞奖励。另有轻微个体死亡、方向反转和频繁换战术惩罚。方向反转按同一存活球的实际速度衡量。
- 每次复活分配新 agent ID，死亡通过 TerminalSteps 上报；同队共享 group ID。每次环境重置重新分配 group ID。

## 对照与上线路径

`evaluate.py` 使用与训练分离的种子：500000 起的 120 秒样本和 600000 起的完整对局。分别比较：原高级规则 AI、相同执行器的手写战术选择、训练后的确定性 ONNX 策略。初始门槛要求两种时长下均优于两种对照，且排名、死亡数不退化；小样本通过也不等于可以上线。

当前基础评估只有一个受控队伍对抗七支规则队，并非模型自我对弈。上线前仍需更多种子、不同强度对手、自我对弈/交叉对手验证、完整对局稳定性，以及服务器模型推理的预算、故障回退和检查点兼容实现。**目前线上继续使用原有规则 AI。**

本次试训结果见 [2026-10-17 训练记录](../docs/2026-10-17_team-ai-model-training.md)。前两轮的源码和已编译模拟器另存 `work/ml-training-20261017/frozen-v1/`，可以复现边界保护修复前的环境。
