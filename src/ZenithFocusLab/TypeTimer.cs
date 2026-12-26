using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace ZenithFocusLab;

/// <summary>What one type took. The parts are in milliseconds, without our own share.</summary>
/// <param name="Around">Code of mods around the whole AI. Some put their own AI for one type there.</param>
/// <param name="Hooks">GlobalProjectile or GlobalNPC: PreAI, AI and PostAI, which run for every entity.</param>
/// <param name="Own">The AI of the game or of the ModProjectile or ModNPC.</param>
/// <param name="OwnCalls">In how many calls the type's own AI was allowed to run.</param>
internal readonly record struct TypeTime(string Name, long Calls, long OwnCalls, double Around, double Hooks, double Own)
{
	public double All => Around + Hooks + Own;
}

/// <param name="Piece">What every piece of time seems to take longer, in ticks.</param>
/// <param name="Total">What one AI takes longer.</param>
internal readonly record struct TypeCost(double Piece, double Total);

/// <summary>
/// Books the time of every AI to the type of the projectile or NPC. There is only one clock, and at any moment it runs for
/// exactly one type: when an AI runs the AI of another entity, that one gets the time until it is done.
/// </summary>
/// <remarks>
/// The outer hooks are the outermost ones, so that they include what other mods put around the AI. Inside of it, marks at
/// the borders between the hooks and the entity's own AI tell the clock whom to give the time to.
/// </remarks>
internal static class TypeTimer
{
	private const BindingFlags Any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

	// Who gets the time from a mark on. The rest says which mark it is.
	private const int Around = 0, Hooks = 1, Own = 2, Parts = 3, PartOf = 3, IsEntry = 4, IsOwnDone = 8, IsEnd = 16;

	private static readonly DetourConfig s_outermost = new("ZenithFocusLab", int.MaxValue, null, null);
	private static readonly List<IDisposable> s_hooks = [];

	// First the types of projectiles, then those of NPCs, each with room for all parts.
	private static int s_projectiles, s_npcs;
	private static long[] s_calls = [], s_ownCalls = [], s_ticks = [], s_pieces = [];
	private static readonly long[] s_entered = new long[2], s_ended = new long[2];

	/// <summary>Whose time it is: the type and the part. Negative outside of every AI.</summary>
	private static int s_now = -1;
	private static long s_since;
	private static bool s_running;
	private static long s_others;

	public static long Others => Interlocked.Read(ref s_others);

	public static bool IsHooked => s_hooks.Count > 0;

	/// <summary>Why there are no parts, or null.</summary>
	public static string NoParts { get; private set; }

	public static MethodInfo ProjectileAi => typeof(ProjectileLoader).GetMethod("ProjectileAI", Any, [typeof(Projectile)]);

	public static MethodInfo NpcAi => typeof(NPCLoader).GetMethod("NPCAI", Any, [typeof(NPC)]);

	/// <summary>The methods that get marks.</summary>
	public static MethodInfo[] Inside =>
	[
		.. new[] { "PreAI", "AI", "PostAI" }.Select(name => typeof(ProjectileLoader).GetMethod(name, Any, [typeof(Projectile)])),
		.. new[] { "PreAI", "AI", "PostAI" }.Select(name => typeof(NPCLoader).GetMethod(name, Any, [typeof(NPC)])),
	];

	/// <summary>Only where hooks may move, and never while an AI is running.</summary>
	/// <param name="noParts">A reason to leave out the marks, or null.</param>
	public static void Hook(string noParts = null)
	{
		if (IsHooked)
			return;
		NoParts = noParts;
		try {
			s_hooks.Add(new Hook(ProjectileAi, TimeProjectile, s_outermost));
			s_hooks.Add(new Hook(NpcAi, TimeNpc, s_outermost));
		}
		catch (Exception) {
			Remove();
			throw;
		}
		if (NoParts != null)
			return;
		int outer = s_hooks.Count;
		try {
			foreach (var method in Inside)
				s_hooks.Add(new ILHook(method, il => AddMarks(il, method.Name)));
		}
		catch (Exception e) {
			NoParts = $"{e.GetType().Name}: {e.Message}";
			s_hooks.Skip(outer).ToList().ForEach(hook => hook.Dispose());
			s_hooks.RemoveRange(outer, s_hooks.Count - outer);
		}
	}

