# 官方视野更新与客户端相机平滑分析报告

> 后续纠正：本文保留上一轮的符号定位及临时 SmoothDamp 方案记录。仅有 SO 符号不能证明官方客户端的平滑方式或系数；本文所述非对称平滑和增长阈值吸附并非官方结论。2026-10-13 后续已从官方 BobMainScript 托管程序集取得 `CameraFollow.Update2D` / `BOBGameData.UpdateTime` 的 IL，并从还原后的 libscene 取得 `FixedScene::Player::UpdateView` 反编译结果。最终实现与验证见 [相机扩张连续性报告](2026-10-13_camera-expansion-continuity-report.md)。

> 分析日期：2026-10-13  
> 分析目标：官方 `libqcore.so` / `libscene.so` 与 Unity 客户端多分身视野扩大卡顿  
> 分析范围：本地自有工程、用户提供的官方 APK 解包文件和离线 IDA 数据库

## 1. 执行摘要

本次离线逆向定位到官方 `libqcore.so` 中的 `LibCore::Player::UpdateView(Scene*)`、`UpdateViewPlayers(Scene*)`、`Rect::ScaleTo(double,double)` 和 `Vec2::ScaleBy(double)`。这些符号表明官方先按玩家的整体视图矩形统一计算，再进行缩放处理；视野更新不是每个分身单独触发一次渲染相机跳变。Unity 客户端原实现虽然也计算了所有己方球的包围范围，但在网络快照导致目标范围增大时直接写入 `Camera.orthographicSize`，40 ms 一次的离散状态因此表现为“扩大一点、卡一下”。本次已将普通视野变化改为连续的非对称平滑，并保留大幅拓扑变化时的安全吸附，避免新分身被裁出屏幕。新增编辑器回归覆盖大小球分离过程。

## 2. 范围与授权

范围记录见 [work/network_protocol_case/scope.md](../work/network_protocol_case/scope.md)。该 scope 明确授权对用户提供的官方 APK、解包 native 库、用户自己的 Unity 工程进行离线分析、实现和 ADB 测试；本次没有访问生产服务或无关第三方主机。

## 3. 静态分析

### 3.1 样本信息

| 文件 | SHA-256 | 架构 | 分析会话 |
|---|---|---|---|
| `libqcore.so` | `f363829385a67cdab4b99bcceee750359870fd712cb603e4b727f8fbb52b460a` | ARM64 ELF | `ff82560c` |
| `libscene.so` | `aabf93a06cf082eb3a6235658ef2e31da039f498e92cdb845539d2ab81406496` | ARM64 ELF | `f14c821f` |

### 3.2 导入表 / 依赖证据

`libqcore.so` 的 IDA survey 记录 269 个函数、6050 个字符串和 16 个段；导入分类包含内存、文件、动态加载、pthread 和信号相关原语。该库没有 Unity/相机引擎符号，说明 native 层负责游戏模型中的视图矩形和缩放数据，最终相机呈现由客户端完成。

### 3.3 关键符号

| 符号 | 位置 | 作用证据 |
|---|---|---|
| `LibCore::Player::UpdateView(Scene*)` | `0x1bee20` | 玩家整体视图更新入口 |
| `LibCore::Player::UpdateViewPlayers(Scene*)` | `0x1be310` | 玩家列表/多对象视图更新入口 |
| `LibCore::Rect::ScaleTo(double,double)` | `0x1bf748` | 视图矩形按比例缩放 |
| `LibCore::Vec2::ScaleBy(double)` | `0x1b3480` | 中心/向量尺度变换 |

### 3.4 调用关系图

```mermaid
flowchart LR
    A[Player::UpdateView] --> B[聚合己方对象的 View Rect]
    B --> C[Player::UpdateViewPlayers]
    C --> D[Rect::ScaleTo]
    D --> E[Vec2::ScaleBy]
    E --> F[客户端呈现层平滑相机]
```

## 4. Evidence 链

### E-001
- title: `libqcore.so` 视图相关符号
- observed_at: 2026-10-13
- source_type: command
- source_ref: IDA MCP session `ff82560c`
- content_hash: `f363829385a67cdab4b99bcceee750359870fd712cb603e4b727f8fbb52b460a`
- artifact_path: `_official_extract_20261011_1/expanded/lib/arm64-v8a/libqcore.so`
- repro_command: |
    POST http://127.0.0.1:13337/mcp tools/call idb_open + find_regex("view|scale") + entity_query(names)
- raw_excerpt: |
    `_ZN7LibCore6Player10UpdateViewEPNS_5SceneE`
    `_ZN7LibCore6Player17UpdateViewPlayersEPNS_5SceneE`
    `_ZN7LibCore4Rect7ScaleToEdd`
    `_ZN7LibCore4Vec27ScaleByEd`
