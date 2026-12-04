using Godot;
using System.Collections.Generic;

namespace LostIsland;

/// <summary>
/// Архипелаг целиком: семь островов (три маленьких вокруг стартового,
/// три километровых и один четырёхкилометровый с горой), две реки на
/// большом острове, пути пещер и овраги их входов. Всё поле высот мира
/// живёт здесь — меш, коллизии и растительность только читают Height().
/// </summary>
public sealed class Archipelago
{
	public sealed class IslandDef
	{
		public string Name = "";
		public Vector2 Center;
		public float Radius;                 // базовый радиус, м
		public Vector2 Squash = Vector2.One; // полуоси эллипса (в долях Radius)
		public float Rot;                    // поворот эллипса, рад
		public float Base;                   // сухое «дно» внутри острова, м
		public float Amp;                    // амплитуда холмов, м
		public float Peak;                   // центральный бугор/хребет, м
		public float FallStart = 0.55f;      // начало берегового спада (в e)
		public float FallEnd = 1.0f;         // конец спада (в e)
		public float Lobe1, Lobe2;           // амплитуды береговых изгибов
		public int LobeFreq1 = 3, LobeFreq2 = 7;
		public float LobePhase1, LobePhase2;
		public bool Big;                     // центральная гора + реки

		public float MaxA => Radius * Mathf.Max(Squash.X, Squash.Y);
		public float MinA => Radius * Mathf.Min(Squash.X, Squash.Y);
		/// <summary>Полуразмер сетки террейна вокруг центра.</summary>
		public float Extent => MaxA * 1.32f;
	}

	public sealed class CaveDef
	{
		public string Name = "Cave";
		public List<Vector3> Path = new();
		public float Width = 2.4f;   // полуширина трубы
		public float Height = 2.3f;  // высота стены до арки
		public bool OpenEnd;         // выход наверх прорезан наружу
		public float ChamberFrom = -1f, ChamberTo = -1f; // доля пути большого зала
	}

	public sealed class RiverDef
	{
		public List<Vector2> Pts = new();
		public List<float> Bed = new();
		public List<float> HalfW = new();
	}

	/// <summary>Зона прорезки оврага: сегмент пути + параметры коридора.</summary>
	private struct Zone
	{
		public Vector2 A, B;
		public float HalfW, FloorY;
		public float MinX, MaxX, MinZ, MaxZ;
	}

	private struct FlattenPad
	{
		public Vector2 C;
		public float R, Y;
	}

	// Клетка убыстрения для рек: сегменты ищутся только в своей клетке.
	private const float RiverCell = 32f;

	public readonly List<IslandDef> Islands = new();
	public readonly List<CaveDef> Caves = new();

	/// <summary>Точка на снежном плато у выхода главной пещеры и её разворот.</summary>
	public Vector3 HelicopterPad { get; private set; }
	public float HelicopterYaw { get; private set; }
	public bool HasHelicopterPad { get; private set; }

	/// <summary>Самая высокая точка большого острова (цель главной пещеры).</summary>
	private Vector3 _peak;

	private readonly FastNoiseLite _shape = new()
	{
		NoiseType = FastNoiseLite.NoiseTypeEnum.Simplex,
		Frequency = 0.013f,
		Seed = 19861201,
	};
	private readonly FastNoiseLite _detail = new()
	{
		NoiseType = FastNoiseLite.NoiseTypeEnum.Simplex,
		Frequency = 0.055f,
		Seed = 77123,
	};
	// Длинная волна для песчаных валов на морском дне.
	private readonly FastNoiseLite _seaRipple = new()
	{
		NoiseType = FastNoiseLite.NoiseTypeEnum.Simplex,
		Frequency = 0.016f,
		Seed = 424001,
	};
	private readonly List<RiverDef> _rivers = new();
	private readonly List<Dictionary<long, List<int>>> _riverCells = new();
	private readonly List<(float MinX, float MaxX, float MinZ, float MaxZ)> _riverBox = new();
	private readonly List<Zone> _gullies = new();
	private readonly List<FlattenPad> _pads = new();

	public Archipelago()
	{
		BuildIslands();
		BuildRivers();
		BuildCaves();
		BuildRiverIndex();
	}

