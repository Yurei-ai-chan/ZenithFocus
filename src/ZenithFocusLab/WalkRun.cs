using System;
using System.Collections.Generic;
using System.Linq;

namespace ZenithFocusLab;

/// <summary>/stlab walk: how much of the time of a hook is only waiting for the memory of the globals.</summary>
internal sealed class WalkRun(double seconds) : TimeRun("walk", GlobalWalk.Methods, seconds)
{
	private const int ShownMods = 5;

	protected override string PutHooksIn()
	{
		if (GlobalWalk.IsHooked)
			return "the hooks of the last time are still in place, because another thread calls these methods. Reload mods first";
		try {
			GlobalWalk.Hook();
			return null;
		}
		catch (Exception e) {
			GlobalWalk.Unhook();
			return Explain("anything", e);
		}
	}

	protected override void Start() => GlobalWalk.Start();

	protected override void Stop() => GlobalWalk.Stop();

	public override void CountUpdate()
	{
		base.CountUpdate();
		GlobalWalk.NextUpdate();
	}

	protected override void TakeHooksOut(Action<string> say)
	{
		if (!GlobalWalk.Unhook())
			say("the hooks stay until mods are reloaded, because another thread calls these methods too. That slows them down a little.");
	}

	protected override void Report(double elapsed, Action<string> say, Action<string> log)
	{
		say($"{Describe(elapsed)} No code of a mod was called. Median ns per entity, first pass / again at once. {GlobalWalk.Others} calls from other threads.");
		if (GlobalWalk.Problem != null)
			say("STOPPED EARLY: " + GlobalWalk.Problem);
		for (int hook = 0; hook < GlobalWalk.Names.Length; hook++)
			Report(hook, say, log);
		say("first minus again is memory. all at once finds the instances as cold as the game's first hook of an update does, right before each call as that very hook does: the game may have read them for another hook just before. "
			+ "Compare that one with /stlab time of the same method: the rest is the calls and the code of the mods. "
			+ "The empty call always goes to the same method, real ones cost more. Everything per instance and per update is in the log.");
	}

	private static void Report(int hook, Action<string> say, Action<string> log)
	{
		string name = GlobalWalk.Names[hook], entity = GlobalWalk.IsNpcs(hook) ? "NPC" : "projectile";
		var samples = GlobalWalk.Take(hook, Way.ByEntity);
		if (samples.Count == 0) {
			say($"{name}: never called");
			return;
		}
		double entities = samples.Average(sample => sample.Entities);
		var mods = GlobalWalk.Attached(hook);
		say($"{name}: {mods.Sum(mod => mod.PerEntity):0.0} globals per {entity} have this hook, {entities:0.0} {entity}s. {string.Join(", ", mods.Take(ShownMods).Select(mod => $"{mod.Mod} {mod.PerEntity:0.0}"))}"
			+ (mods.Count > ShownMods ? $", {mods.Count - ShownMods} other mods {mods.Skip(ShownMods).Sum(mod => mod.PerEntity):0.0}" : ""));
		var parts = new List<string>();
		foreach (var (way, title) in new[] { (Way.ByEntity, "all at once"), (Way.ByType, "type by type"), (Way.Call, "all at once with an empty virtual call"), (Way.Alone, "right before each call") }) {
			var taken = GlobalWalk.Take(hook, way);
			if (taken.Count == 0) {
				string reason = way == Way.Call ? GlobalWalk.IsNpcs(hook) ? GlobalWalk.NoNpcCall : GlobalWalk.NoProjectileCall : null;
				parts.Add($"{title}: left out{(reason == null ? "" : $", {reason}")}");
				continue;
			}
			double first = Median(taken, sample => sample.First), second = Median(taken, sample => sample.Second);
			parts.Add($"{title} {first:0} / {second:0}");
			double instances = PerEntity(way), perUpdate = taken.Average(sample => sample.Entities) / 1e6;
			log($"{name}, {title}: first pass {first:0} ns per {entity}, {first / instances:0.0} per instance, {first * perUpdate:0.000} ms per update. Again {second:0} ns, {second / instances:0.0}, {second * perUpdate:0.000} ms. "
				+ $"{instances:0.0} instances per {entity}, {perUpdate * 1e6:0.0} per update, {taken.Count} updates");
		}
		// It gives a type without an instance of its own to every entity.
		double seen = PerEntity(Way.ByEntity), turned = PerEntity(Way.ByType);
		say($"{name}: {string.Join(", ", parts)}{(turned > seen * 1.02 ? $". TYPE BY TYPE READ MORE, {turned:0.0} instead of {seen:0.0} per {entity}" : "")}");

		double PerEntity(Way way) => GlobalWalk.Take(hook, way) is { Count: > 0 } taken ? (double)taken.Sum(sample => sample.Instances) / taken.Sum(sample => sample.Entities) : 0;
	}

	/// <summary>In ns per entity. One update that the system interrupted must not change it.</summary>
	private static double Median(IReadOnlyList<WalkSample> samples, Func<WalkSample, double> ticks) => Ns(samples.Select(sample => ticks(sample) / sample.Entities).Order().ElementAt(samples.Count / 2));
}
