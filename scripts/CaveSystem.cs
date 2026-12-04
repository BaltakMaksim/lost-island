using Godot;
using System.Collections.Generic;

namespace LostIsland;

/// <summary>
/// Пещеры: по пути из Archipelago строится труба-туннель (пол, стены, свод)
/// со своей коллизией — внутри горы она полностью скрыта, наружу смотрят
/// только порталы входа и выхода. Навигация внутри держится на самой трубе,
/// поэтому террейн под ней не нужен. Внутри — сталактиты, валуны и
/// светящиеся кристаллы, чтобы длинный ход было ради чего идти.
/// </summary>
public static class CaveSystem
{
	private static readonly StandardMaterial3D RockMat = new()
	{
		VertexColorUseAsAlbedo = true,
		Roughness = 1f,
		CullMode = BaseMaterial3D.CullModeEnum.Disabled,
	};
	private static readonly StandardMaterial3D PropMat = new()
	{
		AlbedoColor = new Color(0.22f, 0.21f, 0.27f),
		Roughness = 1f,
	};

	// Камень портала: тон в цвет скал террейна (Rock), двусторонний — купол
	// видно и с улицы, и изнутри оврага.
	private static readonly StandardMaterial3D PortalMat = new()
	{
		AlbedoColor = new Color(0.21f, 0.17f, 0.15f),
		Roughness = 1f,
		CullMode = BaseMaterial3D.CullModeEnum.Disabled,
	};

	private static readonly (Color Albedo, Color Emissive)[] CrystalKinds =
	{
		(new Color(0.35f, 0.9f, 0.95f), new Color(0.12f, 0.75f, 0.85f)),
		(new Color(0.75f, 0.55f, 0.95f), new Color(0.5f, 0.25f, 0.85f)),
	};

	public static void Build(Node3D parent, Archipelago arch)
	{
		int idx = 0;
		foreach (var cave in arch.Caves)
		{
			if (cave.Path.Count < 6)
				continue;
			BuildOne(parent, cave, $"Cave_{cave.Name}_{idx}");
			idx++;
		}
	}

	private static void BuildOne(Node3D parent, Archipelago.CaveDef cave, string name)
	{
		var mesh = BuildTube(cave, out var faces);
		var root = new Node3D { Name = name };

		root.AddChild(new MeshInstance3D { Name = "Tube", Mesh = mesh });

		var body = new StaticBody3D { Name = "CaveBody" };
		body.AddChild(new CollisionShape3D
		{
			Shape = new ConcavePolygonShape3D { Data = faces },
		});
		root.AddChild(body);

		// Каменный портал на входе (и на выходе открытой пещеры): скрывает стык
		// трубы с рельефом там, где береговой склон ниже свода туннеля.
		AddPortal(root, cave, front: true);
		if (cave.OpenEnd)
			AddPortal(root, cave, front: false);

		Decorate(root, cave);
		parent.AddChild(root);
	}

	/// <summary>
	/// Купол-«шапка» над устьем: полусфера, утыкающаяся плоским срезом в устье
	/// по направлению хода. Низ среза уходит под пол, поэтому игрок видит
	/// каменную арку, а не висящий в воздухе торец трубы.
	/// </summary>
	private static void AddPortal(Node3D root, Archipelago.CaveDef cave, bool front)
	{
		var path = cave.Path;
		var anchor = front ? path[0] : path[^1];
		var along = front ? path[1] - path[0] : path[^1] - path[^2];
		along.Y = 0f;
		if (along.LengthSquared() < 0.001f)
			return;
		var outward = (front ? -along : along).Normalized();

		float r = cave.Width + cave.Height + 2.2f;
		var mesh = new SphereMesh
		{
			Radius = r,
			Height = r * 1.56f,
			IsHemisphere = true,
			RadialSegments = 16,
			Rings = 7,
		};

		// Купол стоит «макушкой» в гору: локальная +Y купола направлена прочь
		// от устья, срез смотрит наружу.
		var up = -outward;
		var right = Vector3.Up.Cross(up);
		if (right.LengthSquared() < 0.01f)
			right = Vector3.Right;
		right = right.Normalized();
		var fwd = up.Cross(right);
		var basis = new Basis(right, up, fwd);

		var center = anchor - outward * (r * 0.45f) + Vector3.Up * (r * 0.25f - 0.3f);
		var portal = new MeshInstance3D
		{
			Name = "Portal",
			Mesh = mesh,
			MaterialOverride = PortalMat,
			Transform = new Transform3D(basis, center),
		};
		root.AddChild(portal);
		// Коллизия не нужна: по оврагу игрока ведёт terrain, а внутрь горы
		// проводит труба со своим телом. Купол — только камень снаружи.
	}

