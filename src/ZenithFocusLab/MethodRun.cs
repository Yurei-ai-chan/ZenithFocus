using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using MonoMod.RuntimeDetour;

namespace ZenithFocusLab;

/// <summary>/stlab time.</summary>
/// <param name="hookedBy">For methods that ZenithFocus has hooked: by which patches. These are timed from outside.</param>
/// <param name="leftOut">What cannot be timed, and why.</param>
internal sealed class MethodRun(MethodBase[] methods, double seconds, IReadOnlyDictionary<MethodBase, string> hookedBy = null, string leftOut = null) : TimeRun("time", methods, seconds)
{
	private readonly MethodTimer[] timers = [.. methods.Select(MethodTimer.For)];
	private TimingCost cost, costOutside;

	/// <summary>One name that does not work does not stop the others.</summary>
	/// <param name="guard">The PatchManager of ZenithFocus, or null.</param>
	/// <param name="problem">Everything that is left out. When the result is null, that is all of it.</param>
	public static MethodRun Create(string[] names, IReadOnlyCollection<Type> types, object guard, double seconds, out string problem)
	{
		List<MethodBase> methods = [];
		List<string> problems = [];
		Dictionary<MethodBase, string> hookedBy = [];
		foreach (string name in names) {
			if (MethodNames.Find(name, types, out string wrong) is not { } method) {
				problems.Add(wrong);
				continue;
			}
			if (guard != null && PatchSwitch.Watching(guard, method) is { Length: > 0 } patches) {
				if (PatchSwitch.Watching(guard, method, hookAround: true) is { Length: > 0 } strict) {
					problems.Add($"{MethodNames.Describe(method)} is watched by {string.Join(", ", strict)}, which would turn itself off for good. "
						+ (HookTimer.HookOf(method) is { } hook ? $"/stlab hooks {hook} times it without touching it" : "Turn that off in the settings and reload mods first"));
					continue;
				}
				if (!MethodTimer.CanGoAround(method)) {
					problems.Add($"{MethodNames.Describe(method)} is hooked by {string.Join(", ", patches)}, and it takes or returns references or has too many arguments, so it cannot be timed from outside. Turn that off in the settings and reload mods first");
					continue;
				}
				hookedBy[method] = string.Join(", ", patches);
			}
			methods.Add(method);
		}
		problem = problems.Count == 0 ? null : string.Join(". ", problems);
		return methods.Count == 0 ? null : new MethodRun([.. methods.Distinct()], seconds, hookedBy, problem);
	}

	private bool IsOutside(MethodTimer timer) => hookedBy?.ContainsKey(timer.Method) == true;

	private TimingCost CostOf(MethodTimer timer) => IsOutside(timer) ? costOutside : cost;

	protected override string PutHooksIn()
	{
		MethodTimer current = null;
		try {
			cost = MethodTimer.MeasureCost();
			if (timers.Any(IsOutside))
				costOutside = MethodTimer.MeasureCost(around: true);
			foreach (var timer in timers) {
				current = timer;
				timer.Hook(IsOutside(timer));
			}
			return null;
		}
		catch (Exception e) {
			Array.ForEach(timers, timer => timer.Unhook());
			return Explain(current == null ? "anything" : MethodNames.Describe(current.Method), e);
		}
	}

	protected override void Start() => Array.ForEach(timers, timer => timer.Start());

	protected override void Stop() => Array.ForEach(timers, timer => timer.Stop());

	protected override void TakeHooksOut(Action<string> say)
	{
		foreach (var timer in timers.Where(timer => !timer.Unhook()))
			say($"the hook on {MethodNames.Describe(timer.Method)} stays until mods are reloaded, because another thread calls that method too. It slows it down a little.");
	}

	protected override void Report(double elapsed, Action<string> say, Action<string> log)
	{
		double ours = timers.Sum(timer => (timer.Calls + timer.Nested) * CostOf(timer).Total);
		say($"{Describe(elapsed)} Our own share is {Ns(cost.Inside):0} ns in every call, already taken off below, and {Ns(cost.Total):0} ns per call in all: "
			+ $"{Per(MethodTimer.ToMs(ours), Updates, "0.000")} ms per update, not taken off your other numbers.");
		foreach (var timer in timers)
			say(Describe(timer));
		if (leftOut != null)
			say($"LEFT OUT: {leftOut}");
		say($"times and bytes include everything a method calls. The clock moves every {1e9 / Stopwatch.Frequency:0} ns, so below that only the mean over many calls means something. A timed method runs as a copy that was compiled without knowing how it is used, "
			+ "and cannot be copied into its callers: it can be somewhat slower or faster than without us. Edits of other mods are included, their hooks around it are not, unless it says so.");
	}

	private string Describe(MethodTimer timer)
	{
		var method = timer.Method;
		var cost = CostOf(timer);
		var notes = new List<string>();
		if (timer.Nested > 0)
			notes.Add($"{timer.Nested} more calls came from inside of these, and are part of them");
		if (timer.Others > 0)
			notes.Add("calls from other threads are only counted");
		if (MethodNames.OnlyStarts(method))
			notes.Add("ONLY THE START: this is an async method or an iterator, and the work is in another one");
		if (IsOutside(timer))
			notes.Add($"timed from outside, so {hookedBy[method]} of ZenithFocus and all other hooks around it are INCLUDED");
		else if (DetourManager.GetDetourInfo(method).Detours.Count() is > 0 and var around)
			notes.Add($"{around} hooks around it are not included");
		if (MethodNames.MayBeInlined(method))
			notes.Add("it is small, so callers may have been compiled with a copy of it, which nobody can see here");
		string name = MethodNames.Describe(method), rest = $"{timer.Others} calls from other threads{(notes.Count == 0 ? "" : $" ({string.Join("; ", notes)})")}";
		if (timer.Calls == 0)
			return $"{name}: never called. {rest}";
		double all = timer.Milliseconds(cost), mean = all / timer.Calls * 1e6, raw = timer.RawMilliseconds / timer.Calls * 1e6;
		return $"{name}: {Per(timer.Calls, Updates, "0.0")} calls per update, {Per(timer.Calls, Frames, "0.0")} per frame. {mean:0} ns each ({raw:0} with our share{(mean < Ns(cost.Inside) ? ", WHICH IS THE LARGER PART: take this as about zero" : "")}). "
			+ $"{Per(all, Updates, "0.000")} ms per update, {Per(all, Frames, "0.000")} ms per frame. {(double)timer.Bytes / timer.Calls:0} bytes each. Longest {timer.LongestMs(cost):0.000} ms. {rest}";
	}
}
