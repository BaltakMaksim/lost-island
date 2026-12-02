using Godot;

namespace LostIsland;

/// <summary>First-person movement and mouse look.</summary>
public partial class PlayerController : CharacterBody3D
{
	public const float WalkSpeed = 4.2f;
	public const float SprintSpeed = 7.2f;
	private const float Gravity = -19.6f;
	private const float JumpVelocity = 5.2f;
	private const float MouseSensitivity = 0.0025f;

	private Camera3D _camera = null!;
	private PlayerStats? _stats;

	public override void _Ready()
	{
		_camera = GetNode<Camera3D>("Camera3D");
		_stats = GetNodeOrNull<PlayerStats>("Stats");
		Input.MouseMode = Input.MouseModeEnum.Captured;
	}

	public override void _UnhandledInput(InputEvent @event)
	{
		if (@event is InputEventMouseMotion motion && Input.MouseMode == Input.MouseModeEnum.Captured)
		{
			RotateY(-motion.Relative.X * MouseSensitivity);
			_camera.RotateX(-motion.Relative.Y * MouseSensitivity);
			_camera.RotationDegrees = new Vector3(
				Mathf.Clamp(_camera.RotationDegrees.X, -89f, 89f), 0f, 0f);
		}

		if (@event.IsActionPressed("toggle_mouse"))
		{
			Input.MouseMode = Input.MouseMode == Input.MouseModeEnum.Captured
				? Input.MouseModeEnum.Visible
				: Input.MouseModeEnum.Captured;
		}
	}

	public override void _PhysicsProcess(double delta)
	{
		if (GameManager.Instance.IsGameOver)
			return;

		var inputVec = Input.GetVector("move_left", "move_right", "move_forward", "move_back");
		bool moving = inputVec.LengthSquared() > 0.01f;
		bool sprinting = moving && Input.IsActionPressed("sprint") && _stats is { Stamina: > 0f };
		float speed = sprinting ? SprintSpeed : WalkSpeed;

		Vector3 dir = Transform.Basis * new Vector3(inputVec.X, 0f, inputVec.Y);
		bool inWater = GlobalPosition.Y < 0.3f;
		if (inWater)
			speed *= 0.45f;
		if (dir.LengthSquared() > 0f)
			dir = dir.Normalized() * (inputVec.Length() * speed);

		var velocity = Velocity;
		velocity.X = dir.X;
		velocity.Z = dir.Z;

		if (inWater)
		{
			// Buoyancy: you float near the surface and can swim up with [Space].
			velocity.Y = Mathf.Lerp(velocity.Y, -0.5f, (float)delta * 4f);
			if (Input.IsActionPressed("jump"))
				velocity.Y = 2.2f;
		}
		else
		{
			velocity.Y += Gravity * (float)delta;
			if (IsOnFloor() && Input.IsActionJustPressed("jump"))
				velocity.Y = JumpVelocity;
		}

		Velocity = velocity;
		MoveAndSlide();

		_stats?.UpdateStamina(sprinting, (float)delta);
	}
}
