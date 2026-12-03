using Godot;
using System.Collections.Generic;

namespace LostIsland;

/// <summary>
/// Procedural island in Firewatch style: flat color bands on the terrain,
/// dark conifer silhouettes, distant ridges that fog turns into layers.
/// All geometry is built in code.
/// </summary>
public partial class WorldGenerator : Node3D
{
	public static WorldGenerator Instance { get; private set; } = null!;

	public const float IslandRadius = 70f;
	private const float Size = 260f;
	private const int Res = 100;

	// Kit vegetation from Polyfork "Nature & Forest" (CC BY 4.0). The models
	// share one palette and one scale and carry their colour in vertex colours,
	// so they read the same way as the flat-shaded terrain. Each entry gives
	// the wanted height in metres; the instance is scaled to match.
	private static readonly (string Path, float Height)[] TreeModels =
	{
		("res://models/kit/tall-pine-tree-ab4108.glb", 5.4f),
		("res://models/kit/birch-tree-181b33.glb", 4.6f),
		("res://models/kit/maple-tree-65fa12.glb", 4.8f),
	};
	private const string BushModelPath = "res://models/kit/round-bush-cd2ac0.glb";
	private const float BushHeight = 0.9f;

	// Meadow ground cover, same kit and same vertex-colour palette as the trees.
	// Wildflowers ride along as a rarer variant: they break up the repetition of the
	// tufts, and a field of nothing but flowers would read as a flower bed.
	private static readonly (string Path, float Height, float Weight)[] MeadowModels =
	{
		("res://models/kit/grass-tuft-a40a08.glb", 0.62f, 3.6f),
		("res://models/kit/wildflower-68d3a1.glb", 0.58f, 1f),
	};
	// Reeds belong where the ground meets the water, which no grass band covers.
	private static readonly (string Path, float Height, float Weight)[] ReedModels =
	{
		("res://models/kit/cattail-reed-6abbb3.glb", 1.45f, 1f),
	};

	// The rock models are flat-topped boulders, so their height drives the
	// scale and the footprint comes out with them.
	private static readonly (string Path, float Height)[] RockModels =
	{
		("res://models/kit/small-rock-db33a7.glb", 0.36f),
		("res://models/kit/medium-rock-e08405.glb", 0.62f),
		("res://models/kit/large-boulder-a29b99.glb", 0.86f),
	};

	private readonly List<(PackedScene Scene, float Height)> _treeScenes = new();
	private readonly List<(PackedScene Scene, float Height)> _rockScenes = new();
	private PackedScene? _bushScene;

	// Meadow grass is instanced geometry rather than nodes: a few thousand tufts
	// would otherwise be a few thousand scene entries, and their wind is a shader
	// term instead of a per-frame rotation.
	private const string GrassShaderPath = "res://shaders/grass.gdshader";
	private readonly List<ShaderMaterial> _grassMats = new();

	// Cloud banks carry their own slow drift; WindStrength only pushes it faster.
	private readonly List<(Node3D Bank, float Speed)> _clouds = new();
	private const float CloudWrap = 620f;

	private FastNoiseLite _noise = null!;

	/// <summary>0 = dead calm, 1 = the usual breeze. Campfires and HUD ignore it.</summary>
	public float WindStrength { get; set; } = 1f;

	private float _windTime;
	private readonly List<(Node3D Sway, float Phase, float Amp)> _windables = new();
	private readonly List<ShaderMaterial> _waterMats = new();

	// ---- Firewatch palette (flat, saturated, warm over cool) ----
	private static readonly Color DeepWaterFloor = new Color(0.10f, 0.22f, 0.30f);
	private static readonly Color Sand = new Color(0.91f, 0.66f, 0.44f);
	private static readonly Color Grass = new Color(0.29f, 0.51f, 0.35f);
	private static readonly Color GrassWarm = new Color(0.48f, 0.55f, 0.30f);
	private static readonly Color Rock = new Color(0.30f, 0.35f, 0.47f);
	private static readonly Color Peak = new Color(0.55f, 0.58f, 0.66f);

	private static readonly StandardMaterial3D TerrainMat = new()
	{
		VertexColorUseAsAlbedo = true,
		Roughness = 1f,
	};
	// The kit glTFs ship without a material, so the imported one would come out
	// plain white; this reads their vertex colours instead, like the terrain does.
	private static readonly StandardMaterial3D KitMat = new()
	{
		VertexColorUseAsAlbedo = true,
		Roughness = 1f,
	};
	private static readonly StandardMaterial3D TrunkMat = new()
	{
		AlbedoColor = new Color(0.16f, 0.11f, 0.12f),
		Roughness = 1f,
	};
	private static readonly StandardMaterial3D LeavesMat = new()
	{
		AlbedoColor = new Color(0.07f, 0.24f, 0.20f),
		Roughness = 1f,
	};
	private static readonly StandardMaterial3D StoneMat = new()
	{
		AlbedoColor = new Color(0.26f, 0.29f, 0.40f),
		Roughness = 1f,
	};
	private static readonly StandardMaterial3D BushMat = new()
	{
		AlbedoColor = new Color(0.16f, 0.36f, 0.26f),
		Roughness = 1f,
	};
	private static readonly StandardMaterial3D BerryMat = new()
	{
		AlbedoColor = new Color(0.85f, 0.20f, 0.30f),
	};
	// Backing sea beyond the shader's reach: a flat unshaded disc, so the
	// horizon line never picks up lighting or fog noise.
	private static readonly StandardMaterial3D WaterMat = new()
	{
		AlbedoColor = new Color(0.035f, 0.15f, 0.26f),
		ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
	};

