using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Rooms;
using flametail.Characters;
using STS2RitsuLib.Interop.AutoRegistration;
using STS2RitsuLib.Models;

namespace flametail.Helpers;

/// <summary>
/// 玛恩纳「整局游戏限一次」的追踪。
///
/// 使用记录先只存在当前战斗里（按 <see cref="ICombatState"/> 隔离），
/// 战斗正常结束后才写回角色存档（<see cref="flametailCharacter.MlynarSummoned"/>）。
///
/// 这样在战斗中存档/读档回到战斗开始、或退出重进这场战斗时，本次使用会随
/// 战斗状态一起丢失，玛恩纳重新可选；真正打完这场战斗后才会在整局范围内禁用。
/// 写回必须发生在 <c>SaveManager.SaveRun</c> 之前，所以由
/// <see cref="flametailMlynarUsageHook.AfterCombatEnd"/> 提交。
/// </summary>
public static class MlynarSummonTracker
{
    private static readonly ConditionalWeakTable<ICombatState, HashSet<ulong>> _usedByCombat = new();

    /// <summary>这名玩家本局是否已经用过玛恩纳（含当前战斗里刚用过、尚未提交的情况）。</summary>
    public static bool IsUsed(Player? owner)
    {
        if (owner?.Character is not flametailCharacter character)
        {
            return false;
        }

        if (character.MlynarSummoned)
        {
            return true;
        }

        return owner.Creature.CombatState is { } combat
            && _usedByCombat.TryGetValue(combat, out HashSet<ulong>? used)
            && used.Contains(owner.NetId);
    }

    /// <summary>记录当前战斗里已经用过玛恩纳。战斗结束后才会写入角色存档。</summary>
    public static void MarkUsed(Player? owner)
    {
        if (owner?.Creature.CombatState is not { } combat)
        {
            return;
        }

        if (!_usedByCombat.TryGetValue(combat, out HashSet<ulong>? used))
        {
            used = new HashSet<ulong>();
            _usedByCombat.Add(combat, used);
        }

        used.Add(owner.NetId);
    }

    /// <summary>战斗正常结束：把本场使用记录提交到角色存档，并清理战斗状态。</summary>
    public static void Commit(CombatRoom? room)
    {
        if (room?.CombatState is not { } combat
            || !_usedByCombat.TryGetValue(combat, out HashSet<ulong>? used))
        {
            return;
        }

        _usedByCombat.Remove(combat);
        foreach (Player player in combat.Players)
        {
            if (used.Contains(player.NetId) && player.Character is flametailCharacter character)
            {
                character.MlynarSummoned = true;
            }
        }
    }
}

/// <summary>
/// 在战斗正常结束、自动存档之前提交玛恩纳的使用记录。
/// 必须用 <see cref="HookedSingletonModel"/>(<see cref="HookedSingletonModel.HookType.Combat"/>)：
/// 角色模型不参与战斗钩子枚举。
/// </summary>
[RegisterSingleton]
public sealed class flametailMlynarUsageHook : HookedSingletonModel
{
    public flametailMlynarUsageHook() : base(HookType.Combat)
    {
    }

    public override Task AfterCombatEnd(CombatRoom room)
    {
        MlynarSummonTracker.Commit(room);
        return Task.CompletedTask;
    }
}
