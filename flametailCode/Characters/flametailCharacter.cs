using Godot;
using MegaCrit.Sts2.Core.Animation;
using MegaCrit.Sts2.Core.Bindings.MegaSpine;
using MegaCrit.Sts2.Core.Entities.Characters;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Saves.Runs;
using STS2RitsuLib.Interop.AutoRegistration;
using STS2RitsuLib.Scaffolding.Characters;
using STS2RitsuLib.Scaffolding.Godot;
using STS2RitsuLib.Scaffolding.Visuals.StateMachine;

namespace flametail.Characters;

[RegisterCharacter]
public sealed class flametailCharacter : ModCharacterTemplate<flametailCardPool, flametailRelicPool, flametailPotionPool>
{
	public static readonly Color ThemeColor = new(0.85f, 0.35f, 0.24f);

	private const string SceneRoot = $"{Entry.ResPath}/scenes/characters";
	private const string ImageRoot = $"{Entry.ResPath}/images/characters";
	private const string CharacterScenePath = $"{SceneRoot}/flametail_character.tscn";
	private const string EnergyCounterScenePath = $"{SceneRoot}/flametail_energy_counter.tscn";
	private const string MerchantScenePath = $"{SceneRoot}/flametail_merchant.tscn";
	private const string RestSiteScenePath = $"{SceneRoot}/flametail_rest_site.tscn";
	private const string CharacterSelectBgScenePath = $"{SceneRoot}/flametail_character_select_bg.tscn";

	// 角色名称颜色。
	public override Color NameColor => ThemeColor;
	// 能量图标轮廓颜色。
	public override Color EnergyLabelOutlineColor => new(0.08f, 0.18f, 0.24f);
	// 地图绘制颜色。
	public override Color MapDrawingColor => ThemeColor;

	// 人物性别（男女中立）。
	public override CharacterGender Gender => CharacterGender.Neutral;

	// 初始血量和金币。
	public override int StartingHp => 70;
	public override int StartingGold => 99;

	/// <summary>
	/// 玛恩纳是否已被召唤过（左右逢源升级后的第 8 个选项，整局游戏限一次）。
	///
	/// 存在角色模型上，不存卡上：卡牌实例会被复制/序列化，读档与联机重放会让
	/// 计数翻倍（见 flametailArmorUpgrade 的注释）。角色模型每局唯一，随存档序列化。
	///
	/// 战斗中不会立即置位：使用记录先放在 <see cref="flametail.Helpers.MlynarSummonTracker"/>
	/// 的当前战斗上下文里，战斗正常结束才提交到这里。这样战斗中 SL 回到战斗开始、
	/// 或退出重进这场战斗时，本次使用会一起重置。
	/// </summary>
	[SavedProperty]
	public bool MlynarSummoned { get; set; }

	// CharacterAssetProfile 按类别拆分。你只写需要替换的部分，其他字段会保留回退。
	// AssetProfile 只指定模板自带的静态占位资源；没有复制的音频、拖尾、转场等资源继续从占位角色回退。
	private static readonly CharacterAssetProfile _assetProfile = new(
		Scenes: new CharacterSceneAssetSet(
			// 人物模型 tscn 路径。
			VisualsPath: CharacterScenePath,
			// 能量表盘 tscn 路径。
			EnergyCounterPath: EnergyCounterScenePath,
			// 商店人物场景。
			MerchantAnimPath: MerchantScenePath,
			// 篝火休息场景。
			RestSiteAnimPath: RestSiteScenePath),
		Ui: new CharacterUiAssetSet(
			// 人物头像纹理（用于表情轮盘等）。
			IconTexturePath: $"{ImageRoot}/flametail_character_icon.png",
			// 人物头像轮廓。
			IconOutlineTexturePath: $"{ImageRoot}/flametail_character_icon_outline.png",
			// 顶部 HUD 头像场景。
			IconPath: $"{Entry.ResPath}/scenes/ui/character_icons/flametail_icon.tscn",
			// 人物选择背景。
			CharacterSelectBgPath: CharacterSelectBgScenePath,
			// 人物选择图标。
			CharacterSelectIconPath: $"{ImageRoot}/flametail_character_select.png",
			// 人物选择图标-锁定状态。
			CharacterSelectLockedIconPath: $"{ImageRoot}/flametail_character_select_locked.png",
			// 地图上的角色标记图标、表情轮盘上的角色头像。
			MapMarkerPath: $"{ImageRoot}/flametail_map_marker.png"));
	public override CharacterAssetProfile AssetProfile => _assetProfile;

	// 某个字段没写时，RitsuLib 会从占位角色配置里补齐。
	// public override string? PlaceholderCharacterId => "ironclad";

	// 角色选择音效路径。我们会在 SfxCmd.Play 里用 Harmony 拦截这个 sentinel，
	// 实际播放 mod 里的 YanWei_Select.sample。
	public override string CharacterSelectSfx => "event:/sfx/characters/flametail/flametail_select";

	// 如果你的人物不需要时间线小故事，加上这句。
	public override bool RequiresEpochAndTimeline => false;
	// 攻击和施法动画延迟，以对齐动画。静态占位资源不需要延迟。
	public override float AttackAnimDelay => 0f;
	public override float CastAnimDelay => 0f;

	// 骨架只有 idle_loop / attack / cast / die / relaxed_loop，没有 hurt。
	// 基类 GenerateAnimator 会无条件注册 hurt 状态：角色受击触发 Hit 时
	// CreatureAnimator 会切到骨架里不存在的 hurt 动画，打警告后把状态机停在
	// 无动画状态，待机动画不再恢复。这里用 RitsuLib 的标准状态图工厂，
	// hit 传 null 让其回退到 idle（受击时继续播放待机）。
	protected override CreatureAnimator? SetupCustomCreatureAnimator(MegaSprite controller)
	{
		return ModAnimStateMachines.Standard(
			controller,
			"idle_loop",
			"die", false,
			null, false,
			"attack", false,
			"cast", false,
			"relaxed_loop", true);
	}

	// 让 RitsuLib 把普通 Godot 场景转换成游戏需要的 NCreatureVisuals。
	// 自动转换人物场景，让你不需要手动挂脚本。复制即可。
	protected override NCreatureVisuals? TryCreateCreatureVisuals()
	{
		return RitsuGodotNodeFactories.CreateFromScenePath<NCreatureVisuals>(
			CharacterScenePath);
	}

	// 攻击建筑师的攻击特效列表。
	public override List<string> GetArchitectAttackVfx()
	{
		return
		[
			"vfx/vfx_attack_blunt",
			"vfx/vfx_heavy_blunt",
			"vfx/vfx_attack_slash",
			"vfx/vfx_bloody_impact",
            "vfx/vfx_rock_shatter"
		];
	}
}