	/// <summary>Where <see cref="Hook"/> may be called. Returns false when another thread also runs AIs. Then the hooks stay.</summary>
	public static bool Unhook()
	{
		if (Others > 0)
			return false;
		Remove();
		return true;
	}

	/// <summary>Everything, because the code behind the hooks goes away.</summary>
	public static void Remove()
	{
		s_running = false;
		NoParts = null;
		s_hooks.ForEach(hook => hook.Dispose());
		s_hooks.Clear();
	}

	public static void Start() => Start(ProjectileLoader.ProjectileCount, NPCLoader.NPCCount);

	private static void Start(int projectiles, int npcs)
	{
		(s_projectiles, s_npcs) = (projectiles, npcs);
		(s_calls, s_ownCalls) = (new long[projectiles + npcs], new long[projectiles + npcs]);
		(s_ticks, s_pieces) = (new long[Parts * (projectiles + npcs)], new long[Parts * (projectiles + npcs)]);
		Array.Clear(s_entered);
		Array.Clear(s_ended);
		s_now = -1;
		s_running = true;
	}

	public static void Stop() => s_running = false;

	/// <summary>
	/// Whether the marks were passed as often as they have to be. They are not when the code around them was compiled with
	/// copies of the methods they are in.
	/// </summary>
	public static bool MarksWork(bool npcs) => NoParts == null && s_entered[npcs ? 1 : 0] is > 0 and var entered && s_ended[npcs ? 1 : 0] >= 0.9 * entered;

	/// <summary>All types that ran, those that took longest first.</summary>
	public static List<TypeTime> Take(bool npcs, TypeCost cost)
	{
		int first = npcs ? s_projectiles : 0;
		return [.. Enumerable.Range(0, npcs ? s_npcs : s_projectiles).Where(type => s_calls[first + type] > 0)
			.Select(type => new TypeTime(npcs ? NpcName(type) : ProjectileName(type), s_calls[first + type], s_ownCalls[first + type], Ms(type, Around), Ms(type, Hooks), Ms(type, Own)))
			.OrderByDescending(type => type.All)];

		double Ms(int type, int part)
		{
			int cell = (first + type) * Parts + part;
			return MethodTimer.ToMs(s_ticks[cell] - s_pieces[cell] * cost.Piece);
		}
	}

	// The names in the code, because those on the screen are translated and not unique.
	private static string ProjectileName(int type) => type < ProjectileID.Count ? "Terraria/" + ProjectileID.Search.GetName(type) : ProjectileLoader.GetProjectile(type)?.FullName ?? $"projectile {type}";

	private static string NpcName(int type) => type < NPCID.Count ? "Terraria/" + NPCID.Search.GetName(type) : NPCLoader.GetNPC(type)?.FullName ?? $"NPC {type}";

	// ---- Our own share ----

	private const int CallsPerRound = 20_000;

	/// <summary>
	/// Times an AI that does nothing, with the same hook and as many marks. In the game it can only be more. Only where
	/// hooks may move.
	/// </summary>
	public static TypeCost MeasureCost(bool marks)
	{
		var projectile = (Projectile)RuntimeHelpers.GetUninitializedObject(typeof(Projectile));
		Action<Projectile> empty = marks ? EmptyWithMarks : Empty;
		using var hook = new Hook(empty.Method, TimeProjectile, s_outermost);
		var rounds = Enumerable.Range(0, 9).Select(_ => {
			Start(1, 0);
			double took = Loop(empty, projectile);
			Stop();
			return (Total: took / CallsPerRound, Piece: (double)s_ticks.Sum() / s_pieces.Sum());
		}).ToArray();
		return new TypeCost(rounds.Select(round => round.Piece).Order().ElementAt(4), rounds.Select(round => round.Total).Order().ElementAt(4));
	}

