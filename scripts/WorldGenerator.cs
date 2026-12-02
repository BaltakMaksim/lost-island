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
		if (_windables.Count == 0)
			return;

		_windTime += (float)delta;
		float gust = (Mathf.Sin(_windTime * 0.42f) * 0.5f + 0.5f) * 0.65f + 0.35f;
		float strength = WindStrength * gust;

		foreach (var (sway, phase, amp) in _windables)
		{
			float t = _windTime * 1.35f + phase;
			sway.RotationDegrees = new Vector3(
				Mathf.Sin(t) * amp * strength,
				0f,
				Mathf.Cos(t * 0.83f) * amp * strength);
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
		// that fog cannot turn into a copy of the sky.
		AddChild(new MeshInstance3D
		{
			Name = "WaterVisual",
			Mesh = new PlaneMesh { Size = new Vector2(1600f, 1600f) },
			MaterialOverride = BuildWaterMaterial(),
			Position = new Vector3(0f, -0.06f, 0f),
		});

		// Near field gets the shader: swells, glitter bands, a shallow shelf.
		AddChild(new MeshInstance3D
		{
			Name = "WaterNear",
			Mesh = new PlaneMesh
			{
				Size = new Vector2(360f, 360f),
				SubdivideWidth = 120,
				SubdivideDepth = 120,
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
	private Material BuildWaterMaterial()
	{
		var shader = GD.Load<Shader>("res://shaders/water.gdshader");
		if (shader == null)
			return WaterMat;

		var mat = new ShaderMaterial { Shader = shader };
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

	public Campfire SpawnCampfire(Vector3 pos)
	{
		pos.Y = SampleHeight(pos.X, pos.Z);
		var fire = new Campfire { Name = "Campfire", Position = pos };

		AddMesh(fire, new CylinderMesh { Height = 0.3f, TopRadius = 0.45f, BottomRadius = 0.5f },
			TrunkMat, new Vector3(0f, 0.15f, 0f));
		AddMesh(fire, new BoxMesh { Size = new Vector3(0.32f, 0.6f, 0.32f) },
			new StandardMaterial3D
			{
				AlbedoColor = new Color(1f, 0.45f, 0.1f),
				EmissionEnabled = true,
				Emission = new Color(1f, 0.45f, 0.08f) * 3f,
			},
			new Vector3(0f, 0.55f, 0f));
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
