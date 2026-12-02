using Godot;
using System.Linq;

namespace LostIsland;

/// <summary>Entry point: places the player on the highest ground near the island center.</summary>
public partial class Main : Node3D
{
	public override void _Ready()
	{
		var world = GetNode<WorldGenerator>("World");
		var player = GetNode<PlayerController>("Player");

		// Search a ring around the center for the highest dry spot.
		float bestX = 0f, bestZ = 0f, bestH = float.MinValue;
		for (int a = 0; a < 16; a++)
		{
			float ang = a * Mathf.Tau / 16f;
			for (int r = 8; r <= 32; r += 4)
			{
				float x = Mathf.Cos(ang) * r;
				float z = Mathf.Sin(ang) * r;
				float h = world.SampleHeight(x, z);
				if (h > bestH)
				{
					bestH = h;
					bestX = x;
					bestZ = z;
				}
			}
		}

		player.Position = new Vector3(bestX, bestH + 1.2f, bestZ);

		// Clear resources that spawned on the player, then face the closest remaining tree.
		ResourceNode? nearest = null;
		float bestDist = float.MaxValue;
		foreach (Node child in world.GetChildren())
		{
			if (child is not ResourceNode res)
				continue;
			float dist = new Vector2(res.Position.X - bestX, res.Position.Z - bestZ).Length();
			if (dist < 5f)
			{
				res.QueueFree();
				continue;
			}
			if (res.Type == ResourceType.Tree && dist < bestDist)
			{
				bestDist = dist;
				nearest = res;
			}
		}

		if (nearest != null)
		{
			// Wake up next to the grove, facing it: the first tree is within reach.
			var dir = new Vector3(nearest.Position.X - bestX, 0f, nearest.Position.Z - bestZ).Normalized();
			float px = nearest.Position.X - dir.X * 2.4f;
			float pz = nearest.Position.Z - dir.Z * 2.4f;
			player.Position = new Vector3(px, world.SampleHeight(px, pz) + 1.2f, pz);
			player.LookAt(new Vector3(nearest.Position.X, player.Position.Y, nearest.Position.Z));
		}

		// QA helper: start with materials to verify the crafting chain.
		if (OS.GetCmdlineUserArgs().Contains("--debug-give"))
		{
			var inv = player.GetNode<Inventory>("Inventory");
			inv.Add(Item.Wood, 25);
			inv.Add(Item.Stone, 15);
			inv.Add(Item.Berries, 4);
			GD.Print("LOG: debug materials given");
		}

		GD.Print($"Player spawn: {player.Position}");
	}
}