	// Distant ridges: three layers, farthest one closest to the sky color.
	private static readonly Color[] RidgeColors =
	{
		new Color(0.13f, 0.17f, 0.30f),
		new Color(0.24f, 0.28f, 0.44f),
		new Color(0.38f, 0.42f, 0.58f),
	};

	public override void _Ready()
	{
		Instance = this;
		_noise = new FastNoiseLite
		{
			NoiseType = FastNoiseLite.NoiseTypeEnum.Simplex,
			Frequency = 0.013f,
			Seed = 19861201,
		};

		LoadKitModels();

		BuildTerrain();
		BuildWater();
		BuildDistantRidges();
		BuildGrass();
		BuildClouds();

		var placed = new List<Vector3>();
		var rng = new RandomNumberGenerator { Seed = 19861201 };
		TryPlace(rng, placed, ResourceType.Tree, 70, 2.8f, 0.55f, 4.0f);
		TryPlace(rng, placed, ResourceType.Stone, 42, 2.6f, 0.5f, 4.5f);
		TryPlace(rng, placed, ResourceType.Bush, 30, 2.0f, 0.5f, 3.2f);
	}

	/// <summary>
	/// One shared clock drives every tree and bush: a slow gust envelope over a
	/// per-plant phase, so the forest leans in waves instead of jittering.
	/// </summary>
	public override void _Process(double delta)
	{
		_windTime += (float)delta;
		float gust = (Mathf.Sin(_windTime * 0.42f) * 0.5f + 0.5f) * 0.65f + 0.35f;
		float strength = WindStrength * gust;

		if (_windables.Count > 0)
			foreach (var (sway, phase, amp) in _windables)
			{
				float t = _windTime * 1.35f + phase;
				sway.RotationDegrees = new Vector3(
					Mathf.Sin(t) * amp * strength,
					0f,
					Mathf.Cos(t * 0.83f) * amp * strength);
			}

		// Push the wind envelope into the grass shader every frame — cheap for 3 mats.
		foreach (var m in _grassMats)
			m.SetShaderParameter("wind_strength", strength);

		// Slow cloud drift.
		foreach (var (bank, speed) in _clouds)
		{
			var p = bank.Position;
			p.X += speed * (float)delta * (0.35f + 0.65f * WindStrength);
			if (p.X > CloudWrap) p.X = -CloudWrap;
			bank.Position = p;
		}
	}

	public float SampleHeight(float x, float z)
	{
		var p = new Vector2(x, z);
		float d = p.Length() / IslandRadius;
		// Rolling hills inside, beach ring, underwater shelf outside.
		float interior = 2.2f + (_noise.GetNoise2D(p.X, p.Y) * 0.5f + 0.5f) * 3.2f;
		float fall = Mathf.SmoothStep(0f, 1f, Mathf.Clamp((d - 0.55f) / 0.45f, 0f, 1f));
		return Mathf.Lerp(interior, -2.5f, fall);
	}

	private void BuildTerrain()
	{
		var st = new SurfaceTool();
		st.Begin(Mesh.PrimitiveType.Triangles);
		st.SetMaterial(TerrainMat);

		float step = Size / Res;
		float half = Size * 0.5f;
		for (int z = 0; z <= Res; z++)
		{
			for (int x = 0; x <= Res; x++)
			{
				float wx = x * step - half;
				float wz = z * step - half;
				float h = SampleHeight(wx, wz);
				st.SetColor(TerrainColor(h, wx, wz));
				st.AddVertex(new Vector3(wx, h, wz));
			}
		}

		for (int z = 0; z < Res; z++)
		{
			for (int x = 0; x < Res; x++)
			{
				int i = z * (Res + 1) + x;
				st.AddIndex(i);
				st.AddIndex(i + 1);
				st.AddIndex(i + Res + 1);
				st.AddIndex(i + 1);
				st.AddIndex(i + Res + 2);
				st.AddIndex(i + Res + 1);
			}
		}

		st.GenerateNormals();
		var mesh = st.Commit();

		AddChild(new MeshInstance3D { Name = "TerrainMesh", Mesh = mesh });

		var body = new StaticBody3D { Name = "Ground" };
		// HeightMapShape3D uses a fixed 1 m cell size, so sample the terrain at 1 m steps.
		int hmSize = (int)Size + 1;
		var hm = new HeightMapShape3D { MapWidth = hmSize, MapDepth = hmSize };
		var heights = new float[hmSize * hmSize];
		for (int z = 0; z < hmSize; z++)
			for (int x = 0; x < hmSize; x++)
				heights[z * hmSize + x] = SampleHeight(x - half, z - half);
		hm.MapData = heights;
		body.AddChild(new CollisionShape3D { Shape = hm });
		AddChild(body);
	}

