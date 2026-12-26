using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using Mono.Cecil;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using MonoMod.Utils;
using Terraria;

namespace ZenithFocusLab;

/// <summary>What timing one call costs, in ticks of <see cref="Stopwatch"/>.</summary>
/// <param name="Inside">The part between the two looks at the clock. Every call seems to take that much longer.</param>
/// <param name="Total">All of it. That is what a timed method adds to its caller.</param>
internal readonly record struct TimingCost(double Inside, double Total);

/// <summary>
/// Times every call of one method, for when a profiler cannot be right: that one only looks at certain places in the code,
/// and gives the time to whatever is nearest.
/// </summary>
/// <remarks>
/// The edit goes in last, around the code of the method and all edits of other mods. It only adds a local variable, two
/// calls and a finally block, so it does not depend on parameters or on what the method returns.
/// ZenithFocus turns a patch off when somebody edits a method it has hooked. There the clock goes around the method, with
/// a plain hook that is outside of all others.
/// </remarks>
internal sealed class MethodTimer
{
	/// <summary>A local variable of the timed method.</summary>
	private struct Call
	{
		public bool Timed;
		public long Before, Bytes, Started;
	}

	private static readonly DetourConfig s_outermost = new("ZenithFocusLab", int.MaxValue, null, null);

	// The edited methods know their timer by its place here. So none is ever taken out, only used again.
	private static MethodTimer[] s_timers = [];

	/// <summary>Timed calls of all methods.</summary>
	private static long s_calls;

	private readonly int index;
	private ILHook hook;
	private Hook outside;
	private bool running;
	private int depth;
	private long calls, nested, ticks, inner, bytes, longest, longestInner, others;

	public MethodBase Method { get; }

	private MethodTimer(MethodBase method, int index) => (Method, this.index) = (method, index);

	/// <summary>Calls that were timed. Those inside another call of the same method are in <see cref="Nested"/>.</summary>
	public long Calls => calls;

	public long Nested => nested;

	/// <summary>Allocated during the timed calls, by everything they called too.</summary>
	public long Bytes => bytes;

	/// <summary>Calls from other threads since the hook went in. They are not timed.</summary>
	public long Others => Interlocked.Read(ref others);

	public bool IsHooked => hook != null || outside != null;

	/// <summary>The hooks of others around the method are part of the time.</summary>
	public bool IsOutside => outside != null;

	/// <summary>Of all timers together, for others who have to take off what these cost.</summary>
	public static long TimedCalls => s_calls;

	public static MethodTimer For(MethodBase method)
	{
		if (Array.Find(s_timers, timer => timer.Method == method) is { } known)
			return known;
		var timer = new MethodTimer(method, s_timers.Length);
		s_timers = [.. s_timers, timer];
		return timer;
	}

	/// <summary>Only where hooks may move, and never while the method is running. Throws when the method cannot be edited.</summary>
	/// <param name="around">Around the method and all hooks on it. It costs a little more, see <see cref="MeasureCost"/>.</param>
	public void Hook(bool around = false)
	{
		if (IsHooked)
			return;
		if (around)
			outside = new Hook(Method, FindOutside(Method) ?? throw new NotSupportedException("it takes or returns references, or too many arguments"), new Outside(index), s_outermost);
		else
			hook = new ILHook(Method, il => Surround(il, index));
	}

	/// <summary>
	/// Where <see cref="Hook"/> may be called. Returns false and leaves the hook in place when another thread has called the
	/// method, because it may be doing that right now.
	/// </summary>
	public bool Unhook()
	{
		if (Others > 0)
			return false;
		Remove();
		return true;
	}

	/// <summary>Everything, because the code behind the hooks goes away.</summary>
	public static void RemoveAll() => Array.ForEach(s_timers, timer => timer.Remove());

	private void Remove()
	{
		running = false;
		hook?.Dispose();
		outside?.Dispose();
		(hook, outside) = (null, null);
	}

	public void Start()
	{
		calls = nested = ticks = inner = bytes = longest = longestInner = 0;
		running = true;
	}

