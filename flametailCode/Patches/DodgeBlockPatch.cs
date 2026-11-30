using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.ValueProps;
using flametail.Powers;

namespace flametail.Patches;

/// <summary>
/// Harmony 补丁：让闪避在格挡真正被消耗之前吸收攻击。
///
/// 0.114 的伤害管线是「先算结果、再派发 <c>BeforeDamageReceived</c>」：
/// <list type="number">
/// <item><c>CreatureCmd.Damage</c> 入口（本补丁登记“这次伤害会被闪避”）；</item>
/// <item><c>CreatureCmd.GetDamageResults</c> 用 <c>DamageBlockInternal(dryRun: true)</c> 预演一遍；</item>
/// <item><c>Hook.BeforeDamageReceived</c>（<see cref="flametailDodgePower"/> 在这里扣 1 层）；</item>
/// <item><c>ApplyDamageResults</c> 真正扣格挡 / 扣血。</item>
/// </list>
/// 因此标记必须在第 1 步就登记好，否则第 2 步算出来的未格挡伤害已经带上 HP 损失，
/// 后面再拦截格挡也救不回来（旧实现只在第 3 步登记，结果闪避只扣层、不挡伤害）。
///
/// 敌方意图预览走的是 <see cref="MegaCrit.Sts2.Core.Hooks.Hook.ModifyDamage"/> 与
/// <c>GetDamageResultsPreview</c>，不会经过 <c>CreatureCmd.Damage</c>，所以预览不受影响。
///
/// 维护两组按战斗隔离的标记：
/// - <see cref="_pendingDodgesByCombat"/>：闪避已登记、待由格挡阶段消费的“待缓冲”标记。
/// - <see cref="_dodgedThisDamageByCombat"/>：当前这段伤害实际被闪避抵消的记录，供
///   <c>AfterDamageReceived</c> 之类的后置阶段查询。
/// </summary>
public static class DodgeBlockPatch
{
    // 待消费的闪避标记：真实伤害入口加入，DamageBlockInternal 在真实结算那一遍取出并跳过格挡。
    private static readonly ConditionalWeakTable<ICombatState, HashSet<Creature>> _pendingDodgesByCombat = new();

    // 本段伤害已被闪避抵消的记录：真实结算时写入，每次伤害结算前清空。
    private static readonly ConditionalWeakTable<ICombatState, HashSet<Creature>> _dodgedThisDamageByCombat = new();

    // 本段伤害被 pre-block 重定向（瓦皮 / 留场干员）替该生物接走的记录。
    // 供反制上下文判定「本次攻击已被抵消」：破隙等牌在干员承伤时也应能正常打出。
    private static readonly ConditionalWeakTable<ICombatState, HashSet<Creature>> _preBlockAbsorbedByCombat = new();

    static DodgeBlockPatch()
    {
        CombatManager.Instance.CombatEnded += room =>
        {
            if (room?.CombatState != null)
            {
                _pendingDodgesByCombat.Remove(room.CombatState);
                _dodgedThisDamageByCombat.Remove(room.CombatState);
                _preBlockAbsorbedByCombat.Remove(room.CombatState);
            }
        };
    }

    private static HashSet<Creature> GetSetForCombat(ConditionalWeakTable<ICombatState, HashSet<Creature>> table, ICombatState? combat)
    {
        if (combat == null)
        {
            return new HashSet<Creature>();
        }

        if (!table.TryGetValue(combat, out var set))
        {
            set = new HashSet<Creature>();
            table.Add(combat, set);
        }

        return set;
    }

    /// <summary>
    /// 标记目标在本段伤害中应被闪避抵消。
    /// </summary>
    public static void RegisterDodge(Creature target)
    {
        var set = GetSetForCombat(_pendingDodgesByCombat, target.CombatState);
        // 先清除可能残留的标记，避免目标转移等边界情况导致下一次受击被错误闪避。
        set.Remove(target);
        set.Add(target);
    }

    /// <summary>
    /// 目标本段伤害是否已登记闪避（尚未被真实格挡阶段消费）。
    /// 由 <see cref="flametailDodgePower.BeforeDamageReceived"/> 判断是否要扣层。
    /// </summary>
    public static bool HasPending(Creature target)
    {
        return GetSetForCombat(_pendingDodgesByCombat, target.CombatState).Contains(target);
    }

    /// <summary>
    /// 查询指定生物在本段伤害中是否被闪避抵消。
    /// 只能在伤害结算的后续阶段（如 AfterDamageReceived）调用。
    /// </summary>
    public static bool WasAttackDodged(Creature target)
    {
        return GetSetForCombat(_dodgedThisDamageByCombat, target.CombatState).Contains(target);
    }

    /// <summary>
    /// 清除指定生物在本段伤害中的闪避记录。
    /// 伤害被 pre-block 重定向接走时调用，避免玩家本体的闪避被白白消耗。
    /// </summary>
    public static void ClearDodge(Creature target)
    {
        GetSetForCombat(_pendingDodgesByCombat, target.CombatState).Remove(target);
        GetSetForCombat(_dodgedThisDamageByCombat, target.CombatState).Remove(target);
    }

