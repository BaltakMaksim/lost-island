using Godot;
using System.Collections.Generic;

namespace LostIsland;

/// <summary>
/// Плот: держится на воде, возит игрока между островами.
/// Палуба — физический бокс (слой мира), поэтому игрок на ней стоит по-настоящему.
/// Пока игрок на борту, его собственный ход выключен (MovementDisabled),
/// а WASD толкает плот; плот не садится на мель и переносит игрока вместе с собой.
/// </summary>
public partial class Raft : StaticBody3D
{
	private const float WaterY = 0.28f;
	private const float Speed = 5.4f;
	/// <summary>Верх палубы над точкой привязки плота (ноги игрока стоят здесь).</summary>
	private const float DeckTop = 0.52f;
	/// <summary>
	/// Место на палубе, куда сажается игрок: у кормы. Парус — тонкая пластина
	/// строго по центру палубы (Z от −0.25 до +0.05), встанешь в центр — упрёшься в него спиной.
	/// </summary>
	private static readonly Vector3 DeckSpot = new(0f, DeckTop + 0.05f, -0.85f);

	private PlayerController? _player;
	private float _bobPhase;

	public override void _Ready()
	{
		CollisionLayer = 1; // палуба твёрдая для игрока
		CollisionMask = 0;

		var model = new Node3D { Name = "Model" };
		var scene = GD.Load<PackedScene>("res://models/meshy_raft.glb");
		if (scene != null)
		{
			var glb = scene.Instantiate<Node3D>();
			VertexColors.Enable(glb);
			// Meshy-плот приходит в произвольном масштабе: приводим длину к 3.6 м.
			var (low, high) = MeasureBounds(glb);
			float span = Mathf.Max(high.X - low.X, high.Z - low.Z);
			float scale = span > 0.01f ? 3.6f / span : 1f;
			glb.Scale = Vector3.One * scale;
			glb.Position = Vector3.Up * (-low.Y * scale + 0.06f);
			model.AddChild(glb);
		}
		else
		{
			model.AddChild(new MeshInstance3D
			{
				Mesh = new BoxMesh { Size = new Vector3(2.6f, 0.3f, 3.6f) },
				MaterialOverride = new StandardMaterial3D
				{
					AlbedoColor = new Color(0.45f, 0.32f, 0.2f),
					Roughness = 1f,
				},
				Position = Vector3.Up * 0.15f,
			});
			GD.PushWarning("Raft model not found, using a box.");
		}
		AddChild(model);

		AddChild(new CollisionShape3D
		{
			Shape = new BoxShape3D { Size = new Vector3(2.4f, 0.4f, 3.4f) },
			Position = Vector3.Up * (DeckTop - 0.2f),
		});

		AddChild(new RaftBoard(this) { Name = "RaftInteract" });
	}

	public bool IsAboard(PlayerController player) => ReferenceEquals(_player, player);

	public void ToggleBoard(PlayerController player)
	{
		if (IsAboard(player))
			Disembark(player, searchLand: true);
		else
			Embark(player);
	}

	private void Embark(PlayerController player)
	{
		_player = player;
		player.MovementDisabled = true;
		// Ставим в точку на палубе с учётом текущего разворота плота, а не в его центр.
		player.GlobalPosition = GlobalTransform * DeckSpot;
		player.Velocity = Vector3.Zero;
		GameManager.Instance.Say("Ты на плоту. WASD — грести, посмотреть на плот и [E] — сойти.");
	}

