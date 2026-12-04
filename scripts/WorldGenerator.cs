using Godot;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace LostIsland;

/// <summary>
/// Procedural archipelago in Firewatch style: flat color bands on the terrain,
/// dark conifer silhouettes, real islands where the old painted ridges were.
/// The height field itself lives in <see cref="Archipelago"/>; this node turns
/// it into meshes, collisions, sea, caves, weather and everything that grows.
/// </summary>
public partial class WorldGenerator : Node3D
{
	public static WorldGenerator Instance { get; private set; } = null!;

	/// <summary>Примерный центр архипелага — для моря, облаков и неба.</summary>
	private static readonly Vector2 WorldCenter = new(150f, 1650f);

	private Archipelago _arch = null!;

	// Kit vegetation from Polyfork "Nature & Forest" (CC BY 4.0). The models
	// share one palette and one scale and carry their colour in vertex colours,
	// so they read the same way as the flat-shaded terrain. Each entry gives
	// the wanted height in metres; the instance is scaled to match.
	private static readonly (string Path, float Height)[] TreeModels =
	{
		("res://models/tree/meshy_Maple.glb", 5.4f),
		("res://models/tree/meshyBirchTree.glb", 4.6f),
		("res://models/tree/meshyFir_Tree.glb", 4.8f),
	};
	// Ягодный куст пришёл из meshy с собственной текстурой и ягодами на ветках,
	// поэтому дополнительные ягоды из кода к нему не лепим.
	private const string BushModelPath = "res://models/berries/meshy_bluberries.glb";
	private const float BushHeight = 0.85f;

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

	// Обычные камни — только мелкие: они берутся с одного удара и должны читаться
	// как то, что поднимешь с земли.
	private static readonly (string Path, float Height)[] RockModels =
	{
		("res://models/kit/small-rock-db33a7.glb", 0.34f),
	};
	// Валуны — meshy-модель с текстурой, вдвое крупнее человека, валяется там,
	// где трава не растёт: на песке и на каменистой шапке острова.
	private const string BoulderModelPath = "res://models/kit/meshyRoks.glb";
	private const float BoulderHeight = 2.6f;

	private readonly List<(PackedScene Scene, float Height)> _treeScenes = new();
	private readonly List<(PackedScene Scene, float Height)> _rockScenes = new();
	private PackedScene? _bushScene;
	private PackedScene? _boulderScene;

	// Meadow grass is instanced geometry rather than nodes: a few thousand tufts
	// would otherwise be a few thousand scene entries, and their wind is a shader
	// term instead of a per-frame rotation.
	private const string GrassShaderPath = "res://shaders/grass.gdshader";
	private readonly List<ShaderMaterial> _grassMats = new();

	// Cloud banks carry their own slow drift; WindStrength only pushes it faster.
	private readonly List<(Node3D Bank, float Speed)> _clouds = new();
	private const float CloudWrap = 2600f;

	private FastNoiseLite _noise = null!;

	/// <summary>0 = dead calm, 1 = the usual breeze. Campfires and HUD ignore it.</summary>
	public float WindStrength { get; set; } = 1f;

	private float _windTime;
	private readonly List<(Node3D Sway, float Phase, float Amp)> _windables = new();
	private readonly List<ShaderMaterial> _waterMats = new();
	private MeshInstance3D? _waterNear;
	private Node3D? _playerNode;

	// ---- Firewatch palette (flat, saturated, warm over cool) ----
	private static readonly Color DeepWaterFloor = new Color(0.10f, 0.22f, 0.30f);
	private static readonly Color Sand = new Color(0.91f, 0.66f, 0.44f);
	private static readonly Color Grass = new Color(0.29f, 0.51f, 0.35f);
	private static readonly Color GrassWarm = new Color(0.48f, 0.55f, 0.30f);
	// Скалы тёплые и тёмные. Сине-серый камень при полуденном солнце и
	// ambient-подсветке неба (0.26,0.52,0.83) после Filmic-тонамаппинга
	// выглядел белёсым: склон 45-90 м читался как заснеженный. Тёплый камень
	// отличается от холодного снега тоном, а не только яркостью.
	private static readonly Color Rock = new Color(0.20f, 0.16f, 0.14f);
	private static readonly Color Peak = new Color(0.27f, 0.23f, 0.21f);
	private static readonly Color Snow = new Color(0.93f, 0.95f, 1f);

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

		_arch = new Archipelago();

		BuildTerrain();
		BuildWater();
		CaveSystem.Build(this, _arch);
		BuildClouds();

		foreach (var c in _arch.Caves)
		{
			if (c.Path.Count == 0)
				continue;
			var f = c.Path[0];
			var l = c.Path[^1];
			GD.Print($"CAVE {c.Name} n={c.Path.Count} in=({f.X:F0},{f.Y:F0},{f.Z:F0}) out=({l.X:F0},{l.Y:F0},{l.Z:F0}) open={c.OpenEnd}");
			// Съёмочные точки внутри туннеля (для QA-скриншотов): камера в глубине
			// (шаг ~9 м от входа), взгляд дальше по туннелю (~30 м).
			if (System.Array.IndexOf(OS.GetCmdlineUserArgs(), "--debug-caves") >= 0)
			{
				var camP = c.Path[Mathf.Min(3, c.Path.Count - 2)];
				var lookP = c.Path[Mathf.Min(10, c.Path.Count - 1)];
				GD.Print($"CAVESHOT {c.Name} cam=({camP.X:F1},{camP.Y + 1.5f:F1},{camP.Z:F1}) look=({lookP.X:F1},{lookP.Y + 1.4f:F1},{lookP.Z:F1})");
			}
		}
		if (_arch.HasHelicopterPad)
			GD.Print($"HELPAD {_arch.HelicopterPad} yaw={_arch.HelicopterYaw:F2}");

