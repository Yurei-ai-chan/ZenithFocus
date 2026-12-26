using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MonoMod.RuntimeDetour;
using Terraria.ModLoader;

namespace ZenithFocusLab;

/// <summary>/stlab scenes: what every ModSceneEffect takes in an update, and what tModLoader needs for asking them.</summary>
/// <remarks>
/// In every fifth update nothing is timed. That is where the time of the whole comes from. Where another mod has put a hook
/// around a scene, a second clock runs inside of that hook, so the difference is what the other mod takes.
/// </remarks>
/// <param name="mayEdit">Whether ZenithFocus leaves its patches on when this method is edited.</param>
internal sealed class SceneRun(SceneEffectLoader loader, Func<MethodBase, bool> mayEdit, double seconds) : TimeRun("scenes", [SceneTimer.Update], seconds)
{
	private const int Shown = 25, ShownMethods = 12, ShownWrappers = 5, Turns = 5;

	private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

	/// <summary>What was counted in the updates with the clock on the scenes, or in those without.</summary>
	private struct Part
	{
		public int Updates;
		public long Calls, Bytes;
		public double Ms;

		public static Part operator -(Part a, Part b) => new() { Updates = a.Updates - b.Updates, Calls = a.Calls - b.Calls, Bytes = a.Bytes - b.Bytes, Ms = a.Ms - b.Ms };

		public static Part operator +(Part a, Part b) => new() { Updates = a.Updates + b.Updates, Calls = a.Calls + b.Calls, Bytes = a.Bytes + b.Bytes, Ms = a.Ms + b.Ms };
	}

	private readonly MethodTimer whole = MethodTimer.For(SceneTimer.Update);
	private readonly Dictionary<MethodInfo, MethodTimer> wrapped = [];
	private readonly List<string> notInside = [];
	private ModSceneEffect[] scenes;
	private TimingCost cost, costOfScene;
	private double passing;
	private Part timed, untimed, before;
	private int turn;

	protected override string PutHooksIn()
	{
		if (SceneTimer.IsHooked || whole.IsHooked)
			return "the hooks of the last time are still in place, because another thread calls these methods. Reload mods first";
		try {
			scenes = [.. (List<ModSceneEffect>)typeof(Loader<ModSceneEffect>).GetField("list", Any).GetValue(loader)];
			cost = MethodTimer.MeasureCost();
			(costOfScene, passing) = SceneTimer.MeasureCost();
			SceneTimer.Hook();
			whole.Hook();
			foreach (var method in scenes.SelectMany(scene => SceneTimer.Questions.Select(question => Answer(scene, question))).Where(method => method != null).Distinct().Where(IsWrapped)) {
				if (!mayEdit(method)) {
					notInside.Add(MethodNames.Describe(method));
					continue;
				}
				var timer = MethodTimer.For(method);
				timer.Hook();
				wrapped.Add(method, timer);
			}
			return null;
		}
		catch (Exception e) {
			RemoveAll();
			return Explain("the scenes", e);
		}
	}

	private bool RemoveAll()
	{
		SceneTimer.Remove();
		bool gone = whole.Unhook();
		foreach (var timer in wrapped.Values)
			gone &= timer.Unhook();
		return gone;
	}

	protected override void Start()
	{
		whole.Start();
		foreach (var timer in wrapped.Values)
			timer.Start();
		SceneTimer.Start(scenes);
	}

	protected override void Stop()
	{
		SceneTimer.Switch(false);
		whole.Stop();
		foreach (var timer in wrapped.Values)
			timer.Stop();
	}

	/// <summary>Everything since the last time belongs to the turn that was on.</summary>
	protected override void WhileCounting(double elapsed)
	{
		var now = new Part { Updates = Updates, Calls = whole.Calls, Bytes = whole.Bytes, Ms = whole.Milliseconds(cost) };
		if (turn == Turns - 1)
			untimed += now - before;
		else
			timed += now - before;
		before = now;
		turn = (turn + 1) % Turns;
		SceneTimer.Switch(turn != Turns - 1);
	}