	public void Stop() => running = false;

	/// <summary>All timed calls together, without our own share. In milliseconds.</summary>
	public double Milliseconds(TimingCost cost) => ToMs(WithoutUs(ticks, calls, inner, cost));

	/// <summary>The same with it.</summary>
	public double RawMilliseconds => ToMs(ticks);

	public double LongestMs(TimingCost cost) => ToMs(WithoutUs(longest, Math.Min(calls, 1), longestInner, cost));

	/// <param name="inner">Timed calls, of this or other methods, that ran inside of these.</param>
	public static double WithoutUs(long ticks, long calls, long inner, TimingCost cost) => ticks - calls * cost.Inside - inner * cost.Total;

	public static double ToMs(double ticks) => ticks * 1000 / Stopwatch.Frequency;

	/// <summary>Changing these while we use them would never end.</summary>
	public static bool Needs(MethodBase method) => method.DeclaringType == typeof(MethodTimer) || method == typeof(Program).GetProperty(nameof(Program.IsMainThread)).GetMethod;

	// ---- Our own share ----

	private const int CallsPerRound = 20_000;

	/// <summary>
	/// Times an empty method with the same edit. It does nothing else and everything is in the CPU's caches, so in the game
	/// it can only be more. Only where hooks may move.
	/// </summary>
	/// <param name="around">As for <see cref="Hook"/>.</param>
	public static TimingCost MeasureCost(bool around = false)
	{
		var timer = For(((Action)Empty).Method);
		double without = Median(() => Loop(CallsPerRound));
		timer.Hook(around);
		try {
			double with = Median(() => {
				timer.Start();
				return Loop(CallsPerRound);
			});
			double inside = Median(() => {
				timer.Start();
				Loop(CallsPerRound);
				return timer.ticks;
			});
			return new TimingCost(inside / CallsPerRound, Math.Max(with - without, inside) / CallsPerRound);
		}
		finally {
			timer.Remove();
		}

		static double Median(Func<long> measure) => Enumerable.Range(0, 9).Select(_ => (double)measure()).Order().ElementAt(4);
	}

	[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
	private static void Empty()
	{
	}

	[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
	private static long Loop(int times)
	{
		long start = Stopwatch.GetTimestamp();
		for (int i = 0; i < times; i++)
			Empty();
		return Stopwatch.GetTimestamp() - start;
	}

	// ---- The edit ----

	private static void Surround(ILContext il, int index)
	{
		var body = il.Body;
		var code = body.Instructions;
		if (code.Any(each => each.OpCode == OpCodes.Jmp))
			throw new NotSupportedException("it continues in another method");
		foreach (var each in code) {
			// Some of them have further to go now.
			if (each.OpCode.OperandType == OperandType.ShortInlineBrTarget)
				each.OpCode = each.OpCode.ToLongOp();
			// Not possible inside of a try block, and only there to save stack.
			else if (each.OpCode == OpCodes.Tail)
				each.OpCode = OpCodes.Nop;
		}

		var returns = il.Method.ReturnType;
		while (returns is IModifierType modified)
			returns = modified.ElementType;
		var result = returns.MetadataType == MetadataType.Void ? null : new VariableDefinition(returns);
		var call = new VariableDefinition(il.Import(typeof(Call)));
		body.Variables.Add(call);
		if (result != null)
			body.Variables.Add(result);

		var processor = il.IL;
		var first = code[0];
		var end = result == null ? processor.Create(OpCodes.Ret) : processor.Create(OpCodes.Ldloc, result);
		foreach (var each in code.Where(each => each.OpCode == OpCodes.Ret).ToArray()) {
			// Changed in place, because others may jump to it.
			if (result == null) {
				(each.OpCode, each.Operand) = (OpCodes.Leave, end);
				continue;
			}
			(each.OpCode, each.Operand) = (OpCodes.Stloc, result);
			processor.InsertAfter(each, processor.Create(OpCodes.Leave, end));
		}

		// Jumps back to the first instruction do not come through here again.
		processor.InsertBefore(first, processor.Create(OpCodes.Ldc_I4, index));
		processor.InsertBefore(first, processor.Create(OpCodes.Ldloca, call));
		processor.InsertBefore(first, processor.Create(OpCodes.Call, il.Import(Own(nameof(Enter)))));

		var last = processor.Create(OpCodes.Ldc_I4, index);
		foreach (var handler in body.ExceptionHandlers.Where(handler => handler.HandlerEnd == null))
			handler.HandlerEnd = last;
		processor.Append(last);
		processor.Append(processor.Create(OpCodes.Ldloca, call));
		processor.Append(processor.Create(OpCodes.Call, il.Import(Own(nameof(Exit)))));
		processor.Append(processor.Create(OpCodes.Endfinally));
		processor.Append(end);
		if (result != null)
			processor.Append(processor.Create(OpCodes.Ret));
		// The outermost one has to be the last.
		body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally) { TryStart = first, TryEnd = last, HandlerStart = last, HandlerEnd = end });
	}

