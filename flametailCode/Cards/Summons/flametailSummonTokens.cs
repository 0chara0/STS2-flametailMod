using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.ValueProps;
using flametail.Characters;
using flametail.Helpers;
using flametail.Monsters;
using STS2RitsuLib.Interop.AutoRegistration;
using STS2RitsuLib.Scaffolding.Content;

namespace flametail.Cards.Summons;

/// <summary>
/// 左右逢源召唤出来的干员 token。
///
/// 这些牌只作为「八选一」界面的载荷，不进入任何牌堆、不经过 <c>CardCmd.Play</c>，
/// 所以不会触发双次打出、反制、「每当你打出」这类钩子。
/// 图鉴里可见（<c>CardRarity.Token</c> + 隐藏生成），奖励与商店不会抽到。
/// </summary>
public abstract class flametailSummonToken : ModCardTemplate
{
    protected flametailSummonToken(bool showInCardLibrary = true)
        // 耗能 -1：这些 token 只作为八选一界面的载荷，永远不会被打出。
        // 用 -1 而不是 0，卡面/选择界面才不显示能量消耗图标（与诅咒等不可打出的牌一致）。
        : base(-1, CardType.Skill, CardRarity.Token, TargetType.Self, showInCardLibrary)
    {
    }

    public override bool CanBeGeneratedInCombat => false;

    // token 永远不被打出，OnPlay 只为满足基类。
    protected override Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay) => Task.CompletedTask;

    /// <summary>由左右逢源直接调用，执行干员的支援效果。</summary>
    public abstract Task Execute(PlayerChoiceContext choiceContext, CardPlay cardPlay);

    protected ICombatState Combat => Owner.Creature.CombatState!;
}

/// <summary>灰毫：13（16）格挡 + 对所有敌人 13（16）伤害。</summary>
[RegisterCard(typeof(flametailCardPool))]
public sealed class flametailSummonAshlock : flametailSummonToken
{
    protected override IEnumerable<DynamicVar> CanonicalVars =>
    [
        new BlockVar(13, ValueProp.Move | ValueProp.Unpowered),
        new DamageVar(13, ValueProp.Move | FlametailValueProps.GetIgnoreAttackerDamageModifiers())
    ];

    public override async Task Execute(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await SummonAllyHelper.GainSupportBlock(choiceContext, Owner, cardPlay, DynamicVars.Block.IntValue);
        await SummonAllyHelper.PlaySummonVfx(
            Owner.Creature,
            null,
            $"{Entry.ResPath}/scenes/vfx/summons/cannon_support_summon.tscn",
            aoe: true);
        await SummonAllyHelper.DealSupportDamage(
            choiceContext,
            Owner,
            Combat.HittableEnemies,
            DynamicVars.Damage.IntValue,
            "ashlok_attack_01_hit_02");
    }

    protected override void OnUpgrade()
    {
        DynamicVars.Block.UpgradeValueBy(3m);
        DynamicVars.Damage.UpgradeValueBy(3m);
    }
}

/// <summary>野鬃：对生命上限最低的 1（2）个敌人造成 16 伤害并击晕非 BOSS 目标。</summary>
[RegisterCard(typeof(flametailCardPool))]
public sealed class flametailSummonWildMane : flametailSummonToken
{
    protected override IEnumerable<DynamicVar> CanonicalVars =>
    [
        new DamageVar(16, ValueProp.Move | FlametailValueProps.GetIgnoreAttackerDamageModifiers()),
        new IntVar("Targets", 1)
    ];

    public override async Task Execute(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        List<Creature> targets = SummonAllyHelper.LowestMaxHpEnemies(Combat, DynamicVars["Targets"].IntValue);
        await SummonAllyHelper.PlaySummonVfx(
            Owner.Creature,
            targets.FirstOrDefault(),
            $"{Entry.ResPath}/scenes/vfx/summons/lance_support_summon.tscn");
        await SummonAllyHelper.DealSupportDamage(
            choiceContext,
            Owner,
            targets,
            DynamicVars.Damage.IntValue,
            "wildmn_skill_02_hit");

        // 击晕非 BOSS：普通与精英都算非 BOSS（修改文档没有“升级后才击晕精英”的限制）。
        if (Owner.RunState?.CurrentRoom is CombatRoom room
            && room.RoomType is RoomType.Monster or RoomType.Elite)
        {
            foreach (Creature target in targets.Where(t => t.IsAlive))
            {
                await CreatureCmd.Stun(target);
            }
        }
    }

