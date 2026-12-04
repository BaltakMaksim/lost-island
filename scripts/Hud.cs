using Godot;
using System.Collections.Generic;

namespace LostIsland;

/// <summary>Builds the whole HUD in code: stat bars, clock, prompt, hotbar, log, crafting, end screen.</summary>
public partial class Hud : CanvasLayer
{
	private PlayerController _player = null!;
	private PlayerStats _stats = null!;
	private Inventory _inventory = null!;
	private Interactor _interactor = null!;
	private GameManager _game = null!;

	private Control _root = null!;
	private ProgressBar _hpBar = null!, _hungerBar = null!, _thirstBar = null!, _staminaBar = null!;
	private Label _clock = null!, _prompt = null!;
	private ProgressBar _action = null!;
	private Label[] _slots = null!;
	private PanelContainer _craftPanel = null!;
	private Button[] _craftButtons = null!;
	private ColorRect _end = null!;
	private Label _endTitle = null!, _endReason = null!;
	private Label _endRestart = null!;
	private RichTextLabel _log = null!;
	private TextureRect _vignette = null!;
	private readonly List<string> _logLines = new();

	public override void _Ready()
	{
		_game = (GameManager)GetNode("/root/GameManager");
		_player = GetNode<PlayerController>("../Player");
		_interactor = GetNode<Interactor>("../Player/CameraPivot/Camera3D");
		_stats = GetNode<PlayerStats>("../Player/Stats");
		_inventory = GetNode<Inventory>("../Player/Inventory");

		_root = new Control { Name = "Ui", MouseFilter = Control.MouseFilterEnum.Ignore };
		_root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
		AddChild(_root);

		BuildVignette();
		BuildStats();
		BuildClock();
		BuildCrosshair();
		BuildPrompt();
		BuildHotbar();
		BuildLog();
		BuildCraft();
		BuildEnd();

		_game.Message += AddLog;
		_game.GameOver += ShowEnd;
		_inventory.Changed += OnInventoryChanged;
		_stats.HealthDelta += ShowFloatingNumber;

		_game.Say("День 1. Придёт зима: нужна еда, вода и огонь.");
		_game.Say("WASD — идти, Shift — бег, E — действие, Tab — крафт.");
		_game.Say("V — вид от 1-го/3-го лица, C — камера назад, F — свободный полёт, Space/Ctrl — вверх/нырок.");

		RefreshHotbar();
		RefreshCraft();
	}

	// ---------- Construction ----------

	private static Label MakeLabel(string text, int size, Color color, Control parent, bool center = false)
	{
		var label = new Label
		{
			Text = text,
			MouseFilter = Control.MouseFilterEnum.Ignore,
		};
		label.AddThemeFontSizeOverride("font_size", size);
		label.AddThemeColorOverride("font_color", color);
		if (center)
			label.HorizontalAlignment = HorizontalAlignment.Center;
		parent.AddChild(label);
		return label;
	}

	private void BuildStats()
	{
		var box = new VBoxContainer { Position = new Vector2(16f, 16f) };
		box.AddThemeConstantOverride("separation", 6);
		_root.AddChild(box);

		_hpBar = StatRow(box, "Здоровье", new Color(0.75f, 0.22f, 0.2f));
		_hungerBar = StatRow(box, "Еда", new Color(0.83f, 0.54f, 0.12f));
		_thirstBar = StatRow(box, "Вода", new Color(0.18f, 0.52f, 0.75f));
		_staminaBar = StatRow(box, "Силы", new Color(0.15f, 0.68f, 0.35f));
	}

	private static ProgressBar StatRow(VBoxContainer box, string name, Color color)
	{
		var row = new HBoxContainer();
		row.AddThemeConstantOverride("separation", 8);
		box.AddChild(row);

		var label = MakeLabel(name, 12, new Color(1f, 1f, 1f, 0.85f), row);
		label.CustomMinimumSize = new Vector2(68f, 0f);

		var bar = new ProgressBar
		{
			MinValue = 0f,
			MaxValue = 100f,
			ShowPercentage = false,
			CustomMinimumSize = new Vector2(150f, 12f),
		};
		bar.AddThemeStyleboxOverride("background", new StyleBoxFlat
		{
			BgColor = new Color(0f, 0f, 0f, 0.55f),
		});
		bar.AddThemeStyleboxOverride("fill", new StyleBoxFlat
		{
			BgColor = color,
		});
		row.AddChild(bar);
		return bar;
	}

