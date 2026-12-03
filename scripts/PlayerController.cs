using Godot;

namespace LostIsland;

/// <summary>Third-person movement, camera rig and character animation.</summary>
public partial class PlayerController : CharacterBody3D
{
	public const float WalkSpeed = 4.2f;
	public const float SprintSpeed = 7.2f;
	private const float Gravity = -19.6f;
	private const float JumpVelocity = 5.2f;
	private const float MouseSensitivity = 0.0025f;
	private const float PitchMin = -62f;
	private const float PitchMax = 34f;
	private const float ModelTurnSpeed = 12f;
	private const float LandCutoff = 0.35f;
	private const float PickupDuration = 1.4f;
	private const float WaterSurface = 0.3f;
	private const float DiveSpeed = 2.0f;
	private const float DeepLimit = -3.1f;

	/// <summary>Локальные смещения камеры в CameraPivot для трёх видов.</summary>
	private static readonly Vector3 ThirdPersonCam = new(0f, 0.35f, 3.2f);
	private static readonly Vector3 FirstPersonCam = new(0f, 0.13f, -0.25f);
	private static readonly Vector3 BackstageCam = new(0f, 1.15f, 6.6f);
	private const float CamBlend = 14f;

	private Node3D _cameraPivot = null!;
	private Node3D _model = null!;
	private Camera3D _camera = null!;
	private AnimationPlayer? _anim;
	private PlayerStats? _stats;

	private bool _airborne;
	private bool _firstPerson;
	private bool _camBack;
	private float _landingTimer;
	private float _pickupTimer;
	private float _modelYaw;
	private string _currentAnim = "";

	public bool InWater { get; private set; }

	public override void _Ready()
	{
		_cameraPivot = GetNode<Node3D>("CameraPivot");
	_camera = GetNode<Camera3D>("CameraPivot/Camera3D");
	_model = GetNode<Node3D>("Model");
	// Палитра персонажа лежит в COLOR_0, а glTF-импортёр Godot не включает
	// «вершинный цвет как альбедо» — без этого персонаж рисуется белым.
	VertexColors.Enable(_model);
	_anim = _model.FindChild("AnimationPlayer", true, false) as AnimationPlayer;
	_stats = GetNodeOrNull<PlayerStats>("Stats");
	Input.MouseMode = Input.MouseModeEnum.Captured;
	_camera.Position = ThirdPersonCam;
	ConfigureClips();
	}

	/// <summary>GLB-клипы Godot импортирует без зацикливания, поэтому зацикливаем
	/// все цикличные клипы явно; действия (прыжок/приземление/сбор) — проигрываются один раз.</summary>
	private void ConfigureClips()
	{
		if (_anim == null)
			return;
		foreach (var name in new[] { "Idle", "Walk", "Run", "Swim", "Tread", "JumpAir" })
			SetLoop(name, true);
		foreach (var name in new[] { "JumpStart", "Land", "PickUp" })
			SetLoop(name, false);
	}

	private void SetLoop(string name, bool loop)
	{
		if (_anim!.HasAnimation(name))
			_anim.GetAnimation(name).LoopMode = loop ? Animation.LoopModeEnum.Linear : Animation.LoopModeEnum.None;
	}

	public override void _UnhandledInput(InputEvent @event)
	{
		if (@event is InputEventMouseMotion motion && Input.MouseMode == Input.MouseModeEnum.Captured)
		{
			// Yaw turns the whole rig (the camera is mounted behind the character),
			// pitch only tilts the camera arm.
			RotateY(-motion.Relative.X * MouseSensitivity);
			_cameraPivot.RotateObjectLocal(Vector3.Right, -motion.Relative.Y * MouseSensitivity);
			_cameraPivot.RotationDegrees = new Vector3(
				Mathf.Clamp(_cameraPivot.RotationDegrees.X, PitchMin, PitchMax), 0f, 0f);
		}

		if (@event.IsActionPressed("toggle_mouse"))
		{
			Input.MouseMode = Input.MouseMode == Input.MouseModeEnum.Captured
				? Input.MouseModeEnum.Visible
				: Input.MouseModeEnum.Captured;
		}

		// V — вид от первого/третьего лица, C — отъезд камеры назад без персонажа.
		if (@event.IsActionPressed("view_mode"))
		{
			_firstPerson = !_firstPerson;
			if (_firstPerson)
				_camBack = false;
		}

		if (@event.IsActionPressed("cam_back"))
		{
			_camBack = !_camBack;
			if (_camBack)
				_firstPerson = false;
		}
	}

	/// <summary>Целевое смещение камеры в пивоте для текущего вида.</summary>
	private Vector3 CameraTarget() => _camBack ? BackstageCam
		: _firstPerson ? FirstPersonCam : ThirdPersonCam;

	/// <summary>Персонаж не нужен в кадре в первом лице и в обзорном отъезде.</summary>
	private bool CharacterVisible() => !_camBack && !_firstPerson;

	/// <summary>Plays the gathering animation once (called by the interactor).</summary>
	public void PlayPickUp()
	{
		_pickupTimer = PickupDuration;
		_currentAnim = "";
	}

