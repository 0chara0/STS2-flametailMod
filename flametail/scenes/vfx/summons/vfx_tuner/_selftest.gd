extends SceneTree

# 一次性自检:验证 vfx_tuner_preview 的解析/构建/写回逻辑(headless)。

const OUT := "res://flametail/scenes/vfx/summons/vfx_tuner/_selftest_out.txt"

func _initialize() -> void:
	var f := FileAccess.open(OUT, FileAccess.WRITE)
	var scene: PackedScene = load("res://flametail/scenes/vfx/summons/vfx_tuner/vfx_tuner_preview.tscn")
	var node = scene.instantiate()
	root.add_child(node)
	await process_frame
	await process_frame
	# 等重建完成
	for i in 10:
		await process_frame

	for tscn in [
		"res://flametail/scenes/vfx/summons/armor_upgrade_summon.tscn",
		"res://flametail/scenes/vfx/summons/lance_support_summon.tscn",
		"res://flametail/scenes/vfx/summons/candle_flash_summon.tscn",
		"res://flametail/scenes/vfx/summons/feather_support_summon.tscn",
	]:
		node.summon_scene = tscn
		for i in 12:
			await process_frame
		f.store_line("=== %s" % tscn)
		f.store_line("  attack_dur=%.3f impact=%.3f warnings=%s" % [
			node._attack_dur, node._impact_time, str(node._warnings)])
		for k in node._layers:
			var l: Dictionary = node._layers[k]
			var sp: AnimatedSprite2D = l.sprite
			f.store_line("  %-6s id=%s off=%s sc=%.4f bone=%s frames_ok=%s child_of=%s z=%d" % [
				k, l.cfg.id, str(l.cfg.offset), l.cfg.scale, l.cfg.bone,
				str(l.sprite_ok), sp.get_parent().name if sp.get_parent() != null else "?", sp.z_index])
		# 骨骼世界位置(以 candle 的 F_Sword 为例)
		var skel = node._spine.get_skeleton() if node._spine != null else null
		if skel != null:
			var b = skel.find_bone("F_Sword")
			if b != null:
				f.store_line("  F_Sword global_origin=%s" % str(b.get_global_transform().origin))

	# 写回测试:拷贝一份 tscn,改一个已有属性 + 插入一个缺失属性。
	var src := FileAccess.open("res://flametail/scenes/vfx/summons/armor_upgrade_summon.tscn", FileAccess.READ)
	var tmp_path := "res://flametail/scenes/vfx/summons/vfx_tuner/_write_test.tmp"
	var dst := FileAccess.open(tmp_path, FileAccess.WRITE)
	dst.store_string(src.get_as_text())
	dst.close()
	src.close()
	node.summon_scene = tmp_path
	for i in 5:
		await process_frame
	node._write_prop(tmp_path, "AttackBackEffectOffset", "Vector2(1.2, -3.4)")
	node._write_prop(tmp_path, "AttackEffectDelay", "0.25")
	var check := FileAccess.open(tmp_path, FileAccess.READ)
	var text := check.get_as_text()
	check.close()
	f.store_line("=== write test")
	f.store_line("  has new offset: %s" % str(text.contains("AttackBackEffectOffset = Vector2(1.2, -3.4)")))
	f.store_line("  has inserted delay: %s" % str(text.contains("AttackEffectDelay = 0.25")))
	DirAccess.remove_absolute(ProjectSettings.globalize_path(tmp_path))
	f.close()
	quit()