	public IReadOnlyList<RiverDef> Rivers => _rivers;
	public IslandDef Start => Islands[0];

	// ---------------------------------------------------------------- острова

	private void BuildIslands()
	{
		// Стартовый — тот же круглый остров 260 м, что был в игре всегда.
		Islands.Add(new IslandDef
		{
			Name = "Start", Center = new Vector2(0f, 0f), Radius = 70f,
			Base = 2.2f, Amp = 3.2f,
		});
		// Скалистый гребень северо-западнее: низкий, крутой, почти без травы.
		Islands.Add(new IslandDef
		{
			Name = "StoneCone", Center = new Vector2(-400f, 240f), Radius = 80f,
			Squash = new Vector2(1.3f, 0.72f), Rot = 0.7f,
			Base = 2.4f, Amp = 6f, Peak = 9f,
			FallStart = 0.42f, FallEnd = 0.98f,
			Lobe1 = 0.10f, Lobe2 = 0.06f, LobePhase1 = 1.3f, LobePhase2 = 4.2f,
		});
		// Плоская песчаная коса юго-восточнее: широкие пляжи, лужи-лагуны.
		Islands.Add(new IslandDef
		{
			Name = "Sandbar", Center = new Vector2(340f, -300f), Radius = 66f,
			Squash = new Vector2(1.15f, 0.92f), Rot = -0.4f,
			Base = 1.0f, Amp = 1.7f,
			FallStart = 0.3f, FallEnd = 0.95f,
			Lobe1 = 0.14f, Lobe2 = 0.05f, LobePhase1 = 2.9f, LobePhase2 = 0.6f,
		});
		// Километровый хребет южнее: один длинный горный киль, две пещеры.
		Islands.Add(new IslandDef
		{
			Name = "KilRidge", Center = new Vector2(-60f, -920f), Radius = 470f,
			Squash = new Vector2(1.3f, 0.72f), Rot = 0.26f,
			Base = 3.5f, Amp = 18f, Peak = 46f,
			FallStart = 0.62f, FallEnd = 1.0f,
			Lobe1 = 0.08f, Lobe2 = 0.05f, LobePhase1 = 0.4f, LobePhase2 = 2.1f,
		});
		// Километровый двуглавый западнее: две вершины и седловина, две пещеры.
		Islands.Add(new IslandDef
		{
			Name = "TwinHeads", Center = new Vector2(-1120f, 380f), Radius = 450f,
			Squash = new Vector2(1.05f, 0.95f), Rot = 0f,
			Base = 3.5f, Amp = 16f, Peak = 40f,
			FallStart = 0.6f, FallEnd = 1.0f,
			Lobe1 = 0.09f, Lobe2 = 0.06f, LobePhase1 = 5.1f, LobePhase2 = 1.7f,
		});
		// Километровые зелёные холмы северо-восточнее: мягкие, без гор.
		Islands.Add(new IslandDef
		{
			Name = "Greenswell", Center = new Vector2(900f, 300f), Radius = 440f,
			Squash = new Vector2(1.12f, 0.9f), Rot = -0.5f,
			Base = 3f, Amp = 14f, Peak = 8f,
			FallStart = 0.58f, FallEnd = 1.0f,
			Lobe1 = 0.10f, Lobe2 = 0.04f, LobePhase1 = 3.3f, LobePhase2 = 5.9f,
		});
		// Четыре на четыре: кольцо холмов, в центре гора 170 м со снегом.
		Islands.Add(new IslandDef
		{
			Name = "Skyfall", Center = new Vector2(150f, 2800f), Radius = 1850f,
			Squash = new Vector2(1.05f, 0.95f), Rot = 0.15f, Big = true,
			Base = 3.5f, Amp = 14f,
			FallStart = 0.78f, FallEnd = 1.0f,
			Lobe1 = 0.07f, Lobe2 = 0.05f, LobePhase1 = 2.2f, LobePhase2 = 4.8f,
		});
	}