    /// <summary>
    /// 查询指定生物在本段伤害中是否被 pre-block 重定向（瓦皮/留场干员）接走。
    /// 只能在伤害结算的后续阶段（如 AfterDamageReceived）调用。
    /// </summary>
    public static bool WasPreBlockAbsorbed(Creature target)
    {
        return GetSetForCombat(_preBlockAbsorbedByCombat, target.CombatState).Contains(target);
    }

    private static void RegisterPreBlockAbsorb(Creature target)
    {
        var set = GetSetForCombat(_preBlockAbsorbedByCombat, target.CombatState);
        set.Remove(target);
        set.Add(target);
    }

    private static void ClearPreBlockAbsorb(Creature target)
    {
        GetSetForCombat(_preBlockAbsorbedByCombat, target.CombatState).Remove(target);
    }

    /// <summary>
    /// 承伤重定向（瓦皮、留场干员等）把伤害整段接走后，玩家本体的格挡/闪避都不参与：
    /// 撤掉伤害入口登记的闪避标记，避免白扣一层；同时记下「本段伤害被接走」，
    /// 让反制上下文把这次攻击视为已被抵消（破隙等牌可以正常打出并回到手牌）。
    /// </summary>
    [HarmonyPatch(typeof(Hook), nameof(Hook.ModifyPreBlockDamageTarget))]
    private static class PreBlockRedirectPatch
    {
        private static void Postfix(Creature originalTarget, Creature? __result)
        {
            if (__result == null || __result == originalTarget)
            {
                return;
            }

            ClearDodge(originalTarget);
            RegisterPreBlockAbsorb(originalTarget);
        }
    }

    /// <summary>
    /// 真实伤害入口：在 <c>GetDamageResults</c> 预演之前登记闪避。
    /// 只处理敌人打来的、有实际数值的攻击；预览不经过 <c>CreatureCmd.Damage</c>，
    /// 所以这里不会因为卡面预览而消耗闪避。
    /// </summary>
    [HarmonyPatch(typeof(CreatureCmd), nameof(CreatureCmd.Damage), new[]
    {
        typeof(PlayerChoiceContext),
        typeof(IEnumerable<DamageTargetData>),
        typeof(decimal),
        typeof(ValueProp),
        typeof(Creature),
        typeof(CardModel),
        typeof(CardPlay),
        typeof(ModifyDamageHookType),
    })]
    private static class DamageCommandPatch
    {
        private static void Prefix(IEnumerable<DamageTargetData>? targetData, decimal amount, ValueProp props, Creature? dealer)
        {
            if (targetData == null)
            {
                return;
            }

            // 新的一段真实伤害：先清掉上一段的“被干员/瓦皮接走”标记，
            // 避免卡面预览等中间计算留下的标记被 AfterDamageReceived 误读。
            foreach (DamageTargetData data in targetData)
            {
                ClearPreBlockAbsorb(data.target);
            }

            if (amount <= 0m)
            {
                return;
            }

            if (dealer == null || dealer.IsDead || !dealer.IsEnemy || !props.IsPoweredAttack())
            {
                return;
            }

            foreach (DamageTargetData data in targetData)
            {
                if (!data.target.IsDead && data.target.GetPower<flametailDodgePower>() is { Amount: > 0 })
                {
                    RegisterDodge(data.target);
                }
            }
        }
    }

    [HarmonyPatch(typeof(Creature), nameof(Creature.DamageBlockInternal))]
    private static class DamageBlockInternalPatch
    {
        private static bool Prefix(Creature __instance, decimal amount, bool dryRun, ref decimal __result)
        {
            // 每次进入格挡消耗阶段都重置“本段伤害是否被闪避”的记录；
            // 这样同一生物的下一段/下一次伤害不会误读到上一次的闪避结果。
            var dodgedThisDamage = GetSetForCombat(_dodgedThisDamageByCombat, __instance.CombatState);
            dodgedThisDamage.Remove(__instance);

            var pending = GetSetForCombat(_pendingDodgesByCombat, __instance.CombatState);
            if (!pending.Contains(__instance))
            {
                return true;
            }

            // GetDamageResults 的 dry-run 预演：把伤害视为被完全抵消（未格挡伤害 = 0），
            // 但标记要留给 ApplyDamageResults 那一遍真实结算消费。
            if (dryRun)
            {
                __result = amount;
                return false;
            }

            pending.Remove(__instance);
            dodgedThisDamage.Add(__instance);

            // 跳过原始格挡消耗逻辑，把 amount 全部视为已被“缓冲”抵消，
            // 这样后续未格挡伤害 = 0，HP 不会减少，真实格挡也不会被扣。
            __result = amount;
            return false;
        }
    }
}
