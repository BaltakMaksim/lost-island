using Godot;

namespace LostIsland;

/// <summary>Rotates the sun and tints sky, ambient light and fog. Attach to a DirectionalLight3D.</summary>
public partial class DayNightCycle : DirectionalLight3D
{
	private static readonly Color DayTop = new(0.25f, 0.5f, 0.85f);
	private static readonly Color DayHorizon = new(0.75f, 0.82f, 0.9f);
	private static readonly Color NightTop = new(0.02f, 0.03f, 0.08f);
	private static readonly Color NightHorizon = new(0.06f, 0.08f, 0.16f);
	private static readonly Color DayLight = new(1f, 0.97f, 0.92f);
	private static readonly Color SunsetLight = new(1f, 0.6f, 0.35f);

	private ProceduralSkyMaterial _skyMat = null!;
	private Environment _env = null!;

	public override void _Ready()
	{
		ShadowEnabled = true;

		var worldEnv = new WorldEnvironment();
		_env = new Environment();
		var sky = new Sky();
		_skyMat = new ProceduralSkyMaterial();
		sky.SkyMaterial = _skyMat;
		_env.BackgroundMode = Environment.BGMode.Sky;
		_env.Sky = sky;
		_env.AmbientLightSource = Environment.AmbientSource.Sky;
		_env.FogEnabled = true;
		worldEnv.Environment = _env;
		AddChild(worldEnv);
	}

	public override void _Process(double delta)
	{
		float t = GameManager.Instance.TimeOfDay;
		float angle = (t - 0.25f) * Mathf.Tau; // sunrise at 06:00, noon at 12:00
		RotationDegrees = new Vector3(-Mathf.RadToDeg(angle), -32f, 0f);

		float elev = Mathf.Sin(angle); // -1 at midnight, +1 at noon
		float day = Mathf.Clamp(elev * 2.5f + 0.25f, 0f, 1f);
		float sunset = Mathf.Clamp(1f - Mathf.Abs(elev) * 4f, 0f, 1f);

		LightEnergy = Mathf.Lerp(0.03f, 1.15f, Mathf.Clamp(elev * 2f + 0.2f, 0f, 1f));
		LightColor = SunsetLight.Lerp(DayLight, Mathf.Clamp(sunset, 0f, 1f));
		_skyMat.SkyTopColor = NightTop.Lerp(DayTop, day);
		_skyMat.SkyHorizonColor = NightHorizon.Lerp(DayHorizon, day);
		_skyMat.GroundHorizonColor = NightHorizon.Lerp(DayHorizon, day);
		_env.AmbientLightEnergy = Mathf.Lerp(0.12f, 0.85f, day);
		_env.FogLightColor = NightHorizon.Lerp(DayHorizon, day);
		_env.FogDensity = Mathf.Lerp(0.0045f, 0.0018f, day);
	}
}
