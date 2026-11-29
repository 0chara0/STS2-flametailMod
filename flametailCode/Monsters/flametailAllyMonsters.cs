using System;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Animation;
using MegaCrit.Sts2.Core.Bindings.MegaSpine;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.Nodes.Combat;
using flametail.Nodes.Vfx;
using STS2RitsuLib.Interop.AutoRegistration;
using STS2RitsuLib.Scaffolding.Content;
using STS2RitsuLib.Scaffolding.Godot;
using STS2RitsuLib.Scaffolding.MonsterMoves;

using MoveMachine = MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine.MonsterMoveStateMachine;
using MoveState = MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine.MoveState;

namespace flametail.Monsters;

/// <summary>
/// 留场干员的公共基类：玩家侧生物，不参与回合、不显示在图鉴、不进战斗生成。
///
/// 生命值、缓冲、荆棘、死亡全部走原版；承伤重定向与退场在
/// <see cref="flametailOnFieldAllyPower"/> 里。这里只负责「站着」。
///
/// 视觉场景是「原版风格」的 Node2D（Visuals / Bounds / CenterPos / IntentPos），
/// 由 RitsuLib 的 NCreatureVisuals 节点工厂包成真正的战斗形象，
/// 因此场景里不需要引用游戏本体的 NCreatureVisuals 脚本。
/// </summary>
public abstract class flametailAllyMonster : ModMonsterTemplate
{
    public override bool ShouldShowInCompendium => false;

    // 干员没有随包音频。原版会按怪物 ID 拼出
    // event:/sfx/enemy/enemy_attacks/flametail_monster_..._die，
    // 运行时找不到事件就在日志里报 Audio 警告；这里明确关掉死亡音效。
    public override bool HasDeathSfx => false;

    /// <summary>常驻立绘场景（res:// 路径）。</summary>
    protected abstract string VisualsScenePath { get; }

    public override MonsterAssetProfile AssetProfile => new(VisualsScenePath);

    /// <summary>
    /// 常驻场景是原版风格的 Node2D（Visuals / Bounds / CenterPos / IntentPos），
    /// 不能直接让原版 <c>MonsterModel.CreateVisuals</c> 强转成 <c>NCreatureVisuals</c>。
    /// 这里走 RitsuLib 的节点工厂，把它包成真正的战斗形象。
    /// </summary>
    protected override NCreatureVisuals? TryCreateCreatureVisuals()
    {
        PackedScene? scene = ResourceLoader.Load<PackedScene>(VisualsScenePath);
        if (scene == null)
        {
            return null;
        }

        return RitsuGodotNodeFactories.CreateFromScene<NCreatureVisuals>(scene);
    }

    // 被动干员没有攻击动作，给一个空动作，避免原版要求意图。
    protected override MoveMachine GenerateMoveStateMachine() =>
        ModMonsterMoveStateMachines.SingleMoveLoop(
            new MoveState("idle", _ => Task.CompletedTask, Array.Empty<AbstractIntent>()));

    /// <summary>召唤瞬间播一次的攻击动作；留空表示不播（玛恩纳）。</summary>
    protected virtual string? SummonAttackAnimation => null;

    /// <summary>攻击动作从起手到命中帧的秒数（参照对应召唤场景的 ImpactRatio）。</summary>
    public virtual float AttackImpactDelay => 0.4f;

    /// <summary>攻击动作总时长（秒）；攻击特效到这个时间点统一清除。</summary>
    public virtual float AttackAnimationDuration => 1f;

    /// <summary>命中敌人时播放的特殊命中特效 id；null 表示只用原版受击火花。</summary>
    public virtual string? HitEffectId => null;

    /// <summary>
    /// 常驻 flipbook 特效层（入场 / 攻击）。数值直接沿用对应召唤场景里的配置。
    /// </summary>
    public virtual AllyFxConfig? FxConfig => null;