	/// <summary>Flat bands instead of smooth blends: the posterized Firewatch look.</summary>
	private Color TerrainColor(float h, float x, float z)
	{
		float v = 0.94f + 0.12f * (_noise.GetNoise2D(x * 3f, z * 3f) * 0.5f + 0.5f);
		Color c;

		if (h < -0.1f)
			c = DeepWaterFloor;
		else if (h < 0.35f)
			c = Sand;
		else if (h < 0.55f)
			c = Sand.Lerp(Grass, (h - 0.35f) / 0.2f); // one narrow blend band
		else if (h < 2.4f)
			c = Grass;
		else if (h < 2.7f)
			c = Grass.Lerp(GrassWarm, (h - 2.4f) / 0.3f);
		else if (h < 4.0f)
			c = GrassWarm;
		else if (h < 4.4f)
			c = GrassWarm.Lerp(Rock, (h - 4.0f) / 0.4f);
		else if (h < 5.6f)
			c = Rock;
		else
			c = Rock.Lerp(Peak, Mathf.Clamp((h - 5.6f) / 1.4f, 0f, 1f));

		return c * v;
	}

	private void BuildWater()
	{
		// Backing sea out to the horizon. Same shader, but its 1-quad mesh carries
		// no waves and the shore term resolves to 0, so it is a flat dark disc
		// that fog cannot turn into a copy of the sky. Its middle is cut away so
		// the translucent near sheet above shows the seabed, not this disc twice.
		// The hole has to stay inside the terrain's own footprint (the height map
		// is 260 wide, so ±130 from the origin): outside it there is no seabed at
		// all and the translucent sea would show bare sky — a milky haze on the
		// water instead of water.
		AddChild(new MeshInstance3D
		{
			Name = "WaterVisual",
			Mesh = new PlaneMesh { Size = new Vector2(1600f, 1600f) },
			MaterialOverride = BuildWaterMaterial(104f),
			Position = new Vector3(0f, -0.06f, 0f),
		});

		// Near field gets the shader: swells, glitter bands, a shallow shelf.
		AddChild(new MeshInstance3D
		{
			Name = "WaterNear",
			Mesh = new PlaneMesh
			{
				Size = new Vector2(360f, 360f),
				SubdivideWidth = 200,
				SubdivideDepth = 200,
			},
			MaterialOverride = BuildWaterMaterial(),
		});

		var body = new WaterSource { Name = "Water" };
		body.AddChild(new CollisionShape3D { Shape = new WorldBoundaryShape3D() });
		AddChild(body);
	}

	/// <summary>
	/// Tints the sea toward the current sky and aims its glitter lane at the sun.
	/// DayNightCycle drives this every frame; without it the water keeps its
	/// daytime blue after sunset and its sparkle points nowhere.
	/// {@code dim} is a darkening curve that falls off faster than {@code day},
	/// so the sea never out-shines a sunset sky.
	/// </summary>
	public void SetWaterSkyMood(Color skyTop, float day, float dim, Vector2 sunDir)
	{
		foreach (var mat in _waterMats)
		{
			mat.SetShaderParameter("sky_tint", skyTop);
			mat.SetShaderParameter("sky_tint_amount", Mathf.Lerp(0.10f, 0.03f, day));
			mat.SetShaderParameter("brightness", Mathf.Lerp(0.34f, 1f, dim));
			mat.SetShaderParameter("sun_dir", sunDir);
		}
	}

	/// <summary>Falls back to the flat material rather than crashing if the shader is missing.</summary>
	private Material BuildWaterMaterial(float holeRadius = 0f)
	{
		var shader = GD.Load<Shader>("res://shaders/water.gdshader");
		if (shader == null)
			return WaterMat;

		var mat = new ShaderMaterial { Shader = shader };
		if (holeRadius > 0f)
			mat.SetShaderParameter("hole_radius", holeRadius);
		_waterMats.Add(mat);
		return mat;
	}

