using Godot;

namespace LostIsland;

/// <summary>
/// Финал игры: на снежном плато под вершиной стоит разбитый вертолёт.
/// Удержание [E] чинит его (меняется моделька), повторное [E] — побег.
/// </summary>
public partial class Helicopter : Interactable
{
	private const string DamagedPath =
		"res://models/plane/damaged_helicopter/Meshy_AI_damaged_helicopter_low_poly_3d_20261203_texture.obj";
	private const string FixedPath =
		"res://models/plane/helicopter/Meshy_AI_low_poly_helicopter_3d_20261203_texture.obj";
	private const float WantLength = 5.2f;

	private MeshInstance3D _visual = null!;
	private CollisionShape3D _collider = null!;
	private bool _repaired;

	public override void _Ready()
	{
		CollisionLayer = InteractLayer;
		_visual = new MeshInstance3D { Name = "Visual" };
		AddChild(_visual);
		_collider = new CollisionShape3D { Name = "Shape" };
		AddChild(_collider);
		ApplyModel(DamagedPath);
	}

	/// <summary>Модель приходит из OBJ в произвольном масштабе: сузим до реальной длины
	/// и ставим на землю; коллайдер — коробка по габаритам.</summary>
	private void ApplyModel(string path)
	{
		var mesh = GD.Load<Mesh>(path);
		if (mesh == null)
		{
			GD.PushWarning($"Helicopter model '{path}' not found.");
			_visual.Mesh = new BoxMesh { Size = new Vector3(WantLength, 1.8f, 2.2f) };
			_collider.Shape = new BoxShape3D { Size = new Vector3(WantLength, 1.8f, 2.2f) };
			_collider.Position = Vector3.Up * 0.9f;
			return;
		}

		var box = mesh.GetAabb();
		float span = Mathf.Max(box.Size.X, box.Size.Z);
		float scale = span > 0.01f ? WantLength / span : 1f;
		_visual.Scale = Vector3.One * scale;
		_visual.Position = Vector3.Up * (-box.Position.Y * scale);
		_visual.Mesh = mesh;

		var size = box.Size * scale;
		_collider.Shape = new BoxShape3D { Size = size };
		_collider.Position = Vector3.Up * (size.Y * 0.5f);
	}

	public override string Prompt(PlayerController player) => _repaired
		? "Улететь [E]"
		: "Починить вертолёт [E]";

	public override float WorkTime(PlayerController player) => _repaired ? 0.6f : 2.6f;

	public override void Interact(PlayerController player)
	{
		if (!_repaired)
		{
			_repaired = true;
			ApplyModel(FixedPath);
			GameManager.Instance.Say("Лопасти дрогнули… двигатель ожил. [E] — улететь.");
			return;
		}

		GameManager.Instance.Win("Побег с острова!",
			"Ты поднимаешься в небо. Архипелаг уменьшается внизу — " +
			"с пещерами, рекой и горой, куда ты всё-таки дошёл.");
	}
}
