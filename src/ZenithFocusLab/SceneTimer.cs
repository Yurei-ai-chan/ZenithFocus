using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using Mono.Cecil;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.ModLoader;

namespace ZenithFocusLab;

/// <summary>All timed calls of one method on one scene.</summary>
/// <param name="Question">The place of the method in <see cref="SceneTimer.Questions"/>.</param>
/// <param name="Ticks">Of <see cref="Stopwatch"/>, without our own share.</param>
internal readonly record struct SceneTime(ModSceneEffect Scene, int Question, long Calls, double Ticks, long Bytes);

/// <summary>
/// Times what tModLoader asks every ModSceneEffect in an update, where it asks. The scenes run as they always do, with the
/// hooks of other mods. The edit is in the loader's method, as in <see cref="HookTimer"/>.
/// </summary>
internal static class SceneTimer
{
	/// <summary>A local variable of the edited method.</summary>
	private struct Call
	{
		public ModSceneEffect Scene;
		public long Started, Bytes, Inner;
	}

	private struct Sum
	{
		public long Calls, Ticks, Bytes, Inner;
	}

	private const BindingFlags Any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

	public static readonly MethodInfo Update = typeof(SceneEffectLoader).GetMethod(nameof(SceneEffectLoader.UpdateSceneEffect));

	private static readonly List<string> s_questions = [];
	private static readonly Dictionary<ModSceneEffect, Sum[]> s_sums = [];
	private static ILHook s_hook;
	private static bool s_timing;
	private static long s_others;

	/// <summary>The names of the methods that get called, in the order of the loader's code.</summary>
	public static IReadOnlyList<string> Questions => s_questions;

	public static long Others => Interlocked.Read(ref s_others);

	public static bool IsHooked => s_hook != null;

	/// <summary>Only where hooks may move, and never while the method is running.</summary>
	public static void Hook() => s_hook ??= new ILHook(Update, AddMarks);

	/// <summary>Everything, because the code behind the hook goes away. The scenes belong to other mods.</summary>
	public static void Remove()
	{
		s_timing = false;
		s_hook?.Dispose();
		s_hook = null;
		s_sums.Clear();
		s_questions.Clear();
	}

	/// <summary>From nothing. The places are made here, so that no call pays for them.</summary>
	public static void Start(IEnumerable<ModSceneEffect> scenes)
	{
		s_sums.Clear();
		foreach (ModSceneEffect scene in scenes)
			s_sums[scene] = new Sum[s_questions.Count];
		s_timing = true;
	}

	/// <summary>Between two updates. While it is off, the marks let everything pass.</summary>
	public static void Switch(bool on) => s_timing = on;

	/// <param name="cost">Of one timed call.</param>
	/// <param name="inner">Of one call that a <see cref="MethodTimer"/> timed inside of it.</param>
	public static SceneTime[] Take(TimingCost cost, TimingCost inner) => [.. s_sums.SelectMany(scene => scene.Value.Select((sum, question) =>
		new SceneTime(scene.Key, question, sum.Calls, sum.Ticks - sum.Calls * cost.Inside - sum.Inner * inner.Total, sum.Bytes))).Where(time => time.Calls > 0)];

	// ---- Our own share ----

	private const int CallsPerRound = 20_000;

	[Autoload(false)]
	private sealed class Nothing : ModSceneEffect
	{
	}

	/// <summary>With the same marks around an empty scene. Only where hooks may move, and before <see cref="Hook"/>.</summary>
	/// <returns>What a timed call costs, and what the marks cost when they only let it pass. In ticks.</returns>
	public static (TimingCost Timed, double Passing) MeasureCost()
	{
		var scene = new Nothing();
		double without = Median(() => Loop(scene));
		using var hook = new ILHook(typeof(SceneTimer).GetMethod(nameof(Loop), Any), AddMarks);
		try {
			double passing = Median(() => Loop(scene));
			double with = Median(() => {
				Start([scene]);
				return Loop(scene);
			});
			double inside = Median(() => {
				Start([scene]);
				Loop(scene);
				return s_sums[scene].Sum(sum => (double)sum.Ticks);
			});
			return (new TimingCost(inside / CallsPerRound, Math.Max(with - without, inside) / CallsPerRound), Math.Max(0, passing - without) / CallsPerRound);
		}
		finally {
			Remove();
		}

		static double Median(Func<double> measure) => Enumerable.Range(0, 9).Select(_ => measure()).Order().ElementAt(4);
	}

	[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
	private static double Loop(ModSceneEffect scene)
	{
		long start = Stopwatch.GetTimestamp();
		for (int i = 0; i < CallsPerRound; i++)
			scene.IsSceneEffectActive(null);
		return Stopwatch.GetTimestamp() - start;
	}

	// ---- The edit ----

	private static void AddMarks(ILContext il)
	{
		var call = new VariableDefinition(il.Import(typeof(Call)));
		il.Body.Variables.Add(call);
		il.Body.InitLocals = true;
		s_questions.Clear();
		var cursor = new ILCursor(il);
		while (cursor.TryGotoNext(MoveType.AfterLabel, code => code.OpCode == OpCodes.Callvirt && code.Operand is MethodReference { DeclaringType: var type } && (type.FullName == typeof(ModSceneEffect).FullName || type.FullName == typeof(ModBiome).FullName))) {
			string name = ((MethodReference)cursor.Next.Operand).Name;
			if (!s_questions.Contains(name))
				s_questions.Add(name);
			HookTimer.MarkBefore(cursor, () => {
				cursor.Emit(OpCodes.Ldloca, call);
				cursor.Emit(OpCodes.Call, typeof(SceneTimer).GetMethod(nameof(Enter), Any));
			});
			cursor.Index++;
			cursor.Emit(OpCodes.Ldc_I4, s_questions.IndexOf(name));
			cursor.Emit(OpCodes.Ldloca, call);
			cursor.Emit(OpCodes.Call, typeof(SceneTimer).GetMethod(nameof(Exit), Any));
		}
		if (s_questions.Count == 0)
			throw new InvalidOperationException("it does not ask any scenes");
	}

	// ---- The clock ----

	[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
	private static void Enter(ModSceneEffect scene, ref Call call)
	{
		call.Started = 0;
		if (!s_timing)
			return;
		if (!Program.IsMainThread) {
			Interlocked.Increment(ref s_others);
			return;
		}
		call.Scene = scene;
		call.Inner = MethodTimer.TimedCalls;
		call.Bytes = GC.GetAllocatedBytesForCurrentThread();
		call.Started = Stopwatch.GetTimestamp();
	}

	[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
	private static void Exit(int question, ref Call call)
	{
		long now = Stopwatch.GetTimestamp();
		if (call.Started == 0)
			return;
		long bytes = GC.GetAllocatedBytesForCurrentThread();
		// One that came after the start is left out, and shows up in the rest.
		if (!s_sums.TryGetValue(call.Scene, out Sum[] sums))
			return;
		ref Sum sum = ref sums[question];
		sum.Calls++;
		sum.Ticks += now - call.Started;
		sum.Bytes += bytes - call.Bytes;
		sum.Inner += MethodTimer.TimedCalls - call.Inner;
	}
}