    /// <summary>
    /// 干员的行为 → Spine 动作映射（八个干员的骨架都只有 Idle / Die / Attack 这一档）。
    ///
    /// 原版动画器用的触发器是 <c>Idle / Attack / Hit / Dead / PowerUp / Cast / Revive</c>，
    /// 而明日方舟导出的骨架把死亡叫 <c>Die</c>，名字对不上，所以这里显式接一层：
    /// - 站立：<c>Idle</c>（循环）
    /// - 召唤时攻击：引擎发 <c>Attack</c> → 播各自的攻击动作，结束后回到 <c>Idle</c>
    /// - 退场/死亡：引擎发 <c>Dead</c> → 播 <c>Die</c>
    /// - 受击：不接（骨架没有 Hit，按约定忽略）
    /// </summary>
    protected override CreatureAnimator? SetupCustomCreatureAnimator(MegaSprite controller)
    {
        AnimState idle = new("Idle", true);
        AnimState start = new("Start", false);
        AnimState die = new("Die", false);

        // 入场：先播 Start，再进入 Idle。四个常驻干员的骨架都有 Start；
        // 这样与一次性召唤场景的 EnterAnimationName = "Start" 表现一致。
        start.AddNextState(idle);

        CreatureAnimator animator = new(start, controller);
        animator.AddAnyState("Dead", die, () => true);

        if (!string.IsNullOrEmpty(SummonAttackAnimation))
        {
            AnimState attack = new(SummonAttackAnimation, false);
            attack.AddNextState(idle);
            animator.AddAnyState("Attack", attack, () => true);
        }

        return animator;
    }
}

/// <summary>耀骑士临光：1 点生命，缓冲由召唤方施加。</summary>
[RegisterMonster]
public sealed class flametailAllyNearl : flametailAllyMonster
{
    public override int MinInitialHp => 1;
    public override int MaxInitialHp => 1;
    protected override string? SummonAttackAnimation => "Skill_3";
    protected override string VisualsScenePath => $"{Entry.ResPath}/scenes/allies/flametailAllyNearl.tscn";

    // nocturnal_bright_summon：Skill_3 1.5s × 默认 ImpactRatio 0.4。
    public override float AttackImpactDelay => 0.6f;
    public override float AttackAnimationDuration => 1.5f;
    public override string? HitEffectId => "nearl2_skill_03_hits";

    // 对应 nocturnal_bright_summon.tscn：降临地爆 + 武器光刃。
    private static readonly AllyFxConfig _fx = new()
    {
        Enter =
        [
            // md 锚点 (493,793)、帧 968×1261 → Offset = 图中心 − 锚点 = (-9,-162.5)。
            // 这是 GROUND_CENTER（脚底），所以还要 AtFoot 补掉 SpineSprite 的 -19 下沉。
            new AllyFxLayer("nearl2_birth_01_start", new Vector2(-9f, -162.5f), 0.55f,
                ZIndex: -1, Opacity: 0.6f, Premultiplied: true, AtFoot: true)
        ],
        Attack =
        [
            new AllyFxLayer("nearl2_skill_03_start", new Vector2(46.4f, 0f), 1.5714f, Bone: "F_Weapon")
        ]
    };

    public override AllyFxConfig? FxConfig => _fx;
}

/// <summary>薇薇安娜：1 点生命，缓冲由召唤方施加。</summary>
[RegisterMonster]
public sealed class flametailAllyViviana : flametailAllyMonster
{
    public override int MinInitialHp => 1;
    public override int MaxInitialHp => 1;
    protected override string? SummonAttackAnimation => "Skill_3_Attack_B";
    protected override string VisualsScenePath => $"{Entry.ResPath}/scenes/allies/flametailAllyViviana.tscn";

    // candle_flash_summon：Skill_3_Attack_B 2.0s × ImpactRatio 0.37。
    public override float AttackImpactDelay => 0.74f;
    public override float AttackAnimationDuration => 2.0f;
    public override string? HitEffectId => "vvana_skill_03_hits";

    // 对应 candle_flash_summon.tscn：剑光主层 + 延迟的后层弧光 + 前层光环。
    private static readonly AllyFxConfig _fx = new()
    {
        Attack =
        [
            new AllyFxLayer("vvana_skill_03_s_start_01", Vector2.Zero, 1.4066f,
                Bone: "F_Sword", Premultiplied: true),
            // md 锚点 (252,357)、帧 478×448 → Offset = (-13,-133)；FOOT 挂点 + AtFoot。
            new AllyFxLayer("vvana_skill_03_s_start_02", new Vector2(-13f, -133f), 0.4923f,
                ZIndex: -1, Delay: 0.57f, Premultiplied: true, AtFoot: true),
            // md 锚点 (239,316)、帧 445×445 → Offset = (-16.5,-93.5)；脚底光环 + AtFoot。
            new AllyFxLayer("vvana_skill_03_buffs_front_nocandle", new Vector2(-16.5f, -93.5f), 0.4923f,
                Premultiplied: true, AtFoot: true)
        ]
    };

    public override AllyFxConfig? FxConfig => _fx;
}

