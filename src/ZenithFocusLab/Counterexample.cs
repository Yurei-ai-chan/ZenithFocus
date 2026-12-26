using System;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.ModLoader;
using Terraria.ModLoader.Core;

namespace ZenithFocusLab;

/// <summary>
/// Brings about what the patch must not skip, and makes it skip that. If the comparison calls this the same, it cannot
/// see the difference in this scene, and its other results there mean nothing.
/// </summary>
internal abstract class Counterexample : IDisposable
{
	private const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

	private Hook hook;
	private bool careless;

	public static Counterexample For(PatchSwitch patch) => patch.Id switch {
		"idle-outline" => new VisibleOutline(patch.Decision("MaySkip")),
		"arena-cull" => new SmallerPicture(patch.Decision("Margin")),
		"shadow-scan" => new Blind(patch.Decision("Globals")),
		"segment-sprites" => new NoSegments(patch.Decision("IsGone")),
		"clear-rain" => new VisibleRain(patch.Decision("IsGone")),
		_ => null,
	};

	/// <summary>Call before every draw. The draws without the patch need the same situation.</summary>
	public void Prepare(bool on)
	{
		careless = on;
		Provoke();
	}

	/// <summary>Everything else that <see cref="Prepare"/> did goes away when the state is put back.</summary>
	public void Reset() => careless = false;

	public void Dispose() => hook?.Dispose();

	protected virtual void Provoke()
	{
	}

	private bool Answer(bool answer) => careless || answer;

	/// <summary>The outline fully visible, but its picture without tiles.</summary>
	private sealed class VisibleOutline : Counterexample
	{
		private readonly ModSystem system;
		private readonly FieldInfo fade;

		public VisibleOutline(MethodInfo decision)
		{
			Mod mod = ModLoader.GetMod("CalamityHunt");
			system = mod.GetContent<ModSystem>().Single(system => system.GetType().Name == "TileEdgeHighlight");
			fade = system.GetType().GetField("_fade", Any);
			hook = new Hook(decision, (Func<float, bool> original, float value) => Answer(original(value)));
		}

		protected override void Provoke() => fade.SetValue(system, 1f);
	}

	/// <summary>Finds nothing in any projectile, so nothing casts a shadow. One of the weapons with a shadow has to be in use.</summary>
	private sealed class Blind : Counterexample
	{
		private delegate EntityGlobalsEnumerator<GlobalProjectile> Search(Projectile projectile);

		private delegate EntityGlobalsEnumerator<GlobalProjectile> SearchHook(Search original, Projectile projectile);

		public Blind(MethodInfo decision) => hook = new Hook(decision, new SearchHook((original, projectile) => {
			// Also when the answer is not used: it counts that something was skipped.
			var found = original(projectile);
			return careless ? new([], projectile) : found;
		}));
	}

	/// <summary>Draws neither form of the Devourer of Gods. It has to be in its second phase and on the screen.</summary>
	private sealed class NoSegments : Counterexample
	{
		public NoSegments(MethodInfo decision) => hook = new Hook(decision, (Func<float, bool> original, float strength) => Answer(original(strength)));
	}

	/// <summary>The rain of the Old Duke as strong as it gets, but not drawn. It does not need the Old Duke.</summary>
	private sealed class VisibleRain : Counterexample
	{
		private readonly ModSystem rain = ModLoader.GetMod("CalamityMod").GetContent<ModSystem>().Single(system => system.GetType().Name == "NuclearTorrentForeground");
		private readonly FieldInfo strength;
		private readonly float strongest;

		public VisibleRain(MethodInfo decision)
		{
			strength = rain.GetType().BaseType.GetField("Intensity", Any);
			strongest = (float)rain.GetType().GetProperty("IntensityMaximum", Any).GetValue(rain);
			hook = new Hook(decision, (Func<Color, bool> original, Color color) => Answer(original(color)));
		}

		protected override void Provoke() => strength.SetValue(rain, strongest);
	}

	/// <summary>Leaves out what is at the edges of the screen too, as if the picture ended earlier. The arena has to reach the edge.</summary>
	private sealed class SmallerPicture : Counterexample
	{
		private const float Missing = 200;

		public SmallerPicture(MethodInfo decision) => hook = new Hook(decision, (Func<float> original) => careless ? -Missing : original());
	}
}
