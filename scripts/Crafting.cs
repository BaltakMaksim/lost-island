using System;

namespace LostIsland;

public class Recipe
{
	public string Name { get; init; } = "";
	public string CostText { get; init; } = "";
	public (Item Item, int Count)[] Cost { get; init; } = Array.Empty<(Item, int)>();
	public Action<PlayerController>? Action { get; init; }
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
			Name = "ПЛОТ — побег",
			CostText = "дерево 15, камень 8",
			Cost = new[] { (Item.Wood, 15), (Item.Stone, 8) },
			Action = _ => GameManager.Instance.Win(
				"Ты сбежал!",
				$"День {GameManager.Instance.Day}. Плот уносит тебя за горизонт. " +
				"Остров остаётся позади — со всем, что ты на нём сделал."),
		},
	};

	public static bool CanAfford(Recipe recipe, Inventory inv)
	{
		foreach (var (item, count) in recipe.Cost)
			if (!inv.Has(item, count))
				return false;
		return true;
	}

	public static bool TryCraft(Recipe recipe, PlayerController player)
	{
		var inv = player.GetNode<Inventory>("Inventory");
		if (!CanAfford(recipe, inv))
		{
			GameManager.Instance.Say($"Не хватает материалов для «{recipe.Name}».");
			return false;
		}

		foreach (var (item, count) in recipe.Cost)
			inv.Remove(item, count);

		recipe.Action?.Invoke(player);
		return true;
	}
}
