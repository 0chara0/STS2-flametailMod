#!/usr/bin/env python3
"""把 flametail/images/vfx/hits/hit/ 下的动画 WebP / APNG 命中特效转换成 Godot 资源。

每个 *.webp 或动画 *.png(APNG)生成:
  - flametail/images/vfx/hits/generated/<id>/atlas.png        帧图集
  - flametail/images/vfx/hits/generated/<id>/<id>_frames.tres SpriteFrames
  - flametail/scenes/vfx/hits/<id>.tscn                        播放场景(根节点挂 FlipbookHitVfx.cs)

重复运行安全(幂等,覆盖生成)。加入新特效后重跑即可。
依赖:ffmpeg / ffprobe 在 PATH,python 安装 Pillow。
"""

from __future__ import annotations

import hashlib
import math
import re
import subprocess
import sys
import tempfile
from pathlib import Path

import numpy as np
from PIL import Image

# 本脚本位于 flametail/images/vfx/hits/，向上 4 层是仓库根。
HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[3]
SRC_DIR = HERE / "hit"
GEN_DIR = HERE / "generated"
SCENE_DIR = ROOT / "flametail" / "scenes" / "vfx" / "hits"

FLIPBOOK_SCRIPT = "res://flametailCode/Nodes/Vfx/FlipbookHitVfx.cs"
ATLAS_COLS = 8
PREFIX = "char_420_flamtl_flamtl_"

SHADER_NAME = "hit_vfx_additive.gdshader"
SHADER_SRC = """\
shader_type canvas_item;
render_mode blend_add;
"""

# 含 AlphaBlend(非加色)成分的特效(烟尘/碎石等双背景烘焙素材)必须用预乘混合,
# 复用加色材质会丢掉暗色半透明内容。
PREMUL_SHADER_NAME = "hit_vfx_premul.gdshader"
PREMUL_SHADER_SRC = """\
shader_type canvas_item;
render_mode blend_premul_alpha;
"""
PREMULTIPLIED_EFFECTS = {
    "nearl2_birth_01_start",
    # blemsh buff 光环双层:官方合成烘焙含 AlphaBlend 成员,必须预乘混合。
    "blemsh_skill_02_buffs_front",
    "blemsh_skill_02_buffs_back",
    # vvana(烛火一闪)全套:md 指定 BLEND_MODE_PREMULTIPLIED_ALPHA,
    # hits/buffs 为双背景采集合成,含 AlphaBlend 成分。
    "vvana_skill_03_buffs_front_nocandle",
    "vvana_skill_03_s_start_01",
    "vvana_skill_03_s_start_02",
    "vvana_skill_03_hits",
    # fartth(光箭支援)全套:md 指定预乘混合(含 AlphaBlend 成分)。
    "fartth_skill_03_start",
    "fartth_skill_03_hit_01",
    "fartth_skill_03_trail_02",
    # blemsh(盔甲改良)attack 起手光柱(spine 前/后双层)+ 地面指示环:
    # md 指定双背景烘焙预乘混合。
    "blemsh_skill_02_start_front",
    "blemsh_skill_02_start_back",
    "blemsh_skill_02_range",
    # ashlok(铳炮支援)attack 起手枪气流 + 卡专属命中:md 指定预乘混合。
    "ashlok_skill_02_start",
    "ashlok_attack_01_hit_02",
    # wildmn(骑枪支援)attack 起手枪气纹理(spine 前/后双层) + 卡专属命中:md 指定预乘混合。
    "wildmn_skill_02_start_back",
    "wildmn_skill_02_start_front",
    "wildmn_skill_02_hit",
    # gravel(砾)普攻命中:双背景烘焙,md 指定预乘混合。
    "gravel_attack_01_hit",
    # mlynar(玛恩纳)三技能 buff 光环前后双层 + 三技能命中:
    # 双背景采集合成,含 AlphaBlend 成分,md 指定预乘混合。
    "mlynar_skill_03_buff_01_back",
    "mlynar_skill_03_buff_01_front",
    "mlynar_skill_03_start_01",
    "mlynar_skill_03_hit_01",
    # 天赋/二技能常驻光环：双背景采集合成，md 指定预乘混合。
    "mlynar_attack_01_buff_r_03_loop",
    "mlynar_skill_02_buff_01_back",
    "mlynar_skill_02_buff_01_front",
    # 玛恩纳三技能范围环（地面版）：md 指定预乘色，双背景采集合成。
    "mlynar_skill_03_range_01",
}