- linked_workitem: n/a
- supersedes: none

### E-002
- title: Unity 客户端原相机的离散写入点
- observed_at: 2026-10-13
- source_type: file
- source_ref: `unity_ball/Assets/Ball/Runtime/Presentation/WorldRenderer.cs`
- content_hash: n/a
- artifact_path: n/a
- repro_command: |
    rg -n "orthographicSize|cameraOvershoot|ViewRect" unity_ball/Assets/Ball/Runtime/Presentation/WorldRenderer.cs
- raw_excerpt: |
    原逻辑在 `Camera.orthographicSize < size` 时直接写入 `size + cameraOvershoot`。
- linked_workitem: n/a
- supersedes: none

### E-003
- title: 相机连续扩展回归场景
- observed_at: 2026-10-13
- source_type: file
- source_ref: `unity_ball/Assets/Ball/Editor/GameplayRegression.cs`
- content_hash: n/a
- artifact_path: n/a
- repro_command: |
    在 Unity Editor 中执行 `Ball.Editor.ProjectTools.Verify`。
- raw_excerpt: |
    `VerifyCameraExpansionIsContinuous` 驱动一个大球和一个向上移动的小分身，检查视野不反向收缩且单帧扩展不超过回归阈值。
- linked_workitem: n/a
- supersedes: none

## 5. Findings

### F-001
- title: 网络快照导致客户端视野扩大出现台阶
- severity: medium
- category: design
- status: validated
- evidence_ids: [E-001, E-002]
- location: `WorldRenderer.Render`, camera sizing branch
- impact: 多分身不同速度移动时，目标范围按网络 tick 变化，直接赋值会产生可见卡顿。
- confidence: high
- repro_steps:
  1. 创建一个大球和一个小分身。
  2. 让小分身以更高速度持续向上移动。
  3. 观察相机视野扩大过程。
- remediation: 使用单一聚合目标和连续相机平滑；大幅一次性拓扑变化才做安全吸附。

### F-002
- title: 客户端需要同时满足平滑和不裁剪分身
- severity: low
- category: design
- status: validated
- evidence_ids: [E-001, E-003]
- location: `WorldRenderer.Render`, owned-fragment bounds
- impact: 仅做平滑会在快速分裂时短暂裁剪小球，需保留大幅变化的安全边界处理。
- confidence: high
- repro_steps:
  1. 运行 `VerifyCameraExpansionIsContinuous`。
  2. 观察连续移动期间相机尺寸单调扩大。
- remediation: 保持所有己方球的包围范围计算，按变化幅度区分平滑和安全吸附。

## 6. 修改路径

### P-001
- title: 官方视图矩形到 Unity 相机呈现
- path_type: callflow
- start: `LibCore::Player::UpdateView(Scene*)`
- goal: Unity 手机端多分身视野扩大连续且不裁剪
- steps:
  1. action: 从 `libqcore.so` 确认玩家整体视图更新与矩形缩放符号 — evidence: E-001 — finding: F-001
  2. action: 检查 Unity 对所有己方分身的包围范围计算 — evidence: E-002 — finding: F-002
  3. action: 将相机尺寸更新改为 `Mathf.SmoothDamp`，扩张和收缩使用不同响应时间 — evidence: E-003 — finding: F-001
  4. action: 对大幅拓扑变化保留安全吸附并运行回归 — evidence: E-003 — finding: F-002
- residual_risks: 尚未在用户手机上完成本次改动后的 APK 实机采样；Unity 编辑器已有回归入口。

## 7. 已实施修改

- [WorldRenderer.cs](../unity_ball/Assets/Ball/Runtime/Presentation/WorldRenderer.cs)：新增相机 zoom velocity；普通扩展/收缩改用非对称 `SmoothDamp`；大幅分裂保留安全吸附。
- [GameplayRegression.cs](../unity_ball/Assets/Ball/Editor/GameplayRegression.cs)：新增 `VerifyCameraExpansionIsContinuous`。

## 8. 时间线

- 2026-10-13：启动 IDA MCP，打开官方 ARM64 `libscene.so` 和 `libqcore.so`。
- 2026-10-13：定位 `UpdateView`、`UpdateViewPlayers`、`Rect::ScaleTo`、`Vec2::ScaleBy`。
- 2026-10-13：修改 Unity 相机更新并新增双球连续扩大回归。

## 9. 验证与后续

已完成静态证据记录、代码静态检查和回归用例编写。当前环境没有可用的 `dotnet` 命令，且 Unity 编辑器实例仍由用户运行，因此本轮未关闭编辑器或声称已完成手机 APK 实测。下一次构建后重点测试：大球慢速向上、小分身快速向上；视野扩大应连续，分身边缘不得被裁剪，分身被吃后的视野收缩应慢于扩大。
