
food_star_atlas.png：原版缓存 common/data/ui/activity1/tex_food3d.unity3d_u_4 中的 tex_food3d Texture2D，256×256，未重绘。ThemeConfig 中星空主题 id=1、FoodType=1。DrawData3D.CircleInit 按4×4网格、列优先生成16个UV方块，GetMeshInfo随机选择；当前实现按此选择并保持透明度。FoodContainer3D.AddFood 将单位四边形乘 GamePlaySettingConfig 的 draw3d scale=0.7；当前按固定世界半宽0.7绘制，随镜头缩放。

`caidou_atlas.png`：APK 中的原始 `Texture2D caidou`（128×128），未重绘，仅保留作资源对照。当前巨行星模式使用 `official/giant_planet/color_1.png` 和恢复的二维多边形网格；`food_star_atlas.png` 仍是星空主题的独立资源。

默认按钮与白点：来自uialtas缓存的race图集，引用和裁切记录见default_controls/manifest.json及SOURCES.txt。此前ConcertInGamePanel的霓虹按钮已替换。

`settings_panel_bg.png`、`settings_selected_bg.png`、`settings_close.png`：原样复用 `demo_godot/godot_ball/assets/official` 的已有设置资源。水墨设置当前复用关闭图标；背景和选中态改为 `SettingsPanel` 一次性生成的宣纸纹理与墨迹位图，后两张原始资源保留作对照。游戏操作图标保持原有资源。

`map_background.png`: original `map_xingkong.unity3d_u_5` Texture2D `back_xingkong`, path ID 7829931079756396671, retained for the star-theme reference. 巨行星 mode now draws its dark neutral grid procedurally, matching the supplied official gameplay capture instead of using this star background.

`official/giant_planet/cici2.png`: original `ui/activity22/cici2.unity3d_u_4` Texture2D `cici2`, 256×256, the green sawtooth wheel in 巨行星 mode.

`official/giant_planet/ciqiu_red2.png`: original `ui/activity22/ciqiu_red2.unity3d_u_5` Texture2D `ciqiu_red2`, 128×128, the red sawtooth wheel variant.

`official/giant_planet/color_1.png`: original `Color 1` Texture2D from the client resource cache, 256×256. The 巨行星 2D food renderer samples this gradient with the recovered polygon UVs; it is not the `caidou` atlas or the 3D star-food atlas.

`official/map_glow_08.png`：原始 `map_xingkong` 光晕贴图，用于低数量的背景星光叠加；不是重新绘制的渐变背景。

ball_huihui_1.png：原版缓存ingameeffect/huihui_1.unity3d_u_4，Texture2D huihui_1，512×512，原样导出；ThemeConfig id1 HuiHui=huihui_1，MapManager.SetTheme8088将该纹理绑定Ballmaterial。仅用于球体，默认孢子StaticFoodmaterial随后被单独绑定huihui，尚未取得该纹理。
