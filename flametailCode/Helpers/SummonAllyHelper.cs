using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.TestSupport;
using MegaCrit.Sts2.Core.ValueProps;
using flametail.Helpers;
using flametail.Monsters;
using flametail.Nodes.Vfx;
using flametail.Powers;

namespace flametail.Helpers;

/// <summary>
/// 留场干员的召唤与结算工具。
///
/// 干员是玩家侧的普通生物（不是宠物），槽位由 <see cref="flametailOnFieldAllyPower"/> 认领，
/// 因此这里不碰 <c>PlayerCombatState.Pets</c>。
/// </summary>
public static class SummonAllyHelper
{
    /// <summary>召唤一只留场干员。</summary>
    /// <param name="hp">干员生命值（砾 25/35，临光/薇薇安娜 1，玛恩纳 40）。</param>
    /// <param name="buffer">缓冲层数（抵消几次伤害）。</param>
    /// <param name="thorns">荆棘层数。</param>
    /// <param name="pendingDamage">退场时结算的延迟伤害。</param>
    public static async Task<Creature?> Summon(
        PlayerChoiceContext choiceContext,
        Player owner,
        MonsterModel monster,
        int hp,
        int buffer = 0,
        int thorns = 0,
        int pendingDamage = 0,
        CardModel? source = null)
    {
        Creature? ownerCreature = owner.Creature;
        ICombatState? combatState = ownerCreature?.CombatState;
        if (ownerCreature == null || combatState == null)
        {
            return null;
        }

        int order = NextOrder(combatState, ownerCreature.CombatId);
        // 玩家侧生物没有遭遇战槽位；传 slot 名会让 NCombatRoom.AddCreature 去查
        // EncounterSlots（玩家侧为 null）并直接抛异常。站位由 PlaceBesidePlayer 负责。
        Creature ally = combatState.CreateCreature(monster.ToMutable(), CombatSide.Player, null);

        await CreatureCmd.Add(ally);
        await CreatureCmd.SetMaxAndCurrentHp(ally, hp);

        flametailOnFieldAllyPower? power = await PowerCmd.Apply<flametailOnFieldAllyPower>(
            choiceContext, ally, 1m, ownerCreature, source);

        if (power != null)
        {
            power.SummonOrder = order;
            power.SummonedRound = combatState.RoundNumber;
            power.PendingDamage = pendingDamage;
            power.ProtectedCombatId = ownerCreature.CombatId ?? uint.MaxValue;
        }

        if (buffer > 0)
        {
            await PowerCmd.Apply<BufferPower>(choiceContext, ally, buffer, ownerCreature, source);
        }

        if (thorns > 0)
        {
            await PowerCmd.Apply<ThornsPower>(choiceContext, ally, thorns, ownerCreature, source);
        }

        PlaceBesidePlayer(ally, ownerCreature, order);

        // 常驻特效：入场层在召唤瞬间播，攻击层等 PlayAllyAttack 触发。
        if (monster is flametailAllyMonster allyModel
            && NCombatRoom.Instance?.GetCreatureNode(ally)?.Visuals is { } visuals)
        {
            flametailAllyFx.Attach(visuals, allyModel.FxConfig)?.PlayEnter();
        }

        // 四个留场干员的 Start 入场动画都是 1s；等它播完再返回，
        // 避免调用方紧接着的 PlayAllyAttack 把入场动作直接打断。
        await Cmd.CustomScaledWait(0.5f, 1.0f);

        // 落地后才开常驻光环；死亡动作开始前由 flametailOnFieldAllyPower.BeforeDeath 清掉。
        flametailAllyFx.Find(ally)?.PlayPersistent();

        return ally;
    }

    /// <summary>对一组目标造成支援伤害：忽略攻方增伤，也不触发荆棘/蜂刺。</summary>
    /// <param name="hitEffectId">命中时在目标身上播放的 flipbook 特效 id（不含路径）；null 时只走原版受击火花。</param>
    public static Task DealSupportDamage(
        PlayerChoiceContext choiceContext,
        Player owner,
        IEnumerable<Creature> targets,
        int amount,
        string? hitEffectId = null)
    {
        List<Creature> list = targets.Where(c => c.IsAlive).ToList();
        if (list.Count == 0 || owner.Creature == null)
        {
            return Task.CompletedTask;
        }

        // 伤害前播：目标还活着，Vfx 容器还在；同时避开原版 DamageTargetData.hitVfx
        // 在致死目标上可能拿到 null 容器的问题。
        PlayHitVfx(list, hitEffectId);

        return CreatureCmd.Damage(
            choiceContext,
            list,
            amount,
            ValueProp.Move | FlametailValueProps.GetIgnoreAttackerDamageModifiers(),
            owner.Creature);
    }

    /// <summary>在目标身上播放指定的 flipbook 命中特效（伤害结算前调用，目标还活着）。</summary>
    public static void PlayHitVfx(IEnumerable<Creature> targets, string? hitEffectId)
    {
        if (hitEffectId == null || TestMode.IsOn)
        {
            return;
        }

        foreach (Creature target in targets)
        {
            if (target is { IsAlive: true })
            {
                FlipbookHitVfx.Create(target, hitEffectId);
            }
        }
    }

    /// <summary>支援格挡：不受敏捷/脆弱影响。</summary>
    public static Task GainSupportBlock(
        PlayerChoiceContext choiceContext,
        Player owner,
        CardPlay cardPlay,
        int amount)
    {
        return owner.Creature == null
            ? Task.CompletedTask
            : CreatureCmd.GainBlock(owner.Creature, amount, ValueProp.Move | ValueProp.Unpowered, cardPlay);
    }

