using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.TestSupport;

namespace flametail.Nodes.Vfx;

/// <summary>一层跟随留场干员播放的 flipbook 特效。</summary>
/// <param name="EffectId">build_hit_vfx.py 生成的 generated/&lt;id&gt; 目录名。</param>
/// <param name="Offset">AnimatedSprite2D 的素材像素偏移（= 图中心 − 锚点）；节点 Scale 会再乘一次，不要再预乘世界缩放。</param>
/// <param name="Scale">世界缩放；骨骼跟随层的局部 Scale 还需除以 SpineSprite 的 0.35。</param>
/// <param name="ZIndex">-1 = 画在 SpineSprite 之前（本体之下）；0 = 画在本体之后。只用相对顺序，不使用负 z。</param>
/// <param name="Bone">Spine 骨骼名，留空则挂在干员的视觉原点（贴地从 <see cref="AtFoot"/> 抬到脚底）。</param>
/// <param name="Delay">相对播放起点的延迟（秒）。</param>
/// <param name="Opacity">不透明度。</param>
/// <param name="Premultiplied">素材是否按预乘 alpha 烘焙（含烟尘/暗色半透明的用预乘，否则加法混合会丢内容）。</param>
/// <param name="Loop">是否循环播放（常驻光环用）。</param>
/// <param name="MaterialFile">覆盖材质文件名（hits/ 下的 .tres）；留空则按 <paramref name="Premultiplied"/> 选加色/预乘。</param>
/// <param name="AtFoot">
/// 贴地特效（脚底光环等）：把图层抬到骨架原点（= 导出的骨架的脚底挂点）而不是
/// <c>NCreatureVisuals</c> 原点。SpineSprite 自身有 <c>position</c> 下沉，两者相差
/// <c>|SpineSprite.Position.Y|</c>（玛恩纳 19px），不补的话贴地光环会掉到脚底之下。
/// </param>
public sealed record AllyFxLayer(
    string EffectId,
    Vector2 Offset,
    float Scale,
    int ZIndex = 0,
    string Bone = "",
    float Delay = 0f,
    float Opacity = 1f,
    bool Premultiplied = false,
    bool Loop = false,
    string MaterialFile = "",
    bool AtFoot = false);

/// <summary>一个留场干员的特效配置。</summary>
public sealed class AllyFxConfig
{
    public IReadOnlyList<AllyFxLayer> Enter { get; init; } = Array.Empty<AllyFxLayer>();
    public IReadOnlyList<AllyFxLayer> Attack { get; init; } = Array.Empty<AllyFxLayer>();

    /// <summary>落地后一直循环、直到死亡动作开始前才清除的常驻光环。</summary>
    public IReadOnlyList<AllyFxLayer> Persistent { get; init; } = Array.Empty<AllyFxLayer>();
}

/// <summary>
/// 留场干员的常驻特效层：把原本挂在 <see cref="SummonedAllyVfx"/> 一次性时间轴上的
/// flipbook 特效搬到常驻战斗形象上。
///
/// 节点挂在 <see cref="NCreatureVisuals"/> 下（原点 = 脚底）；骨骼跟随层在 SpineSprite
/// 下放一个原生 <c>SpineBoneNode</c>，精灵直接挂在骨骼节点下，继承完整位置/旋转/缩放。
/// 整条链路都在原生层每帧更新，没有 C# 回调。
/// </summary>
public partial class flametailAllyFx : Node2D
{
    public const string NodeName = "flametailAllyFx";

    private Node2D? _spineRoot;
    private Node2D? _backRoot;
    private readonly List<Node> _attackNodes = new();
    private readonly List<Node> _persistentNodes = new();
    private int _attackGeneration;

    /// <summary>特效配置。</summary>
    public AllyFxConfig? Config { get; set; }

