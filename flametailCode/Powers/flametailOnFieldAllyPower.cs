using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Saves.Runs;
using MegaCrit.Sts2.Core.ValueProps;
using flametail.Helpers;
using flametail.Monsters;
using flametail.Nodes.Vfx;
using STS2RitsuLib.Interop.AutoRegistration;
using STS2RitsuLib.Scaffolding.Content;

namespace flametail.Powers;

/// <summary>
/// 留场干员（左右逢源召唤）：挂在干员生物自己身上，同时充当「槽位标记」。
///
/// 三条职责：
/// 1. 承伤重定向：和原版瓦皮同一个钩子 <see cref="ModifyPreBlockDamageTarget"/>，
///    在扣格挡之前把伤害整段转给干员，玩家本体的格挡/闪避/反制完全不参与。
/// 2. 退场：主人的下一个回合开始时离开（玛恩纳先结算延迟群伤）。
/// 3. 顺序：多只干员同时在场时，<see cref="SummonOrder"/> 最大的那只顶在前面，
///    它倒下之后由次大的接管。
///
/// 不用宠物槽：原版 Pets 被六个事件遗物共用，且 GetPet() 当单数使用，
/// 塞进去会和事件互相顶掉。这里是玩家侧的普通生物，靠本 power 认领。
/// </summary>
[RegisterPower]
public sealed class flametailOnFieldAllyPower : ModPowerTemplate
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Single;

    /// <summary>召唤顺序，越大越晚召唤，越晚召唤的越先承伤。</summary>
    [SavedProperty]
    public int SummonOrder { get; set; }

    /// <summary>召唤时的回合数，用于「下一回合退场」。</summary>
    [SavedProperty]
    public int SummonedRound { get; set; }

    /// <summary>退场时结算的延迟伤害（玛恩纳 60 点群伤，其余为 0）。</summary>
    [SavedProperty]
    public int PendingDamage { get; set; }

    /// <summary>被保护的玩家生物 CombatId；干员的 Player 属性为 null，只能靠这个认主人。</summary>
    [SavedProperty]
    public uint ProtectedCombatId { get; set; } = uint.MaxValue;

    // 状态栏图标：干员本体是生物，这个 power 只作为标记，借用盟友光环的图标。
    private static readonly PowerAssetProfile _assetProfile = new(
        IconPath: $"{Entry.ResPath}/images/powers/flametailLeaderAuraPower.png",
        BigIconPath: $"{Entry.ResPath}/images/powers/flametailLeaderAuraPower.png");
    public override PowerAssetProfile AssetProfile => _assetProfile;

    /// <summary>
    /// 承伤重定向：伤害在扣格挡之前整段转给干员。
    /// 只挡敌人打向自己主人的伤害；多只干员时只有 Order 最大的那只生效。
    /// </summary>
    public override Creature? ModifyPreBlockDamageTarget(
        Creature originalTarget,
        Creature? target,
        decimal amount,
        ValueProp props,
        Creature? dealer)
    {
        // 注意：第二个参数 target 是「上一个监听器给出的重定向目标」，初始为 null。
        // 判断是否该由我承伤必须看 originalTarget（本次伤害的原始目标），不能看 target。
        if (dealer == null || !dealer.IsEnemy)
        {
            return target;
        }

        if (originalTarget.CombatId == null || originalTarget.CombatId != ProtectedCombatId)
        {
            return target;
        }

        Creature? owner = Owner;
        if (owner == null || owner.IsDead || !IsActiveGuard(owner))
        {
            return target;
        }

        // 注意：这里刻意不看上一个监听器给出的 target。瓦皮（Wuppy）也用这个钩子，
        // 干员按设计是「顶在前面」的那只，所以在场期间由它承伤；干员倒下/退场后
        // IsActiveGuard 变为 false，瓦皮会自然接回。
        return owner;
    }

    /// <summary>兜底：干员不被敌方选中。敌人意图本身只指向玩家。</summary>
    public override bool ShouldAllowTargeting(Creature target) => target != Owner;

    /// <summary>
    /// 真实伤害结算时消耗一层缓冲。
    ///
    /// BufferPower 自己的 ModifyHpLostAfterOstyLate 不会对 pre-block 重定向目标执行，
    /// 所以留场干员的缓冲层数必须在这里手动扣；伤害预览由
    /// <see cref="Patches.flametailAllyBufferPatch"/> 负责显示为 0，不会扣层。
    /// </summary>
    public override async Task BeforeDamageReceived(
        PlayerChoiceContext choiceContext,
        Creature target,
        decimal amount,
        ValueProp props,
        Creature? dealer,
        CardModel? cardSource)
    {
        if (amount <= 0m || dealer == null || !dealer.IsEnemy)
        {
            return;
        }

        if (target.CombatId == null || target.CombatId != ProtectedCombatId)
        {
            return;
        }

        Creature? owner = Owner;
        if (owner == null || owner.IsDead || !IsActiveGuard(owner))
        {
            return;
        }

        // 荆棘：这个 hook 的 target 永远是原始目标（玩家），不是被重定向的干员——
        // 游戏的 pre-block 重定向（ModifyPreBlockDamageTarget）不会给重定向目标派发
        // BeforeDamageReceived，所以干员身上的 ThornsPower 自己永远不会反击。
        // 这里按原版 ThornsPower 的口径补一次：受击前把层数打回攻击者。
        if (owner.GetPower<ThornsPower>() is { Amount: > 0 } thorns && props.IsPoweredAttack())
        {
            await CreatureCmd.Damage(
                choiceContext,
                dealer,
                thorns.Amount,
                ValueProp.Unpowered | ValueProp.SkipHurtAnim,
                owner,
                null,
                null);
        }

        BufferPower? buffer = owner.GetPower<BufferPower>();
        if (buffer == null || buffer.Amount <= 0)
        {
            return;
        }

        if (buffer.Amount <= 1)
        {
            buffer.RemoveInternal();
        }
        else
        {
            buffer.SetAmount(buffer.Amount - 1);
        }
    }

    /// <summary>主人的下一个回合开始时退场。</summary>
    public override async Task BeforeSideTurnStart(
        PlayerChoiceContext choiceContext,
        CombatSide side,
        IReadOnlyList<Creature> participants,
        ICombatState combatState)
    {
        if (side != CombatSide.Player)
        {
            return;
        }

        Creature? owner = Owner;
        if (owner == null || owner.IsDead)
        {
            return;
        }

        if (combatState.RoundNumber <= SummonedRound)
        {
            return;
        }

        await Leave(choiceContext, owner);
    }

    /// <summary>当前是否「顶在前面」的那只：同主人、存活、Order 最大。</summary>
    private static bool IsActiveGuard(Creature self)
    {
        ICombatState? combatState = self.CombatState;
        if (combatState == null)
        {
            return false;
        }

        Creature? best = null;
        int bestOrder = int.MinValue;

        foreach (Creature creature in combatState.Creatures)
        {
            if (creature.IsDead)
            {
                continue;
            }

            flametailOnFieldAllyPower? power = creature.GetPower<flametailOnFieldAllyPower>();
            if (power == null || power.ProtectedCombatId != self.GetPower<flametailOnFieldAllyPower>()?.ProtectedCombatId)
            {
                continue;
            }

            if (power.SummonOrder > bestOrder)
            {
                bestOrder = power.SummonOrder;
                best = creature;
            }
        }

        return best == self;
    }

    /// <summary>死亡动作开始前清掉落地后的常驻光环（伤害致死/主动退场都会先走到这里）。</summary>
    public override Task BeforeDeath(Creature creature)
    {
        if (creature == Owner)
        {
            flametailAllyFx.Find(creature)?.StopPersistent();
        }

        return Task.CompletedTask;
    }

    /// <summary>按 CombatId 找回被保护的玩家生物（干员的 Player 属性为 null）。</summary>
    private Creature? FindSummoner(Creature ally)
    {
        if (ally.CombatState == null)
        {
            return null;
        }

        foreach (var player in ally.CombatState.Players)
        {
            if (player.Creature is { } creature && creature.CombatId == ProtectedCombatId)
            {
                return creature;
            }
        }

        return null;
    }

    /// <summary>先结算延迟伤害，再把干员移出战斗。</summary>
    private async Task Leave(PlayerChoiceContext choiceContext, Creature owner)
    {
        if (PendingDamage > 0 && owner.CombatState != null)
        {
            IReadOnlyList<Creature> enemies = owner.CombatState.HittableEnemies;
            int damage = PendingDamage;
            PendingDamage = 0;

            if (enemies.Count > 0)
            {
                // 玛恩纳的 60 点群伤在他的攻击动作里结算；召唤时不播，避免登场动作。
                SummonAllyHelper.PlayAllyAttack(owner);

                float impact = (owner.Monster as flametailAllyMonster)?.AttackImpactDelay ?? 0.5f;
                await Cmd.CustomScaledWait(impact * 0.5f, impact);

                // 玛恩纳的 60 群伤：命中瞬间在整排敌人脚底播一次地面斩击波。
                // 容器用主人（玩家）的身后 VFX 容器，干员随后退场也不会带走它。
                flametailGroundWave.PlayAtEnemyRow(FindSummoner(owner) ?? owner, enemies);

                // 命中特效在伤害前播，目标还活着、Vfx 容器还在。
                SummonAllyHelper.PlayHitVfx(
                    enemies,
                    (owner.Monster as flametailAllyMonster)?.HitEffectId);

                await CreatureCmd.Damage(
                    choiceContext,
                    enemies,
                    damage,
                    ValueProp.Move | FlametailValueProps.GetIgnoreAttackerDamageModifiers(),
                    owner);

                // Skill_3_Loop 总时长 1.2s；命中后等剩余动作播完再 Die。
                float remaining = Math.Max(0.05f, 1.2f - impact);
                await Cmd.CustomScaledWait(remaining * 0.5f, remaining);
            }
        }

        // BeforeDeath 也会清；这里再兜底一次，确保主动退场的 Die 动画开始前光环已消失。
        flametailAllyFx.Find(owner)?.StopPersistent();
        await CreatureCmd.Kill(owner, null, true);
    }
}
