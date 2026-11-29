using System.Collections.Generic;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using flametail.Cards.Summons;

namespace flametail.Patches;

/// <summary>
/// 左右逢源的八选一固定排成 4 + 4。
///
/// 原版简单选牌界面按 ScrollContainer 宽度自动算列数，宽屏下 8 张会排成 5+3。
/// 这里在界面 <c>_Ready</c> 之前把滚动区域改成刚好 4 张牌的宽度并居中，
/// 后续 <c>ConnectSignalsAndInitGrid</c> 就会按 4 列初始化。
///
/// 判据直接看界面自己的候选牌（<c>_cards</c> 全是 <see cref="flametailSummonToken"/>），
/// 不用全局「正在选干员」标记：多人模式下另一名玩家选干员时本地不会弹这个界面，
/// 全局标记会一直挂到他选完，把本地玩家这段时间打开的其它选牌界面也挤成 4 列。
/// </summary>
[HarmonyPatch(typeof(NSimpleCardSelectScreen), nameof(NSimpleCardSelectScreen._Ready))]
internal static class FlametailAllySelectLayoutPatch
{
    private const int ColumnCount = 4;

    // 与 NCardGrid 内部一致：卡片尺寸 = NCard.defaultSize * 小卡缩放，列间距 40。
    private const float CardPadding = 40f;

    // _cards 是 NCardGridSelectionScreen 的 protected 字段，Create 时（入树前）就已赋值，
    // 所以 _Ready 里能直接判断这张界面是不是干员八选一。
    private static readonly AccessTools.FieldRef<NSimpleCardSelectScreen, IReadOnlyList<CardModel>> CardsRef =
        AccessTools.FieldRefAccess<NSimpleCardSelectScreen, IReadOnlyList<CardModel>>("_cards");

    private static void Prefix(NSimpleCardSelectScreen __instance)
    {
        if (!IsAllyChoice(CardsRef(__instance)))
        {
            return;
        }

        Control? scroll = __instance.GetNodeOrNull<Control>("%ScrollContainer");
        if (scroll == null)
        {
            return;
        }

        float cardWidth = NCard.defaultSize.X * NCardHolder.smallScale.X;
        float width = ColumnCount * cardWidth + (ColumnCount - 1) * CardPadding;

        Vector2 viewport = __instance.GetViewport().GetVisibleRect().Size;
        float screenWidth = viewport.X > 1f ? viewport.X : __instance.Size.X;
        float height = viewport.Y > 80f ? viewport.Y - 80f : __instance.Size.Y;

        // 取消左右拉伸锚点，改成固定宽度并水平居中。
        scroll.AnchorLeft = 0f;
        scroll.AnchorTop = 0f;
        scroll.AnchorRight = 0f;
        scroll.AnchorBottom = 0f;
        scroll.OffsetLeft = (screenWidth - width) * 0.5f;
        scroll.OffsetRight = scroll.OffsetLeft + width;
        scroll.OffsetTop = 0f;
        scroll.OffsetBottom = height;
    }

    /// <summary>候选牌是否全部是左右逢源的干员 token（7 张基础版 / 8 张升级版）。</summary>
    private static bool IsAllyChoice(IReadOnlyList<CardModel>? cards)
    {
        if (cards == null || cards.Count == 0)
        {
            return false;
        }

        foreach (CardModel card in cards)
        {
            if (card is not flametailSummonToken)
            {
                return false;
            }
        }

        return true;
    }
}
