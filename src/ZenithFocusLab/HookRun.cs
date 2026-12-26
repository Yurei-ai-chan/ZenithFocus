using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using MonoMod.RuntimeDetour;

namespace ZenithFocusLab;

/// <summary>/stlab hooks: what every single override of a hook takes, and what is left of the whole.</summary>
/// <remarks>First only the loader's method is timed. The marks around the calls go in after a quarter of the time.</remarks>
internal sealed class HookRun(MethodInfo loader, double seconds) : TimeRun("hooks", [loader], seconds)
{
	private const int ShownInChat = 10;

	/// <summary>Updates without the marks, next to the modes of <see cref="HookTimer"/>.</summary>
	private const int Without = HookTimer.Groups + 1;

	/// <summary>The edited method is compiled in the first update after the marks went in.</summary>
	private const int UpdatesToSettle = 5;

	private readonly MethodTimer whole = MethodTimer.For(loader);
	private TimingCost cost;
	private double inside, passing;
	private bool started, marked;
	private int settling, worldUpdates;
	private string problem;

	// One for each mode, about the loader's method.
	private readonly int[] updates = new int[Without + 1];
	private readonly long[] calls = new long[Without + 1];
	private readonly double[] ms = new double[Without + 1];
	private long callsBefore;
	private double msBefore;

	protected override string PutHooksIn()
	{
		if (HookTimer.IsHooked || whole.IsHooked)
			return "the hooks of the last time are still in place, because another thread calls this method. Reload mods first";
		try {
			cost = MethodTimer.MeasureCost();
			(inside, passing) = HookTimer.MeasureCost();
			// Now it is known whether this will work later.
			HookTimer.Hook(loader);
			HookTimer.Remove();
			whole.Hook();
			return null;
		}
		catch (Exception e) {
			HookTimer.Remove();
			whole.Unhook();
			return Explain(MethodNames.Describe(loader), e);
		}
	}

	protected override void Start()
	{
		whole.Start();
		started = true;
	}

	protected override void Stop()
	{
		started = false;
		whole.Stop();
		HookTimer.Stop();
	}

	// This can be inside of the method, when that is SystemLoader.PostUpdateEverything.
	public override void CountUpdate()
	{
		base.CountUpdate();
		if (started)
			worldUpdates++;
	}

	protected override void WhileCounting(double elapsed)
	{
		Book();
		if (marked || elapsed < Seconds / 4)
			return;
		marked = true;
		settling = UpdatesToSettle;
		try {
			HookTimer.Hook(loader);
		}
		catch (Exception e) {
			problem = $"{e.GetType().Name}: {e.Message}";
		}
	}

	/// <summary>Everything since the last time belongs to the mode that was on.</summary>
	private void Book()
	{
		// Paused.
		if (worldUpdates == 0)
			return;
		long callsNow = whole.Calls;
		double msNow = whole.RawMilliseconds;
		if (settling > 0) {
			if (--settling == 0 && problem == null)
				HookTimer.Start();
		}
		else {
			int mode = !marked ? Without : problem == null ? HookTimer.Mode : Without;
			updates[mode] += worldUpdates;
			calls[mode] += callsNow - callsBefore;
			ms[mode] += msNow - msBefore;
			if (marked)
				HookTimer.NextUpdate();
		}
		(callsBefore, msBefore, worldUpdates) = (callsNow, msNow, 0);
	}

	protected override void TakeHooksOut(Action<string> say)
	{
		bool marksOut = HookTimer.Unhook();
		if (!whole.Unhook() || !marksOut)
			say("the hooks stay until mods are reloaded, because another thread calls this method too. They slow it down a little.");
	}

