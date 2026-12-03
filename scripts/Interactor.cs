using System;
using Godot;

namespace LostIsland;

/// <summary>Raycast along the camera aim; hold [interact] to act on what you look at.</summary>
public partial class Interactor : Camera3D
{
	private const float Reach = 3.4f;
	private const float EyeHeight = 1.35f;

	public Interactable? Target { get; private set; }
	public float Progress { get; private set; }

	private PlayerController _player = null!;

	public override void _Ready()
	{
		// The camera lives on the third-person arm, so walk up the rig to find the player.
		Node? node = GetParent();
		while (node != null && node is not PlayerController)
			node = node.GetParent();
		_player = node as PlayerController
			?? throw new InvalidOperationException("Interactor has to be a descendant of PlayerController");
	}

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
			_player.PlayPickUp();
		}
		else if (!Input.IsActionPressed("interact"))
		{
			Progress = Mathf.Max(0f, Progress - (float)delta * 3f);
		}
	}

	private Interactable? RayPick()
	{
		// Aiming happens with the camera, but the ray starts at the character's chest,
		// otherwise the third-person offset would push the reach behind the player.
		var from = _player.GlobalPosition + Vector3.Up * EyeHeight;
		var forward = -GlobalTransform.Basis.Z;
		if (forward.LengthSquared() < 0.0001f)
			return null;
		var to = from + forward.Normalized() * Reach;
		// 2 = interactables, 4 = water surface.
		var query = PhysicsRayQueryParameters3D.Create(from, to, 6);
		var hit = GetWorld3D().DirectSpaceState.IntersectRay(query);
		if (hit.Count == 0)
			return null;
		return hit["collider"].As<GodotObject>() as Interactable;
	}
}
