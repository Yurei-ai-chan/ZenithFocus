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

/// <summary>What one class took for a hook. The times are ticks of <see cref="Stopwatch"/>, without our own share.</summary>
/// <param name="Type">Null for all classes that belong to the entities themselves, a ModNPC or ModProjectile.</param>
/// <param name="PerWhole">Per call of the whole hook.</param>
internal readonly record struct OverrideTime(Type Type, double CallsPerUpdate, double Each, double PerUpdate, double PerWhole);

/// <summary>
/// Times all overrides of one hook where tModLoader calls them. The overrides themselves are not touched, so they run as
/// they always do: with the hooks of other mods, and compiled the way they were.
/// </summary>
/// <remarks>
/// The edit is in the loader's method. It keeps the arguments in local variables for a moment, because the clock has to
/// start right before the call. In every update only some of the calls are timed, and in some updates none.
/// </remarks>
internal static class HookTimer
{
	/// <summary>A local variable of the edited method.</summary>
	private struct Call
	{
		public object Target;
		public long Started;
		public int Position;
		public bool Counted;
	}

	public const int Groups = 4;

	/// <summary>The marks are in and only let everything pass.</summary>
	private const int Idle = Groups;

	private const BindingFlags Any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

	/// <summary>Who has the hooks, and what they call: what is there for every entity, and the entity's own class if it can have one.</summary>
	private static readonly (string Kind, Type Loader, Type Global, Type Own)[] s_kinds =
	[
		("NPC", typeof(NPCLoader), typeof(GlobalNPC), typeof(ModNPC)), ("Projectile", typeof(ProjectileLoader), typeof(GlobalProjectile), typeof(ModProjectile)),
		("Player", typeof(PlayerLoader), typeof(ModPlayer), null), ("System", typeof(SystemLoader), typeof(ModSystem), null),
	];

	private static ILHook s_hook;
	private static bool s_running;
	private static int s_mode;

	/// <summary>How many overrides are running, one inside of the other.</summary>
	private static int s_depth;

	/// <summary>The outermost of them.</summary>
	private static object s_outer;

	private static readonly HashSet<Type> s_throwing = [];
	private static long s_others;

	/// <summary>Places for the classes in the arrays. The first one is for the entities' own classes.</summary>
	private static readonly Dictionary<Type, int> s_places = [];
	private static readonly long[][] s_calls = [new long[1024], new long[1024], new long[1024], new long[1024]], s_ticks = [new long[1024], new long[1024], new long[1024], new long[1024]];

	public static long Others => Interlocked.Read(ref s_others);

	public static bool IsHooked => s_hook != null;

	/// <summary>Classes whose override ended with an exception. Such a call is not timed, because it does not come back to us.</summary>
	public static IReadOnlyCollection<Type> Throwing => s_throwing;

	/// <summary>
	/// All of the loaders' methods that this could be about. A caller with a copy of one would never come through our edit.
	/// </summary>
	public static IEnumerable<MethodInfo> All => s_kinds.SelectMany(kind => kind.Loader.GetMethods(Any).Where(method => Array.Exists(kind.Global.GetMethods(), each => each.IsVirtual && each.Name == method.Name)));

	/// <summary>In which mode an update is: the number of the group that is timed, or <see cref="Groups"/> when none is.</summary>
	public static int Mode => s_mode;

	/// <summary>Looks for the loader's method behind a name like NPC.PostAI.</summary>
	public static MethodInfo Find(string text, out string problem)
	{
		problem = "write a hook of NPCs, projectiles, players or systems, for example NPC.PostAI, Player.PostUpdate or System.PostUpdateWorld";
		string[] parts = text.Split(["::", "."], StringSplitOptions.RemoveEmptyEntries);
		if (parts.Length < 2 || Array.Find(s_kinds, kind => $"{kind.Kind}Loader".StartsWith(parts[^2], StringComparison.OrdinalIgnoreCase) && parts[^2].Length >= kind.Kind.Length) is not { Kind: not null } found)
			return null;
		var methods = found.Loader.GetMethods(Any).Where(method => method.Name.Equals(parts[^1], StringComparison.OrdinalIgnoreCase)).ToArray();
		if (methods.Length != 1) {
			problem = methods.Length == 0 ? $"{found.Loader.Name} has no {parts[^1]}" : $"{found.Loader.Name} has more than one {methods[0].Name}";
			return null;
		}
		problem = null;
		return methods[0];
	}