    /// <summary>
    /// 播放一次「召唤 → 攻击 → 离场」的一次性特效（灰毫/野鬃/远牙/瑕光用）。
    /// 和原支援牌完全同一套场景与参数，入场光环、武器挂点特效、射弹都在里面。
    /// </summary>
    public static async Task PlaySummonVfx(Creature source, Creature? target, string scenePath, bool aoe = false)
    {
        if (TestMode.IsOn)
        {
            return;
        }

        var impactTcs = new TaskCompletionSource();
        SummonedAllyVfx? vfx = SummonedAllyVfx.Create(source, target, scenePath, impactTcs, aoe);
        if (vfx != null)
        {
            source.GetVfxContainer()?.AddChildSafely(vfx);
        }

        await impactTcs.Task;
    }

    /// <summary>让留场干员播一次自己的攻击动作（动画器把 Attack 触发器接在各自的攻击动作上）。</summary>
    public static void PlayAllyAttack(Creature ally)
    {
        if (TestMode.IsOn)
        {
            return;
        }

        NCreature? node = NCombatRoom.Instance?.GetCreatureNode(ally);
        node?.SetAnimationTrigger("Attack");
        float duration = (ally.Monster as flametailAllyMonster)?.AttackAnimationDuration ?? 1f;
        flametailAllyFx.Find(ally)?.PlayAttack(duration);
    }

    /// <summary>
    /// 播攻击动作并等到动作的命中帧，再让调用方结算伤害。
    /// 时序参照对应召唤场景的 ImpactRatio：动作时长 × 命中比例。
    /// </summary>
    public static async Task PlayAllyAttackAndWait(Creature ally, float impactDelay)
    {
        PlayAllyAttack(ally);

        if (impactDelay > 0.001f)
        {
            await Cmd.CustomScaledWait(impactDelay * 0.5f, impactDelay);
        }
    }

    /// <summary>按生命上限取最低的若干敌人。</summary>
    public static List<Creature> LowestMaxHpEnemies(ICombatState combatState, int count) =>
        combatState.HittableEnemies
            .OrderBy(c => c.MaxHp)
            .ThenBy(c => c.CombatId ?? 0)
            .Take(count)
            .ToList();

    /// <summary>当前生命值最低的敌人。</summary>
    public static Creature? LowestCurrentHpEnemy(ICombatState combatState) =>
        combatState.HittableEnemies
            .OrderBy(c => c.CurrentHp)
            .ThenBy(c => c.CombatId ?? 0)
            .FirstOrDefault();

    /// <summary>生命上限最高的敌人。</summary>
    public static Creature? HighestMaxHpEnemy(ICombatState combatState) =>
        combatState.HittableEnemies
            .OrderByDescending(c => c.MaxHp)
            .ThenBy(c => c.CombatId ?? 0)
            .FirstOrDefault();

    /// <summary>第一名敌人（按槽位顺序）。</summary>
    public static Creature? FirstEnemy(ICombatState combatState) =>
        combatState.HittableEnemies.FirstOrDefault();

    /// <summary>
    /// 取下一位空闲的槽位号：存活干员已占用的号里，最小的那个空号。
    ///
    /// 不能简单地取「最大号 + 1」：<c>CreatureCmd.Kill</c> 只把敌对生物移出
    /// <c>combatState.Creatures</c>（`shouldRemoveFromCombat &amp;&amp; Side == Enemy`），
    /// 玩家侧的干员退场后仍然留在 <c>Creatures</c> 里、power 也还在，于是最大号一直
    /// 被死掉的干员占着，下一只干员会越站越远。所以这里只数存活的干员，并且复用
    /// 空出来的号（中间那只退场也能补位），站位才会贴着玩家。
    /// </summary>
    private static int NextOrder(ICombatState combatState, uint? protectedCombatId)
    {
        uint protectedId = protectedCombatId ?? uint.MaxValue;
        var used = new HashSet<int>();

        foreach (Creature creature in combatState.Creatures)
        {
            if (!creature.IsAlive)
            {
                continue;
            }

            flametailOnFieldAllyPower? power = creature.GetPower<flametailOnFieldAllyPower>();
            if (power == null || power.ProtectedCombatId != protectedId)
            {
                continue;
            }

            used.Add(Math.Max(0, power.SummonOrder));
        }

        int order = 0;
        while (used.Contains(order))
        {
            order++;
        }

        return order;
    }

    /// <summary>
    /// 非宠物不会被 <c>NCombatRoom.PlayerAndPets</c> 自动排列，需要手动摆到玩家右侧。
    /// 只做尽力而为：节点还没建好时直接跳过，下一帧不会补位（后续接立绘时再处理）。
    ///
    /// 站位沿用单人规则（主人右侧 +150，同主人第 N 只再右移 90）。多人时靠左玩家的
    /// 这个位置会和邻座玩家重叠，重叠只靠树序解决、不动玩家：
    /// 干员的节点已经由 <see cref="Patches.FlametailAllyContainerPatch"/> 放进玩家容器，
    /// 这里只需把它排到第 0 位——同 z 下先绘制，等于排在所有玩家（包括邻座）下面。
    /// </summary>
    private static void PlaceBesidePlayer(Creature ally, Creature ownerCreature, int order)
    {
        NCombatRoom? room = NCombatRoom.Instance;
        if (room == null)
        {
            return;
        }

        NCreature? playerNode = room.GetCreatureNode(ownerCreature);
        NCreature? allyNode = room.GetCreatureNode(ally);
        if (playerNode == null || allyNode == null)
        {
            return;
        }

        // 排在容器最前面：同 z 时先绘制，等于排在所有玩家下面。
        allyNode.GetParent()?.MoveChildSafely(allyNode, 0);

        allyNode.GlobalPosition = playerNode.GlobalPosition
            + Vector2.Right * (playerNode.Hitbox.Size.X * 0.5f + 150f + 90f * order);
    }
}