	/// <summary>
	/// Труба строится кадрами вдоль пути: пол, две стены и арка. Обход
	/// периметра идёт слева направо, треугольники заведены так, что
	/// GenerateNormals даёт нормали внутрь хода — изнутри всё засвечено,
	/// а с улицы труба закрыта горами.
	/// </summary>
	private static ArrayMesh BuildTube(Archipelago.CaveDef cave, out Vector3[] faces)
	{
		var path = cave.Path;
		int n = path.Count;

		// Кадры: центр, направление, полуширина и высота стены.
		var frames = new (Vector3 C, Vector3 D, float W, float H)[n];
		for (int i = 0; i < n; i++)
		{
			Vector3 d = i + 1 < n ? path[i + 1] - path[i] : path[i] - path[i - 1];
			d.Y *= 0.35f; // направление почти горизонтально: сечение стоит на земле
			d = d.LengthSquared() > 0.0001f ? d.Normalized() : Vector3.Forward;

			float w = cave.Width * (1f + 0.13f * Mathf.Sin(i * 1.7f));
			float h = cave.Height * (1f + 0.10f * Mathf.Sin(i * 0.9f + 2f));
			if (cave.ChamberFrom >= 0f && cave.ChamberTo > cave.ChamberFrom)
			{
				float t = (float)i / (n - 1);
				if (t > cave.ChamberFrom && t < cave.ChamberTo)
				{
					float k = Mathf.Sin(Mathf.Pi * (t - cave.ChamberFrom)
						/ (cave.ChamberTo - cave.ChamberFrom));
					w *= 1f + 0.9f * k;
					h *= 1f + 0.75f * k;
				}
			}
			frames[i] = (path[i], d, w, h);
		}

		// Периметр сечения: пол-лево, стена-лево, четыре точки арки,
		// стена-право, пол-право.
		const int per = 8;

		var st = new SurfaceTool();
		st.Begin(Mesh.PrimitiveType.Triangles);
		st.SetMaterial(RockMat);
		// Каждый вызов AddVert — вершина треугольника; коллекция сразу
		// превращается в коллизию (у ArrayMesh нет GetTriangles).
		var tri = new List<Vector3>();

		Vector3[] prev = null!, cur = null!;
		for (int i = 0; i < n; i++)
		{
			var (c, d, w, h) = frames[i];
			var right = new Vector3(d.Z, 0f, -d.X);
			if (right.LengthSquared() < 0.0001f)
				right = Vector3.Right;
			right = right.Normalized();

			prev = cur;
			cur = new Vector3[per];
			cur[0] = c - right * w + Vector3.Up * 0.02f;
			cur[1] = c - right * w + Vector3.Up * h;
			for (int a = 1; a <= 4; a++)
			{
				float ang = Mathf.Pi * (1f - a * 0.2f); // 180° → 0°
				cur[1 + a] = c + Vector3.Up * (h + w * Mathf.Sin(ang))
					+ right * (w * Mathf.Cos(ang));
			}
			cur[6] = c + right * w + Vector3.Up * h;
			cur[7] = c + right * w + Vector3.Up * 0.02f;

			if (prev == null)
				continue;

			// Полоса между кольцами i-1 и i. Обход периметра слева направо,
			// треугольники заведены так, что нормали смотрят внутрь хода.
			for (int k = 0; k < per; k++)
			{
				int k2 = (k + 1) % per;
				AddVert(st, tri, i, prev[k2]);
				AddVert(st, tri, i, cur[k2]);
				AddVert(st, tri, i, cur[k]);

				AddVert(st, tri, i, prev[k2]);
				AddVert(st, tri, i, cur[k]);
				AddVert(st, tri, i, prev[k]);
			}
		}

		// Дальняя пробка: вход всегда открыт, тупик закрыт веером.
		if (!cave.OpenEnd && cur != null)
		{
			var centroid = Vector3.Zero;
			foreach (var p in cur) centroid += p;
			centroid /= cur.Length;
			for (int k = 0; k < per; k++)
			{
				int k2 = (k + 1) % per;
				AddVert(st, tri, n, centroid);
				AddVert(st, tri, n, cur[k2]);
				AddVert(st, tri, n, cur[k]);
			}
		}

		st.GenerateNormals();
		var mesh = st.Commit();

		faces = tri.ToArray();
		return mesh;
	}

	private static void AddVert(SurfaceTool st, List<Vector3> tri, int frame, Vector3 p)
	{
		st.SetColor(FrameColor(frame, p));
		st.AddVertex(p);
		tri.Add(p);
	}

