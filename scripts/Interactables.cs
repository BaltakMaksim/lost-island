using Godot;

namespace LostIsland;

/// <summary>Base for anything the player can act on with [E]. Lives on collision layer 2.</summary>
public abstract partial class Interactable : StaticBody3D
{
	public const int InteractLayer = 2;

	public virtual string Prompt(PlayerController player) => "Действие [E]";
	public virtual float WorkTime(PlayerController player) => 0.8f;
	public abstract void Interact(PlayerController player);
}

public enum ResourceType
{
	Tree,
	Stone,
	Bush,
}

/// <summary>Choppable/chippable resource with respawn.</summary>
public partial class ResourceNode : Interactable
{
	public ResourceType Type { get; set; } = ResourceType.Tree;

	private int _hits;
	private int _maxHits = 3;
	private bool _depleted;
	private float _respawnLeft;

	public override void _Ready()
	{
		CollisionLayer = InteractLayer;
		_maxHits = Type switch
		{
			ResourceType.Tree => 4,
			ResourceType.Stone => 3,
			_ => 1,
		};
	}

	public override void _Process(double delta)
	{
		if (!_depleted)
			return;
		if ((_respawnLeft -= (float)delta) > 0f)
			return;

		_depleted = false;
		_hits = 0;
		// Recursive: foliage hangs under a sway node. `owned: false` is required —
		// meshes built in code are not scene-owned and the default skips them.
		foreach (var child in FindChildren("*", "MeshInstance3D", true, false))
			if (child is MeshInstance3D m)
				m.Visible = true;
	}

	private static Inventory Inv(PlayerController p) => p.GetNode<Inventory>("Inventory");

	public override string Prompt(PlayerController p)
	{
		if (_depleted)
			return "Пусто (пока что)";
		return Type switch
		{
			ResourceType.Tree => Inv(p).Has(Item.Axe) ? "Рубить дерево [E]" : "Ломать ветки [E] (с топором быстрее)",
			ResourceType.Stone => "Колоть камень [E]",
			_ => "Собрать ягоды [E]",
		};
	}

	public override float WorkTime(PlayerController p) => Type switch
	{
		ResourceType.Tree => Inv(p).Has(Item.Axe) ? 0.55f : 1.1f,
		ResourceType.Stone => 1.1f,
		_ => 0.6f,
	};

	public override void Interact(PlayerController p)
	{
		if (_depleted)
			return;

		var inv = Inv(p);
		switch (Type)
		{
			case ResourceType.Tree:
			{
				bool axe = inv.Has(Item.Axe);
				inv.Add(Item.Wood, axe ? 2 : 1);
				_hits++;
				if (_hits >= _maxHits)
				{
					inv.Add(Item.Wood, axe ? 2 : 1);
					Deplete(90f);
					GameManager.Instance.Say("Дерево поддалось. Дров прибавилось.");
				}
				else
				{
					GameManager.Instance.Say(axe ? "Топор входит глубоко. Дерево." : "Голыми руками. Медленно, но дерево есть дерево.");
				}
				break;
			}
			case ResourceType.Stone:
			{
				inv.Add(Item.Stone, 1);
				_hits++;
				if (_hits >= _maxHits)
				{
					inv.Add(Item.Stone, 1);
					Deplete(120f);
					GameManager.Instance.Say("Камень рассыпался.");
				}
				else
				{
					GameManager.Instance.Say("Откалываешь кусок. Камень.");
				}
				break;
			}
			default:
			{
				inv.Add(Item.Berries, 2);
				Deplete(60f);
				GameManager.Instance.Say("Горсть ягод.");
				break;
			}
		}
	}

	private void Deplete(float respawnSeconds)
	{
		_depleted = true;
		_respawnLeft = respawnSeconds;
		foreach (var child in FindChildren("*", "MeshInstance3D", true, false))
			if (child is MeshInstance3D m)
				m.Visible = false;
	}
}

/// <summary>The sea itself: drinkable, but untreated. Layer 4: pickable, but not solid.</summary>
public partial class WaterSource : Interactable
{
	public override void _Ready() => CollisionLayer = 4;

	public override string Prompt(PlayerController player) => "Пить [E]";

	public override float WorkTime(PlayerController player) => 0.7f;

	public override void Interact(PlayerController player)
	{
		var stats = player.GetNode<PlayerStats>("Stats");
		stats.Drink(45f);
		stats.Damage(2f);
	}
}

/// <summary>Built by the player. Warmth at night, a place to heal.</summary>
public partial class Campfire : Interactable
{
	public override void _Ready()
	{
		CollisionLayer = InteractLayer;
		GameManager.Instance.RegisterCampfire(this);
	}

	public override void _ExitTree()
	{
		if (GameManager.Instance != null)
			GameManager.Instance.UnregisterCampfire(this);
	}

	public override string Prompt(PlayerController player) => "Согреться [E]";

	public override float WorkTime(PlayerController player) => 0.5f;

	public override void Interact(PlayerController player)
	{
		player.GetNode<PlayerStats>("Stats").Heal(15f);
		GameManager.Instance.Say("Греешь руки у огня. Боль чуть отступает.");
	}
}
