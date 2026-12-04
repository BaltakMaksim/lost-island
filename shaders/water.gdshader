shader_type spatial;
// unshaded + fog_disabled: the sea is painted, not lit. Lit water picks up the
// orange sky at dusk and dissolves into it, killing the horizon line.
// cull_disabled: the sheet has to be visible from below when the player dives.
// Translucency comes from ALPHA below; depth stays opaque, which is what the
// original look relied on (opaque objects under the sea are drawn before it,
// so they still blend through).
render_mode blend_mix, depth_draw_opaque, cull_disabled, unshaded, fog_disabled;

// Firewatch water: flat deep/shallow bands plus one sun glitter path.
// No normal maps, no noise textures — the look comes from hard color steps.
uniform vec3 deep_color = vec3(0.035, 0.15, 0.26);
uniform vec3 shallow_color = vec3(0.19, 0.50, 0.50);
uniform vec3 streak_color = vec3(1.0, 0.87, 0.66);
uniform vec3 sky_tint = vec3(0.5, 0.6, 0.8);
uniform float sky_tint_amount = 0.10;
uniform float brightness = 1.0;
uniform vec2 sun_dir = vec2(0.0, -1.0);
uniform float wave_height = 0.18;
uniform float wave_speed = 0.5;
uniform float shore_alpha = 0.55;
// Translucency out deep: enough to read the bottom and the submerged player,
// still dense enough that the sea does not vanish into the floor.
uniform float deep_alpha = 0.55;
// Wave read-out: how much the swells darken troughs and brighten crests, and
// how much white shows on the steepest crests. The sheet is unshaded, so the
// whole wave pattern has to be painted into ALBEDO.
uniform float wave_contrast = 0.50;
uniform float crest_amount = 0.30;
uniform float ripple_amount = 0.20;
uniform vec3 crest_color = vec3(0.78, 0.90, 0.92);
// Архипелаг: по вектору на остров. isl_shore = (центр.x, центр.z, полуось.a,
// полуось.b) — отмель считается как эллипсово расстояние до берега.
// isl_hole = (центр.x, центр.z, радиус, 0) — дыра в фоновом море под островом
// (только когда make_holes > 0), чтобы две полупрозрачные толщи не складывались.
uniform vec4 isl_shore[8];
uniform vec4 isl_hole[8];
uniform int island_count = 0;
uniform float make_holes = 0.0;
// Реки используют тот же шейдер, но вода у них всегда «мелководная».
uniform float force_shallow = 0.0;
// Поле блёсток привязано к этой точке (у ближнего моря она едет за игроком).
uniform vec2 sea_center = vec2(0.0);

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

// Расстояние до ближайшего берега (отрицательное внутри острова), эллипсово
// приближение по полуосям — повороты береговых изгибов тут намеренно игнорируются.
float coast_dist(vec2 q) {
	float best = 1e9;
	for (int i = 0; i < 8; i++) {
		if (i >= island_count) break;
		vec2 p = q - isl_shore[i].xy;
		float e = length(p / max(isl_shore[i].zw, vec2(1.0)));
		float r = 0.5 * (isl_shore[i].z + isl_shore[i].w);
		best = min(best, (e - 1.0) * r);
	}
	return best;
}

// One shared swell field: the vertex displacement and the painted shading read
// the same waves, so the bright crests sit on the real bumps instead of
// sliding across them. y/z hold the analytic slope, which is the fake normal.
// Long swells set the shape, two mid-scale chops carry the visible pattern —
// a 37 m band alone reads as a flat sheet at any normal viewing distance.
vec3 swell(vec2 q, float t) {
	float a = q.x * 0.17 + t * 1.00;
	float b = q.y * 0.21 - t * 0.77;
	float c = (q.x + q.y) * 0.31 + t * 1.60;
	float e = (q.x - q.y) * 0.55 - t * 2.10;
	float f = (q.x * 0.72 + q.y * 0.34) + t * 1.25;
	float h = sin(a) + sin(b) + 0.5 * sin(c) + 0.45 * sin(e) + 0.3 * sin(f);
	vec2 g = vec2(0.17 * cos(a) + 0.155 * cos(c) + 0.247 * cos(e) + 0.216 * cos(f),
		0.21 * cos(b) + 0.155 * cos(c) - 0.247 * cos(e) + 0.102 * cos(f));
	return vec3(h, g);
}

