using Godot;
using System.Collections.Generic;

namespace LostIsland;

/// <summary>
/// Procedural island: heightmap terrain with vertex colors, sea,
/// scattered trees/stones/bushes. All geometry built in code.
/// </summary>
public partial class WorldGenerator : Node3D
{
	public static WorldGenerator Instance { get; private set; } = null!;

	public const float IslandRadius = 70f;
	private const float Size = 260f;
	private const int Res = 100;

	private FastNoiseLite _noise = null!;

	private static readonly StandardMaterial3D TerrainMat = new()
	{
		VertexColorUseAsAlbedo = true,
		Roughness = 0.95f,
	};
	private static readonly StandardMaterial3D TrunkMat = new()
	{
		AlbedoColor = new Color(0.35f, 0.24f, 0.15f),
		Roughness = 0.9f,
	};
	private static readonly StandardMaterial3D LeavesMat = new()
	{
		AlbedoColor = new Color(0.13f, 0.38f, 0.16f),
		Roughness = 0.8f,
	};
	private static readonly StandardMaterial3D StoneMat = new()
	{
		AlbedoColor = new Color(0.48f, 0.47f, 0.45f),
		Roughness = 0.9f,
	};
	private static readonly StandardMaterial3D BushMat = new()
	{
		AlbedoColor = new Color(0.16f, 0.42f, 0.22f),
		Roughness = 0.85f,
	};
	private static readonly StandardMaterial3D BerryMat = new()
	{
		AlbedoColor = new Color(0.55f, 0.1f, 0.3f),
	};
	private static readonly StandardMaterial3D WaterMat = new()
	{
		AlbedoColor = new Color(0.09f, 0.32f, 0.45f, 0.78f),
		Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
		Roughness = 0.1f,
		Metallic = 0.1f,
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

		BuildTerrain();
		BuildWater();

		var placed = new List<Vector3>();
		var rng = new RandomNumberGenerator { Seed = 19861201 };
		TryPlace(rng, placed, ResourceType.Tree, 70, 2.8f, 0.55f, 4.0f);
		TryPlace(rng, placed, ResourceType.Stone, 26, 2.4f, 0.5f, 4.5f);
		TryPlace(rng, placed, ResourceType.Bush, 30, 2.0f, 0.5f, 3.2f);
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

	private Color TerrainColor(float h, float x, float z)
	{
		float v = 0.92f + 0.16f * (_noise.GetNoise2D(x * 3f, z * 3f) * 0.5f + 0.5f);
		var sand = new Color(0.82f, 0.74f, 0.55f);
		var grass = new Color(0.25f, 0.45f, 0.22f);
		var rock = new Color(0.5f, 0.48f, 0.45f);

		Color c;
		if (h < -0.1f)
			c = new Color(0.12f, 0.22f, 0.28f); // ocean floor
		else if (h < 0.4f)
			c = sand;
		else if (h < 0.9f)
			c = sand.Lerp(grass, (h + 0.1f) / 1.0f);
		else if (h < 4.0f)
			c = grass;
		else
			c = grass.Lerp(rock, Mathf.Clamp((h - 4.0f) / 1.5f, 0f, 1f));

		return c * v;
	}

	private void BuildWater()
	{
		AddChild(new MeshInstance3D
		{
			Name = "WaterVisual",
			Mesh = new PlaneMesh { Size = new Vector2(1600f, 1600f) },
			MaterialOverride = WaterMat,
		});

		var body = new WaterSource { Name = "Water" };
		body.AddChild(new CollisionShape3D { Shape = new WorldBoundaryShape3D() });
		AddChild(body);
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

	private static ResourceNode BuildResource(ResourceType type, Vector3 pos, RandomNumberGenerator rng)
	{
		var node = new ResourceNode { Name = type.ToString(), Type = type, Position = pos };
		float s = rng.RandfRange(0.75f, 1.15f);

		switch (type)
		{
			case ResourceType.Tree:
			{
				float trunk = 2.3f * s;
				AddMesh(node, new CylinderMesh { Height = trunk, TopRadius = 0.16f * s, BottomRadius = 0.3f * s },
					TrunkMat, new Vector3(0f, trunk * 0.5f, 0f));
				AddMesh(node, new SphereMesh { Radius = 1.15f * s, Height = 1.7f * s },
					LeavesMat, new Vector3(0f, trunk + 0.55f * s, 0f));
				node.AddChild(new CollisionShape3D
				{
					Shape = new CylinderShape3D { Height = trunk, Radius = 0.35f },
					Position = new Vector3(0f, trunk * 0.5f, 0f),
				});
				break;
			}

			case ResourceType.Stone:
				AddMesh(node, new SphereMesh { Radius = 0.55f * s, Height = 0.7f * s },
					StoneMat, new Vector3(0f, 0.28f * s, 0f));
				node.AddChild(new CollisionShape3D
				{
					Shape = new SphereShape3D { Radius = 0.55f * s },
					Position = new Vector3(0f, 0.4f * s, 0f),
				});
				break;

			default:
				AddMesh(node, new SphereMesh { Radius = 0.62f * s, Height = 0.85f * s },
					BushMat, new Vector3(0f, 0.35f * s, 0f));
				AddMesh(node, new SphereMesh { Radius = 0.09f, Height = 0.16f },
					BerryMat, new Vector3(0.3f * s, 0.6f * s, 0.15f * s));
				AddMesh(node, new SphereMesh { Radius = 0.09f, Height = 0.16f },
					BerryMat, new Vector3(-0.25f * s, 0.55f * s, -0.2f * s));
				node.AddChild(new CollisionShape3D
				{
					Shape = new SphereShape3D { Radius = 0.65f * s },
					Position = new Vector3(0f, 0.4f * s, 0f),
				});
				break;
		}

		return node;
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
		AddMesh(fire, new SphereMesh { Radius = 0.22f, Height = 0.5f },
			new StandardMaterial3D
			{
				AlbedoColor = new Color(1f, 0.45f, 0.1f),
				EmissionEnabled = true,
				Emission = new Color(1f, 0.4f, 0.05f),
			},
			new Vector3(0f, 0.5f, 0f));
		fire.AddChild(new CollisionShape3D
		{
			Shape = new CylinderShape3D { Height = 0.6f, Radius = 0.55f },
			Position = new Vector3(0f, 0.3f, 0f),
		});
		fire.AddChild(new OmniLight3D
		{
			LightColor = new Color(1f, 0.6f, 0.25f),
			LightEnergy = 1.6f,
			OmniRange = 9f,
			Position = new Vector3(0f, 1f, 0f),
		});

		AddChild(fire);
		GameManager.Instance.Say("Костёр готов. Ночью он согреет.");
		return fire;
	}
}
