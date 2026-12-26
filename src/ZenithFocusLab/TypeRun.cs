using System;
using System.Collections.Generic;
using System.Linq;
using Terraria;

namespace ZenithFocusLab;

/// <summary>/stlab types: which few projectiles and NPCs take most of the time.</summary>
/// <param name="noParts">Why the time cannot be split into parts, or null.</param>
/// <param name="pauseOthers">Takes out other hooks of ours inside of the AIs, and returns what puts them back.</param>
internal sealed class TypeRun(double seconds, string noParts = null, Func<Action> pauseOthers = null) : TimeRun("types", [TypeTimer.ProjectileAi, TypeTimer.NpcAi, .. TypeTimer.Inside], seconds)
{
	private const int Shown = 15, ShownInChat = 5;

	private TypeCost cost;
	private Action putBack;
	private long activeProjectiles, activeNpcs;

	protected override string PutHooksIn()
	{
		try {
			putBack = pauseOthers?.Invoke();
			TypeTimer.Hook(noParts);
			cost = TypeTimer.MeasureCost(marks: TypeTimer.NoParts == null);
			return null;
		}
		catch (Exception e) {
			TypeTimer.Unhook();
			putBack?.Invoke();
			return Explain("anything", e);
		}
	}

	protected override void Start()
	{
		(activeProjectiles, activeNpcs) = (0, 0);
		TypeTimer.Start();
	}

	protected override void Stop() => TypeTimer.Stop();

	public override void CountUpdate()
	{
		base.CountUpdate();
		foreach (var projectile in Main.projectile)
			activeProjectiles += projectile is { active: true } ? 1 : 0;
		foreach (var npc in Main.npc)
			activeNpcs += npc is { active: true } ? 1 : 0;
	}

	protected override void TakeHooksOut(Action<string> say)
	{
		if (TypeTimer.Unhook())
			putBack?.Invoke();
		else
			say("the hooks stay until mods are reloaded, because another thread runs AIs too. That slows them down a little.");
	}

	protected override void Report(double elapsed, Action<string> say, Action<string> log)
	{
		var projectiles = TypeTimer.Take(npcs: false, cost);
		var npcs = TypeTimer.Take(npcs: true, cost);
		double ours = (projectiles.Sum(type => type.Calls) + npcs.Sum(type => type.Calls)) * cost.Total;
		say($"{Describe(elapsed)} Our own share is taken off below. It was {Ns(cost.Total):0} ns per AI and made an update {Per(MethodTimer.ToMs(ours), Updates, "0.000")} ms longer. "
			+ $"An AI that runs inside of another one only counts for its own type, never twice. {TypeTimer.Others} calls from other threads.");
		foreach (string line in Lines("PROJECTILE", projectiles, activeProjectiles, TypeTimer.MarksWork(npcs: false)).Concat(Lines("NPC", npcs, activeNpcs, TypeTimer.MarksWork(npcs: true)))) {
			// The long rest only goes to the log.
			if (line.StartsWith(' '))
				log(line.TrimStart());
			else
				say(line);
		}
		if (TypeTimer.NoParts != null)
			say("the times are not split into parts: " + TypeTimer.NoParts);
		else
			say("own is the AI of the game or of the type's own class, hooks are GlobalProjectile and GlobalNPC, which run for every type, and around is code of mods around all of that. Some mods replace the AI of one type from inside of hooks or around: "
				+ "then own did not run, and that type takes much more there than the average. "
				+ "To split the time, six methods run as copies, which makes every AI 0.1 us or a little more slower. /stlab time shows that part without us.");
	}

	/// <summary>Those that start with a space are only for the log.</summary>
	internal IEnumerable<string> Lines(string kind, List<TypeTime> types, long active, bool parts)
	{
		if (types.Count == 0) {
			yield return $"{kind}: no AI ran{(active == 0 ? "" : $", although {Per(active, Updates, "0.0")} were active. Something stops time, or their callers contain copies of the methods")}";
			yield break;
		}
		long calls = types.Sum(type => type.Calls);
		double all = types.Sum(type => type.All);
		yield return $"{kind}: {Per(all, Updates, "0.000")} ms per update in all{Split(all, types.Sum(type => type.Own), types.Sum(type => type.Hooks), types.Sum(type => type.Around), calls)}. "
			+ $"{types.Count} types, {Per(calls, Updates, "0.0")} calls per update with {Per(active, Updates, "0.0")} active. The first {Math.Min(Shown, types.Count)} below take {100 * types.Take(Shown).Sum(type => type.All) / all:0} %"
			+ (NotAllSeen(calls, active) ? ". SOME CALLS ARE MISSING: more were active than AIs ran, so callers may contain copies of the method, or something stops time" : "")
			+ (parts || TypeTimer.NoParts != null ? "" : ". No parts here: the marks were not passed. Either mods replace every one of these AIs, or the code around them contains copies of the methods");
		for (int i = 0; i < Math.Min(Shown, types.Count); i++) {
			var type = types[i];
			yield return $"{(i < ShownInChat ? "" : " ")}{kind} {i + 1}. {type.Name}: {Per(type.Calls, Updates, "0.0")} calls per update, {type.All / type.Calls * 1e6:0} ns each, {Per(type.All, Updates, "0.000")} ms per update"
				+ Split(type.All, type.Own, type.Hooks, type.Around, type.Calls)
				+ (parts && type.OwnCalls < type.Calls ? $", own ran in {100.0 * type.OwnCalls / type.Calls:0} % of the calls" : "");
		}

		string Split(double all, double own, double hooks, double around, long calls) => !parts ? ""
			: $" = {Per(own, Updates, "0.000")} own + {Per(hooks, Updates, "0.000")} hooks + {Per(around, Updates, "0.000")} around (hooks and around {(hooks + around) / calls * 1e6:0} ns per call)";
	}

	/// <summary>Every active one runs its AI at least once per update.</summary>
	private static bool NotAllSeen(long calls, long active) => calls < 0.8 * active;
}