		var placed = new List<Vector3>();
		// Ничего не сажаем у входов в пещеры и на вертолётной площадке.
		foreach (var cave in _arch.Caves)
			for (int i = 0; i < cave.Path.Count; i += 4)
				placed.Add(cave.Path[i]);
		if (_arch.HasHelicopterPad)
			for (int i = 0; i < 8; i++)
			{
				float a = i * Mathf.Tau / 8f;
				placed.Add(_arch.HelicopterPad + new Vector3(Mathf.Cos(a) * 14f, 0f, Mathf.Sin(a) * 14f));
			}

		var rng = new RandomNumberGenerator { Seed = 19861201 };
		ScatterIslandLife(rng, placed);

		if (_arch.HasHelicopterPad)
			SpawnHelicopter();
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
			if (p.X - WorldCenter.X > CloudWrap) p.X = WorldCenter.X - CloudWrap;
			bank.Position = p;
		}

		// The wave sheet rides with the player, so swells stay near where they are
		// seen; the glitter lane is recentred on them too.
		_playerNode ??= GetNodeOrNull<Node3D>("/root/Main/Player");
		if (_playerNode != null)
		{
			var pp = _playerNode.GlobalPosition;
			if (_waterNear != null)
				_waterNear.Position = new Vector3(pp.X, 0f, pp.Z);
			foreach (var m in _waterMats)
				m.SetShaderParameter("sea_center", new Vector2(pp.X, pp.Z));
		}
	}

	/// <summary>World height at any point — the one source of truth for gameplay.</summary>
	public float SampleHeight(float x, float z) => _arch.Height(x, z);

	/// <summary>Правда, если в точке вода или очень близко к берегу (до 4 м).
	/// Используется для крафта плота — ставим только у воды.</summary>
	public bool IsNearWater(Vector3 pos)
	{
		float h = _arch.Height(pos.X, pos.Z);
		if (h <= 0.05f) return true;
		for (float r = 1f; r <= 4f; r += 0.5f)
		{
			for (int i = 0; i < 8; i++)
			{
				float a = i * Mathf.Pi / 4f;
				if (_arch.Height(pos.X + Mathf.Cos(a) * r, pos.Z + Mathf.Sin(a) * r) <= 0.05f)
					return true;
			}
		}
		return false;
	}

	// ------------------------------------------------------------- террейн

	private void BuildTerrain()
	{
		foreach (var isl in _arch.Islands)
		{
			bool medium = isl.Radius > 200f;
			BuildIslandMesh(isl, isl.Big ? 6f : medium ? 3f : 1.6f);
			BuildIslandCollision(isl, isl.Big ? 3f : medium ? 2f : 1f);
		}
	}

	private float[] SampleGrid(Archipelago.IslandDef isl, int n, float step)
	{
		float ext = isl.Extent;
		var heights = new float[n * n];
		Parallel.For(0, n, z =>
		{
			float wz = isl.Center.Y - ext + z * step;
			int row = z * n;
			for (int x = 0; x < n; x++)
				heights[row + x] = _arch.Height(isl.Center.X - ext + x * step, wz);
		});
		return heights;
	}

	private void BuildIslandMesh(Archipelago.IslandDef isl, float step)
	{
		float ext = isl.Extent;
		int n = (int)(2f * ext / step) + 1;
		var heights = SampleGrid(isl, n, step);

		var st = new SurfaceTool();
		st.Begin(Mesh.PrimitiveType.Triangles);
		st.SetMaterial(TerrainMat);
		float k = ReliefScale(isl);
		for (int z = 0; z < n; z++)
		{
			float wz = isl.Center.Y - ext + z * step;
			for (int x = 0; x < n; x++)
			{
				float wx = isl.Center.X - ext + x * step;
				float h = heights[z * n + x];
				st.SetColor(TerrainColor(k, h, wx, wz));
				st.AddVertex(new Vector3(wx, h, wz));
			}
		}

		// Углы сетки за кругом дна — открытая вода, где и так стоит непрозрачное
		// фоновое море; рисовать там дно не нужно.
		float holeR = ext * 0.97f;
		for (int z = 0; z < n - 1; z++)
		{
			for (int x = 0; x < n - 1; x++)
			{
				if (CellBeyondSeaFloor(isl, ext, step, holeR, x, z))
					continue;
				int i0 = z * n + x;
				st.AddIndex(i0);
				st.AddIndex(i0 + 1);
				st.AddIndex(i0 + n);
				st.AddIndex(i0 + 1);
				st.AddIndex(i0 + n + 1);
				st.AddIndex(i0 + n);
			}
		}

		st.GenerateNormals();
		AddChild(new MeshInstance3D { Name = $"Terrain_{isl.Name}", Mesh = st.Commit() });
	}

	private static bool CellBeyondSeaFloor(Archipelago.IslandDef isl, float ext,
		float step, float holeR, int x, int z)
	{
		float min = float.MaxValue;
		for (int dz = 0; dz <= 1; dz++)
		{
			for (int dx = 0; dx <= 1; dx++)
			{
				float wx = isl.Center.X - ext + (x + dx) * step;
				float wz = isl.Center.Y - ext + (z + dz) * step;
				float d = new Vector2(wx - isl.Center.X, wz - isl.Center.Y).Length();
				if (d < min) min = d;
			}
		}
		return min > holeR;
	}

	private void BuildIslandCollision(Archipelago.IslandDef isl, float step)
	{
		float ext = isl.Extent;
		int n = (int)(2f * ext / step) + 1;
		var heights = SampleGrid(isl, n, step);

		var body = new StaticBody3D { Name = $"Ground_{isl.Name}" };
		// HeightMapShape3D keeps a fixed 1 m cell, so the shape node is scaled by
		// the wanted cell size; Y stays 1 because the heights are absolute.
		// The shape is CENTERED on the node, so the node goes to the grid center.
		body.Position = new Vector3(isl.Center.X - ext + (n - 1) * step * 0.5f, 0f,
			isl.Center.Y - ext + (n - 1) * step * 0.5f);
		var hm = new HeightMapShape3D { MapWidth = n, MapDepth = n };
		hm.MapData = heights;
		body.AddChild(new CollisionShape3D { Shape = hm, Scale = new Vector3(step, 1f, step) });
		AddChild(body);

		// У входов пещер овраг уже, чем шаг сетки крупных островов, — кладём
		// поверх точную подложку, чтобы в пещеру можно было войти пешком.
		if (step <= 1f)
			return;
		foreach (var cave in _arch.Caves)
		{
			if (!TouchesIsland(cave, isl))
				continue;
			BuildEntrancePatch(cave);
			if (cave.OpenEnd)
				BuildEntrancePatch(cave, fromEnd: true);
		}
	}

	private static bool TouchesIsland(Archipelago.CaveDef cave, Archipelago.IslandDef isl)
	{
		if (cave.Path.Count == 0)
			return false;
		var p = cave.Path[0];
		return new Vector2(p.X - isl.Center.X, p.Z - isl.Center.Y).Length() < isl.Extent;
	}

	private void BuildEntrancePatch(Archipelago.CaveDef cave, bool fromEnd = false)
	{
		const float half = 26f;
		const float step = 0.75f;
		int n = (int)(2f * half / step) + 1;
		var anchor = fromEnd ? cave.Path[^1] : cave.Path[0];
		float minX = anchor.X - half, minZ = anchor.Z - half;

		var heights = new float[n * n];
		Parallel.For(0, n, z =>
		{
			int row = z * n;
			for (int x = 0; x < n; x++)
				heights[row + x] = _arch.Height(minX + x * step, minZ + z * step) + 0.04f;
		});

		var body = new StaticBody3D { Name = $"GroundMouth_{cave.Name}{(fromEnd ? "Out" : "")}" };
		// Shape centered on the node: the node sits in the middle of the patch.
		body.Position = new Vector3(minX + (n - 1) * step * 0.5f, 0f, minZ + (n - 1) * step * 0.5f);
		var hm = new HeightMapShape3D { MapWidth = n, MapDepth = n };
		hm.MapData = heights;
		body.AddChild(new CollisionShape3D { Shape = hm, Scale = new Vector3(step, 1f, step) });
		AddChild(body);
	}

	/// <summary>
	/// Насколько «толстая» у острова толща рельефа: на стартовом острове
	/// цветовые полосы остаются там, где были, а большой остров получает
	/// те же полосы, растянутые до гор.
	/// </summary>
	private static float ReliefScale(Archipelago.IslandDef isl)
	{
		if (isl.Big)
			return 8f;
		float k = (isl.Base + isl.Amp * 0.9f + isl.Peak) / 5.4f;
		if (k is > 0.85f and < 1.15f)
			return 1f;
		return Mathf.Clamp(k, 0.55f, 6f);
	}

	/// <summary>Flat bands instead of smooth blends: the posterized Firewatch look.</summary>
	private Color TerrainColor(float k, float h, float x, float z)
	{
		float v = 0.94f + 0.12f * (_noise.GetNoise2D(x * 3f, z * 3f) * 0.5f + 0.5f);
		Color c;

		if (h < -0.1f)
			c = DeepWaterFloor;
		else if (h < 0.35f * k)
			c = Sand;
		else if (h < 0.55f * k)
			c = Sand.Lerp(Grass, (h - 0.35f * k) / (0.2f * k)); // one narrow blend band
		else if (h < 2.4f * k)
			c = Grass;
		else if (h < 2.7f * k)
			c = Grass.Lerp(GrassWarm, (h - 2.4f * k) / (0.3f * k));
		else if (h < 4.0f * k)
			c = GrassWarm;
		else if (h < 4.4f * k)
			c = GrassWarm.Lerp(Rock, (h - 4.0f * k) / (0.4f * k));
		else if (h < 8.0f * k)
			c = Rock;
		else if (h < 12.0f * k)
			// Каменный склон горы: на большом острове (k=8) это 64-96 м.
			// Лёгкое высветление кверху, но тёмный камень держится до ~100 м.
			c = Rock.Lerp(Peak, (h - 8.0f * k) / (4.0f * k));
		else if (h < 17.0f * k)
			c = Peak;
		else if (h < 18.4f * k)
			// Снег только на вершине: у большого острова (k=8) снежная шапка
			// начинается с ~147 м при пике 172 м, плато вертолёта (165 м) в снегу.
			c = Peak.Lerp(Snow, (h - 17.0f * k) / (1.4f * k));
		else
			c = Snow;

		return c * v;
	}

	// ----------------------------------------------------------------- вода

	private void BuildWater()
	{
		// Фон моря закрывает весь архипелаг; над дном у островов шейдер делает
		// дыры, чтобы полупрозрачная ближняя вода показывала береговой шельф.
		AddChild(new MeshInstance3D
		{
			Name = "WaterVisual",
			Mesh = new PlaneMesh { Size = new Vector2(12000f, 12000f) },
			MaterialOverride = BuildWaterMaterial(cutHoles: true),
			Position = new Vector3(WorldCenter.X, -0.06f, WorldCenter.Y),
		});

		// Ближнее поле получает шейдер: волнение, блёстки, отмель. Лист едет за
		// игроком, поэтому волны есть и у плотика посреди океана.
		_waterNear = new MeshInstance3D
		{
			Name = "WaterNear",
			Mesh = new PlaneMesh
			{
				Size = new Vector2(420f, 420f),
				SubdivideWidth = 210,
				SubdivideDepth = 210,
			},
			MaterialOverride = BuildWaterMaterial(cutHoles: false),
		};
		AddChild(_waterNear);

		var body = new WaterSource { Name = "Water" };
		body.AddChild(new CollisionShape3D { Shape = new WorldBoundaryShape3D() });
		AddChild(body);

		BuildSeaFloor();
		BuildRiverWater();
	}

	/// <summary>Рельефное дно океана под всей картой: барханы песка на 2.6-4.4 м.
	/// <summary>Дно океана под всей картой: естественный профиль от песчаной
	/// отмели у берега до абиссали -200 м. Под самим островом дно лежит глубже
	/// его шельфа, поэтому не протыкает острова; у дна есть коллизия — пловец
	/// встаёт на песок и не уходит в пустоту.</summary>
	private void BuildSeaFloor()
	{
		const int n = 289;
		const float step = 32f;
		float half = (n - 1) * step * 0.5f;
		var heights = new float[n * n];

		var st = new SurfaceTool();
		st.Begin(Mesh.PrimitiveType.Triangles);
		st.SetMaterial(TerrainMat);
		// Песок мелководья → тёмная abyssal равнина: цвет читаёт глубину.
		var sand = new Color(0.45f, 0.55f, 0.42f);
		var shelf = new Color(0.16f, 0.30f, 0.33f);
		var abyss = new Color(0.03f, 0.08f, 0.14f);
		for (int z = 0; z < n; z++)
		{
			float wz = WorldCenter.Y - half + z * step;
			for (int x = 0; x < n; x++)
			{
				float wx = WorldCenter.X - half + x * step;
				float h = SeaFloorHeight(wx, wz);
				heights[z * n + x] = h;
				float t = Mathf.Clamp((-h - 3f) / 160f, 0f, 1f);
				st.SetColor(t < 0.35f
					? sand.Lerp(shelf, t / 0.35f)
					: shelf.Lerp(abyss, (t - 0.35f) / 0.65f));
				st.AddVertex(new Vector3(wx, h, wz));
			}
		}
		for (int z = 0; z < n - 1; z++)
			for (int x = 0; x < n - 1; x++)
			{
				int i0 = z * n + x;
				st.AddIndex(i0); st.AddIndex(i0 + 1); st.AddIndex(i0 + n);
				st.AddIndex(i0 + 1); st.AddIndex(i0 + n + 1); st.AddIndex(i0 + n);
			}
		st.GenerateNormals();
		AddChild(new MeshInstance3D
		{
			Name = "SeaFloor",
			Mesh = st.Commit(),
		});

		var floor = new StaticBody3D { Name = "SeaFloorCollision" };
		// HeightMap центрирован на узле: узел ставим в центр сетки.
		floor.Position = new Vector3(WorldCenter.X, 0f, WorldCenter.Y);
		var hm = new HeightMapShape3D { MapWidth = n, MapDepth = n };
		hm.MapData = heights;
		floor.AddChild(new CollisionShape3D { Shape = hm, Scale = new Vector3(step, 1f, step) });
		AddChild(floor);
	}

	/// <summary>Дно океана берёт тот же профиль, что и шельф островов, поэтому
	/// между ними нет шва: у берега песок, к горизонту абиссаль -200 м.</summary>
	private float SeaFloorHeight(float x, float z) => _arch.OceanFloor(x, z);

	/// <summary>Точка внутри квадрата-ограждения какого-нибудь острова
	/// (там дно строит сам остров — его шельф, а не общее дно океана).</summary>
	private bool InsideIslandExtent(float x, float z)
	{
		foreach (var isl in _arch.Islands)
			if (Mathf.Abs(x - isl.Center.X) <= isl.Extent && Mathf.Abs(z - isl.Center.Y) <= isl.Extent)
				return true;
		return false;
	}

	/// <summary>Ленты воды по руслам рек: там, где дно ниже уровня моря.</summary>
	private void BuildRiverWater()
	{
		for (int ri = 0; ri < _arch.Rivers.Count; ri++)
		{
			var river = _arch.Rivers[ri];
			var st = new SurfaceTool();
			st.Begin(Mesh.PrimitiveType.Triangles);
			int n = river.Pts.Count;
			int verts = 0;
			for (int i = 0; i + 1 < n; i++)
			{
				if (!Archipelago.RiverHasWater(river.Bed[i]) || !Archipelago.RiverHasWater(river.Bed[i + 1]))
					continue;
				var a = river.Pts[i];
				var b = river.Pts[i + 1];
				var ab = b - a;
				if (ab.LengthSquared() < 0.0001f)
					continue;
				var perp = new Vector2(-ab.Y, ab.X).Normalized();
				float wa = river.HalfW[i] * 0.72f, wb = river.HalfW[i + 1] * 0.72f;
				const float y = 0.24f;

				var a0 = new Vector3(a.X - perp.X * wa, y, a.Y - perp.Y * wa);
				var a1 = new Vector3(a.X + perp.X * wa, y, a.Y + perp.Y * wa);
				var b0 = new Vector3(b.X - perp.X * wb, y, b.Y - perp.Y * wb);
				var b1 = new Vector3(b.X + perp.X * wb, y, b.Y + perp.Y * wb);
				st.AddVertex(a0); st.AddVertex(b0); st.AddVertex(b1);
				st.AddVertex(a0); st.AddVertex(b1); st.AddVertex(a1);
				verts += 6;
			}
			if (verts == 0)
				continue;
			st.GenerateNormals();
			AddChild(new MeshInstance3D
			{
				Name = $"RiverWater_{ri}",
				Mesh = st.Commit(),
				MaterialOverride = BuildWaterMaterial(cutHoles: false, river: true),
			});
		}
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
	private Material BuildWaterMaterial(bool cutHoles, bool river = false)
	{
		var shader = GD.Load<Shader>("res://shaders/water.gdshader");
		if (shader == null)
			return WaterMat;

		var mat = new ShaderMaterial { Shader = shader };
		var shores = new Godot.Collections.Array<Vector4>();
		var holes = new Godot.Collections.Array<Vector4>();
		foreach (var (shore, hole) in _arch.WaterIslands())
		{
			shores.Add(shore);
			holes.Add(hole);
		}
		mat.SetShaderParameter("isl_shore", shores);
		mat.SetShaderParameter("isl_hole", holes);
		mat.SetShaderParameter("island_count", _arch.Islands.Count);
		mat.SetShaderParameter("make_holes", cutHoles ? 1f : 0f);
		mat.SetShaderParameter("sea_center", new Vector2(WorldCenter.X, WorldCenter.Y));
		if (river)
			mat.SetShaderParameter("force_shallow", 1f);
		_waterMats.Add(mat);
		return mat;
	}

	// ------------------------------------------------------------- облака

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

		for (int c = 0; c < 30; c++)
		{
			var bank = new Node3D { Name = $"Cloud{c}" };
			float y = rng.RandfRange(56f, 115f);
			float a = rng.Randf() * Mathf.Tau;
			float dist = rng.RandfRange(200f, 2300f);
			bank.Position = new Vector3(WorldCenter.X + Mathf.Cos(a) * dist, y,
				WorldCenter.Y + Mathf.Sin(a) * dist);

			int puffs = (int)rng.RandfRange(4f, 9f);
			float span = rng.RandfRange(22f, 52f);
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

	// ------------------------------------------------------- растительность

	/// <summary>
	/// Сколько чего ставим на каждый остров — по площади и по характеру:
	/// на скалах больше валунов, на зелёных холмах больше травы и деревьев.
	/// Индексы совпадают с _arch.Islands.
	/// </summary>
	private void ScatterIslandLife(RandomNumberGenerator rng, List<Vector3> placed)
	{
		int[] trees = { 70, 45, 55, 260, 250, 380, 700 };
		int[] bushes = { 30, 14, 22, 90, 90, 130, 220 };
		int[] boulders = { 16, 34, 12, 70, 70, 45, 120 };
		int[] beachStones = { 55, 45, 60, 90, 90, 95, 160 };
		int[] meadowStones = { 22, 18, 20, 60, 60, 80, 130 };
		// Бюджет примитивов позволяет ~25 млн в кадре (замер: 12.5 млн -> 88 fps),
		// поэтому травы вдвое больше против прошлого прогона: только так куртины
		// сливаются в сплошные поля, а не остаются «островами» в песке.
		int[] grass1 = { 56000, 32000, 36000, 56000, 52000, 74000, 72000 };

		var shader = GD.Load<Shader>(GrassShaderPath);
		var meadow = shader != null ? LoadKitMeshes(MeadowModels) : new List<(Mesh, float, float, float, float)>();
		var reeds = shader != null ? LoadKitMeshes(ReedModels) : new List<(Mesh, float, float, float, float)>();
		if (shader == null)
			GD.PushWarning($"Grass shader '{GrassShaderPath}' not found, skipping meadow grass.");
		if (meadow.Count == 0 && shader != null)
			GD.PushWarning("No kit meadow models found, skipping meadow grass.");

		for (int i = 0; i < _arch.Islands.Count; i++)
		{
			var isl = _arch.Islands[i];
			float k = ReliefScale(isl);

			TryPlace(rng, placed, isl, ResourceType.Tree, trees[i], 2.8f, 0.55f * k, Mathf.Min(4.0f * k, 60f));
			TryPlace(rng, placed, isl, ResourceType.Bush, bushes[i], 2.0f, 0.5f * k, 3.2f * k);
			SpawnBoulders(rng, placed, isl, boulders[i], k);
			SpawnPebbles(rng, placed, isl, beachStones[i], meadowStones[i], k);

			if (shader == null)
				continue;
			if (meadow.Count > 0)
			{
				Scatter(rng, shader, meadow, isl, 0.60f * k, 2.4f * k, grass1[i], new Vector3(1f, 1f, 1f), 0.8f, 1.25f, 2.7f);
				Scatter(rng, shader, meadow, isl, 2.4f * k, 3.3f * k, grass1[i] * 45 / 100, new Vector3(1.06f, 1f, 0.88f), 0.75f, 1.2f, 2.3f);
				Scatter(rng, shader, meadow, isl, 3.3f * k, 4.2f * k, grass1[i] * 20 / 100, new Vector3(1.14f, 1.02f, 0.76f), 0.7f, 1.15f, 2.0f);
			}
			if (reeds.Count > 0)
				Scatter(rng, shader, reeds, isl, 0.05f * k, 0.62f * k, 2500 + i * 400, new Vector3(1f, 1f, 1f), 0.8f, 1.3f, 2.2f);

			// Валунчики на морском дне кольцом вокруг острова: под водой пловец
			// видит знакомые камни, а не пустой песок.
			ScatterSeaStones(rng, isl, 600 + i * 120);
		}
	}

	/// <summary>Рассыпает kit-валуны по дну вокруг острова (полоса от берега
	/// до ~1.3 радиуса). Один MultiMesh на вариант модели, без коллизий.</summary>
	private void ScatterSeaStones(RandomNumberGenerator rng, Archipelago.IslandDef isl, int count)
	{
		if (_rockScenes.Count == 0)
			return;

		var perVariant = new List<Transform3D>[_rockScenes.Count];
		for (int v = 0; v < perVariant.Length; v++) perVariant[v] = new List<Transform3D>();

		// Посадочный масштаб каждого kit-варианта: узел с моделью может быть масштабирован.
		var nodeScale = new float[_rockScenes.Count];
		for (int v = 0; v < _rockScenes.Count; v++)
		{
			nodeScale[v] = 1f;
			var inst0 = _rockScenes[v].Scene.Instantiate<Node3D>();
			foreach (var child in inst0.FindChildren("*", "MeshInstance3D", true, false))
			{
				if (child is not MeshInstance3D { Mesh: not null } mi) continue;
				nodeScale[v] = Mathf.Max(0.01f, mi.Transform.Basis.X.Length());
				break;
			}
			inst0.Free();
		}

		int placed = 0, guard = 0;
		while (placed < count && guard++ < count * 40)
		{
			var p = RandomPointOnIsland(rng, isl, rng.RandfRange(0.92f, 1.3f));
			// Дно под точкой: на шельфе острова — его собственный песок,
			// в открытом океане — барханы общего дна.
			float y = InsideIslandExtent(p.X, p.Y) ? SampleHeight(p.X, p.Y) : SeaFloorHeight(p.X, p.Y);
			// Камни нужны на освещённом мелководье, а не на абиссали в 200 м.
			if (y > -0.8f || y < -70f)
				continue;
			int v = (int)(rng.Randf() * _rockScenes.Count) % _rockScenes.Count;
			float s = rng.RandfRange(0.7f, 2.2f) * nodeScale[v];
			var basis = Basis.FromEuler(new Vector3(
					rng.RandfRange(-0.15f, 0.15f), rng.Randf() * Mathf.Tau, rng.RandfRange(-0.15f, 0.15f)))
				* Basis.FromScale(Vector3.One * s);
			perVariant[v].Add(new Transform3D(basis, new Vector3(p.X, y - 0.08f * s, p.Y)));
			placed++;
		}

		for (int v = 0; v < _rockScenes.Count; v++)
		{
			int n = perVariant[v].Count;
			if (n == 0) continue;

			var inst = _rockScenes[v].Scene.Instantiate<Node3D>();
			Mesh? mesh = null;
			foreach (var child in inst.FindChildren("*", "MeshInstance3D", true, false))
			{
				if (child is not MeshInstance3D { Mesh: not null } mi) continue;
				mesh = mi.Mesh;
				break;
			}
			inst.Free();
			if (mesh == null) continue;

			var mm = new MultiMesh
			{
				TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
				Mesh = mesh,
				InstanceCount = n,
			};
			for (int i = 0; i < n; i++)
				mm.SetInstanceTransform(i, perVariant[v][i]);

			float ext = isl.Extent * 1.35f;
			AddChild(new MultiMeshInstance3D
			{
				Name = $"SeaStones_{isl.Name}_{v}",
				Multimesh = mm,
				MaterialOverride = KitMat,
				CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
				CustomAabb = new Aabb(new Vector3(isl.Center.X - ext, -6f, isl.Center.Y - ext),
					new Vector3(ext * 2f, 8f, ext * 2f)),
			});
		}
	}

	/// <summary>
	/// One instanced patch: spots are thrown across a height band, handed to variants
	/// by weight, and each variant becomes a single MultiMesh. Its material is its own
	/// because the material carries that model's numbers: the wind shader bends a share
	/// of the blade, and a share is only meaningful against the height the mesh was
	/// authored at. Patches are per island, so a MultiMesh far away can be culled.
	/// </summary>
	private void Scatter(RandomNumberGenerator rng, Shader shader,
		List<(Mesh Mesh, float Height, float Weight, float LowY, float InvHeight)> variants,
		Archipelago.IslandDef isl, float low, float high, int count, Vector3 tint,
		float jitterLow = 0.7f, float jitterHigh = 1.4f, float clusterR = 0f)
	{
		float total = 0f;
		foreach (var v in variants) total += v.Weight;

		var perVariant = new List<Transform3D>[variants.Count];
		for (int v = 0; v < variants.Count; v++) perVariant[v] = new List<Transform3D>();

		int placed = 0, guard = 0;

		// Плотность: трава растёт густыми куртинами вокруг центров, а не
		// редким «дождём» на весь пояс. ~70 травинок на круг радиуса ~2.7 м
		// дают ~3 травинки на м² внутри куртины; центры ставятся так часто,
		// чтобы соседние куртины перекрывались и слиялись в сплошное поле.
		List<Vector3>? centers = null;
		if (clusterR > 0f)
		{
			int want = Mathf.Max(6, count / 70);
			centers = new List<Vector3>(want);
			for (int c = 0; c < want * 3 && centers.Count < want; c++)
			{
				var s = TryGrassSpot(rng, isl, low, high);
				if (s != null) centers.Add(s.Value);
			}
			if (centers.Count == 0) centers = null;
		}

		while (placed < count && guard++ < count * 30)
		{
			Vector3? spot;
			if (centers != null)
			{
				var c = centers[(int)(rng.Randf() * centers.Count) % centers.Count];
				float a = rng.Randf() * Mathf.Tau;
				float r = Mathf.Sqrt(rng.Randf()) * clusterR;
				var p = new Vector2(c.X + Mathf.Cos(a) * r, c.Z + Mathf.Sin(a) * r);
				float h = SampleHeight(p.X, p.Y);
				spot = h >= low - 0.8f && h <= high + 0.8f
					? new Vector3(p.X, h - 0.03f, p.Y) : null;
			}
			else spot = TryGrassSpot(rng, isl, low, high);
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

			float ext = isl.Extent;
			AddChild(new MultiMeshInstance3D
			{
				Name = $"{kind}_{isl.Name}_{(int)low}to{(int)high}_{v}",
				Multimesh = mm,
				MaterialOverride = mat,
				CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
				CustomAabb = new Aabb(new Vector3(isl.Center.X - ext, -1f, isl.Center.Y - ext),
					new Vector3(ext * 2f, 8f, ext * 2f)),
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
	/// Points are thrown inside the island's own ellipse, not around the world origin.
	/// </summary>
	private Vector3? TryGrassSpot(RandomNumberGenerator rng, Archipelago.IslandDef isl,
		float low, float high)
	{
		for (int attempt = 0; attempt < 20; attempt++)
		{
			var p = RandomPointOnIsland(rng, isl, 0.99f);
			float h = SampleHeight(p.X, p.Y);
			if (h >= low && h <= high)
				return new Vector3(p.X, h - 0.03f, p.Y);
		}
		return null;
	}

	private static Vector2 RandomPointOnIsland(RandomNumberGenerator rng,
		Archipelago.IslandDef isl, float reach)
	{
		float a = rng.Randf() * Mathf.Tau;
		float r = Mathf.Sqrt(rng.Randf()) * reach;
		var local = new Vector2(Mathf.Cos(a) * r * isl.Squash.X,
			Mathf.Sin(a) * r * isl.Squash.Y) * isl.Radius;
		return isl.Center + local.Rotated(isl.Rot);
	}

	private void TryPlace(RandomNumberGenerator rng, List<Vector3> placed,
		Archipelago.IslandDef isl, ResourceType type, int count,
		float minDist, float hMin, float hMax)
	{
		int guard = 0;
		for (int n = 0; n < count && guard++ < count * 90;)
		{
			var p = RandomPointOnIsland(rng, isl, 0.86f);
			var pos = new Vector3(p.X, 0f, p.Y);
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
	/// Валуны ставятся там, где трава не растёт: на песчаной кромке и на каменистой
	/// шапке. Вокруг каждого — несколько мелких камней, чтобы валун читался как
	/// отколовшийся от них гигант.
	/// </summary>
	private void SpawnBoulders(RandomNumberGenerator rng, List<Vector3> placed,
		Archipelago.IslandDef isl, int count, float k)
	{
		if (_boulderScene == null)
			return;

		int done = 0, guard = 0;
		while (done < count && guard++ < count * 90)
		{
			// Чередуем пояса: чётные — к пляжу, нечётные — к вершине.
			var p = RandomPointOnIsland(rng, isl, done % 2 == 0 ? 0.99f : 0.6f);
			var pos = new Vector3(p.X, 0f, p.Y);
			float h = SampleHeight(pos.X, pos.Z);
			bool bare = h < 0.5f * k || h > 4.0f * k;
			if (!bare || TooClose(placed, pos, 7f))
				continue;

			done++;
			placed.Add(pos);
			pos.Y = h;
			AddChild(BuildResource(ResourceType.Boulder, pos, rng));

			int pebbles = 3 + (int)(rng.Randi() % 3);
			for (int i = 0; i < pebbles; i++)
			{
				float pa = rng.Randf() * Mathf.Tau;
				float pr = rng.RandfRange(1.8f, 4.5f);
				var pp = new Vector3(pos.X + Mathf.Cos(pa) * pr, 0f, pos.Z + Mathf.Sin(pa) * pr);
				float ph = SampleHeight(pp.X, pp.Z);
				if (ph < -0.05f || TooClose(placed, pp, 1.5f))
					continue;
				placed.Add(pp);
				pp.Y = ph;
				AddChild(BuildResource(ResourceType.Stone, pp, rng));
			}
		}
	}

	/// <summary>
	/// Мелкие камни: пляжная полоса (их там много) и немного на лугу, чтобы кирку
	/// и топор можно было собрать, не доходя до валунов.
	/// </summary>
	private void SpawnPebbles(RandomNumberGenerator rng, List<Vector3> placed,
		Archipelago.IslandDef isl, int beachCount, int meadowCount, float k)
	{
		if (_rockScenes.Count == 0)
			return;

		int beach = 0, meadow = 0, guard = 0;
		while ((beach < beachCount || meadow < meadowCount) && guard++ < (beachCount + meadowCount) * 90)
		{
			bool toBeach = beach < beachCount;
			var p = RandomPointOnIsland(rng, isl, toBeach ? 0.99f : 0.74f);
			var pos = new Vector3(p.X, 0f, p.Y);
			float h = SampleHeight(pos.X, pos.Z);
			// Пляж — песок (h < 0.5·k), луг — трава (0.6·k..3.3·k).
			bool ok = toBeach ? h >= -0.05f && h < 0.5f * k : h >= 0.6f * k && h <= 3.3f * k;
			if (!ok || TooClose(placed, pos, 1.5f))
				continue;

			if (toBeach) beach++; else meadow++;
			placed.Add(pos);
			pos.Y = h;
			AddChild(BuildResource(ResourceType.Stone, pos, rng));
		}
	}

	// -------------------------------------------------------------- ресурсы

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

			case ResourceType.Boulder:
			{
				if (_boulderScene != null)
				{
					AddKitBoulder(node, s, rng);
					break;
				}

				// Запасной валун: угловатый box, если meshy-модель не загрузилась.
				var size = new Vector3(2.4f * s, 1.7f * s, 2.1f * s);
				AddMesh(node, new BoxMesh { Size = size }, StoneMat, new Vector3(0f, size.Y * 0.5f, 0f));
				node.AddChild(new CollisionShape3D
				{
					Shape = new BoxShape3D { Size = size },
					Position = new Vector3(0f, size.Y * 0.5f, 0f),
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

		_boulderScene = GD.Load<PackedScene>(BoulderModelPath);
		if (_boulderScene == null)
			GD.PushWarning($"Kit model '{BoulderModelPath}' not found, boulders will not spawn.");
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

		float h = height * jitter;
		node.AddChild(new CollisionShape3D
		{
			Shape = new CylinderShape3D { Height = h * 0.6f, Radius = 0.3f },
			Position = new Vector3(0f, h * 0.3f, 0f),
		});
	}

	/// <summary>
	/// Ягодный куст: meshy-модель уже приносит ягоды в текстуре, поэтому лишних
	/// шаров из кода не лепим — только крону на ветровом пивоте и коллайдер.
	/// </summary>
	private void AddKitBush(ResourceNode node, float jitter, RandomNumberGenerator rng)
	{
		float height = BushHeight * jitter;
		PlantKitModel(node, _bushScene!, height, rng, 4.5f);

		node.AddChild(new CollisionShape3D
		{
			Shape = new SphereShape3D { Radius = 0.55f * jitter },
			Position = new Vector3(0f, height * 0.5f, 0f),
		});
	}

	/// <summary>
	/// Валуны не качаются, поэтому модель висит прямо на теле. Коллайдер — тоже на
	/// теле, а не под моделью: Godot привязывает CollisionShape3D только к прямому
	/// родителю, иначе валун был бы невидим для луча взаимодействия.
	/// </summary>
	private void AddKitBoulder(ResourceNode node, float jitter, RandomNumberGenerator rng)
	{
		var (model, bounds) = InstantiateKit(_boulderScene!, BoulderHeight * jitter, rng);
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
			// Модель из набора идёт без материала и красится вершинными цветами,
			// поэтому ей подставляют KitMat. Meshy-деревья приходят со своей
			// текстурой: переопределять её плоской заливкой — обелить модель.
			if (child is MeshInstance3D m && !HasOwnTexture(m))
				m.MaterialOverride = KitMat;

		return (model, new Aabb(low, high - low));
	}

	/// <summary>Есть ли у модели собственный материал с текстурой (meshy-ассеты),
	/// который нельзя перекрасить вершинной палитрой.</summary>
	private static bool HasOwnTexture(MeshInstance3D m)
	{
		if (m.Mesh == null)
			return false;
		for (int i = 0; i < m.Mesh.GetSurfaceCount(); i++)
			if (m.Mesh.SurfaceGetMaterial(i) is StandardMaterial3D mat && mat.AlbedoTexture != null)
				return true;
		return false;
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

	// ------------------------------------------------------- постройки игрока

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

	/// <summary>
	/// Плот ставится только там, где рядом есть вода: ищем точку у берега перед
	/// игроком. Новый плот заменяет старый — заводить флотилию незачем.
	/// </summary>
	public bool SpawnRaft(Vector3 from, Vector3 facing)
	{
		facing.Y = 0f;
		if (facing.LengthSquared() < 0.001f)
			facing = Vector3.Forward;
		facing = facing.Normalized();
		float baseYaw = Mathf.Atan2(facing.X, facing.Z);

		for (float d = 2.5f; d <= 9f; d += 1.25f)
		{
			for (int a = 0; a < 12; a++)
			{
				float ang = baseYaw + (a - 6) * 0.35f * (a % 2 == 0 ? 1f : -1f);
				var p = from + new Vector3(Mathf.Sin(ang), 0f, Mathf.Cos(ang)) * d;
				if (SampleHeight(p.X, p.Z) > -0.15f)
					continue;

				_raft?.QueueFree();
				var raft = new Raft
				{
					Name = "Raft",
					Position = new Vector3(p.X, 0.28f, p.Z),
					// Продольная ось модели — локальный Z; разворачиваем плот «носом» к воде,
					// иначе он стартует боком, а доворачивается только на ходу.
					RotationDegrees = new Vector3(0f, Mathf.RadToDeg(baseYaw), 0f),
				};
				AddChild(raft);
				_raft = raft;
				GameManager.Instance.Say("Плот спущен на воду. Заходи и правь WASD.");
				return true;
			}
		}
		return false;
	}

	private Raft? _raft;

	private void SpawnHelicopter()
	{
		var heli = new Helicopter
		{
			Name = "Helicopter",
			Position = _arch.HelicopterPad,
			RotationDegrees = new Vector3(0f, Mathf.RadToDeg(_arch.HelicopterYaw), 0f),
		};
		AddChild(heli);
	}
}
