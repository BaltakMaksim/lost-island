using Godot;

namespace LostIsland;

/// <summary>
/// Firewatch-style lighting: saturated warm horizon, cool shadows,
/// a large low sun and colored fog that splits the world into layers.
/// Attach to a DirectionalLight3D.
/// </summary>
public partial class DayNightCycle : DirectionalLight3D
{
	// Palette keys: fire (sunrise/sunset), day, night.
	private static readonly Color FireTop = new Color(0.16f, 0.15f, 0.36f);
	private static readonly Color FireHorizon = new Color(0.98f, 0.42f, 0.16f);
	private static readonly Color FireLight = new Color(1f, 0.55f, 0.28f);

	private static readonly Color DayTop = new Color(0.26f, 0.52f, 0.83f);
	private static readonly Color DayHorizon = new Color(0.80f, 0.74f, 0.66f);
	private static readonly Color DayLight = new Color(1f, 0.93f, 0.82f);

	private static readonly Color NightTop = new Color(0.03f, 0.04f, 0.13f);
	private static readonly Color NightHorizon = new Color(0.10f, 0.13f, 0.30f);

	// Fill light: blue by day, sun-warmed at the horizon.
	private static readonly Color CoolShadow = new Color(0.72f, 0.78f, 0.95f);
	private static readonly Color WarmDusk = new Color(1f, 0.62f, 0.40f);

	private ProceduralSkyMaterial _skyMat = null!;
	private Environment _env = null!;

	public override void _Ready()
	{
		ShadowEnabled = true;
		ShadowOpacity = 0.62f;
		DirectionalShadowMaxDistance = 180f;
		DirectionalShadowFadeStart = 0.75f;

		var worldEnv = new WorldEnvironment();
		_env = new Environment();
		var sky = new Sky();
		_skyMat = new ProceduralSkyMaterial
		{
			// A wide sun disc: the signature Firewatch glow.
			SunAngleMax = 22f,
			SunCurve = 0.55f,
			SkyCurve = 0.5f,
			GroundCurve = 0.22f,
		};
		sky.SkyMaterial = _skyMat;
		_env.BackgroundMode = Environment.BGMode.Sky;
		_env.Sky = sky;
		_env.AmbientLightSource = Environment.AmbientSource.Sky;
		_env.AmbientLightSkyContribution = 0.75f;

		// Colored, height-aware fog: this is what creates the layered look.
		_env.FogEnabled = true;
		_env.FogMode = Environment.FogModeEnum.Exponential;
		_env.FogHeight = 1f;
		_env.FogHeightDensity = 2.5f;

		// Filmic response plus a push on saturation: flat shapes, bold color.
		_env.TonemapMode = Environment.ToneMapper.Filmic;
		_env.TonemapWhite = 1.9f;
		_env.TonemapExposure = 0.85f;
		_env.AdjustmentEnabled = true;
		_env.AdjustmentSaturation = 1.32f;
		_env.AdjustmentContrast = 1.10f;
		_env.AdjustmentBrightness = 1.01f;

		// The sun and the campfire should bloom.
		_env.GlowEnabled = true;
		_env.GlowIntensity = 0.55f;
		_env.GlowStrength = 0.9f;
		_env.GlowBloom = 0.25f;
		_env.GlowBlendMode = Environment.GlowBlendModeEnum.Screen;
		_env.GlowHdrThreshold = 1.05f;

		// Contact shadows give the flat terrain some depth.
		_env.SsaoEnabled = true;
		_env.SsaoRadius = 2.2f;
		_env.SsaoIntensity = 0.55f;
		_env.SsaoPower = 1.1f;

		worldEnv.Environment = _env;
		AddChild(worldEnv);
	}

	public override void _Process(double delta)
	{
		float t = GameManager.Instance.TimeOfDay;
		float angle = (t - 0.25f) * Mathf.Tau; // sunrise at 06:00, noon at 12:00
		// Fixed azimuth near 180°: the sun sits over the far ridge, so trees
		// turn into backlit silhouettes and the disc is actually in frame.
		RotationDegrees = new Vector3(-Mathf.RadToDeg(angle), 168f, 0f);

		float elev = Mathf.Sin(angle); // -1 midnight, +1 noon
		float day = Mathf.Clamp(elev * 2.5f + 0.25f, 0f, 1f);
		// Fire peaks exactly at the horizon, both morning and evening.
		float fire = Mathf.Clamp(1f - Mathf.Abs(elev) * 2.6f, 0f, 1f);

		var horizon = NightHorizon.Lerp(DayHorizon, day).Lerp(FireHorizon, fire * 0.85f);
		var top = NightTop.Lerp(DayTop, day).Lerp(FireTop, fire * 0.55f);

		// The low sun has to win over ambient, or the ground reads purple.
		LightEnergy = Mathf.Lerp(0.06f, 1.02f, Mathf.Clamp(elev * 2f + 0.18f, 0f, 1f))
			* Mathf.Lerp(1f, 1.7f, fire);
		LightColor = DayLight.Lerp(FireLight, fire);

		_skyMat.SkyTopColor = top;
		_skyMat.SkyHorizonColor = horizon;
		_skyMat.GroundHorizonColor = horizon.Darkened(0.25f);
		_skyMat.GroundBottomColor = NightTop;
		_skyMat.SkyEnergyMultiplier = Mathf.Lerp(0.35f, 1.0f, day);

		_env.AmbientLightEnergy = Mathf.Lerp(0.2f, 0.5f, day) * Mathf.Lerp(1f, 0.62f, fire);
		// Cool shadows by day, warm bounced light at dusk: keeps the ground out of the blue.
		_env.AmbientLightColor = CoolShadow.Lerp(WarmDusk, fire * 0.85f);

		// Fog carries the silhouette layers: blue haze by day, fire haze at dusk.
		// Painting it with the horizon color alone washes the whole world beige.
		_env.FogLightColor = top.Lerp(horizon, fire);
		_env.FogLightEnergy = Mathf.Lerp(0.45f, 1.15f, day);
		float fogDay = Mathf.Lerp(0.0125f, 0.0021f, day);

		// Под водой высотный туман ослепляет камеру (дно в паре метров — и то
		// сплошная муть). Туман выключается сразу, как камера ушла под
		// поверхность: мутность воды рисует сама полупрозрачная водная гладь.
		var cam = GetViewport().GetCamera3D();
		float under = cam != null ? Mathf.Clamp((-cam.GlobalPosition.Y - 0.05f) / 0.3f, 0f, 1f) : 0f;
		_env.FogDensity = fogDay * Mathf.Lerp(1f, 0.03f, under);
		_env.FogHeightDensity = Mathf.Lerp(2.5f, 0.02f, under);

		_env.GlowIntensity = Mathf.Lerp(0.35f, 0.65f, fire);
		_env.AdjustmentSaturation = Mathf.Lerp(1.22f, 1.45f, fire);

		// A directional light shines along its local -Z, so the sun itself sits
		// toward +Z: that is the direction the water's glitter lane must follow.
		var sunFlat = GlobalTransform.Basis.Z;
		var sunDir = new Vector2(sunFlat.X, sunFlat.Z);
		if (sunDir.LengthSquared() > 0.0001f)
			// Sea mood: dark at dusk so the glitter lane carries the sun, full value
		// at noon. day*day keeps the water from out-shining an orange sky.
		WorldGenerator.Instance?.SetWaterSkyMood(top, day, day * day, sunDir);
	}
}
