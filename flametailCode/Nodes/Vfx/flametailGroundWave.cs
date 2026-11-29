using System.Collections.Generic;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.TestSupport;

namespace flametail.Nodes.Vfx;

/// <summary>
/// 敌方区域的地面斩击波：在整排敌人的脚下播一次 flipbook。
///
/// 素材是明日方舟玛恩纳的 range 特效，build_hit_vfx.py 里绕脚底锚点 y=802 压扁到 0.15，
/// 变成贴地扫出去的一圈波；锚点在素材内 (336,802)，图心 (641,785)，所以
/// Offset = 图心 − 锚点 = (305,-17)，节点位置就是锚点（敌方脚底中心）。
///
/// 不跟随任何生物：位置在播放时按敌方一排算一次，之后固定。
/// 挂在施放者的身后 VFX 容器（AllyContainer 子树），树序在 EnemyContainer 之前，
/// 所以永远画在敌人身后；不用负 z，避免掉到背景后面。
/// </summary>
public static class flametailGroundWave
{
    private const string EffectId = "mlynar_skill_03_range_01";
    private static readonly Vector2 AnchorOffset = new(305f, -17f);

    // 素材内容从锚点到最右端约 941px；角色在屏幕上是 128px/单位、素材是 256px/单位，
    // 所以换算成 1.0 倍率下的屏幕宽度约 470px。放大倍数按这个值算，让可见弧横跨整排。
    private const float ContentSpanPx = 470f;

    /// <summary>在敌方一排的中间播一次地面斩击波，弧长覆盖整排。</summary>
    public static void PlayAtEnemyRow(Creature owner, IReadOnlyList<Creature> enemies)
    {
        if (TestMode.IsOn || NCombatRoom.Instance == null)
        {
            return;
        }

        List<NCreature> nodes = [];
        foreach (Creature enemy in enemies)
        {
            if (!enemy.IsAlive)
            {
                continue;
            }

            if (NCombatRoom.Instance.GetCreatureNode(enemy) is { } node)
            {
                nodes.Add(node);
            }
        }

        if (nodes.Count == 0)
        {
            return;
        }

        // 整排的横向范围 + 竖直中线（不是脚底：斩击从敌人身体中间横着切过去）。
        float minX = float.MaxValue;
        float maxX = float.MinValue;
        float sumY = 0f;
        foreach (NCreature node in nodes)
        {
            Control hitbox = node.Hitbox;
            Transform2D t = hitbox.GetGlobalTransform();
            Vector2 left = t * new Vector2(0f, hitbox.Size.Y * 0.5f);
            Vector2 right = t * new Vector2(hitbox.Size.X, hitbox.Size.Y * 0.5f);
            minX = Mathf.Min(minX, left.X);
            maxX = Mathf.Max(maxX, right.X);
            sumY += left.Y;
        }

        float rowWidth = Mathf.Max(0f, maxX - minX);
        float margin = 30f + rowWidth * 0.15f;
        float scale = Mathf.Clamp((rowWidth + margin * 2f) / ContentSpanPx, 0.8f, 2.4f);

        // 锚点在整排左边缘外一点：素材只有右半圈，这样可见弧正好从左边罩到右边。
        Vector2 anchor = new(minX - margin, sumY / nodes.Count);

        var sprite = new AnimatedSprite2D
        {
            Name = "GroundWave",
            SpriteFrames = PreloadManager.Cache.GetAsset<SpriteFrames>(
                $"{Entry.ResPath}/images/vfx/hits/generated/{EffectId}/{EffectId}_frames.tres"),
            Material = PreloadManager.Cache.GetMaterial(
                $"{Entry.ResPath}/scenes/vfx/hits/hit_vfx_premul.tres"),
            // 锚点像素落在节点位置：Offset 是素材像素，节点 Scale 会再乘一次。
            Offset = AnchorOffset,
            Scale = Vector2.One * scale,
        };
        sprite.AnimationFinished += () => sprite.QueueFreeSafely();

        // 身后容器：和 FootFlashVfx 同一套树序规则，画在敌人之前。
        Control? container = owner.GetBackVfxContainer() ?? owner.GetVfxContainer();
        if (container == null)
        {
            return;
        }

        container.AddChildSafely(sprite);
        sprite.GlobalPosition = anchor;
        sprite.Play("default");
    }
}