	[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
	private static double Loop(Action<Projectile> ai, Projectile projectile)
	{
		long start = Stopwatch.GetTimestamp();
		for (int i = 0; i < CallsPerRound; i++)
			ai(projectile);
		return Stopwatch.GetTimestamp() - start;
	}

	[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
	private static void Empty(Projectile projectile)
	{
	}

	/// <summary>All that one AI passes, in that order.</summary>
	[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
	private static void EmptyWithMarks(Projectile projectile)
	{
		Mark(Hooks | IsEntry);
		Mark(Own);
		Mark(Hooks | IsOwnDone);
		Mark(Own);
		Mark(Hooks);
		Mark(Around | IsEnd);
	}

	// ---- The marks ----

	/// <summary>
	/// PreAI: first the hooks, then the entity's own one, and after it the game's AI. AI and PostAI: first the entity's own
	/// one, then the hooks.
	/// </summary>
	private static void AddMarks(ILContext il, string method)
	{
		var cursor = new ILCursor(il);
		if (method == "PreAI") {
			Insert(cursor, Hooks | IsEntry);
			// The loop over the hooks goes on as long as there is a next one.
			cursor.GotoNext(MoveType.After, code => code.MatchCallOrCallvirt(out var called) && called.Name == "MoveNext", code => code.MatchBrtrue(out _));
			Insert(cursor, Own);
			return;
		}
		cursor.GotoNext(MoveType.AfterLabel, code => code.MatchLdsfld(out var field) && field.Name == "Hook" + method);
		Insert(cursor, method == "AI" ? Hooks | IsOwnDone : Hooks);
		int ends = 0;
		while (cursor.TryGotoNext(MoveType.AfterLabel, code => code.MatchRet())) {
			Insert(cursor, method == "AI" ? Own : Around | IsEnd);
			// Behind it.
			cursor.Index++;
			ends++;
		}
		if (ends == 0)
			throw new InvalidOperationException($"{method} never returns");

		static void Insert(ILCursor cursor, int mark)
		{
			cursor.Emit(OpCodes.Ldc_I4, mark);
			cursor.Emit(OpCodes.Call, typeof(TypeTimer).GetMethod(nameof(Mark), Any));
		}
	}

	// ---- The clock ----

	// As in MethodTimer: compiled once and for good, so that everything costs what it did when the cost was measured.
	[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
	private static void Mark(int mark)
	{
		if (!Program.IsMainThread) {
			Interlocked.Increment(ref s_others);
			return;
		}
		if (!s_running || s_now < 0)
			return;
		int type = s_now / Parts;
		SwitchTo(type * Parts + (mark & PartOf));
		if ((mark & IsOwnDone) != 0)
			s_ownCalls[type]++;
		else if ((mark & IsEntry) != 0)
			s_entered[type < s_projectiles ? 0 : 1]++;
		else if ((mark & IsEnd) != 0)
			s_ended[type < s_projectiles ? 0 : 1]++;
	}

	/// <summary>The time until now belongs to whoever had it, and from now on to somebody else.</summary>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static void SwitchTo(int next)
	{
		long now = Stopwatch.GetTimestamp();
		if (s_now >= 0) {
			s_ticks[s_now] += now - s_since;
			s_pieces[s_now]++;
		}
		(s_now, s_since) = (next, now);
	}

	[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
	private static void TimeProjectile(Action<Projectile> original, Projectile projectile)
	{
		if (!MayTime()) {
			original(projectile);
			return;
		}
		// The game changes it for a moment, for types that borrow the AI of another one.
		int type = projectile.type, outer = s_now;
		Begin((uint)type < (uint)s_projectiles ? type : 0);
		try {
			original(projectile);
		}
		finally {
			SwitchTo(outer);
		}
	}

	[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
	private static void TimeNpc(Action<NPC> original, NPC npc)
	{
		if (!MayTime()) {
			original(npc);
			return;
		}
		int type = npc.type, outer = s_now;
		Begin(s_projectiles + ((uint)type < (uint)s_npcs ? type : 0));
		try {
			original(npc);
		}
		finally {
			SwitchTo(outer);
		}
	}

	private static bool MayTime()
	{
		if (Program.IsMainThread)
			return s_running;
		Interlocked.Increment(ref s_others);
		return false;
	}

	private static void Begin(int type)
	{
		s_calls[type]++;
		SwitchTo(type * Parts + Around);
	}
}
