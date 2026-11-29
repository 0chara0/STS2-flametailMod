@tool
extends Node2D

## 召唤特效编辑器预览/调参工具(仅编辑器内生效,游戏内不执行任何逻辑)。
##
## 用法:用 MegaDot 编辑器打开本场景(flametail/scenes/vfx/summons/vfx_tuner/vfx_tuner_preview.tscn),
## 在 Inspector 里把 Summon Scene 指到某个 *_summon.tscn:
##   - 视口按该 tscn 的导出值摆出 spine + 各层特效(层级/ZIndex/材质与运行时一致)
##   - 拖动各层的 DragHandle(场景树选中后用移动工具/方向键)→ 位移自动写回
##     summon tscn 的对应 Offset 属性(保留 1 位小数)
##   - 勾选 Playing 回放时间线:入场 0.18s → 攻击起点 → 各层按 delay 出现 → 命中标记
##   - 骨骼姿势:选中 SpineSprite 子节点,在 Inspector 里改 preview_animation /
##     preview_time 摆姿势(骨骼跟随层的特效会贴到当前姿势的骨骼位置)
##
## 注意:写回直接改 tscn 文本文件——调整时不要在编辑器里同时打开那个 summon
## tscn,否则编辑器保存旧内容会覆盖写回结果。

const ENTER_DURATION := 0.18
const GEN_DIR := "res://flametail/images/vfx/hits/generated"
const HIT_DIR := "res://flametail/scenes/vfx/hits"

## 与 SummonedAllyVfx.PremultipliedEffects / build_hit_vfx.py 保持一致。
const PREMUL_EFFECTS := [
	"nearl2_birth_01_start", "blemsh_skill_02_buffs_front", "blemsh_skill_02_buffs_back",
	"blemsh_skill_02_start_front", "blemsh_skill_02_start_back", "blemsh_skill_02_range",
	"ashlok_skill_02_start", "wildmn_skill_02_start_back", "wildmn_skill_02_start_front",
	"vvana_skill_03_buffs_front_nocandle", "vvana_skill_03_s_start_01", "vvana_skill_03_s_start_02",
	"fartth_skill_03_start", "fartth_skill_03_trail_02",
]

# 各层规格:id/offset/scale/opacity 的属性名 + 可选 bone/rotation/delay。
const LAYER_SPECS := [
	{"key": "enter", "id": "EnterEffectId", "off": "EnterEffectOffset", "scale": "EnterEffectScale",
		"op": "EnterEffectOpacity", "bone": "", "rot": "", "delay": "EnterEffectDelay", "z": -1,
		"phase": "enter", "zp": "EnterEffectZIndex"},
	{"key": "back", "id": "AttackBackEffectId", "off": "AttackBackEffectOffset", "scale": "AttackBackEffectScale",
		"op": "AttackBackEffectOpacity", "bone": "AttackBackEffectBone", "rot": "AttackBackEffectRotation",
		"delay": "AttackBackEffectDelay", "z": -1, "phase": "attack", "zp": "AttackBackEffectZIndex"},
	{"key": "back2", "id": "AttackBackEffect2Id", "off": "AttackBackEffect2Offset", "scale": "AttackBackEffect2Scale",
		"op": "AttackBackEffect2Opacity", "bone": "", "rot": "", "delay": "", "z": -1, "phase": "attack",
		"zp": "AttackBackEffect2ZIndex"},
	{"key": "main", "id": "AttackEffectId", "off": "AttackEffectOffset", "scale": "AttackEffectScale",
		"op": "AttackEffectOpacity", "bone": "AttackEffectBone", "rot": "", "delay": "", "z": 0, "phase": "attack",
		"zp": "AttackEffectZIndex"},
	{"key": "front", "id": "AttackFrontEffectId", "off": "AttackFrontEffectOffset", "scale": "AttackFrontEffectScale",
		"op": "AttackFrontEffectOpacity", "bone": "", "rot": "AttackFrontEffectRotation",
		"delay": "", "z": 0, "phase": "attack", "zp": "AttackFrontEffectZIndex"},
	{"key": "proj", "id": "ProjectileEffectId", "off": "ProjectileDrawOffset", "scale": "ProjectileScale",
		"op": "", "bone": "ProjectileBone", "rot": "", "delay": "ProjectileDelay", "z": 2,
		"phase": "attack", "proj": true},
]

## 快捷下拉:直接选召唤物,自动填 Summon Scene 路径(不用在文件对话框里找)。
@export_enum("armor_upgrade", "candle_flash", "cannon_support", "feather_support",
	"lance_support", "nocturnal_bright") var summon_preset: String = "armor_upgrade":
	set(v):
		summon_preset = v
		if v != "":
			summon_scene = "res://flametail/scenes/vfx/summons/%s_summon.tscn" % v
@export_file("*.tscn") var summon_scene: String = "res://flametail/scenes/vfx/summons/armor_upgrade_summon.tscn":
	set(v):
		summon_scene = v
		_request_rebuild()
