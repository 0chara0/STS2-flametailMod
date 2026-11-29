using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using flametail.Cards.Summons;

namespace flametail.Patches;

/// <summary>
/// 玛恩纳用过后的第八个选项不可选中。
///
/// 原版简单选牌界面没有「禁用单张卡」的接口，点击/确认统一走
/// <c>NSimpleCardSelectScreen.OnCardClicked</c>。这里拦掉该 token 的点击，
/// 让它只作为「玛恩纳正在享受带薪年假」的展示项，不进入已选集合。
/// </summary>
[HarmonyPatch(typeof(NSimpleCardSelectScreen), "OnCardClicked")]
internal static class FlametailAllyLeaveOptionPatch
{
    private static bool Prefix(CardModel card) =>
        card is not flametailSummonMlynarOnLeave;
}

/// <summary>
/// 把「带薪年假」占位卡在网格里做成禁用外观：不可点击、不可用控制器确认，并压暗颜色。
///
/// 只依赖 <see cref="NSimpleCardSelectScreen"/> 的点击拦截也能保证选不中，
/// 但卡片看起来仍然可选；这里在 holder 绑定卡牌时直接关闭 clickable，避免误导。
/// </summary>
[HarmonyPatch(typeof(NGridCardHolder), "UpdateName")]
internal static class FlametailAllyLeaveHolderPatch
{
    private static void Postfix(NGridCardHolder __instance)
    {
        if (__instance.CardModel is not flametailSummonMlynarOnLeave)
        {
            return;
        }

        __instance.SetClickable(false);
        __instance.Modulate = new Color(0.55f, 0.55f, 0.55f, 1f);

        if (__instance.Hitbox != null)
        {
            __instance.Hitbox.MouseDefaultCursorShape = Control.CursorShape.Arrow;
        }
    }
}
