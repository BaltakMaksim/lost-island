using System;

namespace LostIsland;

public class Recipe
{
	public string Name { get; init; } = "";
	public string CostText { get; init; } = "";
	public (Item Item, int Count)[] Cost { get; init; } = Array.Empty<(Item, int)>();
	public Action<PlayerController>? Action { get; init; }
	/// <summary>Требует стоять у воды (плот ставим только на воду).</summary>
	public bool NeedsWater { get; init; }
}

public static class Crafting
{
	public static readonly Recipe[] All =
	{
		new Recipe
		{
			Name = "Каменный топор",
			CostText = "дерево 3, камень 2",
			Cost = new[] { (Item.Wood, 3), (Item.Stone, 2) },
			Action = p =>
			{
				p.GetNode<Inventory>("Inventory").Add(Item.Axe);
				GameManager.Instance.Say("Топор грубый, но рубит.");
			},
		},
		new Recipe
		{
			// Дороже топора, но дешевле костра: кирка — камень с веткой, а не весь запас.
			Name = "Кирка",
			CostText = "камни 4, ветки 3",
			Cost = new[] { (Item.Stone, 4), (Item.Wood, 3) },
			Action = p =>
			{
				p.GetNode<Inventory>("Inventory").Add(Item.Pickaxe);
				GameManager.Instance.Say("Кирка тяжёлая. Валуны ей по зубам.");
			},
		},
		new Recipe
		{
			Name = "Костёр",
			CostText = "дерево 5, камень 3",
			Cost = new[] { (Item.Wood, 5), (Item.Stone, 3) },
			Action = p =>
			{
				var pos = p.GlobalPosition - p.GlobalTransform.Basis.Z * 2.5f;
				WorldGenerator.Instance.SpawnCampfire(pos);
			},
		},
		new Recipe
		{
			Name = "Съесть ягоды",
			CostText = "ягоды 1",
			Cost = new[] { (Item.Berries, 1) },
			Action = p => p.GetNode<PlayerStats>("Stats").Eat(18f),
		},
		new Recipe
		{
			// Плот больше не даёт победу: это переправа между островами.
			Name = "Плот",
			CostText = "дерево 15, камень 8 · только у воды",
			Cost = new[] { (Item.Wood, 15), (Item.Stone, 8) },
			NeedsWater = true,
			Action = p =>
			{
				var facing = -p.GlobalTransform.Basis.Z;
				if (!WorldGenerator.Instance.SpawnRaft(p.GlobalPosition, facing))
				{
					// Дёшево не отдаём: материалы возвращаем, если воды рядом нет.
					var inv = p.GetNode<Inventory>("Inventory");
					inv.Add(Item.Wood, 15);
					inv.Add(Item.Stone, 8);
					GameManager.Instance.Say("Плоту нужна вода — подойди к берегу.");
				}
			},
		},
	};

	public static bool CanAfford(Recipe recipe, Inventory inv)
	{
		foreach (var (item, count) in recipe.Cost)
			if (!inv.Has(item, count))
				return false;
		return true;
	}

	/// <summary>Нельзя ли крафт прямо сейчас (материалы + условия места).</summary>
	public static bool CanCraft(Recipe recipe, PlayerController player)
	{
		if (!CanAfford(recipe, player.GetNode<Inventory>("Inventory")))
			return false;
		if (recipe.NeedsWater && !WorldGenerator.Instance.IsNearWater(player.GlobalPosition))
			return false;
		return true;
	}

	public static string BlockedReason(Recipe recipe, PlayerController player)
	{
		if (recipe.NeedsWater && !WorldGenerator.Instance.IsNearWater(player.GlobalPosition))
			return "нужна вода рядом";
		if (!CanAfford(recipe, player.GetNode<Inventory>("Inventory")))
			return "мало материалов";
		return "";
	}

	public static bool TryCraft(Recipe recipe, PlayerController player)
	{
		var inv = player.GetNode<Inventory>("Inventory");
		if (!CanAfford(recipe, inv))
		{
			GameManager.Instance.Say($"Не хватает материалов для «{recipe.Name}».");
			return false;
		}
		if (recipe.NeedsWater && !WorldGenerator.Instance.IsNearWater(player.GlobalPosition))
		{
			GameManager.Instance.Say("Плот ставится только на воду — подойди к берегу.");
			return false;
		}

		foreach (var (item, count) in recipe.Cost)
			inv.Remove(item, count);

		recipe.Action?.Invoke(player);
		return true;
	}
}