	/// <summary>
	/// Whether <see cref="Hook"/> can go around it: not when it takes or returns a reference, and not with more than six
	/// arguments, because the hooks are written for that.
	/// </summary>
	public static bool CanGoAround(MethodBase method) => FindOutside(method) != null;

	/// <summary>The one in <see cref="Outside"/> that fits, or null.</summary>
	private static MethodInfo FindOutside(MethodBase method)
	{
		Type[] types = [.. method.IsStatic ? [] : new[] { method.DeclaringType }, .. method.GetParameters().Select(parameter => parameter.ParameterType)];
		if (!method.IsStatic && method.DeclaringType.IsValueType)
			return null;
		Type returns = (method as MethodInfo)?.ReturnType ?? typeof(void);
		bool isAction = returns == typeof(void);
		if (!isAction)
			types = [.. types, returns];
		if (types.Any(type => type.IsByRef || type.IsPointer || type.IsFunctionPointer || type.IsByRefLike))
			return null;
		var fits = Array.Find(typeof(Outside).GetMethods(), each => each.Name == (isAction ? "Action" : "Func") && each.GetGenericArguments().Length == types.Length);
		return types.Length == 0 ? fits : fits?.MakeGenericMethod(types);
	}

	/// <summary>
	/// Does the same as <see cref="Surround"/>, around the method. Written out and not made while the game runs, because
	/// tModLoader asks every hook which mod it belongs to, and a method made at run time cannot tell.
	/// </summary>
	private sealed class Outside(int index)
	{
		public void Action(Action original)
		{
			Enter(index, out Call call);
			try {
				original();
			}
			finally {
				Exit(index, ref call);
			}
		}

		public TResult Func<TResult>(Func<TResult> original)
		{
			Enter(index, out Call call);
			try {
				return original();
			}
			finally {
				Exit(index, ref call);
			}
		}

		public void Action<T1>(Action<T1> original, T1 a1)
		{
			Enter(index, out Call call);
			try {
				original(a1);
			}
			finally {
				Exit(index, ref call);
			}
		}

		public TResult Func<T1, TResult>(Func<T1, TResult> original, T1 a1)
		{
			Enter(index, out Call call);
			try {
				return original(a1);
			}
			finally {
				Exit(index, ref call);
			}
		}

		public void Action<T1, T2>(Action<T1, T2> original, T1 a1, T2 a2)
		{
			Enter(index, out Call call);
			try {
				original(a1, a2);
			}
			finally {
				Exit(index, ref call);
			}
		}

		public TResult Func<T1, T2, TResult>(Func<T1, T2, TResult> original, T1 a1, T2 a2)
		{
			Enter(index, out Call call);
			try {
				return original(a1, a2);
			}
			finally {
				Exit(index, ref call);
			}
		}

