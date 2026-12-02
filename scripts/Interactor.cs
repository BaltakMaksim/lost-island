using Godot;

namespace LostIsland;

/// <summary>Raycast from the camera; hold [interact] to act on what you look at.</summary>
public partial class Interactor : Camera3D
{
	private const float Reach = 3.4f;

	public Interactable? Target { get; private set; }
	public float Progress { get; private set; }

	private PlayerController _player = null!;

	public override void _Ready() => _player = GetParent<PlayerController>();

	public override void _Process(double delta)
	{
		Target = RayPick();
		if (Target == null || GameManager.Instance.IsGameOver)
		{
			Progress = 0f;
			return;
		}

		// Hold [E] to work, or tap it repeatedly: each tap adds a chunk.
		float work = Mathf.Max(0.05f, Target.WorkTime(_player));
		if (Input.IsActionJustPressed("interact"))
			Progress += 0.34f;
		if (Input.IsActionPressed("interact"))
			Progress += (float)delta / work;
		if (Progress >= 1f)
		{
			Progress = 0f;
			Target.Interact(_player);
		}
		else if (!Input.IsActionPressed("interact"))
		{
			Progress = Mathf.Max(0f, Progress - (float)delta * 3f);
		}
	}

	private Interactable? RayPick()
	{
		var from = GlobalPosition;
		var to = from - GlobalTransform.Basis.Z * Reach;
		// 2 = interactables, 4 = water surface.
		var query = PhysicsRayQueryParameters3D.Create(from, to, 6);
		var hit = GetWorld3D().DirectSpaceState.IntersectRay(query);
		if (hit.Count == 0)
			return null;
		return hit["collider"].As<GodotObject>() as Interactable;
	}
}