    /// <summary>在战斗形象上挂一层特效组件；已存在则直接复用。</summary>
    public static flametailAllyFx? Attach(NCreatureVisuals? visuals, AllyFxConfig? config)
    {
        if (visuals == null || config == null || TestMode.IsOn)
        {
            return null;
        }

        if (visuals.GetNodeOrNull<flametailAllyFx>(NodeName) is { } existing)
        {
            existing.Config = config;
            return existing;
        }

        // 背景/地面和玩家都在 CombatSceneContainer(-10) 这一层，任何负的 z 都会掉到
        // 背景后面（表现为特效直接消失）。所以后层不再用 z=-1：在后层单独放一个
        // 排在 SpineSprite 之前的小节点，同 z 下按树序绘制 → 画在干员本体之下。
        Node2D? spineRoot = visuals.GetNodeOrNull<Node2D>("%Visuals")
            ?? visuals.GetNodeOrNull<Node2D>("Visuals");
        Node2D? backRoot = null;
        if (spineRoot != null)
        {
            int spineIndex = spineRoot.GetIndex();
            backRoot = new Node2D { Name = "flametailAllyFxBack" };
            visuals.AddChildSafely(backRoot);
            visuals.MoveChildSafely(backRoot, spineIndex);
        }

        var fx = new flametailAllyFx
        {
            Name = NodeName,
            Config = config,
            ZIndex = 0,
            _spineRoot = spineRoot,
            _backRoot = backRoot,
        };

        visuals.AddChildSafely(fx);
        return fx;
    }

    /// <summary>找场上已有干员身上的特效组件。</summary>
    public static flametailAllyFx? Find(MegaCrit.Sts2.Core.Entities.Creatures.Creature ally)
    {
        NCreature? node = NCombatRoom.Instance?.GetCreatureNode(ally);
        return node?.Visuals?.GetNodeOrNull<flametailAllyFx>(NodeName);
    }

    /// <summary>入场特效（召唤瞬间）。</summary>
    public void PlayEnter() => Play(Config?.Enter, attack: false, generation: -1);

    /// <summary>
    /// 攻击特效（播放攻击动作时）。攻击层不按素材自身时长结束——素材可能比
    /// 攻击动作长（玛恩纳 buff_01/start_01 约 2.5s，Skill_3_Loop 只有 1.2s），
    /// 到 <paramref name="duration"/> 时统一清掉，避免动作结束后还挂在干员身上。
    /// </summary>
    public void PlayAttack(float duration)
    {
        StopAttack();
        int generation = _attackGeneration;
        Play(Config?.Attack, attack: true, generation);
        if (duration > 0.001f)
        {
            _ = StopAttackAfter(duration, generation);
        }
    }

    /// <summary>落地后的常驻光环：循环播放，直到 <see cref="StopPersistent"/>。</summary>
    public void PlayPersistent()
    {
        StopPersistent();
        if (TestMode.IsOn)
        {
            return;
        }

        if (Config?.Persistent is not { Count: > 0 } layers)
        {
            return;
        }

        foreach (AllyFxLayer layer in layers)
        {
            Spawn(layer, attack: false, persistent: true);
        }
    }

    /// <summary>死亡动作开始前清掉常驻光环（可重复调用）。</summary>
    public void StopPersistent()
    {
        foreach (Node node in _persistentNodes)
        {
            if (GodotObject.IsInstanceValid(node) && !node.IsQueuedForDeletion())
            {
                // QueueFree 要等本帧结束；先隐藏，保证死亡动作第一帧前就看不见。
                if (node is CanvasItem canvasItem)
                {
                    canvasItem.Visible = false;
                }
                node.QueueFree();
            }
        }

        _persistentNodes.Clear();
    }

    private void Play(IReadOnlyList<AllyFxLayer>? layers, bool attack, int generation)
    {
        if (layers == null || layers.Count == 0 || TestMode.IsOn)
        {
            return;
        }

        foreach (AllyFxLayer layer in layers)
        {
            if (layer.Delay > 0.001f)
            {
                _ = SpawnDelayed(layer, attack, generation);
            }
            else
            {
                Spawn(layer, attack);
            }
        }
    }

    private async Task SpawnDelayed(AllyFxLayer layer, bool attack, int generation)
    {
        await ToSignal(GetTree().CreateTimer(layer.Delay), "timeout");

        // 延迟期间干员可能已退场/开始新的攻击，场景树释放后不能再访问。
        if (!GodotObject.IsInstanceValid(this) || !IsInsideTree())
        {
            return;
        }
        if (attack && generation != _attackGeneration)
        {
            return;
        }

        Spawn(layer, attack);
    }