# 个别特效覆盖播放帧率(烘焙统一 30fps,但循环光环类原速偏慢,按需提速)。
FPS_OVERRIDE = {
    "skill01_buff02": 45.0,
    # 玛恩纳三技能光环：烘焙统一 30fps；APNG 源的首帧/尾帧是变时长，
    # 逐帧 duration 直接从源 APNG（或 timing/ 孪生）读取，
    # 所以 SpriteFrames 的基准速度必须是 30。
    "mlynar_skill_03_buff_01_back": 30.0,
    "mlynar_skill_03_buff_01_front": 30.0,
    "mlynar_skill_03_start_01": 30.0,
    "mlynar_attack_01_buff_r_03_loop": 30.0,
    "mlynar_skill_02_buff_01_back": 30.0,
    "mlynar_skill_02_buff_01_front": 30.0,
    # 三技能范围环：APNG 尾帧是 1518ms 的停顿，逐帧时长从孪生 APNG 读取。
    "mlynar_skill_03_range_01": 30.0,
}

# 逐帧时长孪生 APNG 目录:部分烘焙 webp 把静止段合并成变时长帧(如 s_start_02
# 首帧 429ms = 烘焙进去的 0.4s 内部延迟),webp 容器本身读不到时长(ffprobe=N/A、
# PIL duration=None),但同内容 APNG(.png)保留完整逐帧时长。帧数与 webp 一一对应,
# 据此写 SpriteFrames 的 per-frame duration 倍率,恢复真实节奏。
TIMING_DIR = HERE / "timing"


def load_frame_durations(effect_id: str, frame_count: int, fps: float,
                         source: Path | None = None) -> list[float] | None:
    """返回每帧 duration 倍率(Godot SpriteFrames 语义,1.0 = 一个速度单位)。

    优先读源 APNG 自带的逐帧时长;源是 WebP 时退回 timing/ 的
    同名 APNG 孪生。无时长、帧数不匹配、或全部等长(统一 fps 已正确)时返回 None。
    """
    apng = source if source is not None and source.suffix.lower() == ".png" else TIMING_DIR / f"{effect_id}.png"
    if not apng.exists():
        return None
    with Image.open(apng) as im:
        if getattr(im, "n_frames", 1) != frame_count:
            print(f"[warn] {effect_id}: APNG frames {getattr(im, 'n_frames', 1)} != source {frame_count}, ignore", file=sys.stderr)
            return None
        ms = []
        for i in range(frame_count):
            im.seek(i)
            ms.append(im.info.get("duration") or 0)
    if len(set(ms)) == 1:
        return None
    return [round(m * fps / 1000.0, 3) for m in ms]