	private void Disembark(PlayerController player, bool searchLand)
	{
		if (!IsAboard(player))
			return;
		_player = null;
		player.MovementDisabled = false;
		if (!searchLand)
			return;

		// Ищем клочок суши рядом; если вокруг только вода — просто отпускаем (упадёт в воду).
		var p = player.GlobalPosition;
		for (int ring = 1; ring <= 4; ring++)
		{
			for (int i = 0; i < 8; i++)
			{
				float a = Mathf.Tau * i / 8f;
				var t = new Vector2(p.X + Mathf.Cos(a) * ring * 1.6f,
				                    p.Z + Mathf.Sin(a) * ring * 1.6f);
				float h = WorldGenerator.Instance.SampleHeight(t.X, t.Y);
				if (h > 0.35f)
				{
					player.GlobalPosition = new Vector3(t.X, h + 0.2f, t.Y);
					player.Velocity = Vector3.Zero;
					return;
				}
			}
		}
	}

	public override void _PhysicsProcess(double delta)
	{
		_bobPhase += (float)delta;
		var pos = GlobalPosition;
		pos.Y = WaterY + Mathf.Sin(_bobPhase * 1.3f) * 0.03f;
		GlobalPosition = pos;

		if (_player == null || GameManager.Instance.IsGameOver)
			return;

		var pp = _player.GlobalPosition;
		if (new Vector2(pp.X - pos.X, pp.Z - pos.Z).Length() > 3.2f)
		{
			// Спрыгнул за борт.
			Disembark(_player, searchLand: false);
			return;
		}

		var iv = Input.GetVector("move_left", "move_right", "move_forward", "move_back");
		if (iv.LengthSquared() < 0.01f)
			return;
		var dir = _player.GlobalTransform.Basis * new Vector3(iv.X, 0f, iv.Y);
		if (dir.LengthSquared() < 0.0001f)
			return;
		dir = dir.Normalized() * Mathf.Min(1f, iv.Length());

		var move = new Vector2(dir.X, dir.Z) * Speed * (float)delta;
		var target = new Vector2(pos.X, pos.Z) + move;
		// На мель не лезем, но скользим вдоль берега.
		if (WorldGenerator.Instance.SampleHeight(target.X, target.Y) > -0.05f)
		{
			var tx = new Vector2(pos.X + move.X, pos.Z);
			var tz = new Vector2(pos.X, pos.Z + move.Y);
			if (WorldGenerator.Instance.SampleHeight(tx.X, tx.Y) <= -0.05f)
				target = tx;
			else if (WorldGenerator.Instance.SampleHeight(tz.X, tz.Y) <= -0.05f)
				target = tz;
			else
				return;
		}

		pos.X = target.X;
		pos.Z = target.Y;
		GlobalPosition = pos;
		// Плот телепортируем и поворачиваем — CharacterBody сам себя по платформе не везёт.
		// Тянем игрока за точкой на палубе, иначе после доворота он остаётся со старым
		// мировым смещением и «съезжает» к мачте или за борт.
		_player.GlobalPosition = GlobalTransform * DeckSpot;
		_player.Velocity = Vector3.Zero;

		float yaw = Mathf.Atan2(dir.X, dir.Z);
		// LerpAngle считает в радианах: в градусах он давал мусор, и плот не доворачивался.
		Rotation = new Vector3(0f, Mathf.LerpAngle(Rotation.Y, yaw, 0.08f), 0f);
	}

	private static (Vector3 Low, Vector3 High) MeasureBounds(Node3D root)
	{
		var low = Vector3.One * float.MaxValue;
		var high = Vector3.One * float.MinValue;
		Accumulate(root, Transform3D.Identity, ref low, ref high);
		return high.X > low.X ? (low, high) : (Vector3.Zero, Vector3.Zero);
	}

	private static void Accumulate(Node3D parent, Transform3D fromRoot, ref Vector3 low, ref Vector3 high)
	{
		foreach (var child in parent.GetChildren())
		{
			if (child is not Node3D node)
				continue;
			var xf = fromRoot * node.Transform;
			if (node is MeshInstance3D mesh)
			{
				var a = xf * mesh.GetAabb();
				low = low.Min(a.Position);
				high = high.Max(a.End);
			}
			Accumulate(node, xf, ref low, ref high);
		}
	}
}