## 回放时间线(循环)。骨骼姿势不随回放动,用 SpineSprite 的 preview_time 手动摆。
@export var playing: bool = false:
	set(v):
		playing = v
		_play_t = 0.0
		_apply_play_state()
## 静止模式下各层 flipbook 停在整段动画的哪个进度(0~1),方便看不同时刻的内容。
@export_range(0.0, 1.0, 0.01) var static_frame_progress: float = 0.35:
	set(v):
		static_frame_progress = v
		_apply_static_frame()
## 回放时射弹的水平飞行距离(px)。
@export var projectile_fly_distance: float = 400.0
## 骨骼姿势动画名(留空 = 用 tscn 的攻击动画,如 "Start"/"Skill_2")。改动重建 SpineSprite。
@export var pose_animation: String = "":
	set(v):
		pose_animation = v
		if v != _pose_anim:
			_pose_anim = v
			_request_rebuild()
## 骨骼姿势时间(秒):把 spine 停在动画的某一刻摆姿势(静止,不重放)。
@export_range(0.0, 5.0, 0.01) var pose_time: float = 0.0:
	set(v):
		pose_time = v
		if _spine != null:
			_spine.set("preview_time", v)
## 时间线刷选:拖动把整个序列刷到该时刻(spine 姿势 + 各层出现/帧进度 + 射弹)。
@export_range(0.0, 5.0, 0.005) var timeline_time: float = 0.0:
	set(v):
		timeline_time = v
		if not playing and not _rebuilding and not _cfg.is_empty():
			_scrub(v)
## 入场层触发延迟(写回 EnterEffectDelay;自序列 t=0 计,0.18 = 攻击动画开始时)。
@export var delay_enter: float = 0.0:
	set(v):
		delay_enter = v
		_write_delay("enter", v)
## 主/前/第二后层共用的触发延迟(写回 AttackEffectDelay)。
@export var delay_main: float = 0.0:
	set(v):
		delay_main = v
		_write_delay("main", v)
## 后层专用触发延迟(写回 AttackBackEffectDelay;0 = 沿用主层延迟)。
@export var delay_back: float = 0.0:
	set(v):
		delay_back = v
		_write_delay("back", v)
## 射弹起飞延迟(写回 ProjectileDelay)。
@export var delay_proj: float = 0.0:
	set(v):
		delay_proj = v
		_write_delay("proj", v)

@export_group("Z Order (write back)")
## z_index 越大越靠前;spine 固定 0;相同 z 按生成顺序(enter→back→back2→main→front)。
@export var z_enter: int = -1:
	set(v):
		z_enter = v
		_write_z("enter", v)
@export var z_back: int = -1:
	set(v):
		z_back = v
		_write_z("back", v)
@export var z_back2: int = -1:
	set(v):
		z_back2 = v
		_write_z("back2", v)
@export var z_main: int = 0:
	set(v):
		z_main = v
		_write_z("main", v)
@export var z_front: int = 0:
	set(v):
		z_front = v
		_write_z("front", v)

var _spine: SpineSprite
var _layers := {}  # key -> {sprite, handle, cfg, spec, start, sprite_ok}
var _cfg := {}  # 解析结果
var _pose_anim := ""  # 当前姿势动画名覆盖(空 = 用攻击动画)
var _pose_dur := 0.0  # 姿势动画时长(preview_time 截断用)
var _delays := {"main": 0.0, "back": 0.0, "proj": 0.0}
var _syncing_delays := false
var _syncing_z := false
var _spine_playing := false  # 回放中 spine 预览是否在循环播攻击动画
var _attack_dur := 0.0
var _impact_time := 0.0
var _play_len := 1.0
var _play_t := 0.0
var _play_started := {}  # key -> bool
var _proj_start := Vector2.ZERO
var _warnings: Array[String] = []
var _rebuild_pending := false
var _rebuilding := false
var _mtime := 0
var _mtime_timer := 0.0
var _needs_scan := false
var _scan_timer := 0.0
var _mouse_down_t := 0.0  # 左键持续按住时长(结算位移用,防止失焦丢松开事件卡死写回)

func _ready() -> void:
	# 若预览场景被误保存过,清掉上次动态生成的残留节点(名字前缀匹配)。
	for c in get_children():
		var n := String(c.name)
		if n.begins_with("Effect_") or n.begins_with("SpineSprite"):
			c.free()
	_spine = null
	_request_rebuild()

## 动态生成的节点必须设 owner 才能在编辑器场景树/视口中选中和编辑。
func _set_owner_if_editor(n: Node) -> void:
	if Engine.is_editor_hint() and get_tree().edited_scene_root != null:
		n.owner = get_tree().edited_scene_root

func _request_rebuild() -> void:
	_rebuild_pending = true