		public void Action<T1, T2, T3>(Action<T1, T2, T3> original, T1 a1, T2 a2, T3 a3)
		{
			Enter(index, out Call call);
			try {
				original(a1, a2, a3);
			}
			finally {
				Exit(index, ref call);
			}
		}

		public TResult Func<T1, T2, T3, TResult>(Func<T1, T2, T3, TResult> original, T1 a1, T2 a2, T3 a3)
		{
			Enter(index, out Call call);
			try {
				return original(a1, a2, a3);
			}
			finally {
				Exit(index, ref call);
			}
		}

		public void Action<T1, T2, T3, T4>(Action<T1, T2, T3, T4> original, T1 a1, T2 a2, T3 a3, T4 a4)
		{
			Enter(index, out Call call);
			try {
				original(a1, a2, a3, a4);
			}
			finally {
				Exit(index, ref call);
			}
		}

		public TResult Func<T1, T2, T3, T4, TResult>(Func<T1, T2, T3, T4, TResult> original, T1 a1, T2 a2, T3 a3, T4 a4)
		{
			Enter(index, out Call call);
			try {
				return original(a1, a2, a3, a4);
			}
			finally {
				Exit(index, ref call);
			}
		}

		public void Action<T1, T2, T3, T4, T5>(Action<T1, T2, T3, T4, T5> original, T1 a1, T2 a2, T3 a3, T4 a4, T5 a5)
		{
			Enter(index, out Call call);
			try {
				original(a1, a2, a3, a4, a5);
			}
			finally {
				Exit(index, ref call);
			}
		}

		public TResult Func<T1, T2, T3, T4, T5, TResult>(Func<T1, T2, T3, T4, T5, TResult> original, T1 a1, T2 a2, T3 a3, T4 a4, T5 a5)
		{
			Enter(index, out Call call);
			try {
				return original(a1, a2, a3, a4, a5);
			}
			finally {
				Exit(index, ref call);
			}
		}

		public void Action<T1, T2, T3, T4, T5, T6>(Action<T1, T2, T3, T4, T5, T6> original, T1 a1, T2 a2, T3 a3, T4 a4, T5 a5, T6 a6)
		{
			Enter(index, out Call call);
			try {
				original(a1, a2, a3, a4, a5, a6);
			}
			finally {
				Exit(index, ref call);
			}
		}

		public TResult Func<T1, T2, T3, T4, T5, T6, TResult>(Func<T1, T2, T3, T4, T5, T6, TResult> original, T1 a1, T2 a2, T3 a3, T4 a4, T5 a5, T6 a6)
		{
			Enter(index, out Call call);
			try {
				return original(a1, a2, a3, a4, a5, a6);
			}
			finally {
				Exit(index, ref call);
			}
		}
	}

	private static MethodInfo Own(string name) => typeof(MethodTimer).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic);

	// Compiled once and for good, so that they cost the same now as when the cost was measured. The clock is the last thing
	// before the method and the first thing after it.
	[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
	private static void Enter(int index, out Call call)
	{
		call = default;
		var timer = s_timers[index];
		if (!Program.IsMainThread) {
			Interlocked.Increment(ref timer.others);
			return;
		}
		if (!timer.running)
			return;
		timer.depth++;
		call.Timed = true;
		call.Before = ++s_calls;
		call.Bytes = GC.GetAllocatedBytesForCurrentThread();
		call.Started = Stopwatch.GetTimestamp();
	}

	[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
	private static void Exit(int index, ref Call call)
	{
		long now = Stopwatch.GetTimestamp();
		if (!call.Timed)
			return;
		long allocated = GC.GetAllocatedBytesForCurrentThread() - call.Bytes;
		var timer = s_timers[index];
		// Only the outermost call counts. The others are part of it.
		if (--timer.depth > 0) {
			timer.nested++;
			return;
		}
		long took = now - call.Started, within = s_calls - call.Before;
		timer.calls++;
		timer.ticks += took;
		timer.inner += within;
		timer.bytes += allocated;
		if (took > timer.longest)
			(timer.longest, timer.longestInner) = (took, within);
	}
}