    protected override void OnUpgrade()
    {
        DynamicVars["Targets"].UpgradeValueBy(1);
    }
}

/// <summary>远牙：对当前生命值最低的敌人造成 30（40）伤害。</summary>
[RegisterCard(typeof(flametailCardPool))]
public sealed class flametailSummonFartooth : flametailSummonToken
{
    protected override IEnumerable<DynamicVar> CanonicalVars =>
    [
        new DamageVar(30, ValueProp.Move | FlametailValueProps.GetIgnoreAttackerDamageModifiers())
    ];

    public override async Task Execute(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        Creature? target = SummonAllyHelper.LowestCurrentHpEnemy(Combat);
        if (target == null)
        {
            return;
        }

        await SummonAllyHelper.PlaySummonVfx(
            Owner.Creature,
            target,
            $"{Entry.ResPath}/scenes/vfx/summons/feather_support_summon.tscn");
        await SummonAllyHelper.DealSupportDamage(
            choiceContext,
            Owner,
            new[] { target },
            DynamicVars.Damage.IntValue,
            "fartth_skill_03_hit_01");
    }

    protected override void OnUpgrade()
    {
        DynamicVars.Damage.UpgradeValueBy(10);
    }
}

/// <summary>瑕光：12（14）格挡 + 6（8）层覆甲。</summary>
[RegisterCard(typeof(flametailCardPool))]
public sealed class flametailSummonBlemishine : flametailSummonToken
{
    protected override IEnumerable<DynamicVar> CanonicalVars =>
    [
        new BlockVar(12, ValueProp.Move | ValueProp.Unpowered),
        new IntVar("Plating", 6)
    ];

    public override async Task Execute(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await SummonAllyHelper.GainSupportBlock(choiceContext, Owner, cardPlay, DynamicVars.Block.IntValue);
        await SummonAllyHelper.PlaySummonVfx(
            Owner.Creature,
            null,
            $"{Entry.ResPath}/scenes/vfx/summons/armor_upgrade_summon.tscn",
            aoe: true);
        await PowerCmd.Apply<PlatingPower>(
            choiceContext,
            Owner.Creature,
            DynamicVars["Plating"].IntValue,
            Owner.Creature,
            this);
    }

    protected override void OnUpgrade()
    {
        DynamicVars.Block.UpgradeValueBy(2m);
        DynamicVars["Plating"].UpgradeValueBy(2);
    }
}

/// <summary>耀骑士临光：对所有敌人 12 伤害；留场，1 生命 + 2（3）层缓冲。</summary>
[RegisterCard(typeof(flametailCardPool))]
public sealed class flametailSummonNearl : flametailSummonToken
{
    protected override IEnumerable<DynamicVar> CanonicalVars =>
    [
        new DamageVar(12, ValueProp.Move | FlametailValueProps.GetIgnoreAttackerDamageModifiers()),
        new IntVar("Buffer", 2)
    ];

    public override async Task Execute(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        flametailAllyNearl monster = ModelDb.Monster<flametailAllyNearl>();

        Creature? ally = await SummonAllyHelper.Summon(
            choiceContext,
            Owner,
            monster,
            hp: 1,
            buffer: DynamicVars["Buffer"].IntValue,
            source: this);

        if (ally != null)
        {
            await SummonAllyHelper.PlayAllyAttackAndWait(ally, monster.AttackImpactDelay);
        }

        await SummonAllyHelper.DealSupportDamage(
            choiceContext,
            Owner,
            Combat.HittableEnemies,
            DynamicVars.Damage.IntValue,
            monster.HitEffectId);
    }

    protected override void OnUpgrade()
    {
        DynamicVars["Buffer"].UpgradeValueBy(1);
    }
}

/// <summary>薇薇安娜：对生命上限最高的敌人造成 8（10）伤害 3 次；留场，1 生命 + 1 缓冲。</summary>
[RegisterCard(typeof(flametailCardPool))]
public sealed class flametailSummonViviana : flametailSummonToken
{
    protected override IEnumerable<DynamicVar> CanonicalVars =>
    [
        new DamageVar(8, ValueProp.Move | FlametailValueProps.GetIgnoreAttackerDamageModifiers())
    ];

