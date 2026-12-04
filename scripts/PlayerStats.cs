using Godot;

namespace LostIsland;

/// <summary>Survival stats node attached to the player.</summary>
public partial class PlayerStats : Node
{
	public const float MaxHealth = 100f;
	public const float MaxHunger = 100f;
	public const float MaxThirst = 100f;
	public const float MaxStamina = 100f;

	/// <summary>Full-to-empty durations in real seconds.</summary>
	private const float HungerDrainTime = 420f;
	private const float ThirstDrainTime = 300f;

	public float Health { get; private set; } = MaxHealth;
	public float Hunger { get; private set; } = MaxHunger;
	public float Thirst { get; private set; } = MaxThirst;
	public float Stamina { get; private set; } = MaxStamina;

	[Signal] public delegate void ChangedEventHandler();

	/// <summary>Разовое изменение здоровья: + лечение, − урон. Нужен HUD для
	/// плавающей цифры над головой.</summary>
	[Signal] public delegate void HealthDeltaEventHandler(float delta);

	public override void _Process(double delta)
	{
		if (GameManager.Instance.IsGameOver)
			return;

		var dt = (float)delta;
		Hunger = Mathf.Max(0f, Hunger - dt * MaxHunger / HungerDrainTime);
		Thirst = Mathf.Max(0f, Thirst - dt * MaxThirst / ThirstDrainTime);

		// Starvation / dehydration damage.
		if (Hunger <= 0f)
			Health -= dt * 1.5f;
		if (Thirst <= 0f)
			Health -= dt * 2.5f;

		// Freezing at night without a campfire nearby. First night is forgiving.
		var owner3d = GetParent<Node3D>();
		if (GameManager.Instance.IsNight && !GameManager.Instance.IsWarmAt(owner3d.GlobalPosition))
			Health -= dt * (GameManager.Instance.Day <= 1 ? 0.6f : 1.2f);

		if (Health <= 0f)
		{
			Health = 0f;
			var cause = Thirst <= 0f ? "Обезвоживание взяло тебя."
				: Hunger <= 0f ? "Голод взял тебя."
				: GameManager.Instance.IsNight ? "Холодная ночь взяла тебя."
				: "Ты не справился.";
			GameManager.Instance.Lose("Ты умер", $"День {GameManager.Instance.Day}. {cause}");
		}

		EmitSignal(SignalName.Changed);
	}

	public void Eat(float amount)
	{
		Hunger = Mathf.Min(MaxHunger, Hunger + amount);
		// Ягоды заживляют раны: +2 к здоровью.
		Heal(2f);
		GameManager.Instance.Say("Ты поел ягод. Не пир, но помогает.");
		EmitSignal(SignalName.Changed);
	}

	public void Drink(float amount)
	{
		Thirst = Mathf.Min(MaxThirst, Thirst + amount);
		GameManager.Instance.Say("Ты выпил воды. На вкус — как металл.");
		EmitSignal(SignalName.Changed);
	}

	public void Heal(float amount)
	{
		Health = Mathf.Min(MaxHealth, Health + amount);
		EmitSignal(SignalName.HealthDelta, amount);
		EmitSignal(SignalName.Changed);
	}

	public void Damage(float amount)
	{
		Health = Mathf.Max(0f, Health - amount);
		EmitSignal(SignalName.HealthDelta, -amount);
		EmitSignal(SignalName.Changed);
	}

	public void UpdateStamina(bool sprinting, float dt)
	{
		Stamina = Mathf.Clamp(sprinting ? Stamina - dt * 18f : Stamina + dt * 8f, 0f, MaxStamina);
	}
}