func _process(delta: float) -> void:
	if _rebuild_pending:
		_do_rebuild()
		return
	# 骨骼跟随层:每帧贴到当前预览姿势的骨骼位置(静止/回放都同步)。
	if Engine.is_editor_hint():
		_sync_bone_layers()
	# tscn 文件变化 → 重建(编辑器里保存 summon tscn 后预览自动刷新)。
	_mtime_timer += delta
	if _mtime_timer >= 0.5:
		_mtime_timer = 0.0
		if summon_scene != "" and FileAccess.file_exists(summon_scene):
			var m := FileAccess.get_modified_time(summon_scene)
			if m != 0 and _mtime != 0 and m != _mtime:
				_request_rebuild()
			_mtime = m
	# 处理拖拽写回。
	if Engine.is_editor_hint():
		_poll_handles(delta)
	# 回放推进。
	if playing:
		_play_t += delta
		if _play_t > _play_len:
			_play_t = 0.0
			_play_started.clear()
		_advance_playback(delta)
		queue_redraw()

# ---------------------------------------------------------------- 构建

func _do_rebuild() -> void:
	if _rebuilding:
		return
	_rebuilding = true
	_rebuild_pending = false
	_warnings.clear()
	for k in _layers:
		var l: Dictionary = _layers[k]
		# 必须立即 free(不能用 queue_free):旧节点存活期间新建同名节点会被
		# Godot 改名为 "@Effect_x@N" 内部名,编辑器对 @ 名节点隐藏且不可选中。
		l.sprite.free()
	_layers.clear()
	_cfg = {}
	_attack_dur = 0.0
	if summon_scene == "" or not FileAccess.file_exists(summon_scene):
		_mtime = 0
		_rebuilding = false
		queue_redraw()
		return
	_mtime = FileAccess.get_modified_time(summon_scene)
	_cfg = _parse_summon_tscn(summon_scene)
	if _cfg.is_empty():
		_warnings.append("failed to parse: " + summon_scene)
		_rebuilding = false
		queue_redraw()
		return
	# Spine 预览:每次重建都新建 SpineSprite 并在入树前设好全部属性——与 tscn
	# 实例化同序(skeleton_data_res 先于 READY 存在),扩展在 READY 一次性建好
	# skeleton + AnimationState。运行中给已入树的 SpineSprite 改赋 skel 会导致
	# editor 里 AnimationState 停留在旧空状态(set_animation 找不到动画并段错误)。
	if _spine != null:
		_spine.free()  # 同上:立即释放,避免新 SpineSprite 被改名成 @ 内部名
	_spine = null
	if _cfg.skel_path != "":
		var skel_res: Resource = load(_cfg.skel_path)
		if skel_res != null:
			var pose_anim: String = _pose_anim if _pose_anim != "" else String(_cfg.anims.attack)
			_spine = SpineSprite.new()
			_spine.name = "SpineSprite"
			_spine.skeleton_data_res = skel_res
			_spine.set("preview_skin", "Default")
			# preview_frame=true:静止姿势(编辑器预览否则会循环重放动画)。
			_spine.set("preview_frame", true)
			_spine.set("preview_animation", pose_anim)
			_spine.set("preview_time", pose_time)
			_spine.scale = Vector2(0.35, 0.35)
			add_child(_spine)
			_set_owner_if_editor(_spine)
	# 攻击时长/命中时点(待 skeleton 就绪后再补一次)。
	_attack_dur = _cfg.attack_dur_override
	await get_tree().process_frame
	await get_tree().process_frame
	if _spine != null and _spine.get_skeleton() != null:
		var data = _spine.get_skeleton().get_data()
		var anim = data.find_animation(_cfg.anims.attack)
		if anim != null and _attack_dur <= 0.001:
			_attack_dur = anim.get_duration()
		var pose_anim: String = _pose_anim if _pose_anim != "" else String(_cfg.anims.attack)
		var panim = data.find_animation(pose_anim)
		_pose_dur = panim.get_duration() if panim != null else 0.0
	if _spine != null:
		_spine.self_modulate = _cfg.spine_tint
	# 射弹起飞点(骨骼当前位置)。
	if _layers.has("proj"):
		_proj_start = _bone_origin(_layers.proj.cfg.bone)
	if _cfg.has_projectile:
		_impact_time = ENTER_DURATION + _cfg.proj_delay + _cfg.proj_duration
	else:
		_impact_time = ENTER_DURATION + _attack_dur * clampf(_cfg.impact_ratio, 0.0, 1.0)
	# 各层。
	var order := ["enter", "back", "back2", "main", "front", "proj"]
	for key in order:
		var spec: Dictionary = {}
		for s in LAYER_SPECS:
			if s.key == key:
				spec = s
				break
		var lcfg: Dictionary = _layer_cfg(spec)
		if lcfg.is_empty():
			continue
		_build_layer(spec, lcfg)
	_play_len = ENTER_DURATION + maxf(_attack_dur, 1.0) + 0.5
	# 同步延迟字段到 Inspector(不触发写回)。
	_delays = {"enter": _cfg.enter_delay, "main": _cfg.attack_delay, "back": _cfg.back_delay, "proj": _cfg.proj_delay}
	_syncing_delays = true
	delay_enter = _delays.enter
	delay_main = _delays.main
	delay_back = _delays.back
	delay_proj = _delays.proj
	_syncing_delays = false
	_syncing_z = true
	for spec in LAYER_SPECS:
		if spec.has("zp") and _layers.has(spec.key):
			set("z_" + spec.key, _layers[spec.key].cfg.z)
	_syncing_z = false
	_rebuilding = false
	if playing:
		_apply_play_state()
	elif timeline_time > 0.001:
		_scrub(timeline_time)
	else:
		_apply_static_frame()
	queue_redraw()