void vertex() {
	vec3 wp = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
	float lift = swell(wp.xz, TIME * wave_speed).x * wave_height * 0.33;
	VERTEX.y += lift;
	wpos = wp + vec3(0.0, lift, 0.0);
}

void fragment() {
	// A wide bright shelf where the sea thins out around any island.
	float dmin = coast_dist(wpos.xz);
	float shore = clamp(1.0 - smoothstep(-30.0, 70.0, dmin) + force_shallow, 0.0, 1.0);

	vec3 col = mix(deep_color, shallow_color, shore);

	// Glitter confined to a lane pointing at the sun, near any shore. The noise
	// is sampled in (along, perp) space with a long stride across the lane, so
	// the sparkle breaks into short horizontal dashes instead of one blurry blob.
	vec2 rel = wpos.xz - sea_center;
	vec2 dir = normalize(sun_dir);
	float along = dot(rel, dir);
	float perp = abs(dot(rel, vec2(-dir.y, dir.x)));
	float lane = exp(-pow(perp / 13.0, 2.0));
	float fade = smoothstep(12.0, 45.0, along) * (1.0 - smoothstep(150.0, 280.0, along));
	// Без берега рядом блёстки тоже не нужны — открытому океану положено быть матовым.
	fade *= 1.0 - smoothstep(60.0, 260.0, dmin);

	float n = noise(vec2(along * 0.055, perp * 0.34) + vec2(TIME * 0.30, TIME * 0.05));
	n += 0.45 * noise(vec2(along * 0.19, perp * 0.9) - vec2(TIME * 0.55, 0.0));
	float glitter = smoothstep(0.86, 1.18, n) * lane * fade;
	col = mix(col, streak_color, clamp(glitter, 0.0, 1.0) * 0.85);

	// --- Waves. The sheet is unshaded, so a wave only reads if its light and
	// shade are painted: swells darken the troughs, brighten the crests, and the
	// steepest crests pick up a pale cap.
	float t = TIME * wave_speed;
	vec3 sw = swell(wpos.xz, t);
	float band = clamp(sw.x * 0.5, -1.0, 1.0);
	// The swell fades out in the shallow water and far out, where a 2 m grid
	// would start to shimmer.
	float calm = mix(1.0, 0.45, shore) * (1.0 - smoothstep(110.0, 170.0, max(dmin, 0.0)));
	col *= 1.0 + band * wave_contrast * calm;
	float crest = smoothstep(0.38, 0.85, band);
	// Fine ripple: it lives on a sub-metre scale, so it has to die out with the
	// distance to the camera, or one pixel covers several noise cells and the
	// sea breaks into axis-aligned tiles. In the fragment stage VERTEX already
	// sits in camera space, so its length is that distance.
	float cd = length(VERTEX);
	float near = 1.0 - smoothstep(10.0, 55.0, cd);
	float rip = noise(wpos.xz * 0.62 + vec2(t * 0.24, -t * 0.17)) - 0.5;
	rip += 0.5 * (noise(wpos.xz * 1.85 - vec2(t * 0.42, t * 0.31)) - 0.5);
	col *= 1.0 + rip * ripple_amount * (calm * 0.4 + near);
	float cap = clamp(crest * crest_amount + max(rip, 0.0) * ripple_amount * near, 0.0, 1.0) * calm;
	col = mix(col, crest_color, cap);

	// A whisper of the current sky keeps the sea tied to the time of day
	// without letting it take the sky's value wholesale.
	col = mix(col, sky_tint, sky_tint_amount) * brightness;

	ALBEDO = col;
	// Glassy over the shelf, denser out deep.
	float a = mix(deep_alpha, shore_alpha, shore);
	// The backing sea is cut out under the islands, otherwise the two
	// translucent sheets stack and the seabed stops showing through.
	if (make_holes > 0.0) {
		for (int i = 0; i < 8; i++) {
			if (i >= island_count) break;
			float hr = isl_hole[i].z;
			if (hr <= 0.0) continue;
			float d = length(wpos.xz - isl_hole[i].xy);
			a *= smoothstep(hr - 14.0, hr + 14.0, d);
		}
	}
	ALPHA = a;
}