# 个别特效覆盖 ScaleMultiplier(默认 1.8=怪物侧目测标定)。细线条素材(斩击线等)
# 放大 1.8× 线性插值会明显发糊,回到 1.0 用原生像素渲染保住锋利感。
SCALE_OVERRIDE = {
    "nearl2_skill_03_hit_01": 1.0,
    "nearl2_skill_03_hit_02": 1.0,
    "nearl2_skill_03_hits": 1.0,
    # 戍夜威光 attack(Skill_3)起手特效:由 SummonedAllyVfx 经 SpineBoneNode 跟随
    # F_Weapon 骨骼播放,生成的 tscn 不直接使用;骨骼节点已继承 SpineSprite 0.35,
    # 局部缩放在召唤物场景里另行配置。
    "nearl2_skill_03_start": 1.0,
    # 盔甲改良 attack(Skill_2)buff 光环双层:由 SummonedAllyVfx 直接生成 sprite 播放,
    # 生成的 tscn 不直接使用;缩放在召唤物场景里另行配置(忠实还原 S=0.613)。
    "blemsh_skill_02_buffs_front": 1.0,
    "blemsh_skill_02_buffs_back": 1.0,
    # 烛火一闪 attack(Skill_3_Attack_B)三层:由 SummonedAllyVfx 直接生成 sprite 播放,
    # 生成的 tscn 不直接使用;忠实还原 S=0.492 在召唤物场景里另行配置。
    "vvana_skill_03_buffs_front_nocandle": 1.0,
    "vvana_skill_03_s_start_01": 1.0,
    "vvana_skill_03_s_start_02": 1.0,
    # 烛火一闪卡专属命中特效(官方三段 hit 合成):原生 1:1 渲染,同 nearl2_skill_03_hits。
    "vvana_skill_03_hits": 1.0,
    # 光箭支援 attack(Skill3_Loop)起手闪光:由 SummonedAllyVfx 经 SpineBoneNode 跟随
    # F_Muzzle 骨骼播放,生成的 tscn 不直接使用;忠实还原 S=0.495 在召唤物场景里另行配置。
    "fartth_skill_03_start": 1.0,
    # 光箭支援卡专属命中特效:同系列卡牌专属命中,原生 1:1 渲染。
    "fartth_skill_03_hit_01": 1.0,
    # 光箭支援射弹飞行拖尾:由 SummonedAllyVfx 射弹节点播放,生成的 tscn 不直接使用。
    "fartth_skill_03_trail_02": 1.0,
    # 盔甲改良 attack(Skill_2)起手光柱前后双层 + 地面指示环:由 SummonedAllyVfx
    # 直接生成 sprite 播放,生成的 tscn 不直接使用;忠实还原 S=0.613 在召唤物场景里另行配置。
    "blemsh_skill_02_start_front": 1.0,
    "blemsh_skill_02_start_back": 1.0,
    "blemsh_skill_02_range": 1.0,
    # 铳炮支援 attack(Attack01)起手枪气流:由 SummonedAllyVfx 直接生成 sprite 播放,
    # 生成的 tscn 不直接使用;忠实还原 S=0.511 在召唤物场景里另行配置。
    "ashlok_skill_02_start": 1.0,
    # 铳炮支援卡专属命中特效:同系列卡牌专属命中,原生 1:1 渲染。
    "ashlok_attack_01_hit_02": 1.0,
    # 骑枪支援 attack(Skill_2)起手枪气纹理:由 SummonedAllyVfx 直接生成 sprite 播放,
    # 生成的 tscn 不直接使用;忠实还原 S=0.627 在召唤物场景里另行配置。
    "wildmn_skill_02_start_back": 1.0,
    "wildmn_skill_02_start_front": 1.0,
    # 骑枪支援卡专属命中特效:同系列卡牌专属命中,原生 1:1 渲染。
    "wildmn_skill_02_hit": 1.0,
    # 砾普攻命中特效:原生 1:1 渲染。
    "gravel_attack_01_hit": 1.0,
    # 玛恩纳三技能 buff 光环双层 + 起手斩击:由 flametailAllyFx 直接生成 sprite 播放,
    # 生成的 tscn 不直接使用;缩放在 AllyFxLayer 里另行配置。
    "mlynar_skill_03_buff_01_back": 1.0,
    "mlynar_skill_03_buff_01_front": 1.0,
    "mlynar_skill_03_start_01": 1.0,
    "mlynar_attack_01_buff_r_03_loop": 1.0,
    "mlynar_skill_02_buff_01_back": 1.0,
    "mlynar_skill_02_buff_01_front": 1.0,
    # 玛恩纳三技能命中特效:卡专属命中,原生 1:1 渲染。
    "mlynar_skill_03_hit_01": 1.0,
    # 三技能范围环（放倒到地面）：由 flametailAllyFx 生成 sprite 播放，
    # 生成的 tscn 不直接使用；0.5 让 256px/单位 的素材以干员实际像素密度 1:1 落地。
    "mlynar_skill_03_range_01": 1.0,
}

MATERIAL_NAME = "hit_vfx_add.tres"
PREMUL_MATERIAL_NAME = "hit_vfx_premul.tres"

# 这些命中特效的素材锚点已经由 FlipbookHitVfx.ImpactAnchorOffsets 精确补偿，
# 场景里不能再叠默认的 (0,-30)，否则特效的 HIT_POINT 会比 %CenterPos 高 30px。
# 只对明确按 md 锚点适配的卡专属命中生效；随机命中池保留原来的手感偏移。
ZERO_POSITION_OFFSET_EFFECTS = {
    "gravel_attack_01_hit",
    "mlynar_skill_03_hit_01",
}

# 烘焙 md 明确写明「WebP 的 RGB 均为预乘色（加色亮度还原）」的素材：
# normalize_premul_frames 的 rgb×a 会把这些加色高光二次压暗（尤其是金色光晕和
# 星点），导致游戏里看起来像缺了一块。这里的素材必须保留烘焙 RGB 原值；
# 用 APNG 无损源可以同时避开有损 WebP 在低 alpha 段产生的方块噪点。
KEEP_BAKED_PREMUL_EFFECTS = {
    "mlynar_skill_03_buff_01_back",
    "mlynar_skill_03_buff_01_front",
    "mlynar_skill_03_start_01",
    "mlynar_attack_01_buff_r_03_loop",
    "mlynar_skill_02_buff_01_back",
    "mlynar_skill_02_buff_01_front",
    # 三技能范围环：md 写明 WebP RGB 为预乘色（加色亮度还原）。
    "mlynar_skill_03_range_01",
}