	private float Profile(IslandDef i, float x, float z)
	{
		var p = (new Vector2(x, z) - i.Center).Rotated(-i.Rot);
		float phi = Mathf.Atan2(p.Y, p.X);
		float e = new Vector2(
			p.X / (i.Radius * i.Squash.X),
			p.Y / (i.Radius * i.Squash.Y)).Length();
		e *= 1f + i.Lobe1 * Mathf.Sin(i.LobeFreq1 * phi + i.LobePhase1)
			+ i.Lobe2 * Mathf.Sin(i.LobeFreq2 * phi + i.LobePhase2);

		float interior = i.Base
			+ (_shape.GetNoise2D(x, z) * 0.5f + 0.5f) * i.Amp
			+ (_detail.GetNoise2D(x, z) * 0.5f + 0.5f) * i.Amp * 0.22f;
		if (i.Peak > 0f)
			interior += i.Peak * Mathf.Max(0f, 1f - e * 1.35f);
		if (i.Big)
		{
			float dm = (new Vector2(x, z) - i.Center).Length();
			float m = 1f - Mathf.SmoothStep(160f, 1080f, dm);
			if (m > 0f)
				interior += 152f * Mathf.Pow(m, 1.35f)
					* (1f + 0.09f * _shape.GetNoise2D(x * 0.4f, z * 0.4f));
		}

		// Песчаные валы на морском дне заданы в OceanFloor: он же задаёт и
		// глубину, и её рельеф, чтобы дно острова и дно океана сходились встык.
		float fall = Mathf.SmoothStep(i.FallStart, i.FallEnd, e);
		return Mathf.Lerp(interior, OceanFloor(x, z), fall);
	}

	/// <summary>Естественный профиль морского дна: песчаный шельф у берега,
	/// пологий спуск, затем материковый склон и абиссаль около -200 м. Ближайший
	/// остров задаёт самую мелкую точку, поэтому у суши всегда мелко. Рельеф
	/// (валы и гряды) растёт с глубиной: метр у берега, до 14 м в абиссали.</summary>
	public float OceanFloor(float x, float z)
	{
		float shelf = float.MinValue;
		foreach (var isl in Islands)
		{
			var p = (new Vector2(x, z) - isl.Center).Rotated(-isl.Rot);
			float e = new Vector2(p.X / (isl.Radius * isl.Squash.X),
				p.Y / (isl.Radius * isl.Squash.Y)).Length();
			float rEff = isl.Radius * (isl.Squash.X + isl.Squash.Y) * 0.5f;
			float d = (e - 1f) * rEff;   // метры от береговой линии
			float y = -2.5f
				- 27.5f * Mathf.SmoothStep(0f, 420f, d)      // шельф: 0-420 м → -30 м
				- 170f * Mathf.SmoothStep(380f, 1700f, d);    // склон: до -200 м
			if (y > shelf) shelf = y;
		}

		float deep = Mathf.Clamp((-shelf - 2.5f) / 197.5f, 0f, 1f);
		float dune = _seaRipple.GetNoise2D(x, z) * 0.55f
			+ _seaRipple.GetNoise2D(x * 0.23f + 61f, z * 0.23f - 23f) * 0.45f;
		return shelf + dune * Mathf.Lerp(0.9f, 14f, deep);
	}

	/// <summary>Острова, гора, холмы — без прорезок пещер и рек.</summary>
	public float BaseHeight(float x, float z)
	{
		float h = -2.5f;
		for (int i = 0; i < Islands.Count; i++)
		{
			var isl = Islands[i];
			float ext = isl.Extent;
			if (Mathf.Abs(x - isl.Center.X) > ext || Mathf.Abs(z - isl.Center.Y) > ext)
				continue;
			float hi = Profile(isl, x, z);
			if (hi > h) h = hi;
		}
		return h;
	}

	/// <summary>Итоговая высота мира: острова + русла рек + овраги пещер + плато.</summary>
	public float Height(float x, float z)
	{
		float h = BaseHeight(x, z);
		h = CarveRivers(h, x, z);
		h = CarveGullies(h, x, z);
		foreach (var pad in _pads)
		{
			float d = new Vector2(x - pad.C.X, z - pad.C.Y).Length();
			if (d < pad.R)
				h = Mathf.Lerp(h, pad.Y, 1f - Mathf.SmoothStep(pad.R * 0.35f, pad.R, d));
		}
		return h;
	}