	protected override void Report(double elapsed, Action<string> say, Action<string> log)
	{
		say(Describe(elapsed) + (whole.Others > 0 ? $" {whole.Others} calls from other threads are not timed." : ""));
		string name = MethodNames.Describe(loader);
		if (calls[Without] == 0) {
			say($"{name}: never called{(whole.Others > 0 ? " from the main thread" : ". Either nobody needs it now, or its callers contain copies of it")}");
			return;
		}
		double all = MsPerCall(Without) * 1e6;
		string around = MethodNames.HookedBy(loader);
		say($"{name}: {all:0} ns per call, {Per(calls[Without], updates[Without], "0.0")} calls per update, {Per(all * calls[Without] / 1e6, updates[Without], "0.000")} ms per update{(around == "" ? "" : $". Not included: hooks around it, or edits, of {around}")}");
		if (problem != null || HookTimer.Groups > updates.Take(HookTimer.Groups).Count(count => count > 0) || calls.Take(HookTimer.Groups).Sum() == 0) {
			say($"the overrides could not be timed: {problem ?? "not enough updates"}");
			return;
		}
		var overrides = HookTimer.Take(inside, updates, calls);
		double sum = Ns(overrides.Sum(each => each.PerWhole)), perCall = overrides.Sum(each => each.CallsPerUpdate) * updates.Take(HookTimer.Groups).Sum() / calls.Take(HookTimer.Groups).Sum();
		double idle = calls[HookTimer.Groups] == 0 ? 0 : MsPerCall(HookTimer.Groups) * 1e6 - perCall * Ns(passing);
		say($"{overrides.Count(each => each.Type != null)} classes ran, {perCall:0.0} calls in each call of the whole. Together they take {sum:0} ns = {100 * sum / all:0} %. The other {all - sum:0} ns, {(all - sum) / perCall:0.0} for each call, are the loop, "
			+ $"tModLoader's enumerator and an empty call. Check: with our marks in it, but nothing timed, the whole took {idle:0} ns, without what they cost.");
		var unoptimized = new SortedSet<string>();
		for (int i = 0; i < overrides.Count; i++) {
			var each = overrides[i];
			string line = $"{i + 1}. {Describe(each.Type, out string mod, out bool slow)}: {each.CallsPerUpdate:0.0} calls per update, {Ns(each.Each):0} ns each, {MethodTimer.ToMs(each.PerUpdate):0.0000} ms per update, {100 * Ns(each.PerWhole) / all:0.0} % of the whole";
			if (slow)
				unoptimized.Add(mod);
			(i < ShownInChat ? say : log)(line);
		}
		if (HookTimer.Throwing.Count > 0)
			say($"EXCEPTIONS: {string.Join(", ", HookTimer.Throwing.Select(type => Describe(type, out _, out _)))}. That is slow, and tModLoader may hide it. Calls that end like this are not in the list, their time is in the rest.");
		if (unoptimized.Count > 0)
			say($"NOT OPTIMIZED: .NET compiles all code of {string.Join(", ", unoptimized)} without optimizations, because these are debug builds. /stlab time runs an optimized copy and shows less than they really take.");
		say("the overrides run as they are, with the hooks of other mods, and only the calls are timed. An empty one would show 0 ns. What a cold or badly guessed call takes longer is part of the override.");
	}

	private double MsPerCall(int mode) => ms[mode] / calls[mode] - MethodTimer.ToMs(cost.Inside);

	private string Describe(Type type, out string mod, out bool slow)
	{
		(mod, slow) = ("", false);
		if (type == null)
			return $"the entity's own class, {(loader.DeclaringType.Name.StartsWith("NPC") ? "ModNPC" : "ModProjectile")}";
		mod = type.Assembly.GetName().Name;
		string name = $"{mod}/{type.Name}";
		try {
			var method = Override(type);
			slow = method.DeclaringType.Assembly.GetCustomAttribute<DebuggableAttribute>()?.IsJITOptimizerDisabled == true || method.MethodImplementationFlags.HasFlag(MethodImplAttributes.NoOptimization);
			mod = method.DeclaringType.Assembly.GetName().Name;
			string by = MethodNames.HookedBy(method);
			return $"{name}{(slow ? " (NOT OPTIMIZED)" : "")}{(by == "" ? "" : $" (hooked or edited by {by})")}";
		}
		catch (Exception) {
			// The class also has to do with another mod that is not there.
			return name;
		}
	}

	/// <summary>What runs for objects of this type.</summary>
	private MethodInfo Override(Type type)
	{
		for (; ; type = type.BaseType) {
			if (Array.Find(type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly), method => method.IsVirtual && method.Name == loader.Name) is { } found)
				return found;
		}
	}
}