	protected override void TakeHooksOut(Action<string> say)
	{
		if (SceneTimer.Others > 0)
			say($"{SceneTimer.Others} calls came from other threads and are not in the numbers.");
		if (!RemoveAll())
			say("some hooks stay until mods are reloaded, because another thread calls these methods too. They slow them down a little.");
	}

	protected override void Report(double elapsed, Action<string> say, Action<string> log)
	{
		say(Describe(elapsed));
		SceneTime[] times = SceneTimer.Take(costOfScene, cost);
		if (timed.Updates == 0 || untimed.Updates == 0 || times.Length == 0) {
			say("not enough updates");
			return;
		}
		double calls = (double)times.Sum(time => time.Calls) / timed.Updates;
		double all = untimed.Ms / untimed.Updates - calls * MethodTimer.ToMs(passing), ofScenes = Ms(times);
		double allBytes = (double)untimed.Bytes / untimed.Updates, sceneBytes = Bytes(times);
		say($"SceneEffectLoader.UpdateSceneEffect: {all:0.000} ms and {allBytes / 1024:0.0} KB per update, {Per(timed.Calls + untimed.Calls, timed.Updates + untimed.Updates, "0.0")} calls per update.");
		say($"{scenes.Length} scenes: {ofScenes:0.000} ms and {sceneBytes / 1024:0.0} KB. The rest, in no scene: {all - ofScenes:0.000} ms and {(allBytes - sceneBytes) / 1024:0.0} KB. "
			+ $"Check: with the clock on, the whole took {timed.Ms / timed.Updates - calls * MethodTimer.ToMs(costOfScene.Total):0.000} ms without our own share.");
		say("by question, ms per update: " + string.Join("; ", times.GroupBy(time => time.Question).OrderByDescending(Ms).Select(group => $"{SceneTimer.Questions[group.Key]} {Ms(group):0.0000} ({Bytes(group) / 1024:0.0} KB)")));

		var ranked = times.GroupBy(time => time.Scene).OrderByDescending(Ms).ToArray();
		for (int i = 0; i < Math.Min(Shown, ranked.Length); i++) {
			var scene = ranked[i];
			var others = scene.Where(time => SceneTimer.Questions[time.Question] is not (nameof(ModSceneEffect.IsSceneEffectActive) or nameof(ModSceneEffect.SpecialVisuals)));
			say($"{i + 1}. {Name(scene.Key)}: {Ms(scene):0.0000} ms and {Bytes(scene) / 1024:0.00} KB per update. {Took(scene, nameof(ModSceneEffect.IsSceneEffectActive))}, {Took(scene, nameof(ModSceneEffect.SpecialVisuals))}, properties {Ms(others):0.0000}. "
				+ $"Active in {100.0 * Calls(scene, "GetCorrWeight") / Calls(scene, nameof(ModSceneEffect.IsSceneEffectActive)):0} %");
		}
		if (ranked.Length > Shown)
			say($"{ranked.Length - Shown} more scenes together: {ranked.Skip(Shown).Sum(Ms):0.000} ms and {ranked.Skip(Shown).Sum(Bytes) / 1024:0.0} KB");
		say("by mod, ms and KB per update: " + string.Join("; ", times.GroupBy(time => ModOf(time.Scene.GetType())).OrderByDescending(Ms).Select(mod => $"{mod.Key} {Ms(mod):0.0000} and {Bytes(mod) / 1024:0.0} ({mod.Select(time => time.Scene).Distinct().Count()} scenes)")));

		// Many scenes of a mod often share one method.
		var methods = times.GroupBy(time => Answer(time.Scene, SceneTimer.Questions[time.Question])).OrderByDescending(Ms).ToArray();
		say("by method, ms per update: " + string.Join("; ", methods.Take(ShownMethods).Select(method => $"{ModOf(method.Key.DeclaringType)}/{Short(method.Key)} {Ms(method):0.0000} ({method.Count()} scenes, {Ns(method.Sum(time => time.Ticks) / method.Sum(time => time.Calls)):0} ns each)")));

		// Without those that never asked the scene inside. What they take is all in the list of scenes.
		var wrappers = methods.Where(method => wrapped.TryGetValue(method.Key, out MethodTimer timer) && timer.Calls > 0).Select(method => {
			MethodTimer timer = wrapped[method.Key];
			double count = (double)method.Sum(time => time.Calls) / timed.Updates, inside = timer.Milliseconds(cost) / timer.Calls;
			return (Method: method.Key, Count: count, Each: Ms(method) / count, Inside: inside, Ms: Ms(method) - count * inside);
		}).OrderByDescending(wrapper => wrapper.Ms).ToArray();
		if (wrapped.Count > 0)
			say($"WRAPPED: {wrapped.Count} methods have a hook of another mod around them. Without the scenes inside, these hooks take {wrappers.Sum(wrapper => wrapper.Ms):0.0000} ms per update.");
		for (int i = 0; i < wrappers.Length; i++) {
			var wrapper = wrappers[i];
			(i < ShownWrappers ? say : log)($"wrapped by {MethodNames.HookedBy(wrapper.Method)}: {ModOf(wrapper.Method.DeclaringType)}/{Short(wrapper.Method)}, {wrapper.Count:0.0} calls per update of {wrapper.Each * 1e6:0} ns, inside {wrapper.Inside * 1e6:0} ns. The hook takes {wrapper.Ms:0.0000} ms per update");
		}
		if (notInside.Count > 0)
			say($"not looked inside, because ZenithFocus watches them: {string.Join(", ", notInside)}");
		say($"Our own share is taken off: {Ns(costOfScene.Total):0} ns for each of {calls:0} timed calls per update, {calls * MethodTimer.ToMs(costOfScene.Total):0.000} ms in an update with the clock on, and it allocates nothing.");
	}