	// ------------------------------------------------------------------- реки

	private void BuildRivers()
	{
		var b = Islands[Islands.Count - 1];
		// Обе реки рождаются у подножия горы и уходят в океан в разные стороны.
		_rivers.Add(MakeRiver(b.Center + new Vector2(-0.55f, -0.83f).Normalized() * 860f,
			Mathf.Atan2(-0.83f, -0.55f), 1500f, 911));
		_rivers.Add(MakeRiver(b.Center + new Vector2(0.72f, -0.69f).Normalized() * 860f,
			Mathf.Atan2(-0.69f, 0.72f), 1500f, 424));
	}

	private static RiverDef MakeRiver(Vector2 from, float az, float length, int seed)
	{
		var rng = new RandomNumberGenerator { Seed = (ulong)seed };
		var r = new RiverDef();
		var p = from;
		float a = az;
		int steps = (int)(length / 46f);
		for (int i = 0; i <= steps; i++)
		{
			float t = (float)i / steps;
			r.Pts.Add(p);
			// Русло: у истока овраг суше уровня моря, к устью — ниже воды.
			r.Bed.Add(Mathf.Lerp(1.05f, -0.75f, t));
			r.HalfW.Add(Mathf.Lerp(5.5f, 10.5f, t));
			a += ((float)rng.Randf() - 0.5f) * 0.42f;
			p += new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * 46f;
		}
		return r;
	}

	private void BuildRiverIndex()
	{
		foreach (var r in _rivers)
		{
			float minX = float.MaxValue, maxX = float.MinValue;
			float minZ = float.MaxValue, maxZ = float.MinValue;
			for (int i = 0; i < r.Pts.Count; i++)
			{
				minX = Mathf.Min(minX, r.Pts[i].X - 24f);
				maxX = Mathf.Max(maxX, r.Pts[i].X + 24f);
				minZ = Mathf.Min(minZ, r.Pts[i].Y - 24f);
				maxZ = Mathf.Max(maxZ, r.Pts[i].Y + 24f);
			}
			_riverBox.Add((minX, maxX, minZ, maxZ));

			var cells = new Dictionary<long, List<int>>();
			for (int i = 0; i + 1 < r.Pts.Count; i++)
			{
				float m = r.HalfW[i] + 14f;
				float ax = Mathf.Min(r.Pts[i].X, r.Pts[i + 1].X) - m;
				float bx = Mathf.Max(r.Pts[i].X, r.Pts[i + 1].X) + m;
				float az = Mathf.Min(r.Pts[i].Y, r.Pts[i + 1].Y) - m;
				float bz = Mathf.Max(r.Pts[i].Y, r.Pts[i + 1].Y) + m;
				for (int cx = (int)(ax / RiverCell); cx <= (int)(bx / RiverCell); cx++)
					for (int cz = (int)(az / RiverCell); cz <= (int)(bz / RiverCell); cz++)
					{
						long key = ((long)cx << 32) | (uint)cz;
						if (!cells.TryGetValue(key, out var list))
							cells[key] = list = new List<int>();
						list.Add(i);
					}
			}
			_riverCells.Add(cells);
		}
	}

	private float CarveRivers(float h, float x, float z)
	{
		for (int r = 0; r < _rivers.Count; r++)
		{
			var box = _riverBox[r];
			if (x < box.MinX || x > box.MaxX || z < box.MinZ || z > box.MaxZ)
				continue;
			if (!_riverCells[r].TryGetValue(
				((long)(int)(x / RiverCell) << 32) | (uint)(int)(z / RiverCell),
				out var segs))
				continue;

			var river = _rivers[r];
			foreach (int i in segs)
			{
				var a = river.Pts[i];
				var b = river.Pts[i + 1];
				var ab = b - a;
				float t = Mathf.Clamp((new Vector2(x, z) - a).Dot(ab) / ab.LengthSquared(), 0f, 1f);
				var near = a + ab * t;
				float d = new Vector2(x - near.X, z - near.Y).Length();
				float halfW = Mathf.Lerp(river.HalfW[i], river.HalfW[i + 1], t);
				float bed = Mathf.Lerp(river.Bed[i], river.Bed[i + 1], t);
				float out_ = d - halfW;
				float target = out_ <= 0f ? bed
					: bed + (out_ / halfW) * (out_ / halfW) * 2.6f + out_ * 1.15f;
				if (target < h) h = target;
			}
		}
		return h;
	}