    private async Task StopAttackAfter(float duration, int generation)
    {
        await ToSignal(GetTree().CreateTimer(duration), "timeout");

        if (!GodotObject.IsInstanceValid(this) || generation != _attackGeneration)
        {
            return;
        }

        StopAttack();
    }

    /// <summary>立即清掉当前攻击动作产生的全部图层（含骨骼节点）。</summary>
    private void StopAttack()
    {
        _attackGeneration++;

        foreach (Node node in _attackNodes)
        {
            if (GodotObject.IsInstanceValid(node) && !node.IsQueuedForDeletion())
            {
                if (node is CanvasItem canvasItem)
                {
                    canvasItem.Visible = false;
                }
                node.QueueFree();
            }
        }

        _attackNodes.Clear();
    }

    private void Spawn(AllyFxLayer layer, bool attack, bool persistent = false)
    {
        if (TestMode.IsOn || string.IsNullOrEmpty(layer.EffectId))
        {
            return;
        }

        Node2D? boneNode = null;

        if (!string.IsNullOrEmpty(layer.Bone) && _spineRoot != null)
        {
            // 原生骨骼跟随节点必须直接挂在 SpineSprite 下；它自己每帧更新全变换。
            boneNode = ClassDB.Instantiate("SpineBoneNode").As<Node2D>();
            if (boneNode != null)
            {
                boneNode.Name = layer.EffectId + "Bone";
                boneNode.Set("bone_name", layer.Bone);
                _spineRoot.AddChildSafely(boneNode);
            }
        }

        // 骨骼层把精灵直接挂在 SpineBoneNode 下：位置、旋转、缩放都继承，
        // 匹配 md 的 BoneFollower 行为（粒子根 fixed 不等于整个世界朝向 fixed）。
        // 注意：骨骼节点在 SpineSprite 之下，同 z 时一定画在本体之后（前面）。
        // 非骨骼的后层走 _backRoot（排在 SpineSprite 之前），仍然在本体之下。
        Node2D attachTo = boneNode
            ?? (layer.ZIndex < 0 && _backRoot != null ? _backRoot : this);

        SpriteFrames frames = PreloadManager.Cache.GetAsset<SpriteFrames>(
            $"{Entry.ResPath}/images/vfx/hits/generated/{layer.EffectId}/{layer.EffectId}_frames.tres");
        if (layer.Loop)
        {
            // 共享缓存资源不能改 loop；复制一份（纹理仍共享）并打开循环。
            frames = (SpriteFrames)frames.Duplicate();
            frames.SetAnimationLoop("default", true);
        }

        string materialFile = string.IsNullOrEmpty(layer.MaterialFile)
            ? (layer.Premultiplied ? "hit_vfx_premul.tres" : "hit_vfx_add.tres")
            : layer.MaterialFile;
        var sprite = new AnimatedSprite2D
        {
            Name = layer.EffectId,
            SpriteFrames = frames,
            Material = PreloadManager.Cache.GetMaterial($"{Entry.ResPath}/scenes/vfx/hits/{materialFile}"),
            Offset = layer.Offset,
            Scale = Vector2.One * layer.Scale,
            Modulate = new Color(1f, 1f, 1f, Mathf.Clamp(layer.Opacity, 0f, 1f)),
            Position = layer.AtFoot && boneNode == null && _spineRoot != null
                ? new Vector2(0f, _spineRoot.Position.Y)
                : Vector2.Zero,
        };

        sprite.AnimationFinished += () =>
        {
            sprite.QueueFreeSafely();
            boneNode?.QueueFreeSafely();
        };

        attachTo.AddChildSafely(sprite);
        List<Node>? registry = attack ? _attackNodes : persistent ? _persistentNodes : null;
        if (registry != null)
        {
            if (boneNode != null)
            {
                registry.Add(boneNode);
            }
            registry.Add(sprite);
        }
        sprite.Play("default");
    }
}