# 这些特效的首帧是完全空白的「起手 + FxDelay」。不要把空白留成超长首帧：
# AnimatedSprite2D 第一次 _process 的 delta 可能是加载/战斗停顿后的几百毫秒，
# 会直接把这段空白跳过去，斩击就会提前出现。正确做法是丢掉空白首帧，
# 由 AllyFxLayer.Delay（SceneTreeTimer）精确等待：
#   buff_01: 0.2s（md 的 prefab FxDelay；起手 0.333s 已在 Skill_3_Loop 之前）
#   start_01: 0.45s（同上）
DROP_LEADING_FRAME_EFFECTS = {
    "mlynar_skill_03_buff_01_back",
    "mlynar_skill_03_buff_01_front",
    "mlynar_skill_03_start_01",
}


# 「立着的环」贴地：明日方舟的正交侧视烘焙里，范围/斩击环是**面向镜头**的竖直圆环，
# 直接放进尖塔会立在干员身上。把它绕水平轴放倒到地面后仍是正交投影，2D 上等价于
# **只压 Y、不动 X**（绕锚点线压缩），压扁比例 = 地面椭圆的短轴/长轴。
# 不要用平面内旋转 90°:那只是把环在屏幕上倒过来，仍然立在画面里。
# 值和 <id> 对应;锚点取 md 的「锚点像素位置」y(默认图中心),压缩后该像素不动,
# 下游的 offset（图中心 − 锚点）规则不用改。
SQUASH_Y: dict[str, float] = {
    # mlynar 三技能范围环：2026-11-29 修复了误激活的静态白色半环（daohhj_03_dm），
    # 现在是 29 帧 / 0.99s、自带淡出的单次气浪；锚点从 (336,874) 变为 (336,802)。
    "mlynar_skill_03_range_01": 0.15,
}
SQUASH_PIVOT_Y: dict[str, float] = {
    "mlynar_skill_03_range_01": 802.0,
}

# 压扁后还要补“地面深度”：同一张图上下对称地亮，会读成罩子而不是躺在地上的环。
# 这里在锚点线以上按高度把 RGB/alpha 一起压暗（预乘材质必须两者同比缩放），
# 远处更暗更灰，环顶就不会再“浮在头顶”。
# 值 = 到达图片顶边时的最大压暗比例。
SQUASH_FAR_FADE: dict[str, float] = {
    # 新素材自带淡出、也没有静态白环，默认不压暗；要地面远近感可开 0.3~0.35。
    # "mlynar_skill_03_range_01": 0.35,
}


def derive_id(path: Path) -> str:
    """char_420_flamtl_flamtl_attack_01_hit_02_1_alpha -> attack01_hit02a"""
    name = path.stem
    if name.startswith(PREFIX):
        name = name[len(PREFIX):]
    if name.endswith("_alpha"):
        name = name[: -len("_alpha")]
    head, _, tail = name.rpartition("_")
    if tail in ("1", "2"):
        name = f"{head}{'a' if tail == '1' else 'b'}"
    return name


def is_animated_png(path: Path) -> bool:
    if path.suffix.lower() != ".png":
        return False
    try:
        with Image.open(path) as im:
            return getattr(im, "n_frames", 1) > 1
    except Exception:
        return False


def extract_apng_frames(apng: Path, tmp: Path) -> list[Path]:
    """逐帧 seek + convert 让 Pillow 完成 APNG 的 dispose/blend 合成。

    不能交给 ffmpeg 或再做一次 WebP 有损转码:前者会丢帧间合成,后者在低 alpha
    段留下方块噪点;这两者都会让金色光晕看起来缺一块。
    """
    frames: list[Path] = []
    with Image.open(apng) as im:
        for i in range(getattr(im, "n_frames", 1)):
            im.seek(i)
            out = tmp / f"f_{i:04d}.png"
            im.convert("RGBA").save(out)
            frames.append(out)
    return frames