	private double Ms(IEnumerable<SceneTime> times) => MethodTimer.ToMs(times.Sum(time => time.Ticks)) / timed.Updates;

	private double Bytes(IEnumerable<SceneTime> times) => (double)times.Sum(time => time.Bytes) / timed.Updates;

	private static long Calls(IEnumerable<SceneTime> times, string question) => times.Where(time => SceneTimer.Questions[time.Question] == question).Sum(time => time.Calls);

	/// <summary>The time, and whose code it is when the class only inherits it or somebody has changed it.</summary>
	private string Took(IGrouping<ModSceneEffect, SceneTime> scene, string question)
	{
		var method = Answer(scene.Key, question);
		string from = method.DeclaringType == scene.Key.GetType() || method.DeclaringType == typeof(ModSceneEffect) ? "" : $"from {method.DeclaringType.Name}", by = MethodNames.HookedBy(method);
		string note = string.Join(", ", new[] { from, by == "" ? "" : $"hooked or edited by {by}" }.Where(text => text != ""));
		return $"{question} {Ms(scene.Where(time => SceneTimer.Questions[time.Question] == question)):0.0000}{(note == "" ? "" : $" ({note})")}";
	}

	/// <summary>What runs when the loader calls this on the scene, or null: some things only a ModBiome is asked.</summary>
	private static MethodInfo Answer(ModSceneEffect scene, string question)
	{
		for (Type type = scene.GetType(); type != null; type = type.BaseType) {
			// Not everything the loader calls can be overridden.
			if (Array.Find(type.GetMethods(Any | BindingFlags.DeclaredOnly), method => method.Name == question && (method.IsVirtual || type == typeof(ModSceneEffect))) is { } found)
				return found;
		}
		return null;
	}

	/// <summary>By a plain hook. Edits are part of the method itself.</summary>
	private static bool IsWrapped(MethodInfo method)
	{
		var info = DetourManager.GetDetourInfo(method);
		using (info.WithLock()) {
			return info.Detours.Any();
		}
	}

	private static string Short(MethodInfo method) => $"{method.DeclaringType.Name}::{method.Name}";

	private static string ModOf(Type type) => type.Assembly.GetName().Name;

	private static string Name(ModSceneEffect scene) => $"{ModOf(scene.GetType())}/{scene.GetType().Name}";
}