	private static Color FrameColor(int i, Vector3 p)
	{
		float v = 0.72f + 0.28f * (Mathf.Sin(i * 0.55f + p.X * 0.7f + p.Z * 0.4f) * 0.5f + 0.5f);
		return new Color(0.30f * v, 0.28f * v, 0.34f * v);
	}

	/// <summary>Сталактиты, каменный хлам и светящиеся кристаллы вдоль пути.</summary>
	private static void Decorate(Node3D root, Archipelago.CaveDef cave)
	{
		var path = cave.Path;
		var rng = new RandomNumberGenerator { Seed = (uint)(1000 + path.Count * 31) };

		var stalMesh = new CylinderMesh
		{ TopRadius = 0f, BottomRadius = 0.16f, Height = 1f, RadialSegments = 5, Rings = 1 };
		var rubbleMesh = new BoxMesh { Size = new Vector3(0.55f, 0.4f, 0.5f) };

		int crystals = 0;
		for (int i = 5; i < path.Count - 2; i++)
		{
			Vector3 d = i + 1 < path.Count ? path[i + 1] - path[i] : Vector3.Forward;
			d.Y *= 0.35f;
			d = d.LengthSquared() > 0.0001f ? d.Normalized() : Vector3.Forward;
			var right = new Vector3(d.Z, 0f, -d.X).Normalized();
			float w = cave.Width, h = cave.Height;

			// Сталактит: висит с арки, шпилькой вниз.
			if (rng.Randf() < 0.5f)
			{
				float len = rng.RandfRange(0.45f, 1.35f);
				var stal = new MeshInstance3D
				{
					Mesh = stalMesh,
					MaterialOverride = PropMat,
					Scale = new Vector3(rng.RandfRange(0.7f, 1.5f), len, rng.RandfRange(0.7f, 1.5f)),
					RotationDegrees = new Vector3(180f, rng.Randf() * 90f, rng.RandfRange(-8f, 8f)),
					Position = path[i] + Vector3.Up * (h + w * 0.5f - len * 0.5f)
						+ right * rng.RandfRange(-w * 0.5f, w * 0.5f),
				};
				root.AddChild(stal);
			}

			// Каменный хлам у стены — под ноги, не по центру хода.
			if (rng.Randf() < 0.28f)
			{
				float side = rng.Randf() < 0.5f ? -1f : 1f;
				root.AddChild(new MeshInstance3D
				{
					Mesh = rubbleMesh,
					MaterialOverride = PropMat,
					Scale = Vector3.One * rng.RandfRange(0.6f, 1.5f),
					RotationDegrees = new Vector3(rng.RandfRange(-14f, 14f), rng.Randf() * 90f, 0f),
					Position = path[i] + right * side * w * 0.72f + Vector3.Up * 0.12f,
				});
			}

			// Кристаллы: раз в несколько кадров, с холодным светом.
			if (i % 5 == 0 && rng.Randf() < 0.45f)
			{
				var kind = CrystalKinds[(int)(rng.Randi() % 2)];
				var mat = new StandardMaterial3D
				{
					AlbedoColor = kind.Albedo,
					EmissionEnabled = true,
					Emission = kind.Emissive,
					Roughness = 0.35f,
				};
				float side = rng.Randf() < 0.5f ? -1f : 1f;
				var cluster = new Node3D
				{
					Position = path[i] + right * side * w * 0.8f + Vector3.Up * 0.25f,
				};
				for (int s = 0; s < 3; s++)
					cluster.AddChild(new MeshInstance3D
					{
						Mesh = new BoxMesh { Size = new Vector3(0.14f, rng.RandfRange(0.4f, 0.95f), 0.14f) },
						MaterialOverride = mat,
						RotationDegrees = new Vector3(rng.RandfRange(-22f, 22f), rng.Randf() * 90f,
							rng.RandfRange(-22f, 22f)),
						Position = new Vector3(rng.RandfRange(-0.2f, 0.2f), 0.2f, rng.RandfRange(-0.2f, 0.2f)),
					});
				if (++crystals % 3 == 0)
					cluster.AddChild(new OmniLight3D
					{
						LightColor = kind.Albedo,
						LightEnergy = 0.7f,
						OmniRange = 7.5f,
						Position = Vector3.Up * 0.8f,
					});
				root.AddChild(cluster);
			}
		}

		// Тёплый свет у самого входа, чтобы портал читался с берега.
		root.AddChild(new OmniLight3D
		{
			LightColor = new Color(1f, 0.75f, 0.45f),
			LightEnergy = 0.5f,
			OmniRange = 6f,
			Position = path[2] + Vector3.Up * 1.8f,
		});
	}
}
