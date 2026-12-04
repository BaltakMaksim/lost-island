using Godot;

namespace LostIsland;

/// <summary>Base for anything the player can act on with [E]. Lives on collision layer 2.</summary>
public abstract partial class Interactable : StaticBody3D
{
	public const int InteractLayer = 2;

	public virtual string Prompt(PlayerController player) => "Действие [E]";
	public virtual float WorkTime(PlayerController player) => 0.8f;

	/// <summary>Ложь — если для действия не хватает инструмента: полоска не растёт,
	/// но подсказка всё равно показывается и объясняет причину.</summary>
	public virtual bool CanUse(PlayerController player) => true;

	public abstract void Interact(PlayerController player);
}

public enum ResourceType
{
	Tree,
	Stone,
	Boulder,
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
			// Валун колется киркой в три захода, мелкий камень берётся с одного.
			ResourceType.Boulder => 3,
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

	/// <summary>Валун поддаётся только кирке — до неё он просто мешает идти.</summary>
	public override bool CanUse(PlayerController p)
		=> Type != ResourceType.Boulder || Inv(p).Has(Item.Pickaxe);

	public override string Prompt(PlayerController p)
	{
		if (_depleted)
			return "Пусто (пока что)";
		return Type switch
		{
			ResourceType.Tree => Inv(p).Has(Item.Axe) ? "Рубить дерево [E]" : "Ломать ветки [E] (с топором быстрее)",
			ResourceType.Boulder => Inv(p).Has(Item.Pickaxe) ? "Колоть валун [E]" : "Огромный камень. Нужна кирка",
			ResourceType.Stone => "Подобрать камень [E]",
			_ => "Собрать ягоды [E]",
		};
	}

	public override float WorkTime(PlayerController p) => Type switch
	{
		ResourceType.Tree => Inv(p).Has(Item.Axe) ? 0.55f : 1.1f,
		ResourceType.Boulder => 1.25f,
		ResourceType.Stone => 0.45f,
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
				if (!axe)
				{
					// Ветки ломаются только силой, поэтому достается рукам.
					p.GetNode<PlayerStats>("Stats").Damage(4f);
					GameManager.Instance.Say("Ветки ломаются тяжело, руки в крови.");
				}
				if (_hits >= _maxHits)
				{
					inv.Add(Item.Wood, axe ? 2 : 1);
					Deplete(90f);
					GameManager.Instance.Say("Дерево поддалось. Дров прибавилось.");
				}
				else if (axe)
				{
					GameManager.Instance.Say("Топор входит глубоко. Дерево.");
				}
				break;
			}
			case ResourceType.Boulder:
			{
				inv.Add(Item.Stone, 2);
				_hits++;
				if (_hits >= _maxHits)
				{
					inv.Add(Item.Stone, 3);
					Deplete(120f);
					GameManager.Instance.Say("Валун раскололся. Камень на все руки.");
				}
				else
				{
					GameManager.Instance.Say("Глубокий удар. Камень.");
				}
				break;
			}
			case ResourceType.Stone:
			{
				// Мелкий камень берётся с одного удара.
				inv.Add(Item.Stone, 1);
				Deplete(40f);
				GameManager.Instance.Say("Поднимаешь булыжник.");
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

/// <summary>Посадка на плот / высадка на берег.</summary>
public partial class RaftBoard : Interactable
{
	private readonly Raft _raft;

	public RaftBoard(Raft raft)
	{
		_raft = raft;
		Name = "RaftInteract";
	}

	public override void _Ready()
	{
		// Слой 4: луч интерактора его видит, а капсула игрока — нет,
		// иначе сфера вокруг плота не пустила бы на палубу.
		CollisionLayer = 4;
		CollisionMask = 0;
		AddChild(new CollisionShape3D { Shape = new SphereShape3D { Radius = 3.0f } });
	}

	public override string Prompt(PlayerController player)
	{
		bool aboard = _raft.IsAboard(player);
		float d = GlobalPosition.DistanceTo(player.GlobalPosition);
		if (aboard)
			return d < 7f ? "Прыгнуть в воду [E]" : "";
		return d < 3.4f ? "Сесть на плот [E]" : "";
	}

	public override void Interact(PlayerController player)
	{
		_raft.ToggleBoard(player);
	}
}

/// <summary>Костёр: отдых у огня спасает от голода и жажды.</summary>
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