/// <summary>砾：25/35 点生命的纯血池。</summary>
[RegisterMonster]
public sealed class flametailAllyGravel : flametailAllyMonster
{
    public override int MinInitialHp => 25;
    public override int MaxInitialHp => 25;

    protected override string? SummonAttackAnimation => "Attack";
    protected override string VisualsScenePath => $"{Entry.ResPath}/scenes/allies/flametailAllyGravel.tscn";

    // 没有现成召唤场景可参照：Attack 0.967s，取 0.4 比例。
    public override float AttackImpactDelay => 0.39f;
    public override float AttackAnimationDuration => 0.9667f;
    public override string? HitEffectId => "gravel_attack_01_hit";
}

/// <summary>玛恩纳：40 点生命，3 层荆棘，退场时结算 60 点群伤。</summary>
[RegisterMonster]
public sealed class flametailAllyMlynar : flametailAllyMonster
{
    public override int MinInitialHp => 40;
    public override int MaxInitialHp => 40;

    protected override string? SummonAttackAnimation => "Skill_3_Loop";
    protected override string VisualsScenePath => $"{Entry.ResPath}/scenes/allies/flametailAllyMlynar.tscn";

    // Skill_3_Loop 1.2s，取中段作为命中帧。
    public override float AttackImpactDelay => 0.5f;
    public override float AttackAnimationDuration => 1.2f;
    public override string? HitEffectId => "mlynar_skill_03_hit_01";

    // 三技能特效：buff_01 跟随武器骨骼 F_Weapon3（前后两层），
    // start_01 是技能起手斩击（FOOT_POINT，画在 spine 之后）。
    // Sprite 的 offset 是素材像素，且会被节点自身 scale 再乘一次；所以偏移只填
    //   (图中心 − 锚点)，不要再乘世界缩放；Scale 才是世界缩放：
    //   无骨骼 Scale = 世界缩放；骨骼跟随 Scale = 世界缩放 ÷ SpineSprite 0.35。
    // buff_01 / start_01 的烘焙首帧是纯空白（起手 0.333s + FxDelay）。
    // build_hit_vfx.py 已把空白首帧丢掉，这里用 Delay 精确补上 FxDelay：
    // buff_01 0.2s，start_01 0.45s；不能用超长首帧，否则第一次 _process 的
    // 大 delta 会跳过空白，斩击提前出现。
    private static readonly AllyFxConfig _fx = new()
    {
        Attack =
        [
            new AllyFxLayer("mlynar_skill_03_buff_01_back", new Vector2(96.5f, 0f), 1.5714f,
                ZIndex: -1, Bone: "F_Weapon3", Delay: 0.2f, Premultiplied: true),
            new AllyFxLayer("mlynar_skill_03_buff_01_front", new Vector2(45f, 11f), 1.5714f,
                Bone: "F_Weapon3", Delay: 0.2f, Premultiplied: true),
            new AllyFxLayer("mlynar_skill_03_start_01", new Vector2(45.5f, -179.5f), 0.55f,
                ZIndex: -1, Delay: 0.45f, Premultiplied: true, AtFoot: true),
        ],
        // 落地后常驻、死亡动作开始前清除：天赋 3 层的剑上星光 + 二技能/天赋光环。
        Persistent =
        [
            new AllyFxLayer("mlynar_attack_01_buff_r_03_loop", new Vector2(49.5f, -19.5f), 1.5714f,
                Bone: "F_Weapon3", Loop: true, Premultiplied: true),
            // 两层圆环都按 FOOT 锚点烘焙（back (211,70) / front (178,67)），锚点对准
            // 脚底挂点，所以 ZIndex: -1 的后层要 AtFoot；否则会掉到脚底之下 19px。
            // 圆环中心在素材里比 FOOT 锚点左 22px（等距相机烘焙），这里加回 22px，
            // 让圆环中心落到脚底；两层共用同一世界锚点，所以都加同样的 22px。
            new AllyFxLayer("mlynar_skill_02_buff_01_back", new Vector2(0f, 1f), 0.55f,
                ZIndex: -1, Loop: true, Premultiplied: true, AtFoot: true),
            // 前层是星星/闪烁粒子：普通透明 + RGB×3。普通透明再乘一次 alpha，
            // 把低 alpha 的方块边缘压掉；×3 补回星点亮度，方块基本不可见。
            new AllyFxLayer("mlynar_skill_02_buff_01_front", new Vector2(-5.5f, -1.5f), 0.55f,
                Loop: true, MaterialFile: "hit_vfx_mix_boost.tres", AtFoot: true),
        ]
    };

    public override AllyFxConfig? FxConfig => _fx;
}

