using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.UI;

namespace ZenithFocusLab;

/// <summary>All draws of one layer. Without the layers that were drawn inside of it, and without our own share.</summary>
/// <param name="Mod">Whose code draws it. A mod can also put its own hooks into the layers of the game, and that counts for the game here.</param>
internal sealed record LayerTime(string Name, string Mod)
{
	public long Calls, Bytes;
	public double Ticks, Longest;
}

/// <summary>Times every layer of the interface where the game draws it: a plain hook around GameInterfaceLayer.Draw.</summary>
internal static class LayerTimer
{
	private struct Entry
	{
		public GameInterfaceLayer Layer;
		public long Ticks, Bytes, InnerTicks, InnerBytes;
		public int Inner;
	}

	public static readonly MethodInfo Draw = typeof(GameInterfaceLayer).GetMethod(nameof(GameInterfaceLayer.Draw));

	private static readonly FieldInfo s_legacy = typeof(LegacyGameInterfaceLayer).GetField("_drawMethod", BindingFlags.Instance | BindingFlags.NonPublic);
	private static readonly DetourConfig s_outermost = new("ZenithFocusLab", int.MaxValue, null, null);

	// Only written down while drawing. Many mods make new layers for every frame, so names are looked up in between.
	private static readonly Entry[] s_entries = new Entry[8192];
	private static readonly Dictionary<(string, string), LayerTime> s_times = [];
	private static int s_count, s_open;
	private static bool s_running;
	private static Hook s_hook;

	/// <summary>Draws that did not fit, or came from another thread. They are not in the list.</summary>
	public static long Lost { get; private set; }

	public static bool IsHooked => s_hook != null;

	/// <summary>Only where hooks may move.</summary>
	public static void Hook() => s_hook ??= new Hook(Draw, Time, s_outermost);

	/// <summary>Everything, because the code behind the hook goes away. The layers belong to other mods.</summary>
	public static void Remove()
	{
		s_running = false;
		s_hook?.Dispose();
		s_hook = null;
		Clear();
	}

	public static void Start()
	{
		Clear();
		s_running = true;
	}

	public static void Stop() => s_running = false;

	private static void Clear()
	{
		Array.Clear(s_entries);
		s_times.Clear();
		(s_count, s_open, Lost) = (0, -1, 0);
	}

	/// <summary>Between two frames.</summary>
	public static void Collect(TimingCost cost)
	{
		for (int i = 0; i < s_count; i++) {
			ref Entry entry = ref s_entries[i];
			string mod = ModOf(entry.Layer);
			if (!s_times.TryGetValue((entry.Layer.Name, mod), out LayerTime time))
				s_times.Add((entry.Layer.Name, mod), time = new LayerTime(entry.Layer.Name, mod));
			double own = entry.Ticks - cost.Inside - entry.InnerTicks - entry.Inner * (cost.Total - cost.Inside);
			time.Calls++;
			time.Ticks += own;
			time.Longest = Math.Max(time.Longest, own);
			time.Bytes += entry.Bytes - entry.InnerBytes;
			entry = default;
		}
		(s_count, s_open) = (0, -1);
	}

	/// <summary>The longest first.</summary>
	public static LayerTime[] Take() => [.. s_times.Values.OrderByDescending(time => time.Ticks)];

	private static string ModOf(GameInterfaceLayer layer)
	{
		var code = (layer is LegacyGameInterfaceLayer ? s_legacy.GetValue(layer) as Delegate : null)?.Method.DeclaringType?.Assembly ?? layer.GetType().Assembly;
		return code == typeof(Main).Assembly ? "Terraria" : code.GetName().Name;
	}

	// ---- Our own share ----

	private const int CallsPerRound = 5000;

	/// <summary>With the same hook on a method that does nothing. Only where hooks may move, and before <see cref="Hook"/>.</summary>
	public static TimingCost MeasureCost()
	{
		var layer = new LegacyGameInterfaceLayer("", () => true);
		double without = Median(() => Loop(layer));
		using var hook = new Hook(((Func<GameInterfaceLayer, bool>)Nothing).Method, Time, s_outermost);
		try {
			double with = Median(() => {
				Start();
				return Loop(layer);
			});
			double inside = Median(() => {
				Start();
				Loop(layer);
				return s_entries.Take(s_count).Sum(entry => (double)entry.Ticks);
			});
			return new TimingCost(inside / CallsPerRound, Math.Max(with - without, inside) / CallsPerRound);
		}
		finally {
			Stop();
			Clear();
		}

		static double Median(Func<double> measure) => Enumerable.Range(0, 9).Select(_ => measure()).Order().ElementAt(4);
	}

	[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
	private static bool Nothing(GameInterfaceLayer layer) => true;

	[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
	private static double Loop(GameInterfaceLayer layer)
	{
		long start = Stopwatch.GetTimestamp();
		for (int i = 0; i < CallsPerRound; i++)
			Nothing(layer);
		return Stopwatch.GetTimestamp() - start;
	}

	// ---- The hook ----

	[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
	private static bool Time(Func<GameInterfaceLayer, bool> original, GameInterfaceLayer layer)
	{
		if (!s_running)
			return original(layer);
		if (!Program.IsMainThread || s_count == s_entries.Length) {
			Lost++;
			return original(layer);
		}
		int index = s_count++, around = s_open;
		s_open = index;
		long bytes = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
		try {
			return original(layer);
		}
		finally {
			long ticks = Stopwatch.GetTimestamp() - start;
			bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
			s_open = around;
			ref Entry entry = ref s_entries[index];
			(entry.Layer, entry.Ticks, entry.Bytes) = (layer, ticks, bytes);
			if (around >= 0) {
				ref Entry outer = ref s_entries[around];
				outer.InnerTicks += ticks;
				outer.InnerBytes += bytes;
				outer.Inner++;
			}
		}
	}
}
