using System;
using System.Linq;
using System.Reflection;
using Terraria.IO;
using Terraria.ModLoader;
using Terraria.ModLoader.Core;

namespace ZenithFocusLoad;

/// <summary>
/// Goes into the small extra worlds that SubworldLibrary gives to other mods, because some bosses are only fought there. The library
/// is looked up by name, so this mod also loads without it. It saves the world it leaves, which is a test world like all others here.
/// </summary>
internal static class Subworlds
{
	private const BindingFlags Any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

	private static Type system;
	private static FieldInfo current, main;

	private static bool Found()
	{
		if (system == null && ModLoader.TryGetMod("SubworldLibrary", out Mod library)) {
			system = library.Code.GetType("SubworldLibrary.SubworldSystem");
			current = system?.GetField("current", Any);
			main = system?.GetField("main", Any);
		}
		return current != null && main != null;
	}

	/// <summary>Full name of the subworld the player is in, or null.</summary>
	public static string Current => Found() && current.GetValue(null) is ModType world ? world.FullName : null;

	/// <summary>Name of the world the player came from. A subworld has a name of its own.</summary>
	public static string MainName => Found() ? (main.GetValue(null) as WorldFileData)?.Name : null;

	/// <summary>Some mods prepare things first in a method of their own.</summary>
	public static bool Enter(string name)
	{
		string[] parts = name.Split('/');
		if (!Found() || Current != null || parts.Length != 2 || !ModLoader.TryGetMod(parts[0], out Mod mod))
			return false;
		Type type = AssemblyManager.GetLoadableTypes(mod.Code).FirstOrDefault(t => t.Name == parts[1] && !t.IsAbstract && typeof(ModType).IsAssignableFrom(t));
		if (type == null)
			return false;
		if (type.GetMethod("EnterWorld", Any, Type.EmptyTypes) is MethodInfo own) {
			own.Invoke(null, null);
			return true;
		}
		return system.GetMethod("Enter", Any, new[] { typeof(string) })?.Invoke(null, new object[] { name }) is true;
	}

	public static bool Exit()
	{
		if (Current == null)
			return false;
		system.GetMethod("Exit", Any, Type.EmptyTypes)?.Invoke(null, null);
		return true;
	}

	public static void Unload()
	{
		system = null;
		current = main = null;
	}
}