	/// <summary>The other way round: what to write for the hook that this method overrides, or null.</summary>
	public static string HookOf(MethodBase method) => s_kinds.Where(kind => method.IsVirtual && kind.Global.IsAssignableFrom(method.DeclaringType))
		.SelectMany(kind => kind.Loader.GetMethods(Any).Where(loader => loader.Name == method.Name).Select(loader => $"{kind.Kind}.{loader.Name}")).FirstOrDefault();

	/// <summary>
	/// Only where hooks may move, and never while the method is running. Throws when it does not call any overrides, or when
	/// the edit does not work.
	/// </summary>
	public static void Hook(MethodInfo loader) => s_hook ??= new ILHook(loader, il => AddMarks(il, loader.Name));

	/// <summary>Where <see cref="Hook"/> may be called. Returns false when another thread also calls the method. Then the edit stays.</summary>
	public static bool Unhook()
	{
		if (Others > 0)
			return false;
		Remove();
		return true;
	}

	/// <summary>Everything, because the code behind the hook goes away.</summary>
	public static void Remove()
	{
		s_running = false;
		s_hook?.Dispose();
		s_hook = null;
		// These belong to other mods.
		s_places.Clear();
		s_throwing.Clear();
		s_outer = null;
	}

	public static void Start()
	{
		s_places.Clear();
		s_throwing.Clear();
		foreach (long[] numbers in s_calls.Concat(s_ticks))
			Array.Clear(numbers);
		(s_mode, s_depth, s_running) = (Idle, 0, true);
	}

	public static void Stop() => s_running = false;

	/// <summary>Between two updates, when nothing of this is running. An override that threw an exception did not come back to us.</summary>
	public static void NextUpdate()
	{
		if (s_depth > 0)
			s_throwing.Add(s_outer.GetType());
		(s_mode, s_depth) = ((s_mode + 1) % (Groups + 1), 0);
	}

	/// <summary>The longest first.</summary>
	/// <param name="inside">What our own share is in every timed call, in ticks.</param>
	/// <param name="updates">How many there were in each mode.</param>
	/// <param name="wholes">How often the whole hook was called in each of them.</param>
	public static List<OverrideTime> Take(double inside, IReadOnlyList<int> updates, IReadOnlyList<long> wholes)
	{
		// Every call is in one of the groups, so the groups add up to an update in which all of them are timed.
		return [.. s_places.Select(place => (Type: place.Key, Index: place.Value)).Append((null, 0)).Select(place => {
			double calls = 0, perUpdate = 0, perWhole = 0, ticks = 0, all = 0;
			for (int group = 0; group < Groups; group++) {
				double net = s_ticks[group][place.Index] - s_calls[group][place.Index] * inside;
				ticks += net;
				all += s_calls[group][place.Index];
				if (updates[group] > 0)
					(calls, perUpdate) = (calls + (double)s_calls[group][place.Index] / updates[group], perUpdate + net / updates[group]);
				if (wholes[group] > 0)
					perWhole += net / wholes[group];
			}
			return (All: all, Time: new OverrideTime(place.Type, calls, all == 0 ? 0 : ticks / all, perUpdate, perWhole));
		}).Where(each => each.All > 0).Select(each => each.Time).OrderByDescending(time => time.PerWhole)];
	}

	// ---- Our own share ----

	private const int CallsPerRound = 20_000;

	private class Nothing
	{
		[MethodImpl(MethodImplOptions.NoInlining)]
		public virtual void Run(object argument)
		{
		}
	}

	/// <summary>
	/// Times calls of an empty override with the same marks, so what stays is only what an override does more than return.
	/// Only where hooks may move, and before <see cref="Hook"/>.
	/// </summary>
	/// <returns>What every timed call seems to take longer, and what the marks cost when they only let it pass. In ticks.</returns>
	public static (double Inside, double Passing) MeasureCost()
	{
		var target = new Nothing();
		double without = Median(() => Loop(target));
		using var hook = new ILHook(typeof(HookTimer).GetMethod(nameof(Loop), Any), il => AddMarks(il, nameof(Nothing.Run)));
		Start();
		double passing = Median(() => Loop(target));
		double inside = Median(() => {
			Start();
			NextUpdate();
			Loop(target);
			return (double)s_ticks[0].Sum() / s_calls[0].Sum() * CallsPerRound;
		});
		Stop();
		return (inside / CallsPerRound, Math.Max(0, passing - without) / CallsPerRound);

		static double Median(Func<double> measure) => Enumerable.Range(0, 9).Select(_ => measure()).Order().ElementAt(4);
	}

