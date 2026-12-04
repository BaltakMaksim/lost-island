using Godot;

namespace LostIsland;

public enum Item
{
	Wood,
	Stone,
	Berries,
	Axe,
	Pickaxe,
	CampfireKit,
}

public static class Items
{
	public static string Name(Item item) => item switch
	{
		Item.Wood => "Дерево",
		Item.Stone => "Камень",
		Item.Berries => "Ягоды",
		Item.Axe => "Топор",
		Item.Pickaxe => "Кирка",
		Item.CampfireKit => "Костёр",
		_ => "?",
	};

	public static string Icon(Item item) => item switch
	{
		Item.Wood => "🪵",
		Item.Stone => "🪨",
		Item.Berries => "🫐",
		Item.Axe => "🪓",
		Item.Pickaxe => "⛏️",
		Item.CampfireKit => "🔥",
		_ => "?",
	};

	public static int MaxStack(Item item) => item switch
	{
		Item.Axe => 1,
		Item.Pickaxe => 1,
		Item.CampfireKit => 3,
		_ => 50,
	};
}

/// <summary>Simple stacked inventory node owned by the player.</summary>
public partial class Inventory : Node
{
	public const int Slots = 8;

	public struct Stack
	{
		public Item Item;
		public int Count;
	}

	public Stack[] Stacks { get; } = new Stack[Slots];

	[Signal] public delegate void ChangedEventHandler();

	public bool Add(Item item, int count = 1)
	{
		int max = Items.MaxStack(item);

		for (int i = 0; i < Slots; i++)
		{
			if (Stacks[i].Item == item && Stacks[i].Count > 0 && Stacks[i].Count < max)
			{
				int take = Mathf.Min(count, max - Stacks[i].Count);
				Stacks[i].Count += take;
				count -= take;
			}
		}

		for (int i = 0; i < Slots && count > 0; i++)
		{
			if (Stacks[i].Count == 0)
			{
				int take = Mathf.Min(count, max);
				Stacks[i] = new Stack { Item = item, Count = take };
				count -= take;
			}
		}

		if (count < 1)
		{
			EmitSignal(SignalName.Changed);
			return true;
		}
		return false;
	}

	public bool Remove(Item item, int count = 1)
	{
		if (Count(item) < count)
			return false;

		for (int i = 0; i < Slots && count > 0; i++)
		{
			if (Stacks[i].Item != item)
				continue;
			int take = Mathf.Min(count, Stacks[i].Count);
			Stacks[i].Count -= take;
			count -= take;
			if (Stacks[i].Count == 0)
				Stacks[i] = default;
		}

		EmitSignal(SignalName.Changed);
		return true;
	}

	public int Count(Item item)
	{
		int total = 0;
		for (int i = 0; i < Slots; i++)
			if (Stacks[i].Item == item)
				total += Stacks[i].Count;
		return total;
	}

	public bool Has(Item item, int count = 1) => Count(item) >= count;
}
