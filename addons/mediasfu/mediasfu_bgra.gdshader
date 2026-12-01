shader_type canvas_item;

// MediaSFU remote video arrives as B,G,R,A bytes and is uploaded unchanged into an RGBA8 texture, so red and blue
// are swapped here, on the GPU, instead of on the CPU for every frame. Modulate still applies.
varying vec4 modulate;

void vertex() {
	modulate = COLOR;
}

void fragment() {
	COLOR = texture(TEXTURE, UV).bgra * modulate;
}
