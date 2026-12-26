using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using ZenithFocus;
using Terraria;
using Terraria.ModLoader;

namespace ZenithFocusLab;

/// <summary>Puts the counting hooks in and takes everything of this mod out, both on the main thread.</summary>
public sealed class ThreadSystem : ModSystem
{
	// All patches are there by now. Nothing has moved a hook yet, and this mod's own hook on DoDraw comes and goes as well.
	public override void PostSetupContent()
	{
		var moved = new List<(string, MethodInfo)> { ("ZenithFocusLab", typeof(Main).GetMethod("DoDraw", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, [typeof(GameTime)])) };
		if (PatchSwitch.FindGuard() is { } guard)
			moved.AddRange(PatchSwitch.HookedMethods(guard));
		HookMoment.OnMainThread(() => ThreadCount.Install(moved));
	}

	// Comes first when mods are unloaded, see GuardSystem.ClearWorld.
	public override void ClearWorld()
	{
		if (HookMoment.ModsAreLoading)
			HookMoment.OnMainThread(ZenithFocusLab.RemoveHooks);
	}
}