	private void BuildClock()
	{
		_clock = MakeLabel("Day 1", 15, Colors.White, _root);
		_clock.HorizontalAlignment = HorizontalAlignment.Right;
		_clock.AnchorLeft = 1f;
		_clock.AnchorRight = 1f;
		_clock.OffsetLeft = -260f;
		_clock.OffsetRight = -16f;
		_clock.OffsetTop = 14f;
		_clock.OffsetBottom = 44f;
	}

	private void BuildCrosshair()
	{
		var cross = MakeLabel("+", 18, new Color(1f, 1f, 1f, 0.75f), _root, center: true);
		cross.AnchorLeft = cross.AnchorTop = cross.AnchorRight = cross.AnchorBottom = 0.5f;
		cross.OffsetLeft = -20f;
		cross.OffsetRight = 20f;
		cross.OffsetTop = -16f;
		cross.OffsetBottom = 16f;
		cross.VerticalAlignment = VerticalAlignment.Center;
	}

	private void BuildPrompt()
	{
		var box = new VBoxContainer();
		box.AddThemeConstantOverride("separation", 4);
		box.AnchorLeft = box.AnchorRight = 0.5f;
		box.AnchorTop = 0.7f;
		box.OffsetLeft = -180f;
		box.OffsetRight = 180f;
		_root.AddChild(box);

		_prompt = MakeLabel("", 14, Colors.White, box, center: true);
		_prompt.Visible = false;

		_action = new ProgressBar
		{
			MinValue = 0f,
			MaxValue = 100f,
			ShowPercentage = false,
			CustomMinimumSize = new Vector2(220f, 8f),
			SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter,
			Visible = false,
		};
		_action.AddThemeStyleboxOverride("background", new StyleBoxFlat
		{
			BgColor = new Color(0f, 0f, 0f, 0.55f),
		});
		_action.AddThemeStyleboxOverride("fill", new StyleBoxFlat
		{
			BgColor = new Color(0.95f, 0.9f, 0.7f),
		});
		box.AddChild(_action);
	}

