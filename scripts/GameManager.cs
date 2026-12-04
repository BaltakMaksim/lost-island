using Godot;
using System.Collections.Generic;
using System.Linq;

namespace LostIsland;

/// <summary>Autoload: game state, day/night time, messages, win/lose.</summary>
public partial class GameManager : Node
{
	public static GameManager Instance { get; private set; } = null!;

	[Signal] public delegate void MessageEventHandler(string text);
	[Signal] public delegate void GameOverEventHandler(string title, string reason);

	/// <summary>Real seconds per in-game day.</summary>
	public const float SecondsPerDay = 300f;

	/// <summary>0..1, 0.0 = midnight, 0.5 = noon.</summary>
	public float TimeOfDay { get; private set; } = 0.32f;
	public int Day { get; private set; } = 1;
	public bool IsNight => TimeOfDay < 0.23f || TimeOfDay > 0.77f;
	public bool IsGameOver { get; private set; }

	private readonly List<Campfire> _campfires = new();
	private bool _eveningWarned;
	private bool _Frozen; // debug only: hold the clock to judge the light

	public override void _EnterTree()
	{
		Instance = this;
		if (OS.GetCmdlineUserArgs().Contains("--debug-night"))
			TimeOfDay = 0.82f; // 19:40, dark
		if (OS.GetCmdlineUserArgs().Contains("--debug-dusk"))
		{
			TimeOfDay = 0.735f; // 17:38, sun just above the ridge
			_Frozen = true; // hold the light so the look can be judged
		}
		if (OS.GetCmdlineUserArgs().Contains("--debug-noon"))
		{
			TimeOfDay = 0.5f; // 12:00, full daylight
			_Frozen = true;
		}
	}

	public override void _Process(double delta)
	{
		if (IsGameOver || _Frozen)
			return;

		TimeOfDay += (float)(delta / SecondsPerDay);
		if (TimeOfDay >= 1f)
		{
			TimeOfDay -= 1f;
			Day++;
			_eveningWarned = false;
			Say($"День {Day}. Ты всё ещё жив.");
		}

		if (!_eveningWarned && TimeOfDay > 0.69f) // ~16:30
		{
			_eveningWarned = true;
			Say("Вечереет. Ночью без костра замёрзнешь: [Tab] → Костёр (дерево 5, камень 3).");
		}
	}

	public string ClockText => $"{(int)(TimeOfDay * 24f):00}:{(int)(TimeOfDay * 24f % 1f * 60f):00}";

	public void Reset()
	{
		TimeOfDay = 0.32f;
		Day = 1;
		IsGameOver = false;
		_eveningWarned = false;
		_campfires.Clear();
	}

	public void Say(string text)
	{
		GD.Print($"LOG: {text}");
		EmitSignal(SignalName.Message, text);
	}

	public void Win(string title, string reason) => End(title, reason);
	public void Lose(string title, string reason) => End(title, reason);

	private void End(string title, string reason)
	{
		if (IsGameOver)
			return;
		IsGameOver = true;
		EmitSignal(SignalName.GameOver, title, reason);
	}

	public void RegisterCampfire(Campfire fire) => _campfires.Add(fire);
	public void UnregisterCampfire(Campfire fire) => _campfires.Remove(fire);

	public bool IsWarmAt(Vector3 position)
	{
		foreach (var fire in _campfires)
			if (fire.GlobalPosition.DistanceTo(position) < 7f)
				return true;
		return false;
	}
}