func _parse_summon_tscn(path: String) -> Dictionary:
	var f := FileAccess.open(path, FileAccess.READ)
	if f == null:
		return {}
	var skel_path := ""
	var tint := Color(1, 1, 1, 1)
	var props := {}
	var in_root := false
	var in_spine := false
	for line in f.get_as_text().split("\n"):
		var t := line.strip_edges()
		# ext_resource 行没有 " = ",单独解析 skel 资源路径。
		if t.begins_with("[ext_resource") and t.contains("SpineSkeletonDataResource"):
			var pi := t.find("path=\"")
			if pi >= 0:
				var pr := t.substr(pi + 6)
				skel_path = pr.substr(0, pr.find("\""))
			continue
		if t.begins_with("[node"):
			if in_root:
				in_root = false
				in_spine = true
			else:
				in_root = true
			continue
		if not in_root and not in_spine:
			continue
		var eq := t.find(" = ")
		if eq <= 0:
			continue
		var k := t.substr(0, eq).strip_edges()
		var v := t.substr(eq + 3).strip_edges()
		if in_root:
			props[k] = v
		elif in_spine and k == "self_modulate":
			tint = _parse_color(v)
		elif in_spine and k == "skeleton_data_res":
			var i := v.find("path=\"")
			if i >= 0:
				var rest := v.substr(i + 6)
				skel_path = rest.substr(0, rest.find("\""))
	f.close()
	var anims := {
		"enter": _as_str(props, "EnterAnimationName", ""),
		"attack": _as_str(props, "AttackAnimationName", "attack"),
		"leave": _as_str(props, "LeaveAnimationName", ""),
	}
	var proj_delay := _as_float(props, "ProjectileDelay", 0.0)
	return {
		"skel_path": skel_path,
		"spine_tint": tint,
		"props": props,
		"anims": anims,
		"impact_ratio": _as_float(props, "ImpactRatio", 0.4),
		"enter_delay": _as_float(props, "EnterEffectDelay", 0.0),
		"attack_delay": _as_float(props, "AttackEffectDelay", 0.0),
		"back_delay": _as_float(props, "AttackBackEffectDelay", 0.0),
		"attack_dur_override": _as_float(props, "AttackDurationOverride", 0.0),
		"cut_on_impact": props.get("CutAttackOnImpact", "false") == "true",
		"leave_loop": props.get("LeaveLoop", "false") == "true",
		"has_projectile": props.has("ProjectileEffectId"),
		"proj_delay": proj_delay,
		"proj_duration": _as_float(props, "ProjectileDuration", 0.35),
	}

func _layer_cfg(spec: Dictionary) -> Dictionary:
	var props: Dictionary = _cfg.props
	if not props.has(spec.id):
		return {}
	var delay := 0.0
	if spec.delay != "":
		delay = _as_float(props, spec.delay, 0.0)
		if spec.key == "back" and delay <= 0.001:
			delay = _cfg.attack_delay
	return {
		"id": _as_str(props, spec.id, ""),
		"offset": _parse_vec2(props.get(spec.off, "Vector2(0, 0)")),
		"scale": _as_float(props, spec.scale, 1.0),
		"opacity": _as_float(props, spec.op, 1.0) if spec.op != "" else 1.0,
		"bone": _as_str(props, spec.bone, "") if spec.bone != "" else "",
		"rot": _as_float(props, spec.rot, 0.0) if spec.rot != "" else 0.0,
		"delay": delay,
		"z": _as_int(props, spec.zp, spec.z) if spec.has("zp") else spec.z,
	}

