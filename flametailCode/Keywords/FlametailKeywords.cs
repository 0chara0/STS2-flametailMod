using MegaCrit.Sts2.Core.Entities.Cards;
using STS2RitsuLib.Interop.AutoRegistration;
using STS2RitsuLib.Keywords;

namespace flametail.Keywords;

/// <summary>
/// 注册 flametail 的自定义卡牌词条。
/// “反制”词条本身不注入描述文本（由各卡牌描述以 [gold] 手动呈现“反制/反制时：”），
/// 仅提供卡牌悬停说明（IncludeInCardHoverTip）。
///
/// 注意：RitsuLib 0.6.x 的 ModTypeDiscoveryHub 已会自动处理 [RegisterOwnedCardKeyword]；
/// Entry.Initialize 中的显式注册用于让词条更早建立，其数据必须与本文件的 attribute 完全一致
/// （相同数据的重复注册是幂等的，数据不一致会抛异常）。
/// </summary>
[RegisterOwnedCardKeyword(
    "Counter",
    CardDescriptionPlacement = ModKeywordCardDescriptionPlacement.None,
    IncludeInCardHoverTip = true)]
[RegisterOwnedCardKeyword(
    "Pain",
    CardDescriptionPlacement = ModKeywordCardDescriptionPlacement.BeforeCardDescription,
    IncludeInCardHoverTip = true)]
[RegisterOwnedCardKeyword(
    "Support",
    CardDescriptionPlacement = ModKeywordCardDescriptionPlacement.BeforeCardDescription,
    IncludeInCardHoverTip = true)]
[RegisterOwnedCardKeyword(
    "Ephemeral",
    CardDescriptionPlacement = ModKeywordCardDescriptionPlacement.None,
    IncludeInCardHoverTip = true)]
[RegisterOwnedCardKeyword(
    "Footwork",
    CardDescriptionPlacement = ModKeywordCardDescriptionPlacement.None,
    IncludeInCardHoverTip = true)]
[RegisterOwnedCardKeyword(
    "Dodge",
    CardDescriptionPlacement = ModKeywordCardDescriptionPlacement.None,
    IncludeInCardHoverTip = true)]
[RegisterOwnedCardKeyword(
    "Onfield",
    CardDescriptionPlacement = ModKeywordCardDescriptionPlacement.None,
    IncludeInCardHoverTip = true)]
public static class FlametailKeywords
{
    /// <summary>
    /// 反制词条的 CardKeyword 值，用于卡牌的 CanonicalKeywords。
    /// 该 ID 由 RegisterOwnedCardKeyword("Counter") 自动生成。
    /// </summary>
    public static readonly CardKeyword Counter =
        ModKeywordRegistry.GetCardKeyword("FLAMETAIL_KEYWORD_COUNTER");

    /// <summary>
    /// 疼痛词条的 CardKeyword 值，用于卡牌的 CanonicalKeywords。
    /// 该 ID 由 RegisterOwnedCardKeyword("Pain") 自动生成。
    /// </summary>
    public static readonly CardKeyword Pain =
        ModKeywordRegistry.GetCardKeyword("FLAMETAIL_KEYWORD_PAIN");

    /// <summary>
    /// 支援词条的 CardKeyword 值，用于卡牌的 CanonicalKeywords。
    /// 该 ID 由 RegisterOwnedCardKeyword("Support") 自动生成。
    /// </summary>
    public static readonly CardKeyword Support =
        ModKeywordRegistry.GetCardKeyword("FLAMETAIL_KEYWORD_SUPPORT");

    /// <summary>
    /// 即逝词条的 CardKeyword 值，用于卡牌的 CanonicalKeywords。
    /// 该 ID 由 RegisterOwnedCardKeyword("Ephemeral") 自动生成。
    /// </summary>
    public static readonly CardKeyword Ephemeral =
        ModKeywordRegistry.GetCardKeyword("FLAMETAIL_KEYWORD_EPHEMERAL");

    /// <summary>
    /// 步法词条的 CardKeyword 值。
    /// 该 ID 由 RegisterOwnedCardKeyword("Footwork") 自动生成。
    /// 使用 <see cref="ModKeywordCardDescriptionPlacement.None"/> 使其不会作为顶部/底部独立金句插入描述，
    /// 但 <see cref="IncludeInCardHoverTip"/> 仍会把它加入卡牌悬停提示。
    /// </summary>
    public static readonly CardKeyword Footwork =
        ModKeywordRegistry.GetCardKeyword("FLAMETAIL_KEYWORD_FOOTWORK");

    /// <summary>
    /// 闪避词条的 CardKeyword 值。
    /// 描述复用闪避 power 的文案（闪避优先于格挡，抵消1次攻击伤害），
    /// 供描述里以 [gold]闪避[/gold] 呈现的卡牌加入 CanonicalKeywords 以获得侧边说明。
    /// </summary>
    public static readonly CardKeyword Dodge =
        ModKeywordRegistry.GetCardKeyword("FLAMETAIL_KEYWORD_DODGE");

    /// <summary>
    /// 场上词条的 CardKeyword 值（手牌、抽牌堆和弃牌堆）。
    /// 描述用 None 不注入独立行（各卡描述里已以 [gold]场上[/gold] 手动呈现），
    /// 仅保留 IncludeInCardHoverTip=true 的悬停说明。
    /// </summary>
    public static readonly CardKeyword Onfield =
        ModKeywordRegistry.GetCardKeyword("FLAMETAIL_KEYWORD_ONFIELD");
}
