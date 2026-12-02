shader_type spatial;
// unshaded + fog_disabled: the sea is painted, not lit. Lit water picks up the
// orange sky at dusk and dissolves into it, killing the horizon line.
render_mode blend_mix, depth_draw_opaque, cull_back, unshaded, fog_disabled;

// Firewatch water: flat deep/shallow bands plus one sun glitter path.
// No normal maps, no noise textures — the look comes from hard color steps.
uniform vec3 deep_color = vec3(0.035, 0.15, 0.26);
uniform vec3 shallow_color = vec3(0.19, 0.50, 0.50);
uniform vec3 streak_color = vec3(1.0, 0.87, 0.66);
uniform vec3 sky_tint = vec3(0.5, 0.6, 0.8);
uniform float sky_tint_amount = 0.10;
uniform float brightness = 1.0;
uniform vec2 sun_dir = vec2(0.0, -1.0);
uniform float wave_height = 0.06;
uniform float wave_speed = 0.5;
uniform float shore_inner = 50.0;
uniform float shore_outer = 78.0;
uniform float shore_alpha = 0.55;

varying vec3 wpos;

// Cheap hash-based value noise: keeps the glitter scattered instead of forming
// a grid, which two crossing sines always do at this scale.
float hash(vec2 p) {
	return fract(sin(dot(p, vec2(41.31, 289.7))) * 43758.5453);
}

float noise(vec2 p) {
	vec2 i = floor(p);
	vec2 f = fract(p);
	f = f * f * (3.0 - 2.0 * f);
	return mix(
		mix(hash(i), hash(i + vec2(1.0, 0.0)), f.x),
		mix(hash(i + vec2(0.0, 1.0)), hash(i + vec2(1.0, 1.0)), f.x),
		f.y);
}

void vertex() {
	vec3 wp = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
	// Three crossing swells: enough to break up a huge flat sheet.
	float w = sin(wp.x * 0.17 + TIME * wave_speed)
		+ sin(wp.z * 0.21 - TIME * wave_speed * 0.77)
		+ 0.5 * sin((wp.x + wp.z) * 0.31 + TIME * wave_speed * 1.6);
	float lift = w * wave_height * 0.33;
	VERTEX.y += lift;
	wpos = wp + vec3(0.0, lift, 0.0);
}

void fragment() {
	float d = length(wpos.xz);
	// A wide bright shelf where the sea thins out around the island.
	float shore = 1.0 - smoothstep(shore_inner, shore_outer, d);

	vec3 col = mix(deep_color, shallow_color, shore);

	// Glitter confined to a lane pointing at the sun. The noise is sampled in
	// (along, perp) space with a long stride across the lane, so the sparkle
	// breaks into short horizontal dashes instead of one blurry blob.
	vec2 dir = normalize(sun_dir);
	float along = dot(wpos.xz, dir);
	float perp = abs(dot(wpos.xz, vec2(-dir.y, dir.x)));
	float lane = exp(-pow(perp / 13.0, 2.0));
	float fade = smoothstep(12.0, 45.0, along) * (1.0 - smoothstep(150.0, 280.0, along));

	float n = noise(vec2(along * 0.055, perp * 0.34) + vec2(TIME * 0.30, TIME * 0.05));
	n += 0.45 * noise(vec2(along * 0.19, perp * 0.9) - vec2(TIME * 0.55, 0.0));
	float glitter = smoothstep(0.86, 1.18, n) * lane * fade;
	col = mix(col, streak_color, clamp(glitter, 0.0, 1.0) * 0.85);

	// A whisper of the current sky keeps the sea tied to the time of day
	// without letting it take the sky's value wholesale.
	col = mix(col, sky_tint, sky_tint_amount) * brightness;

	ALBEDO = col;
	// Glassy over the shelf, solid out deep: the backing sea plane must not
	// double-blend through the middle of the bay.
	ALPHA = mix(1.0, shore_alpha, shore);
}