func _build_layer(spec: Dictionary, lcfg: Dictionary) -> void:
	var frames: SpriteFrames = load("%s/%s/%s_frames.tres" % [GEN_DIR, lcfg.id, lcfg.id])
	if frames == null:
		_warnings.append("%s: SpriteFrames not found: %s" % [spec.key, lcfg.id])
	var mat: Material = load("%s/%s" % [HIT_DIR,
		"hit_vfx_premul.tres" if lcfg.id in PREMUL_EFFECTS else "hit_vfx_add.tres"])
	var sprite := AnimatedSprite2D.new()
	sprite.name = "Effect_" + spec.key
	if frames != null:
		sprite.sprite_frames = frames
		# 必须显式设置当前动画名:未设置(空串)时 AnimatedSprite2D 不渲染任何内容。
		sprite.animation = "default"
	if mat != null:
		sprite.material = mat
	sprite.offset = lcfg.offset
	sprite.scale = Vector2.ONE * lcfg.scale
	sprite.modulate = Color(1, 1, 1, clampf(lcfg.opacity, 0.0, 1.0))
	sprite.z_index = lcfg.z
	sprite.rotation_degrees = lcfg.rot
	sprite.visible = not playing
	add_child(sprite)
	_set_owner_if_editor(sprite)
	var handle := Node2D.new()
	handle.name = "DragHandle_" + spec.key
	sprite.add_child(handle)
	_set_owner_if_editor(handle)
	var start := 0.0
	if spec.phase == "attack":
		start = ENTER_DURATION + lcfg.delay
	elif spec.key == "enter":
		# EnterEffectDelay 自序列 t=0 计(0.18 = 攻击动画开始时才出)。
		start = lcfg.delay
	_layers[spec.key] = {
		"sprite": sprite, "handle": handle, "cfg": lcfg, "spec": spec, "start": start,
		"sprite_ok": frames != null, "total": _frames_total_time(frames),
	}

func _apply_static_frame() -> void:
	for k in _layers:
		var l: Dictionary = _layers[k]
		if not l.sprite_ok:
			continue
		_set_flipbook_time(l.sprite, l.total * static_frame_progress)

## 编辑器内不跑 AnimatedSprite2D 内部处理,手动按帧时长把精灵定位到时间 t。
func _set_flipbook_time(sp: AnimatedSprite2D, t: float) -> void:
	var frames := sp.sprite_frames
	if frames == null or not frames.has_animation("default"):
		return
	if sp.animation != "default":
		sp.animation = "default"
	var fps: float = frames.get_animation_speed("default")
	if fps <= 0.0:
		fps = 30.0
	var unit := 1.0 / fps
	var count := frames.get_frame_count("default")
	var remaining := fmod(maxf(t, 0.0), _frames_total_time(frames) + 0.0001)
	for i in count:
		var d := frames.get_frame_duration("default", i) * unit
		if remaining <= d or i == count - 1:
			sp.set_frame_and_progress(i, clampf(remaining / maxf(d, 0.0001), 0.0, 1.0))
			return
		remaining -= d

## 时间线刷选:把整个序列静止地刷到时刻 t(spine 姿势 + 各层出现/帧进度 + 射弹)。
func _scrub(t: float) -> void:
	if _spine != null:
		# spine 显示攻击内相对时刻(t-0.18),与各层的触发/帧进度同一参照系;
		# 直接用 t 会让 spine 姿势比特效层快出整整一个入场时长(0.18s)。
		var st := maxf(t - ENTER_DURATION, 0.0)
		if _pose_dur > 0.0:
			st = minf(st, _pose_dur)
		_spine.set("preview_time", st)
	for k in _layers:
		var l: Dictionary = _layers[k]
		var sp: AnimatedSprite2D = l.sprite
		if t < l.start:
			sp.visible = false
			continue
		sp.visible = true
		if l.sprite_ok:
			_set_flipbook_time(sp, t - l.start)
		if l.spec.get("proj", false):
			var dur: float = maxf(_cfg.proj_duration, 0.001)
			var p := clampf((t - l.start) / dur, 0.0, 1.0)
			sp.global_position = _proj_start + Vector2(projectile_fly_distance * p, 0)
			sp.visible = p < 1.0
	queue_redraw()

func _refresh_starts() -> void:
	for k in _layers:
		var l: Dictionary = _layers[k]
		match k:
			"enter":
				# EnterEffectDelay 自序列 t=0 计(0.18 = 攻击动画开始时才出)。
				l.start = _delays.enter
				l.cfg.delay = _delays.enter
			"back":
				var d: float = _delays.back if _delays.back > 0.001 else _delays.main
				l.start = ENTER_DURATION + d
				l.cfg.delay = d
			"proj":
				l.start = ENTER_DURATION + _delays.proj
				l.cfg.delay = _delays.proj
				_cfg.proj_delay = _delays.proj
				_impact_time = ENTER_DURATION + _delays.proj + _cfg.proj_duration
			_:
				l.start = ENTER_DURATION + _delays.main
				l.cfg.delay = _delays.main

