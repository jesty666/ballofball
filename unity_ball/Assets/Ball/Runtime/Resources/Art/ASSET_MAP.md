# Godot 美术迁移

## 官方排行榜素材

`rank_crown.png`、`rank_silver.png`、`rank_bronze.png` 分别原样复制自
`E:/ballofball/official_assets_20261011/parsed_device_shard_3/uiprefab.unity3d_u_b58b15c0bafb5add5b508da45ff3662a/textures/`
下的 `dengji_huangguan.png`、`UI_icon_mingci2.png`、`UI_icon_mingci3.png`。
奖牌数字由 UI 文本叠加，贴图保持原始像素。

下表中的 Godot 图片从 `E:/ballofball/demo_godot/godot_ball/assets` 原样复制，未重绘。Unity 单独生成导入元数据，不复制 Godot 的 `.import`。

| Unity PNG | Godot 相对路径 | 使用位置 |
|---|---|---|
| home_sky | official/home/home_sky.png | 启动、主页、模式选择 |
| start_button | official/home/prefab/2293504837453568100_startBtn.png | 主页开始按钮 |
| joystick_ring | joystick_ring.png | 摇杆外圈 |
| joystick_knob | joystick_knob.png | 摇杆白点 |
| split_button | official/device_devide_tex.png | 分裂按钮 |
| feed_button | official/device_spit_tex.png | 吐球按钮 |
| ball_huihui_1 | ball_huihui_1.png | 球体、主页球体装饰 |
| virus | official/giant_planet/cici2.png | 绿刺 |
| food_gradient | official/giant_planet/color_1.png | 多边形食物 |

球体、绿刺和食物分别使用共享 Mesh 与贴图材质，每种资源只加载一次。规则与物理没有因美术替换而修改。对局网格继续保留代码绘制，与 Godot 当前巨行星主题一致；未混入星空主题的地图或星形食物。

原始来源记录保存在 `GODOT_SOURCES.md`。球体使用 Godot 提供的 huihui 贴图，但这是复用已有素材的显示选择，不声称巨行星原版默认也使用该皮肤。当前食物 UV 使用简化映射，尚未完整迁移 Godot 的原版图集采样算法。

## 官方指南针皮肤

`official_compass_28.png` 原样复制自 `E:/ballofball/official_assets_20261011/parsed_device_shard_1/28.unity3d_u_4/textures/28.png`，对应 `alltextures/iconmaterial/28.unity3d_u_4` 和 `IconConfig Id=28`。它是 256×256 的不透明方形贴图，通过圆形球体网格裁切，UV 为 `unitPosition * 0.5 + 0.5`，不叠加球体颜色或 3D 光晕。所有指南针球体共用材质和网格批次。导入采用 bilinear、clamp、无 mipmap；Unity 使用无压缩以保留导出像素。

名字匹配依据 `BobMainScript.dll` 的 `CheckIcon.CheckIconWithName`、`CheckSingleIcon`，贴图应用依据 `DrawCircle.SetIconID`、`MeshInfo.DrawIcon`。原始 IL 保存在 `E:/ballofball/work/compass_evidence`。其他程序化皮肤尚未替换成官方资源。