	/// <summary>Где дно русла уже ниже воды — там река; для построения ленты воды.</summary>
	public static bool RiverHasWater(float bed) => bed < 0.18f;

	// ----------------------------------------------------------------- пещеры

	private void BuildCaves()
	{
		// Две пещеры на Хребте.
		var ridge = Islands[3];
		AddCave(ridge, "RidgeCaveA", 9f, 24f, 0.05f, 3.2f, 2.3f, 52, false, 33001, 0.45f, 0.7f);
		AddCave(ridge, "RidgeCaveB", 9f, 24f, 0.045f, 3.0f, 2.2f, 42, false, 33002, -1f, -1f);
		// Две пещеры на Двуглавом.
		var twin = Islands[4];
		AddCave(twin, "TwinCaveA", 9f, 26f, 0.05f, 3.2f, 2.3f, 58, false, 33003, 0.5f, 0.75f);
		AddCave(twin, "TwinCaveB", 9f, 26f, 0.04f, 3.0f, 2.2f, 46, false, 33004, -1f, -1f);

		// Главная пещера: вход на склоне горы, подъём внутри, выход на плато.
		var big = Islands[Islands.Count - 1];
		_peak = PeakOf(big);
		var entry = FindBigEntrance(big);
		var main = GrowMainCave(entry, 33005);
		main.Name = "SkyfallMain";
		main.ChamberFrom = 0.32f;
		main.ChamberTo = 0.52f;
		Caves.Add(main);
		AddGullies(main);
		if (main.OpenEnd && main.Path.Count > 4)
		{
			var last = main.Path[^1];
			var prev = main.Path[^2];
			var outward = new Vector2(last.X - prev.X, last.Z - prev.Z);
			if (outward.LengthSquared() > 0.001f)
				outward = outward.Normalized();
			else
				outward = Vector2.Right;
			var padC = new Vector2(last.X, last.Z) + outward * 4f;
			_pads.Add(new FlattenPad { C = padC, R = 22f, Y = last.Y + 0.05f });
			HelicopterPad = new Vector3(
				padC.X + outward.X * 8f, last.Y + 0.05f, padC.Y + outward.Y * 8f);
			HelicopterYaw = Mathf.Atan2(outward.X, outward.Y);
			HasHelicopterPad = true;
		}

		// Две боковые пещеры на кольце холмов большого острова.
		AddCave(big, "SkyfallSideA", 7f, 22f, 0.05f, 3.2f, 2.3f, 60, false, 33006, 0.5f, 0.72f);
		AddCave(big, "SkyfallSideB", 7f, 22f, 0.045f, 3.0f, 2.2f, 50, false, 33007, -1f, -1f);
	}

	private void AddCave(IslandDef isl, string name, float hMin, float hMax,
		float grade, float ceil, float width, int steps, bool openEnd, uint seed,
		float chamberFrom, float chamberTo)
	{
		// Перебираем входы, пока не найдём трассу в стороне от уже построенных
		// пещер: иначе их овраги прорезают чужой вход и туннель повисает в воздухе.
		for (int attempt = 0; attempt < 12; attempt++)
		{
			uint seedTry = seed + (uint)(attempt * 1009);
			var entry = FindEntrance(isl, hMin, hMax, seedTry);
			if (entry == null)
				continue;
			var cave = GrowCave(entry.Value, grade, steps, ceil, width, seedTry, openEnd);
			cave.Name = name;
			cave.ChamberFrom = chamberFrom;
			cave.ChamberTo = chamberTo;
			if (cave.Path.Count < 8)
				continue;
			if (!Isolated(cave))
				continue;
			Caves.Add(cave);
			AddGullies(cave);
			return;
		}
		GD.PushWarning($"Cave '{name}': no isolated route found on {isl.Name}.");
	}