## 延迟字段改动 → 写回 tscn 对应延迟属性 + 即时更新各层起始时刻。
func _write_delay(key: String, v: float) -> void:
	if _syncing_delays or _rebuilding or _cfg.is_empty() or summon_scene == "":
		return
	var rv := roundf(v * 100.0) / 100.0
	_delays[key] = rv
	var prop := "AttackEffectDelay"
	if key == "enter":
		prop = "EnterEffectDelay"
	elif key == "back":
		prop = "AttackBackEffectDelay"
	elif key == "proj":
		prop = "ProjectileDelay"
	_write_prop(summon_scene, prop, "%.2f" % rv)
	_mtime = FileAccess.get_modified_time(summon_scene)
	_needs_scan = true
	_scan_timer = 1.0
	_refresh_starts()
	if not playing and timeline_time > 0.001:
		_scrub(timeline_time)
	queue_redraw()

## ZIndex 字段改动 → 写回 tscn + 即时改预览层 z_index。
func _write_z(key: String, v: int) -> void:
	if _syncing_z or _rebuilding or _cfg.is_empty() or summon_scene == "":
		return
	if not _layers.has(key):
		return
	var l: Dictionary = _layers[key]
	var zp: String = l.spec.get("zp", "")
	if zp == "":
		return
	_write_prop(summon_scene, zp, str(v))
	_mtime = FileAccess.get_modified_time(summon_scene)
	_needs_scan = true
	_scan_timer = 1.0
	l.cfg.z = v
	l.sprite.z_index = v
	queue_redraw()

func _frames_total_time(frames: SpriteFrames) -> float:
	if frames == null or not frames.has_animation("default"):
		return 0.0
	var fps: float = frames.get_animation_speed("default")
	if fps <= 0.0:
		fps = 30.0
	var sum := 0.0
	for i in frames.get_frame_count("default"):
		sum += frames.get_frame_duration("default", i)
	return sum / fps

# ---------------------------------------------------------------- 回放

func _apply_play_state() -> void:
	_spine_playing = false
	if _spine != null:
		# 停止回放 → 回到静止姿势。
		_spine.set("preview_frame", true)
		_spine.set("preview_time", pose_time)
	for k in _layers:
		var l: Dictionary = _layers[k]
		var sp: AnimatedSprite2D = l.sprite
		sp.visible = false
		l.erase("spawned")
	_play_started.clear()
	_proj_start = Vector2.ZERO
	if not playing:
		_apply_static_frame()

func _advance_playback(delta: float) -> void:
	var t := _play_t
	# spine 与特效一起动:回放进入攻击阶段(0.18s)时,让编辑器预览开始
	# 循环播攻击动画,与攻击层的出现时刻对齐;循环回卷时回静止姿势再重新起播。
	if _spine != null:
		if t < ENTER_DURATION:
			if _spine_playing:
				_spine.set("preview_frame", true)
				_spine.set("preview_time", 0.0)
				_spine_playing = false
		elif not _spine_playing:
			_spine.set("preview_frame", false)
			_spine_playing = true
	for k in _layers:
		var l: Dictionary = _layers[k]
		var sp: AnimatedSprite2D = l.sprite
		if t < l.start:
			sp.visible = false
			continue
		if not l.has("spawned"):
			l.spawned = true
			l.t = 0.0
			sp.visible = true
			if l.spec.get("proj", false):
				_proj_start = _bone_origin(l.cfg.bone)
		if l.sprite_ok:
			l.t = fmod(l.t + delta, maxf(l.total, 0.001))
			_set_flipbook_time(sp, l.t)
		if l.spec.get("proj", false):
			var dur: float = maxf(_cfg.proj_duration, 0.001)
			var p := clampf((t - l.start) / dur, 0.0, 1.0)
			sp.global_position = _proj_start + Vector2(projectile_fly_distance * p, 0)
			sp.visible = p < 1.0 or _play_t < l.start + dur

func _bone_origin(bone_name: String) -> Vector2:
	if bone_name == "" or _spine == null or _spine.get_skeleton() == null:
		return global_position
	var bone = _spine.get_skeleton().find_bone(bone_name)
	if bone == null:
		_warn_once("bone not found: " + bone_name)
		return global_position
	return bone.get_global_transform().origin

func _warn_once(msg: String) -> void:
	if not _warnings.has(msg):
		_warnings.append(msg)

# 骨骼跟随层:每帧贴到骨骼位置(等价运行时 follow_rotation/follow_scale=false)。
func _sync_bone_layers() -> void:
	for k in _layers:
		var l: Dictionary = _layers[k]
		if l.cfg.bone == "" or l.spec.get("proj", false):
			continue
		l.sprite.global_position = _bone_origin(l.cfg.bone)

# ---------------------------------------------------------------- 拖拽写回

