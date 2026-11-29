using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models.Powers;
using flametail.Powers;

namespace flametail.Patches;

/// <summary>
/// 让留场干员身上的缓冲参与伤害预览。
///
/// 0.114 的 <c>CreatureCmd.Damage</c> 会先用
/// <c>LoseHpInternal(amount, dryRun: true)</c> 算出 pre-block 承伤结果，
/// 而 <c>BufferPower</c> 的 <c>ModifyHpLostAfterOstyLate</c> 只会在
/// <c>Hook.ModifyHpLost</c> 阶段跑；pre-block 重定向目标不会走那一步。
///
/// 这里只在 dry-run 时把「带 flametailOnFieldAllyPower + 有缓冲」的己方生物
/// 的 HP 损失预览为 0，让后续的玩家格挡/溢出计算也按 0 推进。
/// 真正的缓冲层数由 <see cref="flametailOnFieldAllyPower.BeforeDamageReceived"/>
/// 在真实伤害结算时消耗，预览不会扣层。
/// </summary>
[HarmonyPatch(
    typeof(Creature),
    nameof(Creature.LoseHpInternal),
    new[] { typeof(decimal), typeof(bool) })]
internal static class flametailAllyBufferPatch
{
    private static bool Prefix(
        Creature __instance,
        decimal amount,
        bool dryRun,
        ref HpLossResult __result)
    {
        if (!dryRun || amount <= 0m)
        {
            return true;
        }

        if (__instance.GetPower<flametailOnFieldAllyPower>() == null)
        {
            return true;
        }

        BufferPower? buffer = __instance.GetPower<BufferPower>();
        if (buffer == null || buffer.Amount <= 0)
        {
            return true;
        }

        __result = new HpLossResult
        {
            hpLost = 0,
            killed = false,
            overkillAmount = 0,
        };
        return false;
    }
}