	/// <summary>Новая трасса не должна проходить ближе 12 м к чужим туннелям.</summary>
	private bool Isolated(CaveDef c)
	{
		foreach (var other in Caves)
			foreach (var p in c.Path)
				foreach (var q in other.Path)
					if ((p - q).LengthSquared() < 144f)
						return false;
		return true;
	}

	private Vector3? FindEntrance(IslandDef isl, float hMin, float hMax, uint seed)
	{
		var rng = new RandomNumberGenerator { Seed = seed };
		for (int i = 0; i < 900; i++)
		{
			float a = rng.Randf() * Mathf.Tau;
			float r = Mathf.Sqrt(rng.Randf()) * 0.82f;
			var local = new Vector2(Mathf.Cos(a) * r * isl.Squash.X,
				Mathf.Sin(a) * r * isl.Squash.Y) * isl.Radius;
			var p = isl.Center + local.Rotated(isl.Rot);
			float h = BaseHeight(p.X, p.Y);
			if (h < hMin || h > hMax)
				continue;
			var up = UpHill(p);
			var ahead = p + up * 46f;
			if (BaseHeight(ahead.X, ahead.Y) < h + 4f)
				continue;
			return new Vector3(p.X, h - 0.2f, p.Y);
		}
		return null;
	}

	private Vector3 FindBigEntrance(IslandDef big)
	{
		for (int az = 0; az < 16; az++)
		{
			float a = az * Mathf.Tau / 16f + 0.3f;
			var dir = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
			for (float dm = 560f; dm < 1000f; dm += 24f)
			{
				var p = big.Center + dir * dm;
				float h = BaseHeight(p.X, p.Y);
				if (h >= 34f && h <= 64f)
					return new Vector3(p.X, h - 0.2f, p.Y);
			}
		}
		var fallback = big.Center + Vector2.Right * 760f;
		return new Vector3(fallback.X, BaseHeight(fallback.X, fallback.Y) - 0.2f, fallback.Y);
	}

	private Vector2 UpHill(Vector2 p)
	{
		var best = Vector2.Right;
		float bestH = float.MinValue;
		for (int i = 0; i < 8; i++)
		{
			float a = i * Mathf.Tau / 8f;
			var d = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
			float h = BaseHeight(p.X + d.X * 7f, p.Y + d.Y * 7f);
			if (h > bestH)
			{
				bestH = h;
				best = d;
			}
		}
		return best;
	}

	/// <summary>Где на острове выше всего (сетка по всему диску острова).</summary>
	private Vector3 PeakOf(IslandDef isl)
	{
		var best = new Vector3(isl.Center.X, BaseHeight(isl.Center.X, isl.Center.Y), isl.Center.Y);
		float r = isl.Radius * Mathf.Max(isl.Squash.X, isl.Squash.Y);
		for (float dz = -r; dz <= r; dz += 40f)
			for (float dx = -r; dx <= r; dx += 40f)
			{
				float h = BaseHeight(isl.Center.X + dx, isl.Center.Y + dz);
				if (h > best.Y)
					best = new Vector3(isl.Center.X + dx, h, isl.Center.Y + dz);
			}
		return best;
	}

