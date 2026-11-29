# 召唤特效编辑器调参工具

在 Godot(MegaDot)编辑器里可视化调整召唤物特效的绑定点与触发时机,替代
"改 tscn → 构建 → 进游戏看" 的盲调循环。

## 打开编辑器

```
E:\BaiduNetdiskDownload\尖塔2工具\megadot-4.5.1-m.8-windows-x86_64-llvm-editor-csharp\MegaDot_v4.5.1-stable_mono_win64.exe --path E:\aitool\flametailMod --editor
```

## 使用

1. 打开本目录的 `vfx_tuner_preview.tscn`。
2. 选中根节点,在 Inspector 的 **Summon Preset** 下拉里选召唤物
   (或用 Summon Scene 手动指定路径)。
3. 视口会按该 tscn 的当前数值摆出 spine + 各层特效(层级/材质与运行时一致):
   - **直接拖动/编辑 Effect_* 节点本身也可以**,所有改动自动写回 summon tscn:
     拖节点本体或其 DragHandle(移动工具/方向键/视口拖拽)→ 写回对应 Offset;
     Inspector 里改节点的 z_index / Scale / Rotation / Modulate.a / Offset →
     写回对应属性。位移在鼠标松开且停稳约 0.12s 后结算(防 gizmo 叠加失控);
     z/缩放/旋转/透明度立即写回
   - 橙色十字 = 各层 **DragHandle**;青色十字 = 骨架原点/脚底;灰线 = 地面
   - 红线 = 命中时点(enter 0.18s + attack_dur × ImpactRatio,射弹时 = delay + duration)
   - 左上角信息栏列出各层 id/offset/scale/delay/z/bone/rot/混合模式
4. 骨骼姿势(spine 默认静止,不会重放):Inspector 根节点上
   - **Pose Animation**:动画名,如 `Start`(入场)/ `Skill_2`(攻击);
     留空 = 攻击动画。改动会重建 SpineSprite
   - **Pose Time**:滑条,把骨骼停在动画的某一刻;骨骼跟随层
     (如 candle 的 F_Sword 剑光)会实时贴到骨骼当前位置
   - 也可直接选中 SpineSprite 节点改它的 preview_time
5. **时间线(触发时机)调整**:
   - **Timeline Time** 滑条:拖动把整个序列静止刷到该时刻——spine 姿势、
     各层出现/帧进度、射弹位置、命中标记全部跟随,用于精确核对"某层在
     攻击第几秒出现、和动作哪一帧对齐"
   - **Delay Enter / Main / Back / Proj**:Inspector 里直接拖数值 = 各层触发延迟,
     拖动即时生效(时间线跟随刷新)并自动写回 tscn
     (Enter=EnterEffectDelay,自序列 t=0 计,0.18=攻击动画开始时才出;
     Main=AttackEffectDelay,主/前/第二后层共用;Back=AttackBackEffectDelay;
     Proj=ProjectileDelay)
   - **Playing**(勾选)自动回放:入场 0.18s → 攻击起点(spine 预览从此刻
     开始循环播攻击动画,**与特效层一起动**)→ 各层按 delay 出现 → 命中标记,
     循环。注意 spine 循环的是攻击动画本身,不会播入场/离场动作链;精确对帧
     用 Timeline Time 刷选。
6. **Static Frame Progress** 滑条把各层 flipbook 停在整段动画的某进度,
   方便看内容全貌(如 range 环展开后的尺寸)。

## 注意

- **调整时不要在编辑器里同时打开那个 summon tscn 标签页**:写回直接改
  summon tscn 文本文件,若该场景在编辑器里处于打开状态,之后保存它会把
  旧内容整份覆盖回去(改动静默丢失的常见原因)。写回后预览自动检测文件
  变化刷新。
- 调参只认 summon tscn 里写回的值;预览场景(Ctrl+S 存的 vfx_tuner_preview.tscn)
  本身不保存任何调参数据,重开会从 summon tscn 重建。
- 调好的 tscn 之后照常 `dotnet build flametail.sln` 部署进游戏验证。
- 本工具仅编辑器内生效,打进 pck 不影响游戏运行时逻辑。
- 改动 `SummonedAllyVfx.cs` 的导出属性/`SpawnAttackLayer` 语义后,需同步
  `vfx_tuner_preview.gd` 里的 `LAYER_SPECS` / 摆放逻辑;
  `PREMUL_EFFECTS` 与 C# 侧 `PremultipliedEffects` 保持一致。
- 自检:`flametail/scenes/vfx/summons/vfx_tuner/_selftest.gd`(headless 验证解析/建层/写回)。

## 已知限制

- spine 骨骼跟随层用 `bone.get_global_transform().origin` 手动贴位置
  (等价运行时 follow_rotation/follow_scale=false);若发现 Y 镜像等偏差,
  以游戏内实际表现为准回报修正。
- 回放不驱动 spine 动画本身,只验证特效层出现时机与节奏。
