shader_type canvas_item;
render_mode blend_mix;

// 玛恩纳脚底星光前层：普通透明混合 + RGB 提亮。
// 预乘混合会把烘焙图低 alpha 的方块边缘直接加亮；普通透明再乘一次 alpha，
// 方块被压掉，提亮 3 倍补回星点亮度。方块基本消失，星点会融入光环。
void fragment() {
	vec4 c = texture(TEXTURE, UV) * COLOR;
	c.rgb *= 3.0;
	COLOR = c;
}