## 写回规则:
##  - 非位移属性(Inspector 直接改节点的 z_index/缩放/旋转/透明度/offset)为
##    绝对值,立即写回,无叠加风险。
##  - 位移(拖动 DragHandle 或节点本体)是增量,必须等"鼠标松开且位移稳定"
##    才结算:视口 gizmo 拖拽是每帧绝对定位,若逐帧增量写回会与它叠加导致
##    位移失控(此前 offset 被写到 13328px 的事故根因)。
func _poll_handles(delta: float) -> void:
	if playing or _rebuilding:
		return
	var mouse_down: bool = Input.is_mouse_button_pressed(MOUSE_BUTTON_LEFT)
	if mouse_down:
		_mouse_down_t += delta
		# 失焦等极端情况下松开事件可能丢失,长时间按住且数值稳定则强制结算。
		if _mouse_down_t <= 5.0:
			return
	else:
		_mouse_down_t = 0.0
	var changed := false
	for k in _layers:
		var l: Dictionary = _layers[k]
		var sp: AnimatedSprite2D = l.sprite
		var spec: Dictionary = l.spec
		var h: Node2D = l.handle
		if _poll_direct_props(l, sp, spec):
			changed = true
		# ---- 位移结算 ----
		var spos := Vector2.ZERO
		if _can_direct_drag(l):
			spos = sp.position
		var disp := h.position + spos
		if disp != Vector2(l.get("prev_disp", Vector2.ZERO)):
			l.prev_disp = disp
			l.stable_t = 0.0
		else:
			l.stable_t = float(l.get("stable_t", 0.0)) + delta
		var stable := float(l.get("stable_t", 0.0))
		# 拖拽中(位移持续变化)不结算;停稳 0.12s 或强制模式(停稳 0.5s)才写回。
		if disp.length() <= 0.01 or stable < (0.5 if _mouse_down_t > 5.0 else 0.12):
			continue
		# 单次拖动超过 2000px 视为误操作,丢弃不写回。
		if disp.length() > 2000.0:
			h.position = Vector2.ZERO
			sp.position = Vector2.ZERO
			l.prev_disp = Vector2.ZERO
			l.stable_t = 0.0
			continue
		var new_off: Vector2 = l.cfg.offset + disp
		new_off = Vector2(roundf(new_off.x * 10.0) / 10.0, roundf(new_off.y * 10.0) / 10.0)
		l.cfg.offset = new_off
		sp.offset = new_off
		h.position = Vector2.ZERO
		sp.position = Vector2.ZERO
		l.prev_disp = Vector2.ZERO
		l.stable_t = 0.0
		_write_prop(summon_scene, spec.off, "Vector2(%.1f, %.1f)" % [new_off.x, new_off.y])
		changed = true
	if changed:
		_mtime = FileAccess.get_modified_time(summon_scene)
		_needs_scan = true
		_scan_timer = 1.0
	# 写回后延迟触发一次文件系统扫描,让编辑器感知外部修改。
	if _needs_scan:
		_scan_timer -= delta
		if _scan_timer <= 0.0:
			_needs_scan = false
			EditorInterface.get_resource_filesystem().scan()

## 节点属性被直接改动 → 写回 tscn 对应属性(全部绝对值,幂等,立即生效)。
func _poll_direct_props(l: Dictionary, sp: AnimatedSprite2D, spec: Dictionary) -> bool:
	var changed := false
	var cfg: Dictionary = l.cfg
	if String(spec.rot) != "" and absf(sp.rotation_degrees - float(cfg.rot)) > 0.05:
		cfg.rot = sp.rotation_degrees
		_write_prop(summon_scene, spec.rot, "%.1f" % sp.rotation_degrees)
		changed = true
	if absf(sp.scale.x - float(cfg.scale)) > 0.0001:
		cfg.scale = sp.scale.x
		_write_prop(summon_scene, spec.scale, "%.4f" % sp.scale.x)
		changed = true
	if String(spec.op) != "" and absf(sp.modulate.a - float(cfg.opacity)) > 0.005:
		cfg.opacity = sp.modulate.a
		_write_prop(summon_scene, spec.op, "%.3f" % sp.modulate.a)
		changed = true
	if spec.has("zp") and sp.z_index != int(cfg.z):
		var zp: String = spec.zp
		cfg.z = sp.z_index
		_write_prop(summon_scene, zp, str(sp.z_index))
		changed = true
	if sp.offset != cfg.offset:
		cfg.offset = sp.offset
		_write_prop(summon_scene, spec.off, "Vector2(%.1f, %.1f)" % [sp.offset.x, sp.offset.y])
		changed = true
	return changed

## 节点本体 position 只对非骨骼跟随、非射弹层生效(骨骼跟随层每帧被同步覆盖,
## 射弹位置由时间线驱动)。
func _can_direct_drag(l: Dictionary) -> bool:
	return String(l.cfg.bone) == "" and not bool(l.spec.get("proj", false))