	[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
	private static double Loop(Nothing target)
	{
		long start = Stopwatch.GetTimestamp();
		for (int i = 0; i < CallsPerRound; i++)
			target.Run(target);
		return Stopwatch.GetTimestamp() - start;
	}

	// ---- The edit ----

	private static void AddMarks(ILContext il, string hook)
	{
		var call = new VariableDefinition(il.Import(typeof(Call)));
		il.Body.Variables.Add(call);
		il.Body.InitLocals = true;
		var cursor = new ILCursor(il);
		int found = 0;
		// Only the hook itself. Some of these methods also call others.
		bool own = false;
		while (cursor.TryGotoNext(MoveType.AfterLabel, code => code.OpCode == OpCodes.Callvirt && code.Operand is MethodReference method && method.Name == hook && IsOverridden(method, out own))) {
			MarkBefore(cursor, () => {
				cursor.Emit(OpCodes.Ldloca, call);
				cursor.Emit(OpCodes.Call, typeof(HookTimer).GetMethod(nameof(Enter), Any));
			});
			// Behind the call.
			cursor.Index++;
			cursor.Emit(OpCodes.Ldloca, call);
			cursor.Emit(OpCodes.Call, typeof(HookTimer).GetMethod(own ? nameof(ExitOwn) : nameof(Exit), Any));
			found++;
		}
		if (found == 0)
			throw new InvalidOperationException("it does not call overrides directly");
	}

	/// <summary>In front of the call that comes next. Its arguments wait in local variables, so the mark finds the object on the stack.</summary>
	internal static void MarkBefore(ILCursor cursor, Action mark)
	{
		var arguments = ((MethodReference)cursor.Next.Operand).Parameters.Select(parameter => new VariableDefinition(parameter.ParameterType)).ToArray();
		foreach (var argument in arguments)
			cursor.Body.Variables.Add(argument);
		foreach (var argument in arguments.Reverse())
			cursor.Emit(OpCodes.Stloc, argument);
		cursor.Emit(OpCodes.Dup);
		mark();
		foreach (var argument in arguments)
			cursor.Emit(OpCodes.Ldloc, argument);
	}

	/// <summary>Whether this is a call of the hook on a global class, or on the entity's own one.</summary>
	private static bool IsOverridden(MethodReference method, out bool own)
	{
		string type = method.DeclaringType.FullName.Replace('/', '+');
		own = s_kinds.Any(kind => kind.Own?.FullName == type);
		return own || type == typeof(Nothing).FullName || s_kinds.Any(kind => kind.Global.FullName == type);
	}

	// ---- The clock. As in MethodTimer ----

	[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
	private static void Enter(object target, ref Call call)
	{
		// The one before did not come back to us: some loaders catch the exceptions of an override and go on.
		if (call.Counted) {
			s_depth--;
			s_throwing.Add(call.Target.GetType());
		}
		(call.Started, call.Counted) = (0, false);
		if (!Program.IsMainThread) {
			Interlocked.Increment(ref s_others);
			return;
		}
		if (!s_running || s_mode == Idle)
			return;
		call.Counted = true;
		// Only the reference. Whoever looks at the object first pays for its memory, and that has to be the call.
		call.Target = target;
		// When an override runs the same hook for another entity, all of that is part of the override.
		if (s_depth++ > 0)
			return;
		s_outer = target;
		if (call.Position++ % Groups != s_mode)
			return;
		call.Started = Stopwatch.GetTimestamp();
	}

	[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
	private static void Exit(ref Call call)
	{
		long now = Stopwatch.GetTimestamp();
		if (!IsTimed(ref call))
			return;
		var type = call.Target.GetType();
		if (!s_places.TryGetValue(type, out int place)) {
			place = s_places.Count + 1;
			// There are not that many. It would only be left out.
			if (place < s_calls[0].Length)
				s_places.Add(type, place);
			else
				place = 0;
		}
		Book(place, now, ref call);
	}

	[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
	private static void ExitOwn(ref Call call)
	{
		long now = Stopwatch.GetTimestamp();
		if (IsTimed(ref call))
			Book(0, now, ref call);
	}

	private static bool IsTimed(ref Call call)
	{
		if (call.Counted)
			(call.Counted, s_depth) = (false, s_depth - 1);
		return call.Started != 0;
	}

	private static void Book(int place, long now, ref Call call)
	{
		s_calls[s_mode][place]++;
		s_ticks[s_mode][place] += now - call.Started;
	}
}