	private CaveDef GrowCave(Vector3 entry, float grade, int maxSteps,
		float ceil, float width, uint seed, bool openEnd)
	{
		var rng = new RandomNumberGenerator { Seed = seed };
		var cave = new CaveDef { Width = width, Height = ceil, OpenEnd = false };
		const float step = 3f;

		var p = new Vector2(entry.X, entry.Z);
		float y = entry.Y;
		float yaw = Azimuth(UpHill(p));
		cave.Path.Add(new Vector3(p.X, y, p.Y));

		for (int i = 1; i < maxSteps; i++)
		{
			yaw += ((float)rng.Randf() - 0.5f) * 0.3f;
			var dir = new Vector2(Mathf.Cos(yaw), Mathf.Sin(yaw));
			var np = p + dir * step;
			float hb = BaseHeight(np.X, np.Y);
			float yWant = y + grade * step;

			// Потолок трубы не должен проткнуть поверхность: если уперлись —
			// разворачиваемся круче к подъёму и не поднимаемся выше потолка.
			float cap = hb - ceil - 0.9f;
			if (yWant > cap)
			{
				yaw = Azimuth(UpHill(p)) + ((float)rng.Randf() - 0.5f) * 0.6f;
				dir = new Vector2(Mathf.Cos(yaw), Mathf.Sin(yaw));
				np = p + dir * step;
				hb = BaseHeight(np.X, np.Y);
				cap = hb - ceil - 0.9f;
				if (yWant > cap)
					yWant = cap;
			}
			if (yWant < 1.4f)
				yWant = 1.4f; // не затапливаем пещеру
			if (hb < 2.5f)
			{
				yaw += Mathf.Pi; // край острова — разворот, шаг не расходуется
				continue;
			}
			// Самопересечение запрещено: собственный овраг трассы прорежет вход
			// или другую её часть, и туннель повиснет над землёй.
			if (TooCloseToOwnPath(cave, np, yWant))
			{
				yaw = Azimuth(UpHill(p)) + ((float)rng.Randf() - 0.5f) * 1.2f;
				continue;
			}

			y = yWant;
			p = np;
			cave.Path.Add(new Vector3(p.X, y, p.Y));

			if (openEnd && hb - y < 5.5f && i > 40)
				break; // крыша стала тонкой — прорезаем выход
		}

		cave.OpenEnd = openEnd;
		return cave;
	}

	/// <summary>Главная пещера: подъём внутри горы к снежному плато. Пол идёт
	/// параллельно склону на глубине ~10.5 м (глубже, чем овраг-выемка), а у
	/// вершины начинает подниматься круче склона — крыша истончается и туннель
	/// прорезается наружу на плато.</summary>
	private CaveDef GrowMainCave(Vector3 entry, uint seed)
	{
		var rng = new RandomNumberGenerator { Seed = seed };
		var cave = new CaveDef { Width = 2.9f, Height = 4.2f, OpenEnd = true };
		const float step = 3f;
		const float roof = 10.5f;
		var p = new Vector2(entry.X, entry.Z);
		float y = entry.Y;
		float yaw = Azimuth(UpHill(p));
		cave.Path.Add(new Vector3(p.X, y, p.Y));

		int blocked = 0;
		for (int i = 1; i < 520; i++)
		{
			// Цель — вершина горы; локальный градиент только дёргает трассу.
			var toPeak = new Vector2(_peak.X, _peak.Z) - p;
			float dist = toPeak.Length();
			float heading = dist > 30f ? Azimuth(toPeak) : Azimuth(UpHill(p));
			float diff = heading - yaw;
			while (diff > Mathf.Pi) diff -= Mathf.Tau;
			while (diff < -Mathf.Pi) diff += Mathf.Tau;
			yaw += diff * 0.45f + ((float)rng.Randf() - 0.5f) * 0.22f;

			bool final = dist < 240f;
			var dir = new Vector2(Mathf.Cos(yaw), Mathf.Sin(yaw));
			var np = p + dir * step;
			float hb = BaseHeight(np.X, np.Y);

			// Пол держит крышу ~10.5 м, поднимаясь не круче ~19°. У самой
			// вершины пол идёт вверх быстрее склона и прорезает крышу наружу.
			float yWant = final ? y + 1.6f : Mathf.Clamp(hb - roof, y - 1.05f, y + 1.05f);
			if (yWant < 1.4f)
				yWant = 1.4f;

			// Самопересечение нежелательно, но после 60 отказов разрешаем —
			// иначе трасса будет ползти на месте внутри горы.
			if (blocked < 60 && TooCloseToOwnPath(cave, np, yWant))
			{
				blocked++;
				yaw += 1.3f;
				continue;
			}
			blocked = 0;

			y = yWant;
			p = np;
			cave.Path.Add(new Vector3(p.X, y, p.Y));

			if (i > 60 && final && hb - y < 7f)
				break; // крыша тонкая — выход на плато
		}

		// Страховка: если цикл кончился внутри горы, пробиваем вертикальную
		// шахту до поверхности — выход обязан быть под открытым небом.
		var tail = cave.Path[^1];
		float hTail = BaseHeight(tail.X, tail.Z);
		if (hTail - tail.Y > 7f)
			cave.Path.Add(new Vector3(tail.X, hTail + 1.5f, tail.Z));
		return cave;
	}