def extract_frames(src: Path, tmp: Path) -> list[Path]:
    if src.suffix.lower() == ".png":
        return extract_apng_frames(src, tmp)

    subprocess.run(
        ["ffmpeg", "-y", "-v", "error", "-i", str(src), "-fps_mode", "passthrough", str(tmp / "f_%04d.png")],
        check=True,
    )
    return sorted(tmp.glob("f_*.png"))


def normalize_premul_frames(frames: list[Path], effect_id: str) -> str:
    """预乘材质假定纹理为预乘编码(rgb ≤ alpha)。双背景烘焙常混入加色亮度:
    部分特效实际是直通编码(rgb ≈ 1.2~1.5 × alpha),预乘混合下辉光多加
    20~50% 且不随 alpha 淡出——表现为尾帧刺眼的"像素方块"(a=0 残留清零后
    仍存在的系统性问题)。检测半透明段(30<a<250)rgb/a 中位数,超过阈值判定
    为直通编码,按 rgb×a/255 转真预乘——预乘材质渲染结果随即与图片查看器的
    over 混合一致,尾帧平滑淡出。真预乘素材(中位 ≤1.05)原样保留:对真预乘
    纹理再做 rgb×a 会二次衰减,杀死低 alpha 的淡辉光尾。
    返回处理决策(用于日志)。"""
    # 注意必须"逐帧中位数的 median",不能把所有帧像素池化后取中位数:
    # 高亮帧(如 hits 的白闪帧)像素数占绝对多数,会把整体中位数拉偏。
    meds = []
    for f in frames:
        s = np.asarray(Image.open(f).convert("RGBA")).astype(float)
        mx = s[:, :, :3].max(axis=2)
        a = s[:, :, 3]
        m = (a > 30) & (a < 250)
        if m.sum() >= 20:
            meds.append(float(np.median(mx[m] / a[m])))
    if not meds:
        return "no semi-transparent pixels, keep"
    median = float(np.median(meds))
    if median <= 1.12:
        return f"true premul (rgb/a median {median:.2f} ≤ 1.12), keep"
    for f in frames:
        im = Image.open(f).convert("RGBA")
        arr = np.asarray(im).astype(np.uint16)
        alpha = arr[:, :, 3:4]
        arr[:, :, :3] = (arr[:, :, :3] * alpha + 127) // 255
        Image.fromarray(arr.astype(np.uint8), "RGBA").save(f)
    return f"straight-alpha detected (rgb/a median {median:.2f} > 1.12), premultiplied rgb×a"


def squash_frames_y(frames: list[Path], k: float, pivot_y: float) -> None:
    """绕 pivot_y 这条横线把每帧按 k 压缩 Y（k = 地面椭圆短轴/长轴）。

    立着的圆环放倒到地面：正交投影下 x' = x、y' = pivot + (y−pivot)·k。
    素材像素密度在 X 方向不变，所以锚点像素、图心偏移都保持原值。
    用双线性重采样而不是简单抽行：细线环压缩后行距变大，最近邻会出现断线。
    """
    for f in frames:
        im = Image.open(f).convert("RGBA")
        w, h = im.size
        # AFFINE 是反向映射：目标行 y' 取样源行 y = pivot + (y'−pivot)/k。
        im = im.transform((w, h), Image.AFFINE,
                          (1, 0, 0, 0, 1 / k, pivot_y - pivot_y / k),
                          resample=Image.BILINEAR)
        im.save(f)


def far_fade_frames(frames: list[Path], pivot_y: float, strength: float) -> None:
    """锚点线以上的部分按高度压暗，补出“地面远处更暗”的深度线索。

    压扁只解决形状：上下对称地亮会读成罩子。这里取 t = (pivot−y)/pivot，
    在 t=1（图片顶边）把 RGB 与 alpha 一起乘 (1−strength)。预乘编码下
    RGB 必须和 alpha 同比例缩放，否则远处会出现“亮边不透明”的假高光。
    """
    for f in frames:
        im = Image.open(f).convert("RGBA")
        arr = np.asarray(im).astype(np.float32)
        ys = np.arange(arr.shape[0], dtype=np.float32)[:, None]
        t = np.clip((pivot_y - ys) / max(pivot_y, 1.0), 0.0, 1.0)
        mul = 1.0 - strength * t
        arr *= mul[:, :, None]
        Image.fromarray(np.clip(arr, 0, 255).astype(np.uint8), "RGBA").save(f)