	/// <summary>Three rings of peaks beyond the shore; fog turns them into layers.</summary>
	private void BuildDistantRidges()
	{
		var rng = new RandomNumberGenerator { Seed = 777 };
		(float Radius, float Height, int Count, int ColorIdx)[] layers =
		{
			(150f, 26f, 16, 0),
			(215f, 48f, 14, 1),
			(300f, 78f, 12, 2),
		};

		foreach (var (radius, height, count, colorIdx) in layers)
		{
			var mat = new StandardMaterial3D
			{
				AlbedoColor = RidgeColors[colorIdx],
				ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
				Roughness = 1f,
			};

			for (int i = 0; i < count; i++)
			{
				float a = (i + rng.Randf() * 0.7f) * Mathf.Tau / count;
				float r = radius + rng.RandfRange(-18f, 18f);
				float peak = height * rng.RandfRange(0.55f, 1.25f);
				float width = peak * rng.RandfRange(1.1f, 1.9f);

				AddChild(new MeshInstance3D
				{
					Name = $"Ridge{colorIdx}_{i}",
					Mesh = new CylinderMesh { Height = peak * 2f, TopRadius = 0f, BottomRadius = width },
					MaterialOverride = mat,
					Position = new Vector3(Mathf.Cos(a) * r, -1.5f, Mathf.Sin(a) * r),
					RotationDegrees = new Vector3(0f, rng.RandfRange(0f, 90f), 0f),
				});
			}
		}
	}

	/// <summary>
	/// Tufts only where the terrain is painted grass: the beach ring and the rocky
	/// top stay bare, so the ground and its plants tell the same story.  Three
	/// height bands shift the palette from cool green through to dry olive.
	/// </summary>
	private void BuildGrass()
	{
		var shader = GD.Load<Shader>(GrassShaderPath);
		if (shader == null)
		{
			GD.PushWarning($"Grass shader '{GrassShaderPath}' not found, skipping meadow grass.");
			return;
		}

		var rng = new RandomNumberGenerator { Seed = 4242 };

		var meadow = LoadKitMeshes(MeadowModels);
		if (meadow.Count == 0)
		{
			GD.PushWarning("No kit meadow models found, skipping meadow grass.");
			return;
		}

		// Counts run thick enough to close the ground into a sward you walk through,
		// thinning with height as the meadow gives out; tints only nudge the model's
		// own vertex colour, warming it where the grass dries out on the ridge.
		Scatter(rng, shader, meadow, 0.60f, 2.4f, 22000, new Vector3(1f, 1f, 1f), 0.8f, 1.25f);
		Scatter(rng, shader, meadow, 2.4f, 3.3f, 10000, new Vector3(1.06f, 1f, 0.88f), 0.75f, 1.2f);
		Scatter(rng, shader, meadow, 3.3f, 4.2f, 4500, new Vector3(1.14f, 1.02f, 0.76f), 0.7f, 1.15f);

		// Reeds fill the wet strip between the waterline and the first grass, the one
		// height band no meadow covers.
		var reeds = LoadKitMeshes(ReedModels);
		if (reeds.Count > 0)
			Scatter(rng, shader, reeds, 0.05f, 0.62f, 2500, new Vector3(1f, 1f, 1f), 0.8f, 1.3f);
	}

	/// <summary>
	/// One instanced patch: spots are thrown across a height band, handed to variants
	/// by weight, and each variant becomes a single MultiMesh. Its material is its own
	/// because the material carries that model's numbers: the wind shader bends a share
	/// of the blade, and a share is only meaningful against the height the mesh was
	/// authored at.
	/// </summary>
	private void Scatter(RandomNumberGenerator rng, Shader shader,
		List<(Mesh Mesh, float Height, float Weight, float LowY, float InvHeight)> variants,
		float low, float high, int count, Vector3 tint,
		float jitterLow = 0.7f, float jitterHigh = 1.4f)
	{
		float total = 0f;
		foreach (var v in variants) total += v.Weight;

		var perVariant = new List<Transform3D>[variants.Count];
		for (int v = 0; v < variants.Count; v++) perVariant[v] = new List<Transform3D>();

		int placed = 0, guard = 0;
		while (placed < count && guard++ < count * 40)
		{
			Vector3? spot = TryGrassSpot(rng, low, high);
			if (spot == null) continue;

			float pick = rng.Randf() * total, acc = 0f;
			int v = variants.Count - 1;
			for (int i = 0; i < variants.Count; i++)
			{
				acc += variants[i].Weight;
				if (pick <= acc) { v = i; break; }
			}

			var model = variants[v];
			// Instance scale is wanted metres over authored metres, so the same jitter
			// reads as the same handful of centimetres on every model.
			float s = model.Height * rng.RandfRange(jitterLow, jitterHigh) * model.InvHeight;
			var basis = Basis.FromEuler(new Vector3(0f, rng.Randf() * Mathf.Tau, 0f))
				* Basis.FromScale(Vector3.One * s);
			// The geometry is kept as authored, so its base is lifted to the ground
			// by the instance rather than by re-cutting the mesh.
			perVariant[v].Add(new Transform3D(basis,
				spot.Value - Vector3.Up * (model.LowY * s)));
			placed++;
		}

		string kind = low < 0.1f ? "Reeds" : "Grass";
		for (int v = 0; v < variants.Count; v++)
		{
			int n = perVariant[v].Count;
			if (n == 0) continue;

			var mat = new ShaderMaterial { Shader = shader };
			mat.SetShaderParameter("tint", tint);
			mat.SetShaderParameter("base_y", variants[v].LowY);
			mat.SetShaderParameter("inv_height", variants[v].InvHeight);
			_grassMats.Add(mat);

			var mm = new MultiMesh
			{
				TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
				Mesh = variants[v].Mesh,
				InstanceCount = n,
			};
			for (int i = 0; i < n; i++)
				mm.SetInstanceTransform(i, perVariant[v][i]);

			AddChild(new MultiMeshInstance3D
			{
				Name = $"{kind}{v}_{(int)low}to{(int)high}",
				Multimesh = mm,
				MaterialOverride = mat,
				CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
				CustomAabb = new Aabb(new Vector3(-Size * 0.5f, -1f, -Size * 0.5f), new Vector3(Size, 6f, Size)),
			});
		}
	}

