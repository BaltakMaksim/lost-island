using Godot;

namespace LostIsland;

/// <summary>Polyfork packs colors into vertex colors (COLOR_0), but the Godot glTF
/// importer never turns on "vertex color as albedo", which renders models plain white.
/// Call <see cref="Enable"/> on any freshly instantiated Polyfork scene.</summary>
public static class VertexColors
{
	public static void Enable(Node root)
	{
		foreach (var node in root.FindChildren("*", "MeshInstance3D", true, false))
		{
			if (node is not MeshInstance3D instance || instance.MaterialOverride != null)
				continue;
			var mesh = instance.Mesh;
			if (mesh == null || mesh.GetSurfaceCount() == 0)
				continue;
			// Every Polyfork surface ships with COLOR_0, so the flag needs no format check.
			if (mesh.SurfaceGetMaterial(0) is StandardMaterial3D baseMat)
			{
				var mat = (StandardMaterial3D)baseMat.Duplicate();
				mat.VertexColorUseAsAlbedo = true;
				instance.MaterialOverride = mat;
			}
		}
	}
}