def clean_premul_frames(frames: list[Path]) -> None:
    """预乘编码要求 rgb ≤ alpha·255。烘焙合成常在 alpha=0 处残留 rgb=1~9 的加色亮度
    (三段 hit 叠加时 alpha 先归零、RGB 未清):图片查看器按 over 混合,alpha=0
    直接隐形;进游戏用预乘混合(out = src.rgb + dst·(1−a)),这些像素整块加亮
    背景,表现为覆盖画面的"方块"。把 alpha=0 像素的 RGB 归零即可。"""
    for f in frames:
        im = Image.open(f).convert("RGBA")
        r, g, b, a = im.split()
        # alpha>0 保留原通道;alpha==0 的像素 RGB 全部清零。
        keep = a.point(lambda v: 255 if v > 0 else 0)
        black = Image.new("L", im.size, 0)
        im = Image.merge("RGBA", (
            Image.composite(r, black, keep),
            Image.composite(g, black, keep),
            Image.composite(b, black, keep),
            a,
        ))
        im.save(f)


def write_vram_import(atlas: Path) -> None:
    """直写图集 .import:VRAM 压缩(BPTC/BC7 高质量,1 字节/像素)。

    全部图集默认 lossless 导入会按 RGBA8 解压进显存(27 个图集约 2.1GB),且加载时
    需 CPU 解压大 PNG——这是特效首播卡顿的主因之一。compress/mode=2 + high_quality
    (桌面端用 BPTC/BC7,质量接近无损)降到 1 字节/像素(~530MB),ctex 直接上传
    GPU 无需解压,加载与显存双赢。detect_3d/compress_to=0 关闭"检测到 3D 用途自动
    重压缩"的回写。dest 哈希 = 源 res:// 路径的 md5(已实证);uid 由导入器补写。
    对已存在的 .import 只做参数级替换,幂等。"""
    imp = Path(str(atlas) + ".import")
    src = atlas.as_posix().replace(ROOT.as_posix() + "/", "res://")
    dest = f"res://.godot/imported/{atlas.name}-{hashlib.md5(src.encode()).hexdigest()}.ctex"
    params = {
        "compress/mode": "2",
        "compress/high_quality": "true",
        "detect_3d/compress_to": "0",
    }
    if imp.exists():
        text = imp.read_text(encoding="utf-8")
        for key, value in params.items():
            text = re.sub(rf"^{re.escape(key)}=.*$", f"{key}={value}", text, flags=re.MULTILINE)
        imp.write_text(text, encoding="utf-8")
        return
    imp.write_text(
        "[remap]\n\n"
        'importer="texture"\n'
        'type="CompressedTexture2D"\n'
        f'path="{dest}"\n\n'
        "[deps]\n\n"
        f'source_file="{src}"\n'
        f'dest_files=["{dest}"]\n\n'
        "[params]\n\n"
        "compress/mode=2\n"
        "compress/high_quality=true\n"
        "compress/lossy_quality=0.7\n"
        "compress/uastc_level=0\n"
        "compress/rdo_quality_loss=0.0\n"
        "compress/hdr_compression=1\n"
        "compress/normal_map=0\n"
        "compress/channel_pack=0\n"
        "mipmaps/generate=false\n"
        "mipmaps/limit=-1\n"
        "roughness/mode=0\n"
        'roughness/src_normal=""\n'
        "process/channel_remap/red=0\n"
        "process/channel_remap/green=1\n"
        "process/channel_remap/blue=2\n"
        "process/channel_remap/alpha=3\n"
        "process/fix_alpha_border=true\n"
        "process/premult_alpha=false\n"
        "process/normal_map_invert_y=false\n"
        "process/hdr_as_srgb=false\n"
        "process/hdr_clamp_exposure=false\n"
        "process/size_limit=0\n"
        "detect_3d/compress_to=0\n",
        encoding="utf-8",
    )


def probe_fps(webp: Path, frame_count: int) -> float:
    if webp.suffix.lower() == ".png":
        total_ms = 0
        with Image.open(webp) as im:
            for i in range(getattr(im, "n_frames", 1)):
                im.seek(i)
                total_ms += im.info.get("duration") or 0
        duration = total_ms / 1000.0
        return round(frame_count / duration, 2) if duration > 0 else 30.0

    out = subprocess.run(
        ["ffprobe", "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", str(webp)],
        capture_output=True,
        text=True,
        check=True,
    ).stdout.strip()
    duration = 0.0
    try:
        duration = float(out)
    except ValueError:
        pass
    if duration <= 0:
        # ffprobe 读不到 webp 容器时长(常见于烘焙导出),回退用 PIL 的逐帧时长。
        with Image.open(webp) as im:
            per_frame = (im.info.get("duration") or 0) / 1000.0
        duration = per_frame * frame_count
    return round(frame_count / duration, 2) if duration > 0 else 30.0