	/// <summary>
	/// Meshes for a model table, kept exactly as the kit ships them, together with the
	/// two numbers placing and bending them takes: where the authored geometry starts
	/// and how tall it is. A MultiMesh wants a bare mesh rather than a node tree, so the
	/// mesh is read off its node and that node's own scale folded into the measurements.
	/// </summary>
	private static List<(Mesh Mesh, float Height, float Weight, float LowY, float InvHeight)>
		LoadKitMeshes((string Path, float Height, float Weight)[] wanted)
	{
		var loaded = new List<(Mesh, float, float, float, float)>();
		foreach (var (path, height, weight) in wanted)
		{
			var scene = GD.Load<PackedScene>(path);
			if (scene == null)
			{
				GD.PushWarning($"Kit model '{path}' not found, ground cover loses one variant.");
				continue;
			}

			var inst = scene.Instantiate<Node3D>();
			foreach (var child in inst.FindChildren("*", "MeshInstance3D", true, false))
			{
				if (child is not MeshInstance3D { Mesh: not null } mi) continue;
				var box = mi.Mesh.GetAabb();
				// Kit models nest their mesh under nodes carrying their own scale, so
				// the authored height is only right once that scale is counted in.
				float k = mi.Transform.Basis.X.Length();
				if (box.Size.Y * k <= 0.01f) continue;

				loaded.Add((mi.Mesh, height, weight,
					mi.Transform.Origin.Y + box.Position.Y * k, 1f / (box.Size.Y * k)));
				break;
			}
			inst.Free();
		}
		return loaded;
	}

	/// <summary>
	/// Rejection sampling: the height band is what decides where grass belongs, so
	/// a spot is thrown away rather than snapped onto a slope it would float over.
	/// </summary>
	private Vector3? TryGrassSpot(RandomNumberGenerator rng, float low, float high)
	{
		for (int attempt = 0; attempt < 20; attempt++)
		{
			float a = rng.Randf() * Mathf.Tau;
			float r = Mathf.Sqrt(rng.Randf()) * IslandRadius * 0.97f;
			float x = Mathf.Cos(a) * r, z = Mathf.Sin(a) * r;
			float h = SampleHeight(x, z);
			if (h >= low && h <= high)
				return new Vector3(x, h - 0.03f, z);
		}
		return null;
	}

	/// <summary>
	/// Cloud banks: clusters of chunky puffs, matte and low-poly so they read as
	/// painted shapes. They are lit like the rest of the world, which is what turns
	/// them peach at sunset and near-black at night without any extra plumbing.
	/// </summary>
	private void BuildClouds()
	{
		var rng = new RandomNumberGenerator { Seed = 3311 };
		var mat = new StandardMaterial3D
		{
			AlbedoColor = new Color(0.94f, 0.96f, 1f),
			Roughness = 1f,
			SpecularMode = BaseMaterial3D.SpecularModeEnum.Disabled,
			Metallic = 0f,
		};

		for (int c = 0; c < 14; c++)
		{
			var bank = new Node3D { Name = $"Cloud{c}" };
			float y = rng.RandfRange(46f, 84f);
			float a = rng.Randf() * Mathf.Tau;
			float dist = rng.RandfRange(70f, 340f);
			bank.Position = new Vector3(Mathf.Cos(a) * dist, y, Mathf.Sin(a) * dist);

			int puffs = (int)rng.RandfRange(4f, 8f);
			float span = rng.RandfRange(16f, 34f);
			for (int p = 0; p < puffs; p++)
			{
				float r = rng.RandfRange(0.55f, 1f) * span * 0.4f;
				var puff = new MeshInstance3D
				{
					Mesh = new SphereMesh
					{
						Radius = r,
						Height = r * rng.RandfRange(0.5f, 0.72f),
						RadialSegments = 8,
						Rings = 5,
					},
					MaterialOverride = mat,
					CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
				};
				puff.Position = new Vector3(
					rng.RandfRange(-span, span) * 0.5f,
					rng.RandfRange(-r * 0.15f, r * 0.2f),
					rng.RandfRange(-span, span) * 0.25f);
				bank.AddChild(puff);
			}

			bank.RotationDegrees = new Vector3(0f, rng.RandfRange(0f, 360f), 0f);
			AddChild(bank);
			_clouds.Add((bank, rng.RandfRange(0.6f, 1.7f)));
		}
	}