	private void BuildHotbar()
	{
		var bar = new HBoxContainer();
		bar.AddThemeConstantOverride("separation", 6);
		bar.AnchorLeft = bar.AnchorRight = 0.5f;
		bar.AnchorTop = bar.AnchorBottom = 1f;
		bar.OffsetLeft = -272f;
		bar.OffsetRight = 272f;
		bar.OffsetTop = -84f;
		bar.OffsetBottom = -16f;
		_root.AddChild(bar);

		_slots = new Label[Inventory.Slots];
		for (int i = 0; i < Inventory.Slots; i++)
		{
			var panel = new PanelContainer { CustomMinimumSize = new Vector2(62f, 62f) };
			panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
			{
				BgColor = new Color(0f, 0f, 0f, 0.45f),
				BorderColor = new Color(1f, 1f, 1f, 0.18f),
			BorderWidthLeft = 1,
				BorderWidthTop = 1,
				BorderWidthRight = 1,
				BorderWidthBottom = 1,
			});
			_slots[i] = MakeLabel("", 10, Colors.White, panel, center: true);
			bar.AddChild(panel);
		}
	}

	private void BuildLog()
	{
		// Fixed rect above the hotbar; text is rebuilt on every message.
		_log = new RichTextLabel
		{
			BbcodeEnabled = false,
			ScrollActive = false,
			MouseFilter = Control.MouseFilterEnum.Ignore,
		};
		_log.AnchorLeft = 0f;
		_log.AnchorRight = 0f;
		_log.AnchorTop = 1f;
		_log.AnchorBottom = 1f;
		_log.OffsetLeft = 16f;
		_log.OffsetRight = 336f;
		_log.OffsetTop = -160f;
		_log.OffsetBottom = -90f;
		_log.AddThemeFontSizeOverride("normal_font_size", 12);
		_log.AddThemeColorOverride("default_color", new Color(1f, 1f, 1f, 0.9f));
		_root.AddChild(_log);
	}

	/// <summary>Soft dark corners: the framed-poster look.</summary>
	private void BuildVignette()
	{
		var gradient = new Gradient();
		gradient.Colors = new[]
		{
			new Color(0.02f, 0.02f, 0.07f, 0f),
			new Color(0.02f, 0.02f, 0.07f, 0f),
			new Color(0.02f, 0.02f, 0.07f, 0.55f),
		};
		gradient.Offsets = new[] { 0f, 0.52f, 1f };

		_vignette = new TextureRect
		{
			Texture = new GradientTexture2D
			{
				Gradient = gradient,
				Fill = GradientTexture2D.FillEnum.Radial,
				FillFrom = new Vector2(0.5f, 0.5f),
				FillTo = new Vector2(1.0f, 0.55f),
				Width = 256,
				Height = 256,
			},
			ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
			StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
			MouseFilter = Control.MouseFilterEnum.Ignore,
		};
		_vignette.SetAnchorsPreset(Control.LayoutPreset.FullRect);
		_root.AddChild(_vignette);
	}

	private void BuildCraft()
	{
		_craftPanel = new PanelContainer { Visible = false };
		_craftPanel.AnchorLeft = _craftPanel.AnchorRight = 1f;
		_craftPanel.AnchorTop = 0.5f;
		_craftPanel.OffsetLeft = -280f;
		_craftPanel.OffsetRight = -16f;
		_craftPanel.OffsetTop = -150f;
		_craftPanel.OffsetBottom = 150f;
		_craftPanel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
		{
			BgColor = new Color(0f, 0f, 0f, 0.75f),
		});
		_root.AddChild(_craftPanel);

		var v = new VBoxContainer();
		v.AddThemeConstantOverride("separation", 10);
		_craftPanel.AddChild(v);

		MakeLabel("Крафт [Tab]", 16, Colors.White, v);

		_craftButtons = new Button[Crafting.All.Length];
		for (int i = 0; i < Crafting.All.Length; i++)
		{
			int index = i;
			var button = new Button
			{
				// Without focus the button cannot swallow Tab/Esc/Space keys.
				FocusMode = Control.FocusModeEnum.None,
			};
			button.Pressed += () => Craft(index);
			v.AddChild(button);
			_craftButtons[i] = button;
		}
	}

	private void BuildEnd()
	{
		_end = new ColorRect
		{
			Color = new Color(0f, 0f, 0f, 0.86f),
			Visible = false,
			MouseFilter = Control.MouseFilterEnum.Stop,
		};
		_end.SetAnchorsPreset(Control.LayoutPreset.FullRect);
		_root.AddChild(_end);

		var v = new VBoxContainer();
		v.SetAnchorsPreset(Control.LayoutPreset.FullRect);
		v.Alignment = BoxContainer.AlignmentMode.Center;
		v.AddThemeConstantOverride("separation", 14);
		_end.AddChild(v);

		_endTitle = MakeLabel("", 34, Colors.White, v, center: true);
		_endReason = MakeLabel("", 15, new Color(0.85f, 0.85f, 0.85f), v, center: true);
		_endRestart = MakeLabel("R — начать заново", 16, new Color(0.55f, 0.8f, 1f), v, center: true);
	}

	// ---------- Runtime ----------

	public override void _Process(double delta)
	{
		_hpBar.Value = _stats.Health;
		_hungerBar.Value = _stats.Hunger;
		_thirstBar.Value = _stats.Thirst;
		_staminaBar.Value = _stats.Stamina;
		_clock.Text = $"День {_game.Day} \u00b7 {_game.ClockText}{(_game.IsNight ? " \u00b7 ночь" : "")}";

		var current = _interactor.Target;
		if (current != null && !_game.IsGameOver)
		{
			_prompt.Text = current.Prompt(_player);
			_prompt.Visible = true;
			_action.Visible = _interactor.Progress > 0.01f;
			_action.Value = _interactor.Progress * 100f;
		}
		else
		{
			_prompt.Visible = false;
			_action.Visible = false;
		}
	}

	public override void _UnhandledInput(InputEvent @event)
	{
		if (@event.IsActionPressed("craft"))
			ToggleCraft();
		if (@event.IsActionPressed("toggle_mouse") && _craftPanel.Visible)
			ToggleCraft(); // Esc closes the crafting panel first
		if (@event.IsActionPressed("restart") && _game.IsGameOver)
			Restart();
	}

	private void ToggleCraft()
	{
		if (_game.IsGameOver)
			return;

		bool show = !_craftPanel.Visible;
		_craftPanel.Visible = show;
		if (show)
			RefreshCraft();
		Input.MouseMode = show ? Input.MouseModeEnum.Visible : Input.MouseModeEnum.Captured;
	}

	private void Craft(int index)
	{
		if (!Crafting.TryCraft(Crafting.All[index], _player))
			return;

		RefreshCraft();

		// Close the panel after a successful craft and return control to the player.
		if (!_game.IsGameOver && _craftPanel.Visible)
			ToggleCraft();
	}

	private void OnInventoryChanged()
	{
		RefreshHotbar();
		RefreshCraft();
	}

	private void RefreshHotbar()
	{
		for (int i = 0; i < Inventory.Slots; i++)
		{
			var stack = _inventory.Stacks[i];
			_slots[i].Text = stack.Count > 0 ? $"{Items.Name(stack.Item)}\n{stack.Count}" : "";
		}
	}

	private void RefreshCraft()
	{
		for (int i = 0; i < Crafting.All.Length; i++)
		{
			var recipe = Crafting.All[i];
			bool can = Crafting.CanAfford(recipe, _inventory);
			_craftButtons[i].Text = can
				? $"{recipe.Name}\n{recipe.CostText}"
				: $"{recipe.Name}\n{recipe.CostText} — мало";
			_craftButtons[i].Disabled = !can;
		}
	}

	private void AddLog(string text)
	{
		_logLines.Add(text);
		while (_logLines.Count > 4)
			_logLines.RemoveAt(0);
		_log.Text = string.Join("\n", _logLines);
	}

	/// <summary>Цифра изменения здоровья над головой: «+» зелёный, «−» красный.
	/// Выезжает вверх и гаснет ровно через секунду.</summary>
	private void ShowFloatingNumber(float delta)
	{
		bool heal = delta >= 0f;
		var label = new Label
		{
			Text = (heal ? "+" : "-") + Mathf.Abs(Mathf.Round(delta)),
			MouseFilter = Control.MouseFilterEnum.Ignore,
			ZIndex = 20,
		};
		label.AddThemeFontSizeOverride("font_size", 28);
		label.AddThemeColorOverride("font_color", heal ? new Color(0.35f, 0.95f, 0.4f) : new Color(0.95f, 0.28f, 0.22f));
		label.AddThemeColorOverride("font_outline_color", new Color(0f, 0f, 0f, 0.85f));
		label.AddThemeConstantOverride("outline_size", 7);
		_root.AddChild(label);

		// Точка над головой игрока в экранных координатах. В первом лице голова
		// стоит за камерой и проецируется неверно, поэтому для точки за камерой
		// берём фиксированное место над прицелом.
		Vector2 view = GetViewport().GetVisibleRect().Size;
		Vector2 at;
		Vector3 local = _interactor.ToLocal(_player.GlobalPosition + Vector3.Up * 2.05f);
		if (local.Z < 0f)
			at = _interactor.UnprojectPosition(_player.GlobalPosition + Vector3.Up * 2.05f);
		else
			at = view * 0.5f + new Vector2(0f, -90f);
		at.X -= label.GetMinimumSize().X * 0.5f;
		at.X = Mathf.Clamp(at.X, 8f, view.X - 70f);
		at.Y = Mathf.Clamp(at.Y, 64f, view.Y * 0.5f - 130f);
		label.Position = at;

		var tween = CreateTween();
		tween.SetParallel(true);
		tween.TweenProperty(label, "position:y", at.Y - 64f, 1f)
			.SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
		tween.TweenProperty(label, "modulate:a", 0f, 0.5f).SetDelay(0.5f);
		tween.TweenCallback(Callable.From(label.QueueFree)).SetDelay(1f);
	}

	private void ShowEnd(string title, string reason)
	{
		_endTitle.Text = title;
		_endReason.Text = $"{reason}\nТы продержался до дня {GameManager.Instance.Day}.";
		// Tint the backdrop: cool blue for victory, deep red for death.
		_end.Color = title.Contains("сбежал")
			? new Color(0.02f, 0.08f, 0.16f, 0.92f)
			: new Color(0.14f, 0.02f, 0.02f, 0.92f);
		_end.Visible = true;
		_craftPanel.Visible = false;
		Input.MouseMode = Input.MouseModeEnum.Visible;
	}

	private void Restart()
	{
		_game.Reset();
		GetTree().ReloadCurrentScene();
	}
}