func _write_prop(path: String, prop: String, value_text: String) -> void:
	var f := FileAccess.open(path, FileAccess.READ)
	if f == null:
		push_error("[vfx_tuner] cannot read: " + path)
		return
	var lines := f.get_as_text().split("\n")
	f.close()
	var root_start := -1
	for i in lines.size():
		if String(lines[i]).begins_with("[node"):
			root_start = i
			break
	if root_start < 0:
		return
	var root_end := lines.size()
	for i in range(root_start + 1, lines.size()):
		if String(lines[i]).begins_with("[node"):
			root_end = i
			break
	var prefix := prop + " "
	for i in range(root_start + 1, root_end):
		if String(lines[i]).begins_with(prefix):
			lines[i] = "%s = %s" % [prop, value_text]
			_flush(path, lines)
			return
	for i in range(root_start + 1, root_end):
		if String(lines[i]).begins_with("script = "):
			lines.insert(i + 1, "%s = %s" % [prop, value_text])
			_flush(path, lines)
			return
	push_error("[vfx_tuner] no anchor line to insert %s in %s" % [prop, path])

func _flush(path: String, lines: PackedStringArray) -> void:
	var w := FileAccess.open(path, FileAccess.WRITE)
	if w == null:
		push_error("[vfx_tuner] cannot write: " + path)
		return
	w.store_string("\n".join(lines))
	w.close()

# ---------------------------------------------------------------- 解析辅助

func _as_str(props: Dictionary, k: String, d: String) -> String:
	if not props.has(k):
		return d
	return String(props[k]).trim_prefix("\"").trim_suffix("\"")

func _as_float(props: Dictionary, k: String, d: float) -> float:
	if not props.has(k):
		return d
	return float(props[k])

func _as_int(props: Dictionary, k: String, d: int) -> int:
	if not props.has(k):
		return d
	return int(float(props[k]))

func _parse_vec2(v: String) -> Vector2:
	var inner := v.trim_prefix("Vector2(").trim_suffix(")")
	var parts := inner.split(",")
	if parts.size() < 2:
		return Vector2.ZERO
	return Vector2(float(parts[0]), float(parts[1]))

func _parse_color(v: String) -> Color:
	var inner := v.trim_prefix("Color(").trim_suffix(")")
	var parts := inner.split(",")
	var c := Color(1, 1, 1, 1)
	for i in mini(parts.size(), 4):
		c[i] = float(parts[i])
	return c

# ---------------------------------------------------------------- 绘制

func _draw() -> void:
	var font := ThemeDB.fallback_font
	# 地面线 + 原点十字(骨架原点/脚底)。
	draw_line(Vector2(-300, 0), Vector2(300, 0), Color(0.4, 0.4, 0.4, 0.8), 1.0)
	_draw_cross(Vector2.ZERO, Color(0, 1, 1, 0.9))
	# 命中时点标记。
	if _impact_time > 0.0:
		draw_line(Vector2(0, -30), Vector2(0, -80), Color(1, 0.25, 0.25, 0.9), 2.0)
		if font != null:
			draw_string(font, Vector2(6, -44), "impact %.3fs" % _impact_time,
				HORIZONTAL_ALIGNMENT_LEFT, -1, 12, Color(1, 0.25, 0.25, 0.9))
	# 拖拽把手十字。
	for k in _layers:
		var h: Node2D = _layers[k].handle
		_draw_cross(to_local(h.global_position), Color(1, 0.6, 0, 0.9))
	# 信息文本。
	if font != null:
		var y := -320.0
		var col := Color(0.9, 0.9, 0.9)
		var lines: Array[String] = []
		lines.append("tscn: " + summon_scene)
		lines.append("pose: Pose Animation (e.g. Start / attack name) + Pose Time scrub")
		if _attack_dur > 0.0:
			lines.append("attack %s dur=%.3f  impact=%.3f (enter %.2f + hit)" %
				[_cfg.get("anims", {}).get("attack", "?"), _attack_dur,
				_impact_time, ENTER_DURATION])
		for k in ["enter", "back", "back2", "main", "front", "proj"]:
			if not _layers.has(k):
				continue
			var l: Dictionary = _layers[k]
			var c: Dictionary = l.cfg
			var blend := "premul" if c.id in PREMUL_EFFECTS else "add"
			lines.append("%-6s %-34s off=%s sc=%.4f delay=%.2f z=%d bone=%s rot=%.0f [%s]%s" %
				[k, c.id, c.offset, c.scale, c.delay, c.z, c.bone, c.rot, blend,
				"" if l.sprite_ok else "  (FRAMES MISSING)"])
		for w in _warnings:
			lines.append("WARN: " + w)
		for line in lines:
			draw_string(font, Vector2(-470, y), line, HORIZONTAL_ALIGNMENT_LEFT, -1, 12, col)
			y += 16.0
		if playing:
			draw_string(font, Vector2(10, 20), "t=%.3f / %.3f" % [_play_t, _play_len],
				HORIZONTAL_ALIGNMENT_LEFT, -1, 14, Color(0.5, 1, 0.5))

func _draw_cross(p: Vector2, col: Color) -> void:
	draw_line(p + Vector2(-6, 0), p + Vector2(6, 0), col, 1.5)
	draw_line(p + Vector2(0, -6), p + Vector2(0, 6), col, 1.5)