	private void TryPlace(
		RandomNumberGenerator rng,
		List<Vector3> placed,
		ResourceType type,
		int count,
		float minDist,
		float hMin,
		float hMax)
	{
		int guard = 0;
		for (int n = 0; n < count && guard++ < count * 80;)
		{
			float a = rng.Randf() * Mathf.Tau;
			float r = 7f + rng.Randf() * (IslandRadius * 0.8f);
			var pos = new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r);
			float h = SampleHeight(pos.X, pos.Z);
			if (h < hMin || h > hMax || TooClose(placed, pos, minDist))
				continue;

			n++;
			placed.Add(pos);
			pos.Y = h;
			AddChild(BuildResource(type, pos, rng));
		}
	}

	private static bool TooClose(List<Vector3> list, Vector3 p, float dist)
	{
		foreach (var q in list)
			if (q.DistanceTo(p) < dist)
				return true;
		return false;
	}

	/// <summary>
	/// Trunks and foliage hang under a "Sway" pivot so the wind loop can lean them
	/// without moving the StaticBody3D itself — a constantly moving static body
	/// would churn the physics broadphase for every tree on the island.
	/// </summary>
	private ResourceNode BuildResource(ResourceType type, Vector3 pos, RandomNumberGenerator rng)
	{
		var node = new ResourceNode { Name = type.ToString(), Type = type, Position = pos };
		float s = rng.RandfRange(0.8f, 1.25f);

		switch (type)
		{
			case ResourceType.Tree:
			{
				if (_treeScenes.Count > 0)
				{
					AddKitTree(node, s, rng);
					break;
				}

				// Conifer silhouette: trunk plus stacked cones.
				float trunk = 1.5f * s;
				var leaves = AddSway(node, rng, 2.6f * s);
				AddMesh(node, new CylinderMesh { Height = trunk, TopRadius = 0.12f * s, BottomRadius = 0.22f * s },
					TrunkMat, new Vector3(0f, trunk * 0.5f, 0f));

				var tiers = new (float Y, float R, float H)[]
				{
					(trunk + 0.35f * s, 1.05f * s, 1.9f * s),
					(trunk + 1.25f * s, 0.78f * s, 1.6f * s),
					(trunk + 2.05f * s, 0.5f * s, 1.35f * s),
				};
				foreach (var (y, r, h) in tiers)
					AddMesh(leaves, new CylinderMesh { Height = h, TopRadius = 0f, BottomRadius = r },
						LeavesMat, new Vector3(0f, y, 0f));

				node.AddChild(new CollisionShape3D
				{
					Shape = new CylinderShape3D { Height = trunk + 2f * s, Radius = 0.35f },
					Position = new Vector3(0f, (trunk + 2f * s) * 0.5f, 0f),
				});
				break;
			}

			case ResourceType.Stone:
			{
				if (_rockScenes.Count > 0)
				{
					AddKitRock(node, s, rng);
					break;
				}

				AddMesh(node, new BoxMesh { Size = new Vector3(0.9f * s, 0.7f * s, 0.8f * s) },
					StoneMat, new Vector3(0f, 0.3f * s, 0f));
				node.AddChild(new CollisionShape3D
				{
					Shape = new BoxShape3D { Size = new Vector3(0.9f * s, 0.7f * s, 0.8f * s) },
					Position = new Vector3(0f, 0.3f * s, 0f),
				});
				break;
			}

			default:
			{
				if (_bushScene != null)
				{
					AddKitBush(node, s, rng);
					break;
				}

				var bush = AddSway(node, rng, 4.5f * s); // short, so it needs a bigger angle
				AddMesh(bush, new BoxMesh { Size = new Vector3(1.1f * s, 0.8f * s, 1.0f * s) },
					BushMat, new Vector3(0f, 0.4f * s, 0f));
				AddMesh(bush, new SphereMesh { Radius = 0.08f, Height = 0.16f },
					BerryMat, new Vector3(0.3f * s, 0.75f * s, 0.15f * s));
				AddMesh(bush, new SphereMesh { Radius = 0.08f, Height = 0.16f },
					BerryMat, new Vector3(-0.25f * s, 0.7f * s, -0.2f * s));
				node.AddChild(new CollisionShape3D
				{
					Shape = new SphereShape3D { Radius = 0.65f * s },
					Position = new Vector3(0f, 0.4f * s, 0f),
				});
				break;
			}
		}

		return node;
	}

	/// <summary>
	/// Loads the kit vegetation. A missing file is reported once and leaves that
	/// species to its procedural fallback, so a half-installed pack still runs.
	/// </summary>
	private void LoadKitModels()
	{
		LoadKitSet(TreeModels, _treeScenes, "cone trees");
		LoadKitSet(RockModels, _rockScenes, "box stones");

		_bushScene = GD.Load<PackedScene>(BushModelPath);
		if (_bushScene == null)
			GD.PushWarning($"Kit model '{BushModelPath}' not found, falling back to box bushes.");
	}

	/// <summary>
	/// Loads one species set. A missing file is reported and leaves that species
	/// to its procedural fallback, so a half-installed pack still runs.
	/// </summary>
	private static void LoadKitSet(
		(string Path, float Height)[] wanted,
		List<(PackedScene Scene, float Height)> into,
		string fallbackName)
	{
		foreach (var (path, height) in wanted)
		{
			var scene = GD.Load<PackedScene>(path);
			if (scene == null)
			{
				GD.PushWarning($"Kit model '{path}' not found, falling back to {fallbackName}.");
				continue;
			}
			into.Add((scene, height));
		}
	}

	/// <summary>Picks one loaded variant at random, or null when the set is empty.</summary>
	private static (PackedScene Scene, float Height)? Pick(
		List<(PackedScene Scene, float Height)> set, RandomNumberGenerator rng)
		=> set.Count == 0 ? null : set[(int)(rng.Randi() % (uint)set.Count)];

	/// <summary>
	/// Picks a species at random, so the forest is not one silhouette repeated 70
	/// times, and gives the trunk a collider the kit model does not carry.
	/// </summary>
	private void AddKitTree(ResourceNode node, float jitter, RandomNumberGenerator rng)
	{
		var (scene, height) = Pick(_treeScenes, rng)!.Value;
		PlantKitModel(node, scene, height * jitter, rng, 1.4f);

		node.AddChild(new CollisionShape3D
		{
			Shape = new CylinderShape3D { Height = 2.4f, Radius = 0.3f },
			Position = new Vector3(0f, 1.2f, 0f),
		});
	}

	/// <summary>
	/// Kit bush with code-built berries on top: they are the cue that this is the
	/// edible kind, and the kit model carries no fruit of its own.
	/// </summary>
	private void AddKitBush(ResourceNode node, float jitter, RandomNumberGenerator rng)
	{
		float height = BushHeight * jitter;
		var sway = PlantKitModel(node, _bushScene!, height, rng, 4.5f);

		AddMesh(sway, new SphereMesh { Radius = 0.08f, Height = 0.16f },
			BerryMat, new Vector3(0.3f * jitter, height * 0.8f, 0.15f * jitter));
		AddMesh(sway, new SphereMesh { Radius = 0.08f, Height = 0.16f },
			BerryMat, new Vector3(-0.25f * jitter, height * 0.72f, -0.2f * jitter));

		node.AddChild(new CollisionShape3D
		{
			Shape = new SphereShape3D { Radius = 0.55f * jitter },
			Position = new Vector3(0f, height * 0.5f, 0f),
		});
	}

	/// <summary>
	/// Boulders do not sway, so the model hangs straight off the body. The collider
	/// still goes on the body itself, not under the model: Godot only binds a
	/// CollisionShape3D to the body that is its *direct* parent, so a shape nested
	/// under the imported model would sit in the scene tree and never reach the
	/// physics space, leaving the rock invisible to the interaction ray. The model's
	/// facing and scale are therefore copied onto the shape by hand.
	/// </summary>
	private void AddKitRock(ResourceNode node, float jitter, RandomNumberGenerator rng)
	{
		var (scene, height) = Pick(_rockScenes, rng)!.Value;

		// The box lives on the unscaled body, so the model's own scale has to be
		// folded into the box size and offset instead of being inherited.
		var (model, bounds) = InstantiateKit(scene, height * jitter, rng);
		node.AddChild(model);

		float scale = model.Scale.X;
		node.AddChild(new CollisionShape3D
		{
			Shape = new BoxShape3D { Size = bounds.Size * scale },
			Position = model.Transform * bounds.GetCenter(),
			RotationDegrees = new Vector3(0f, model.RotationDegrees.Y, 0f),
		});
	}

	/// <summary>
	/// Plants a kit instance under its own wind pivot, sized to the wanted height
	/// and turned to a random facing.
	/// </summary>
	private Node3D PlantKitModel(Node3D parent, PackedScene scene, float targetHeight,
		RandomNumberGenerator rng, float swayAmplitude)
	{
		var (model, _) = InstantiateKit(scene, targetHeight, rng);
		var sway = AddSway(parent, rng, swayAmplitude);
		sway.AddChild(model);
		return sway;
	}

	/// <summary>
	/// Instantiates a kit model, scales it to the wanted height and gives it a
	/// random facing. The models ship without a material, so the flat vertex-colour
	/// material goes on every mesh they bring along. Returns the node and its bounds
	/// in the model's own units, so a collider parented to it lands at world size.
	/// </summary>
	private static (Node3D Model, Aabb LocalBounds) InstantiateKit(
		PackedScene scene, float targetHeight, RandomNumberGenerator rng)
	{
		var model = scene.Instantiate<Node3D>();
		var (low, high) = MeasureBounds(model);

		float measured = high.Y - low.Y;
		float scale = measured > 0.01f ? targetHeight / measured : 1f;
		model.Scale = Vector3.One * scale;
		// Sit the mesh on the ground even if its geometry starts above the origin.
		model.Position = Vector3.Up * (-low.Y * scale);
		model.RotationDegrees = new Vector3(0f, rng.RandfRange(0f, 360f), 0f);

		foreach (var child in model.FindChildren("*", "MeshInstance3D", true, false))
			if (child is MeshInstance3D m)
				m.MaterialOverride = KitMat;

		return (model, new Aabb(low, high - low));
	}

	/// <summary>
	/// Corners of the combined AABB of every mesh under {@code root}, in the root's
	/// own units. Kit scenes nest their meshes under nodes that carry their own turn
	/// and scale, so the path down to each mesh has to be walked: reading only the
	/// mesh's local box yields a slab instead of the stone.
	/// </summary>
	private static (Vector3 Low, Vector3 High) MeasureBounds(Node3D root)
	{
		var low = Vector3.One * float.MaxValue;
		var high = Vector3.One * float.MinValue;
		AccumulateBounds(root, Transform3D.Identity, ref low, ref high);
		return high.X > low.X ? (low, high) : (Vector3.Zero, Vector3.Zero);
	}

	/// <summary>Adds every mesh below {@code parent} to the running bounds, {@code fromRoot}
	/// being the transform that brings a mesh's own space into the scene root's space.</summary>
	private static void AccumulateBounds(Node3D parent, Transform3D fromRoot,
		ref Vector3 low, ref Vector3 high)
	{
		foreach (var child in parent.GetChildren())
		{
			if (child is not Node3D node)
				continue;

			var xform = fromRoot * node.Transform;
			if (node is MeshInstance3D mesh)
			{
				var a = xform * mesh.GetAabb();
				low = low.Min(a.Position);
				high = high.Max(a.End);
			}

			AccumulateBounds(node, xform, ref low, ref high);
		}
	}

	/// <summary>Creates a wind pivot under {@code parent} and registers it for the gust loop.</summary>
	private Node3D AddSway(Node3D parent, RandomNumberGenerator rng, float amplitudeDegrees)
	{
		var sway = new Node3D { Name = "Sway" };
		parent.AddChild(sway);
		_windables.Add((sway, rng.Randf() * Mathf.Tau, amplitudeDegrees));
		return sway;
	}

	private static void AddMesh(Node parent, Mesh mesh, Material mat, Vector3 pos)
	{
		parent.AddChild(new MeshInstance3D { Mesh = mesh, MaterialOverride = mat, Position = pos });
	}

	private PackedScene? _bonfireScene;

	/// <summary>The Polyfork bonfire: stone ring, logs and animated flames.</summary>
	private PackedScene BonfireScene => _bonfireScene ??= GD.Load<PackedScene>("res://models/bonfire.glb");

	public Campfire SpawnCampfire(Vector3 pos)
	{
		pos.Y = SampleHeight(pos.X, pos.Z);
		var fire = new Campfire { Name = "Campfire", Position = pos };

		var model = BonfireScene.Instantiate();
		VertexColors.Enable(model);
		if (model.FindChild("AnimationPlayer", true, false) is AnimationPlayer ap
			&& ap.HasAnimation("tick"))
		{
			ap.GetAnimation("tick").LoopMode = Animation.LoopModeEnum.Linear;
			ap.Play("tick");
		}
		fire.AddChild(model);
		fire.AddChild(new CollisionShape3D
		{
			Shape = new CylinderShape3D { Height = 0.6f, Radius = 0.55f },
			Position = new Vector3(0f, 0.3f, 0f),
		});
		fire.AddChild(new OmniLight3D
		{
			LightColor = new Color(1f, 0.55f, 0.22f),
			LightEnergy = 2.4f,
			OmniRange = 12f,
			ShadowEnabled = true,
			Position = new Vector3(0f, 1f, 0f),
		});

		AddChild(fire);
		GameManager.Instance.Say("Костёр готов. Ночью он согреет.");
		return fire;
	}
}
