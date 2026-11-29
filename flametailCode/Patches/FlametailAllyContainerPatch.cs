using System.Collections.Generic;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using flametail.Monsters;

namespace flametail.Patches;

/// <summary>
/// 把玩家侧的留场干员放进 <c>AllyContainer</c>（和原版宠物同一个容器）。
///
/// <c>NCombatRoom.AddCreature</c> 是按「是不是玩家 / 有没有 PetOwner」分容器的：
/// <code>
/// if (creature.IsPlayer || creature.PetOwner != null) _allyContainer.AddChildSafely(nCreature);
/// else _enemyContainer.AddChildSafely(nCreature);
/// </code>
/// 奥斯提、瓦皮是宠物（<c>PetOwner != null</c>），所以直接进 AllyContainer；
/// 我们的干员既不是玩家也不是宠物，会被当成敌人放进 EnemyContainer，
/// 而 EnemyContainer 排在 AllyContainer 之后，同层时就会画在玩家前面。
///
/// 不能做成宠物来蹭这段逻辑：<c>PetOwner</c> 会牵动玩法语义——
/// <c>CreatureCmd.GetDamageResults</c> 把 <c>target.PetOwner?.Creature</c> 当作格挡来源，
/// <c>NCreature</c> 会把队友的宠物标记成 <c>_isRemotePlayerOrPet</c> 并隐藏血条，
/// 而且 <c>PlayerCombatState.Pets</c> 还被瓦皮/护符/鸟等来源共用。
///
/// 也不能等 AddCreature 返回后再 Reparent：那会触发 <c>NCreature._ExitTree</c>，
/// 它会 Cancel 掉 <c>DeathAnimCancelToken</c> 并退订一堆事件。
/// 所以在创建节点时就按宠物的方式放进 AllyContainer，之后只做同容器内的排序。
/// </summary>
[HarmonyPatch(typeof(NCombatRoom), nameof(NCombatRoom.AddCreature))]
internal static class FlametailAllyContainerPatch
{
    private static readonly AccessTools.FieldRef<NCombatRoom, List<NCreature>> CreatureNodes =
        AccessTools.FieldRefAccess<NCombatRoom, List<NCreature>>("_creatureNodes");

    private static readonly AccessTools.FieldRef<NCombatRoom, Control> AllyContainer =
        AccessTools.FieldRefAccess<NCombatRoom, Control>("_allyContainer");

    private static bool Prefix(NCombatRoom __instance, Creature creature)
    {
        if (creature.Player != null || creature.PetOwner != null)
        {
            return true;
        }

        if (creature.Monster is not flametailAllyMonster)
        {
            return true;
        }

        NCreature? node = NCreature.Create(creature);
        if (node == null)
        {
            return true;
        }

        // 复刻 AddCreature 里「宠物以外没有槽位」的那条路径，只把容器换成 AllyContainer。
        CreatureNodes(__instance).Add(node);
        AllyContainer(__instance).AddChildSafely(node);
        __instance.UpdateCreatureNavigation();
        return false;
    }
}