    public override async Task Execute(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        Creature? target = SummonAllyHelper.HighestMaxHpEnemy(Combat);
        flametailAllyViviana monster = ModelDb.Monster<flametailAllyViviana>();

        Creature? ally = await SummonAllyHelper.Summon(
            choiceContext,
            Owner,
            monster,
            hp: 1,
            buffer: 1,
            source: this);

        if (ally != null)
        {
            await SummonAllyHelper.PlayAllyAttackAndWait(ally, monster.AttackImpactDelay);
        }

        if (target != null)
        {
            for (int i = 0; i < 3 && target.IsAlive; i++)
            {
                await SummonAllyHelper.DealSupportDamage(
                    choiceContext,
                    Owner,
                    new[] { target },
                    DynamicVars.Damage.IntValue,
                    monster.HitEffectId);
            }
        }
    }

    protected override void OnUpgrade()
    {
        DynamicVars.Damage.UpgradeValueBy(2);
    }
}

/// <summary>砾：对第一名敌人造成 1 伤害 2 次；留场，25（35）生命。</summary>
[RegisterCard(typeof(flametailCardPool))]
public sealed class flametailSummonGravel : flametailSummonToken
{
    protected override IEnumerable<DynamicVar> CanonicalVars =>
    [
        new DamageVar(1, ValueProp.Move | FlametailValueProps.GetIgnoreAttackerDamageModifiers()),
        new IntVar("Hp", 25)
    ];

    public override async Task Execute(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        Creature? target = SummonAllyHelper.FirstEnemy(Combat);
        flametailAllyGravel monster = ModelDb.Monster<flametailAllyGravel>();

        Creature? ally = await SummonAllyHelper.Summon(
            choiceContext,
            Owner,
            monster,
            hp: DynamicVars["Hp"].IntValue,
            source: this);

        if (ally != null)
        {
            await SummonAllyHelper.PlayAllyAttackAndWait(ally, monster.AttackImpactDelay);
        }

        if (target != null)
        {
            for (int i = 0; i < 2 && target.IsAlive; i++)
            {
                await SummonAllyHelper.DealSupportDamage(
                    choiceContext,
                    Owner,
                    new[] { target },
                    DynamicVars.Damage.IntValue,
                    monster.HitEffectId);
            }
        }
    }

    protected override void OnUpgrade()
    {
        DynamicVars["Hp"].UpgradeValueBy(10);
    }
}

/// <summary>玛恩纳（仅升级后）：留场 40 生命 + 3 荆棘，下回合开始时对所有敌人造成 60 伤害。</summary>
[RegisterCard(typeof(flametailCardPool))]
public sealed class flametailSummonMlynar : flametailSummonToken
{
    protected override IEnumerable<DynamicVar> CanonicalVars =>
    [
        new IntVar("Damage", 60),
        new IntVar("Thorns", 3)
    ];

    public override async Task Execute(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        // 整局游戏限一次：使用记录先挂在当前战斗上，战斗结束后才写回角色模型。
        // 因此战斗中 SL 回到战斗开始后，本次使用会被一起重置。
        if (Owner.Character is flametailCharacter)
        {
            if (MlynarSummonTracker.IsUsed(Owner))
            {
                return;
            }

            MlynarSummonTracker.MarkUsed(Owner);
        }

        await SummonAllyHelper.Summon(
            choiceContext,
            Owner,
            ModelDb.Monster<flametailAllyMlynar>(),
            hp: 40,
            thorns: DynamicVars["Thorns"].IntValue,
            pendingDamage: DynamicVars["Damage"].IntValue,
            source: this);

        // 玛恩纳的攻击动作只在下回合的 60 群伤时播放（由 Power 的 Leave 触发）。
    }

    protected override void OnUpgrade()
    {
        // 这张 token 只在升级后的左右逢源里出现，数值固定。
    }
}

/// <summary>
/// 玛恩纳用过后的第八个选项。
///
/// 修改文档要求：用过之后这个选项变为「玛恩纳正在享受带薪年假」。
/// 保留占位而不是直接删掉，既符合文档，也让升级后的候选始终是 8 张（4 + 4）。
/// 选中它不会产生任何效果。
/// </summary>
[RegisterCard(typeof(flametailCardPool))]
public sealed class flametailSummonMlynarOnLeave : flametailSummonToken
{
    public flametailSummonMlynarOnLeave() : base(showInCardLibrary: false)
    {
    }

    public override Task Execute(PlayerChoiceContext choiceContext, CardPlay cardPlay) =>
        Task.CompletedTask;

    protected override void OnUpgrade()
    {
    }
}