def build_atlas(frames: list[Path]) -> tuple[Image.Image, int, int]:
    imgs = [Image.open(f).convert("RGBA") for f in frames]
    cell_w = max(i.width for i in imgs)
    cell_h = max(i.height for i in imgs)
    cols = ATLAS_COLS
    rows = math.ceil(len(imgs) / cols)
    atlas = Image.new("RGBA", (cols * cell_w, rows * cell_h), (0, 0, 0, 0))
    for idx, im in enumerate(imgs):
        x = (idx % cols) * cell_w + (cell_w - im.width) // 2
        y = (idx // cols) * cell_h + (cell_h - im.height) // 2
        # ⚠️ 不能传 im 自身当 mask:那会按 alpha 合成到透明底上,半透明像素被
        # 再次预乘(RGB×a、alpha²),淡色内容亮度平方级变暗、几乎消失(实测
        # a=128 的像素 RGB 128→64)。格子互不重叠,直接区域替换保真。
        atlas.paste(im, (x, y))
    return atlas, cell_w, cell_h


def write_spriteframes_tres(path: Path, effect_id: str, frame_count: int, cell_w: int, cell_h: int, fps: float,
                            durations: list[float] | None = None) -> None:
    lines = [
        f'[gd_resource type="SpriteFrames" load_steps={frame_count + 2} format=3]',
        "",
        f'[ext_resource type="Texture2D" path="res://flametail/images/vfx/hits/generated/{effect_id}/atlas.png" id="1_atlas"]',
        "",
    ]
    frame_refs = []
    for i in range(frame_count):
        x = (i % ATLAS_COLS) * cell_w
        y = (i // ATLAS_COLS) * cell_h
        sid = f"AtlasTexture_{effect_id}_{i}"
        lines += [
            f'[sub_resource type="AtlasTexture" id="{sid}"]',
            'atlas = ExtResource("1_atlas")',
            f"region = Rect2({x}, {y}, {cell_w}, {cell_h})",
            # 图集帧是紧挨着排的；不裁切时线性过滤会采样到相邻帧，
            # 细线/光环边缘会露出方块状色块。filter_clip 让边缘外按透明采样。
            "filter_clip = true",
            "",
        ]
        dur = durations[i] if durations else 1.0
        frame_refs.append(f'{{\n"duration": {dur},\n"texture": SubResource("{sid}")\n}}')

    animations = (
        '[\n{\n"frames": [' + ", ".join(frame_refs) + f'],\n"loop": false,\n"name": &"default",\n"speed": {fps}\n}}\n]'
    )
    lines += ["[resource]", f"animations = {animations}", ""]
    path.write_text("\n".join(lines), encoding="utf-8")


def write_scene(path: Path, effect_id: str, node_name: str, material_name: str, scale: float) -> None:
    position_offset = "Vector2(0, 0)" if effect_id in ZERO_POSITION_OFFSET_EFFECTS else "Vector2(0, -30)"
    content = f"""\
[gd_scene load_steps=4 format=3]

[ext_resource type="Script" path="{FLIPBOOK_SCRIPT}" id="1_script"]
[ext_resource type="SpriteFrames" path="res://flametail/images/vfx/hits/generated/{effect_id}/{effect_id}_frames.tres" id="2_frames"]
[ext_resource type="ShaderMaterial" path="res://flametail/scenes/vfx/hits/{material_name}" id="3_mat"]

[node name="{node_name}" type="Node2D"]
script = ExtResource("1_script")
PositionOffset = {position_offset}
ScaleMultiplier = {scale}
ScaleJitter = 0.1
FlipChance = 0.5

[node name="Sprite" type="AnimatedSprite2D" parent="."]
material = ExtResource("3_mat")
sprite_frames = ExtResource("2_frames")
animation = &"default"
"""
    path.write_text(content, encoding="utf-8")


def ensure_shader_material() -> None:
    for shader_name, shader_src, material_name in (
        (SHADER_NAME, SHADER_SRC, MATERIAL_NAME),
        (PREMUL_SHADER_NAME, PREMUL_SHADER_SRC, PREMUL_MATERIAL_NAME),
    ):
        (SCENE_DIR / shader_name).write_text(shader_src, encoding="utf-8")
        (SCENE_DIR / material_name).write_text(
            "[gd_resource type=\"ShaderMaterial\" load_steps=2 format=3]\n\n"
            f'[ext_resource type="Shader" path="res://flametail/scenes/vfx/hits/{shader_name}" id="1_shader"]\n\n'
            "[resource]\n"
            'shader = ExtResource("1_shader")\n',
            encoding="utf-8",
        )


def main() -> int:
    sources = sorted(SRC_DIR.glob("*.webp"))
    sources += [p for p in sorted(SRC_DIR.glob("*.png")) if is_animated_png(p)]
    # 可选：只在命令行给出 effect id 时重建指定特效（完整重建仍然无参数运行）。
    only = {a for a in sys.argv[1:] if not a.startswith("-")}
    if only:
        sources = [p for p in sources if derive_id(p) in only]
        if not sources:
            print(f"no source matches {sorted(only)}", file=sys.stderr)
            return 1
    if not sources:
        print(f"no webp/apng sources in {SRC_DIR}", file=sys.stderr)
        return 1

    GEN_DIR.mkdir(parents=True, exist_ok=True)
    SCENE_DIR.mkdir(parents=True, exist_ok=True)
    ensure_shader_material()

    for source in sources:
        effect_id = derive_id(source)
        with tempfile.TemporaryDirectory() as td:
            tmp = Path(td)
            frames = extract_frames(source, tmp)
            if not frames:
                print(f"[skip] {source.name}: no frames extracted", file=sys.stderr)
                continue
            fps = FPS_OVERRIDE.get(effect_id) or probe_fps(source, len(frames))
            durations = load_frame_durations(effect_id, len(frames), fps, source)
            if effect_id in DROP_LEADING_FRAME_EFFECTS:
                # 首帧必须是纯空白；丢掉它，空白时间改由 AllyFxLayer.Delay 承担。
                if len(frames) <= 1:
                    raise SystemExit(f"{effect_id}: no frame left after dropping leading blank")
                with Image.open(frames[0]) as first:
                    if first.convert("RGBA").getextrema()[3][1] != 0:
                        raise SystemExit(f"{effect_id}: leading frame is not fully transparent")
                frames = frames[1:]
                if durations is not None:
                    durations = durations[1:]
            if effect_id in SQUASH_Y:
                with Image.open(frames[0]) as first:
                    pivot_y = SQUASH_PIVOT_Y.get(effect_id, first.size[1] / 2.0)
                squash_frames_y(frames, SQUASH_Y[effect_id], pivot_y)
                print(f"      {effect_id}: flatten Y x{SQUASH_Y[effect_id]} about y={pivot_y:g}")
                if effect_id in SQUASH_FAR_FADE:
                    far_fade_frames(frames, pivot_y, SQUASH_FAR_FADE[effect_id])
                    print(f"      {effect_id}: far-side fade {SQUASH_FAR_FADE[effect_id]:.2f} above y={pivot_y:g}")
            if effect_id in PREMULTIPLIED_EFFECTS:
                clean_premul_frames(frames)
                if effect_id in KEEP_BAKED_PREMUL_EFFECTS:
                    print(f"      {effect_id}: baked premul kept (skip rgb×a)")
                else:
                    print(f"      {effect_id}: {normalize_premul_frames(frames, effect_id)}")
            atlas, cell_w, cell_h = build_atlas(frames)

        out_dir = GEN_DIR / effect_id
        out_dir.mkdir(parents=True, exist_ok=True)
        atlas.save(out_dir / "atlas.png")
        write_vram_import(out_dir / "atlas.png")

        write_spriteframes_tres(out_dir / f"{effect_id}_frames.tres", effect_id, len(frames), cell_w, cell_h, fps,
                                durations)
        if durations:
            print(f"      per-frame durations from APNG twin: {durations}")
        node_name = "".join(p.capitalize() for p in effect_id.split("_"))
        material = PREMUL_MATERIAL_NAME if effect_id in PREMULTIPLIED_EFFECTS else MATERIAL_NAME
        scale = SCALE_OVERRIDE.get(effect_id, 1.8)
        write_scene(SCENE_DIR / f"{effect_id}.tscn", effect_id, node_name, material, scale)
        print(f"[ok] {effect_id}: {len(frames)} frames, {cell_w}x{cell_h}, {fps} fps")

    return 0


if __name__ == "__main__":
    sys.exit(main())
