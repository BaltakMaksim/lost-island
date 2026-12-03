shader_type spatial;
// A blade is a flat sheet, so both faces have to draw. Specular is off: a meadow
// of shiny shards would fight the matte, posterized look of the rest of the island.
render_mode cull_disabled, depth_draw_opaque, specular_disabled;

// Instanced meadow grass. Only the shader moves a blade, which is the whole point:
// tens of thousands of tufts stay one draw call and cost the CPU nothing per frame,
// while the node-per-plant wind loop used for trees could never afford that.
//
// The tufts are the Polyfork kit models, whose real palette already lives in their
// vertex colours, so `tint` is a multiplier around 1 and not a colour of its own:
// multiplying a kit green by another green would only darken it into mud.
uniform vec3 tint = vec3(1.0, 1.0, 1.0);
uniform float wind_strength = 1.0;
uniform float bend_amount = 0.22;
// Where this model's authored geometry starts and how tall it is, so the bend can be
// a share of the blade. Kit meshes are instanced as shipped rather than re-cut to the
// origin, so the shader is where the authored scale gets turned into a normalised one.
uniform float base_y = 0.0;
uniform float inv_height = 1.0;

varying vec3 blade_color;

void vertex() {
	// Where the tuft stands, so the gust travels across the meadow in waves
	// instead of every blade beating on the same second. Yaw and size ride in the
	// instance matrix as well, so two tufts sharing a patch of ground still sway
	// out of step. (INSTANCE is particle-only, so it cannot be used here.)
	vec3 root = MODEL_MATRIX[3].xyz;
	float phase = dot(root.xz, vec2(0.53, 0.87))
		+ MODEL_MATRIX[0].z * 4.0 + MODEL_MATRIX[1].y * 1.7;
	float gust = 0.55 + 0.45 * sin(TIME * 0.4 + phase * 0.18);
	float sway = sin(TIME * 1.7 + phase) + 0.35 * sin(TIME * 3.3 + phase * 1.7);

	// Cubed share of the blade's height: it hinges at its root and the tip does the
	// work, which is what separates grass from paper sliding sideways. Working in
	// shares also means a tall reed leans further than a short tuft, as it should.
	float up = clamp((VERTEX.y - base_y) * inv_height, 0.0, 1.0);
	float bend = up * up * up * bend_amount * wind_strength * gust * sway;
	VERTEX.x += bend / inv_height;
	VERTEX.z += bend * 0.4 / inv_height;

	blade_color = COLOR.rgb * tint;
}

void fragment() {
	// Lit like the terrain, so the meadow goes amber at sunset and blue at night
	// on its own: DayNightCycle does not need to know grass exists.
	ALBEDO = blade_color;
	ROUGHNESS = 1.0;
}
