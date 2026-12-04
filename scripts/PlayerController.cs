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
	private const float PickupDuration = 1.4f;
	// Клип Chop длится 0.567 с и теперь проигрывается целиком за один удар:
	// таймер выровнен по длине клипа, чтобы взмах не обрывался на середине.
	private const float ChopDuration = 0.57f;
	// Boxing - вырезанный цикл из двух джебов, 3.333 с: таймер равен длине клипа,
	// чтобы джеб тоже проигрывался целиком.
	private const float BoxingDuration = 3.34f;
	// Родной клип прыжка скелета Back_Jump_inplace длится 0.933 с.
	private const float JumpDuration = 0.93f;
	private const float WaterSurface = 0.3f;
	private const float DiveSpeed = 2.0f;
	// Дно океана есть везде (отмель -4.6, абиссаль -200), так что это просто
	// страховка от падения за пределы мира, а не «пол» под пловцом.
	private const float DeepLimit = -260f;

	// Свободный полёт камеры по [F]: камера отрывается от персонажа и летает
	// сама (WASD + мышь, Space/Ctrl — вверх/вниз, Shift — ускорение).
	private const float FreeCamSpeed = 14f;
	private const float FreeCamSprint = 46f;

	/// <summary>Локальные смещения камеры в CameraPivot для трёх видов.</summary>
	private static readonly Vector3 ThirdPersonCam = new(0f, 0.35f, 3.2f);
	// Чуть впереди лица: голова остаётся за камерой, поэтому в первом лице
	// видны торс, руки и топор, а меш головы не перекрывает обзор.
	private static readonly Vector3 FirstPersonCam = new(0f, 0.14f, -0.28f);
	private static readonly Vector3 BackstageCam = new(0f, 1.15f, 6.6f);
	private const float CamBlend = 14f;

	private Node3D _cameraPivot = null!;
	private Node3D _model = null!;
	private Camera3D _camera = null!;
	private AnimationPlayer? _anim;
	private PlayerStats? _stats;

	private bool _firstPerson;
	private bool _camBack;
	// Свободный полёт: камера вынута из пивота в сцену, её путь задаёт игрок.
	private bool _freeCam;
	private Node3D? _camHome;
	private float _freeYaw;
	private float _freePitch;
	private float _pickupTimer;
	private float _chopTimer;
	private float _crackTimer;
	private float _boxTimer;
	private float _jumpTimer;
	private float _modelYaw;
	private string _currentAnim = "";
	// Следующий запрос анимации запускает клип с первого кадра (повторный удар).
	private bool _restartNext;
	private Inventory? _inventory;
	private Node3D? _axe;
	private Node3D? _pick;

	public bool InWater { get; private set; }
	/// <summary>Игрок едет на плоте: сам не ходит, камера и действия работают.</summary>
	public bool MovementDisabled { get; set; }
	public bool HasAxe => _inventory is not null && _inventory.Has(Item.Axe);
	public bool HasPickaxe => _inventory is not null && _inventory.Has(Item.Pickaxe);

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
	_inventory = GetNodeOrNull<Inventory>("Inventory");
	Input.MouseMode = Input.MouseModeEnum.Captured;
	// Стартовый вид — от третьего лица; V переключает на первый.
	_camera.Position = CameraTarget();
	ConfigureClips();
	SetupAxe();
	}

	/// <summary>Топор и кирка висят на кости кисти: BoneAttachment3D следует за позой
	/// кости, поэтому клип Chop двигает инструмент вместе с рукой. Видим тот, чем
	/// работают сейчас: кирка — при колке валуна, топор — всё остальное.</summary>
	private void SetupAxe()
	{
		// Имя правой кисти зависит от схемы скелета: mixamo (meshy_men) или Rigify.
		Skeleton3D? skeleton = null;
		string bone = "";
		foreach (var node in _model.FindChildren("*", "Skeleton3D", true, false))
		{
			if (node is not Skeleton3D s)
				continue;
			// Godot заменяет ':' в именах костей на '_' при импорте GLB.
			foreach (var cand in new[] { "mixamorig_RightHand", "mixamorig:RightHand", "hand.R" })
				if (s.FindBone(cand) >= 0)
				{
					skeleton = s;
					bone = cand;
					break;
				}
			if (skeleton != null)
				break;
		}
		if (skeleton == null)
			return;

		var anchor = new BoneAttachment3D { Name = "AxeAnchor", BoneName = bone };
		skeleton.AddChild(anchor);

		_axe = HandTool(anchor, "res://models/kit/ax.glb", Vector3.One, true);
		// Кирка авторски около 1.9 м — до длины рукояти топора её ужимает масштаб.
		_pick = HandTool(anchor, "res://models/meshy_pick.glb", Vector3.One * 0.3f, false);
	}

	/// <summary>Ставит инструмент в кисть: тот же посадочный поворот, что у топора,
	/// поэтому клип рубки выглядит одинаково в обоих руках. Возвращает null, если
	/// модель не загрузилась — инструмент просто не появится в кадре.</summary>
	private Node3D? HandTool(Node3D anchor, string path, Vector3 scale, bool vertexColors)
	{
		var scene = GD.Load<PackedScene>(path);
		var tool = scene?.Instantiate<Node3D>();
		if (tool == null)
		{
			GD.PushWarning($"Tool model '{path}' not found, it will not appear in hand.");
			return null;
		}

		anchor.AddChild(tool);
		// У топора палитра в COLOR_0 - без этого он рисуется белым. У кирки своя
		// текстура, ей этот флаг только испортил бы альбедо.
		if (vertexColors)
			VertexColors.Enable(tool);
		// Рукоять идёт вдоль +Y её локальной системы; кисть развёрнута так, что
		// инструмент ложится вдоль пальцев рабочей частью вперёд.
		tool.Scale = scale;
		tool.RotationDegrees = new Vector3(90f, 180f, 0f);
		tool.Position = new Vector3(0.05f, 0.02f, 0.02f);
		tool.Visible = false;
		return tool;
	}

	/// <summary>GLB-клипы Godot импортирует без зацикливания, поэтому зацикливаем
	/// все цикличные клипы явно; действия (прыжок/приземление/сбор) — проигрываются один раз.</summary>
	private void ConfigureClips()
	{
		if (_anim == null)
			return;
		foreach (var name in new[] { "Idle", "Walk", "Run", "Swim", "Tread" })
			SetLoop(name, true);
		// Удары и сбор - один полный цикл клипа без обрыва на середине взмаха.
		foreach (var name in new[] { "Chop", "Boxing", "PickUp", "Back_Jump_inplace" })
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
			if (_freeCam)
			{
				// Камера летит сама: мышь вращает её, а не риг персонажа.
				_freeYaw -= motion.Relative.X * MouseSensitivity;
				_freePitch = Mathf.Clamp(_freePitch - motion.Relative.Y * MouseSensitivity,
					-Mathf.Pi / 2f + 0.02f, Mathf.Pi / 2f - 0.02f);
				_camera.GlobalRotation = new Vector3(_freePitch, _freeYaw, 0f);
				return;
			}
			// Yaw turns the whole rig (the camera is mounted behind the character),
			// pitch only tilts the camera arm.
			RotateY(-motion.Relative.X * MouseSensitivity);
			_cameraPivot.RotateObjectLocal(Vector3.Right, -motion.Relative.Y * MouseSensitivity);
			_cameraPivot.RotationDegrees = new Vector3(
				Mathf.Clamp(_cameraPivot.RotationDegrees.X, PitchMin, PitchMax), 0f, 0f);
		}

		if (@event is InputEventKey { Pressed: true, Echo: false, Keycode: Key.F })
		{
			if (_freeCam)
				ExitFreeCam();
			else
				EnterFreeCam();
			return;
		}

		// В свободном полёте мы наблюдатель: удары и смена видов не нужны.
		if (_freeCam)
			return;

		if (@event is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Left && mb.Pressed)
			PlayAttack();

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

	/// <summary>Персонаж не нужен только в обзорном отъезде; в первом лице тело видно,
	/// чтобы игрок видел руки и топор.</summary>
	private bool CharacterVisible() => !_camBack;

	/// <summary>Plays the gathering animation once (called by the interactor).</summary>
	public void PlayPickUp()
	{
		_pickupTimer = PickupDuration;
		_restartNext = true;
	}

	/// <summary>Запускает удар топором. Интерактор вызывает его каждый кадр удержания,
	/// но новый замах начинается только когда предыдущий полностью проигран: иначе
	/// удержание сбрасывало бы таймер и клип обрывался бы на середине взмаха.</summary>
	public void StartChop()
	{
		if (_chopTimer > 0f)
			return;
		_chopTimer = ChopDuration;
		_restartNext = true;
	}

	/// <summary>Удар киркой по валуну: тот же замах рубки, но в руке кирка.</summary>
	public void StartCrack()
	{
		if (_chopTimer > 0f)
			return;
		_chopTimer = ChopDuration;
		_crackTimer = ChopDuration;
		_restartNext = true;
	}

	/// <summary>Удар руками по дереву (когда топора нет): полный цикл Boxing-клипа.</summary>
	public void StartBareHands()
	{
		if (_boxTimer > 0f)
			return;
		_boxTimer = BoxingDuration;
		_restartNext = true;
	}

	/// <summary>ЛКМ - атака: в руке оружие ближнего боя (топор либо кирка) играется
	/// взмах рубки; без оружия - боевой джеб.</summary>
	private void PlayAttack()
	{
		if (HasAxe || HasPickaxe)
			StartChop();
		else
			PlayBoxing();
	}

	/// <summary>ЛКМ без оружия: клип Boxing проигрывается один полный цикл.</summary>
	private void PlayBoxing()
	{
		_boxTimer = BoxingDuration;
		_restartNext = true;
	}

	public override void _PhysicsProcess(double delta)
	{
		if (GameManager.Instance.IsGameOver)
			return;

		if (_freeCam)
		{
			FlyCamera((float)delta);
			return;
		}

		var inputVec = Input.GetVector("move_left", "move_right", "move_forward", "move_back");
		if (MovementDisabled)
			inputVec = Vector2.Zero;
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
			float target = Input.IsActionPressed("jump") ? 2.2f
				: Input.IsActionPressed("dive") ? -DiveSpeed
				: GlobalPosition.Y < WaterSurface - 0.45f ? 0.7f : -0.5f;
			velocity.Y = Mathf.Lerp(velocity.Y, target, (float)delta * 4f);
		}
		else
		{
			velocity.Y += Gravity * (float)delta;
			if (IsOnFloor() && Input.IsActionJustPressed("jump"))
			{
				velocity.Y = JumpVelocity;
				_jumpTimer = JumpDuration;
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

		_pickupTimer -= (float)delta;
		_chopTimer -= (float)delta;
		_crackTimer -= (float)delta;
		_boxTimer -= (float)delta;
		_jumpTimer -= (float)delta;
		UpdateTools();

		ApplyCamera((float)delta);
		TurnModel(dir, (float)delta);
		UpdateAnimation(velocity, sprinting);

		_stats?.UpdateStamina(sprinting, (float)delta);
	}

	/// <summary>В руке всегда только один инструмент: во время удара по валуну —
	/// кирка, иначе топор. Кирка видна и сама по себе, если топора нет.
	/// Оба висят на кости кисти и двигаются вместе с анимацией.</summary>
	private void UpdateTools()
	{
		bool cracking = _crackTimer > 0f;
		if (_axe != null)
			_axe.Visible = HasAxe && !cracking;
		if (_pick != null)
			_pick.Visible = HasPickaxe && (cracking || !HasAxe);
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

	/// <summary>[F] — камера вынимается из пивота в корень сцены и летает сама:
	/// WASD — по своим осям, [Space]/[Ctrl] — вверх/вниз, [Shift] — ускорение.
	/// Персонаж замирает на месте, мир и время продолжают идти.</summary>
	private void EnterFreeCam()
	{
		_camHome = _camera.GetParent() as Node3D;
		if (_camHome == null)
			return;
		var worldPos = _camera.GlobalPosition;
		var rot = _camera.GlobalRotationDegrees;
		_camHome.RemoveChild(_camera);
		GetTree().CurrentScene.AddChild(_camera);
		_camera.GlobalPosition = worldPos;
		_camera.GlobalRotationDegrees = new Vector3(rot.X, rot.Y, 0f);
		_camera.Current = true;
		_freeYaw = Mathf.DegToRad(rot.Y);
		_freePitch = Mathf.DegToRad(rot.X);
		Velocity = Vector3.Zero;
		_freeCam = true;
		GD.Print("FreeCam on: WASD+мышь, Space/Ctrl вверх-вниз, Shift быстро, F — к игроку");
	}

	/// <summary>Возврат камеры в пивот: вид восстанавливается мгновенно,
	/// без перелёта из точки, где остался обзор.</summary>
	private void ExitFreeCam()
	{
		_freeCam = false;
		var parent = _camera.GetParent();
		if (parent != null)
		{
			parent.RemoveChild(_camera);
			if (_camHome != null && GodotObject.IsInstanceValid(_camHome))
				_camHome.AddChild(_camera);
			else
				_cameraPivot.AddChild(_camera);
		}
		_camHome = null;
		_camera.Position = CameraTarget();
		_camera.Rotation = Vector3.Zero;
		_camera.Current = true;
	}

	/// <summary>Полёт камеры по её собственным осям.</summary>
	private void FlyCamera(float delta)
	{
		var input = Input.GetVector("move_left", "move_right", "move_forward", "move_back");
		float speed = Input.IsActionPressed("sprint") ? FreeCamSprint : FreeCamSpeed;
		var dir = _camera.GlobalBasis * new Vector3(input.X, 0f, input.Y);
		if (Input.IsActionPressed("jump"))
			dir += Vector3.Up;
		if (Input.IsActionPressed("dive"))
			dir -= Vector3.Up;
		if (dir.LengthSquared() > 0.001f)
			_camera.GlobalPosition += dir.Normalized() * (speed * delta);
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

		// Удар топором важнее сбора и локомоции: полоска рубки уже идёт, её нельзя перебить.
		if (_chopTimer > 0f)
		{
			Play("Chop", 1f);
			return;
		}

		if (_pickupTimer > 0f)
		{
			Play("PickUp", 1f);
			return;
		}

		// Боевой джеб идёт полным циклом, локомоция его не перебивает.
		if (_boxTimer > 0f)
		{
			Play("Boxing", 1f);
			return;
		}

		float planar = new Vector2(velocity.X, velocity.Z).Length();
		string clip;
		if (InWater)
		{
			// Дрейф бёдер из клипа Swim вырезан: персонажа везёт контроллер,
			// анимация крутит руки и ноги на месте - как в Run/Walk.
			clip = planar > 0.4f ? "Swim" : "Tread";
		}
		else if (_jumpTimer > 0f)
		{
			// Родной клип скелета: полный цикл прыжка на месте (присед, полёт, приземление).
			clip = "Back_Jump_inplace";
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
		// Повторный запуск того же one-shot клипа (следующий замах) обязан начаться с
		// первого кадра: Play() на уже активной анимации продолжает её с текущей
		// позиции, поэтому сначала останавливаем её, сохраняя позу (без дёрганья).
		if (_restartNext && _anim.GetCurrentAnimation().ToString() == clip)
			_anim.Stop(true);
		if (_currentAnim != clip || _restartNext)
		{
			_anim.Play(clip, 0.18);
			_currentAnim = clip;
		}
		_restartNext = false;
		_anim.SpeedScale = speed;
	}
}