	/// <summary>Кандидат в точки трассы слишком близок к ранним точкам той же
	/// трассы (петля). Последние 6 точек — это «хвост» рядом с текущей, их не считаем.</summary>
	private static bool TooCloseToOwnPath(CaveDef cave, Vector2 np, float y)
	{
		int limit = cave.Path.Count - 6;
		for (int k = 0; k < limit; k++)
		{
			var q = cave.Path[k];
			float dx = np.X - q.X, dz = np.Y - q.Z, dy = y - q.Y;
			if (dx * dx + dz * dz + dy * dy * 0.25f < 121f)
				return true;
		}
		return false;
	}

	private static float Azimuth(Vector2 d) => Mathf.Atan2(d.Y, d.X);

	/// <summary>Прорезает овраги там, где труба идёт под открытым небом
	/// (у входа и, для главной пещеры, у выхода).</summary>
	private void AddGullies(CaveDef c)
	{
		float margin = c.Height + c.Width + 2.2f;
		int n = c.Path.Count;

		int entrance = 3;
		while (entrance < n - 1 && Buried(c.Path[entrance]) < margin)
			entrance++;
		AddGullyRun(c, 0, entrance + 1);

		if (c.OpenEnd)
		{
			int exit = n - 4;
			while (exit > 1 && Buried(c.Path[exit]) < margin)
				exit--;
			AddGullyRun(c, exit, n - 1);
		}
	}

	private float Buried(Vector3 pt) => BaseHeight(pt.X, pt.Z) - pt.Y;

	private void AddGullyRun(CaveDef c, int from, int to)
	{
		float halfW = c.Width + 0.9f;
		for (int i = from; i < to && i + 1 < c.Path.Count; i++)
		{
			var a = new Vector2(c.Path[i].X, c.Path[i].Z);
			var b = new Vector2(c.Path[i + 1].X, c.Path[i + 1].Z);
			float fy = Mathf.Min(c.Path[i].Y, c.Path[i + 1].Y);
			_gullies.Add(new Zone
			{
				A = a, B = b, HalfW = halfW, FloorY = fy,
				MinX = Mathf.Min(a.X, b.X) - halfW - 2f,
				MaxX = Mathf.Max(a.X, b.X) + halfW + 2f,
				MinZ = Mathf.Min(a.Y, b.Y) - halfW - 2f,
				MaxZ = Mathf.Max(a.Y, b.Y) + halfW + 2f,
			});
		}
	}

	private float CarveGullies(float h, float x, float z)
	{
		var p = new Vector2(x, z);
		foreach (var g in _gullies)
		{
			if (x < g.MinX || x > g.MaxX || z < g.MinZ || z > g.MaxZ)
				continue;
			var ab = g.B - g.A;
			float t = Mathf.Clamp((p - g.A).Dot(ab) / ab.LengthSquared(), 0f, 1f);
			var near = g.A + ab * t;
			float d = p.DistanceTo(near) - g.HalfW;
			float target = d <= 0f ? g.FloorY : g.FloorY + d * d * 0.35f + d * 2.1f;
			if (target < h)
				h = target;
		}
		return h;
	}

	// ----------------------------------------------------- данные для воды

	/// <summary>Круг береговой отмели для шейдера: центр + радиусы полосы.</summary>
	public (Vector4 Shore, Vector4 Hole)[] WaterIslands()
		{
				var arr = new (Vector4 Shore, Vector4 Hole)[Islands.Count];
				for (int i = 0; i < Islands.Count; i++)
				{
						var isl = Islands[i];
						// Береговая отмель: эллипс чуть больше берега (изгибы срезают до 19%).
						arr[i].Shore = new Vector4(isl.Center.X, isl.Center.Y,
								isl.MaxA * 1.12f, isl.MinA * 1.12f);
						// Дыра под островом заведомо меньше минимальной береговой линии —
						// её всегда целиком закрывает непрозрачный берег.
						arr[i].Hole = new Vector4(isl.Center.X, isl.Center.Y, isl.MinA * 0.78f, 0f);
				}
				return arr;
		}
}
