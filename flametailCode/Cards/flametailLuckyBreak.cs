using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using flametail.Cards.Summons;
using flametail.Characters;
using flametail.Helpers;
using STS2RitsuLib.Interop.AutoRegistration;
using STS2RitsuLib.Scaffolding.Content;

namespace flametail.Cards;

/// <summary>
/// 左右逢源：从卡西米尔干员中选一名召唤，支援你一次。
///
/// 八个选项是各自独立的 token 卡（<see cref="flametailSummonToken"/>），
/// 只作为选牌界面的载荷：不进入牌堆、不经过 <c>CardCmd.Play</c>，
/// 所以不会触发双次打出/反制/「每当你打出」这类钩子。
/// 效果文字写在各 token 的图鉴条目里，卡面不展开。
/// </summary>
[RegisterCard(typeof(flametailCardPool))]
public sealed class flametailLuckyBreak : ModCardTemplate
{
    private const int BaseEnergyCost = 2;
    private const CardType CardKind = CardType.Skill;
    private const CardRarity CardRarityValue = CardRarity.Rare;
    private const TargetType CardTarget = TargetType.Self;
    private const bool ShowInCardLibrary = true;

    private static readonly CardAssetProfile _assetProfile = new(
        PortraitPath: $"{Entry.ResPath}/images/cards/{"flametailLuckyBreak"}.png");
    public override CardAssetProfile AssetProfile => _assetProfile;

    public override IEnumerable<CardKeyword> CanonicalKeywords =>
        new[] { CardKeyword.Exhaust };

    public flametailLuckyBreak() : base(BaseEnergyCost, CardKind, CardRarityValue, CardTarget, ShowInCardLibrary)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        ICombatState combatState = Owner.Creature.CombatState!;

        List<CardModel> choices = new()
        {
            combatState.CreateCard<flametailSummonAshlock>(Owner),
            combatState.CreateCard<flametailSummonWildMane>(Owner),
            combatState.CreateCard<flametailSummonFartooth>(Owner),
            combatState.CreateCard<flametailSummonBlemishine>(Owner),
            combatState.CreateCard<flametailSummonNearl>(Owner),
            combatState.CreateCard<flametailSummonViviana>(Owner),
            combatState.CreateCard<flametailSummonGravel>(Owner)
        };

        // 玛恩纳只在升级后可选，且整局游戏限一次；
        // 用过之后第八个选项变成「玛恩纳正在享受带薪年假」的占位（文档要求），
        // 这样升级后的候选始终是 8 张，保持 4 + 4。
        if (IsUpgraded)
        {
            // 本次战斗里的使用记录只在该战斗内有效；SL 回到战斗开始后会重置。
            choices.Add(MlynarSummonTracker.IsUsed(Owner)
                ? combatState.CreateCard<flametailSummonMlynarOnLeave>(Owner)
                : combatState.CreateCard<flametailSummonMlynar>(Owner));
        }

        // 升级后的卡面直接展示升级值，玩家看到的就是最终形态。
        if (IsUpgraded)
        {
            foreach (CardModel choice in choices)
            {
                CardCmd.Upgrade(choice);
            }
        }

        // 八选一不能用 FromChooseACardScreen：原版该方法只接受 3 张以内的牌。
        // FromSimpleGrid 支持任意数量，并保留多人选择同步。
        var prefs = new CardSelectorPrefs(
            new LocString("cards", "FLAMETAIL_LUCKY_BREAK_PROMPT"),
            1,
            1)
        {
            Cancelable = false,
        };

        // 4 + 4 的布局由 FlametailAllySelectLayoutPatch 直接按候选牌判断；
        // 多人模式下另一名玩家选择时本地不会弹界面，不需要也不应该挂全局标记。
        CardModel? chosen = (await CardSelectCmd.FromSimpleGrid(
            choiceContext,
            choices,
            Owner,
            prefs)).FirstOrDefault();

        if (chosen is flametailSummonToken token)
        {
            await token.Execute(choiceContext, cardPlay);
        }
    }

    protected override void OnUpgrade()
    {
        // 升级效果由 OnPlay 实现：解锁玛恩纳，并让所有候选干员按升级值结算。
    }
}