	public override void _PhysicsProcess(double delta)
	{
		if (GameManager.Instance.IsGameOver)
			return;

		var inputVec = Input.GetVector("move_left", "move_right", "move_forward", "move_back");
		bool sprinting = inputVec.LengthSquared() > 0.01f && Input.IsActionPressed("sprint") && _stats is { Stamina: > 0f };
		float speed = sprinting ? SprintSpeed : WalkSpeed;

		Vector3 dir = Transform.Basis * new Vector3(inputVec.X, 0f, inputVec.Y);
		InWater = GlobalPosition.Y < WaterSurface;
		if (InWater)
			speed *= 0.45f;
		if (dir.LengthSquared() > 0f)
			dir = dir.Normalized() * (inputVec.Length() * speed);

		var velocity = Velocity;
		velocity.X = dir.X;
		velocity.Z = dir.Z;

		if (InWater)
		{
			// Вода: [Space] — всплыть, [Ctrl] — нырнуть. Без ввода у самой поверхности
			// слегка тонем, глубже — всплываем, поэтому под водой можно удержаться
			// только удерживая [Ctrl].
			_airborne = false;
			float target = Input.IsActionPressed("jump") ? 2.2f
				: Input.IsActionPressed("dive") ? -DiveSpeed
				: GlobalPosition.Y < WaterSurface - 0.45f ? 0.7f : -0.5f;
			velocity.Y = Mathf.Lerp(velocity.Y, target, (float)delta * 4f);
		}
		else
		{
			velocity.Y += Gravity * (float)delta;
			if (IsOnFloor())
			{
				if (_airborne)
					_landingTimer = LandCutoff;
				_airborne = false;
				if (Input.IsActionJustPressed("jump"))
				{
					velocity.Y = JumpVelocity;
					_airborne = true;
				}
			}
			else if (velocity.Y < 0f)
			{
				_airborne = true;
			}
		}

		Velocity = velocity;
		MoveAndSlide();

		// За пределами карты дна нет (HeightMap ограничен размером мира), поэтому
		// подстраховываемся: глубже этой отметки пловец не уходит.
		if (InWater && GlobalPosition.Y < DeepLimit)
		{
			var pos = GlobalPosition;
			pos.Y = DeepLimit;
			GlobalPosition = pos;
			if (Velocity.Y < 0f)
				Velocity = new Vector3(Velocity.X, 0f, Velocity.Z);
		}

		_landingTimer -= (float)delta;
		_pickupTimer -= (float)delta;

		ApplyCamera((float)delta);
		TurnModel(dir, (float)delta);
		UpdateAnimation(velocity, sprinting);

		_stats?.UpdateStamina(sprinting, (float)delta);
	}

	/// <summary>Плавно подводит камеру к выбранному виду и прячет персонажа там,
	/// где его быть не должно (первое лицо, обзорный отъезд).</summary>
	private void ApplyCamera(float delta)
	{
		_camera.Position = _camera.Position.Lerp(CameraTarget(), Mathf.Min(1f, CamBlend * delta));
		_camera.Current = true;
		bool visible = CharacterVisible();
		if (_model.Visible != visible)
			_model.Visible = visible;
	}

	/// <summary>Keeps the character facing where it walks; the rig itself keeps facing
	/// the way the camera looks.</summary>
	private void TurnModel(Vector3 velocity, float delta)
	{
		var flat = new Vector3(velocity.X, 0f, velocity.Z);
		if (flat.LengthSquared() < 0.04f)
			return;
		Vector3 local = Transform.Basis.Transposed() * flat;
		float target = Mathf.Atan2(-local.X, -local.Z);
		_modelYaw = Mathf.LerpAngle(_modelYaw, target, Mathf.Min(1f, ModelTurnSpeed * delta));
		_model.Rotation = new Vector3(0f, Mathf.Pi + _modelYaw, 0f);
	}

	private void UpdateAnimation(Vector3 velocity, bool sprinting)
	{
		if (_anim == null)
			return;

		if (_pickupTimer > 0f)
		{
			Play("PickUp", 1f);
			return;
		}

		float planar = new Vector2(velocity.X, velocity.Z).Length();
		string clip;
		if (InWater)
		{
			clip = planar > 0.4f ? "Swim" : "Tread";
		}
		else if (!IsOnFloor())
		{
			clip = _airborne && velocity.Y > 1.2f ? "JumpStart" : "JumpAir";
		}
		else if (_landingTimer > 0f)
		{
			clip = "Land";
		}
		else if (planar < 0.25f)
		{
			clip = "Idle";
		}
		else
		{
			clip = sprinting ? "Run" : "Walk";
		}

		float speed = clip == "Run" ? 1.15f
			: clip is "Walk" or "Swim" ? Mathf.Clamp(planar / 3.2f, 0.7f, 1.35f)
			: 1f;
		Play(clip, speed);
	}

	private void Play(string clip, float speed)
	{
		if (!_anim!.HasAnimation(clip))
			return;
		if (_currentAnim != clip)
		{
			_anim.Play(clip, 0.18);
			_currentAnim = clip;
		}
		_anim.SpeedScale = speed;
	}
}
