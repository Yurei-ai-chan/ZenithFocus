using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.ModLoader;
using Terraria.ModLoader.Core;

namespace ZenithFocusLab;

/// <summary>How the instances are visited, always twice in a row.</summary>
internal enum Way
{
	/// <summary>All entities at once, one after the other, in the order of tModLoader.</summary>
	ByEntity,

	/// <summary>The same inside out: for each global type all entities.</summary>
	ByType,

	/// <summary>
	/// Like <see cref="ByEntity"/>, and calls an empty method of tModLoader on each instance. It is the same one every time,
	/// so the processor guesses it better than the methods of the mods.
	/// </summary>
	Call,

	/// <summary>Every entity by itself, right before the game calls the hook for it.</summary>
	Alone,
}

/// <summary>What one update gave. The times are ticks of <see cref="Stopwatch"/>.</summary>
internal readonly record struct WalkSample(int Entities, long Instances, double First, double Second);

/// <summary>
/// Visits the instances of GlobalNPC or GlobalProjectile that tModLoader is about to call for a hook, reads one field of
/// each, and calls none of them. The second visit finds everything in the caches, so the difference is memory.
/// </summary>
/// <remarks>
/// It happens when the game calls the hook for the first time in an update, so the caches hold what they hold in the real
/// game. Every update only does one way for one hook, because it leaves the caches warm for the others.
/// </remarks>
internal static class GlobalWalk
{
	private const BindingFlags Any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

	private const int PostAi = 0, ResetEffects = 1, LifeRegen = 2, PreAi = 3;

	public static readonly string[] Names = ["NPCLoader.PostAI", "NPCLoader.ResetEffects", "NPCLoader.UpdateLifeRegen", "ProjectileLoader.PreAI"];

	private static readonly int s_ways = Enum.GetValues<Way>().Length;
	private static readonly List<IDisposable> s_hooks = [];

	private static GlobalHookList<GlobalNPC>[] s_npcLists;
	private static GlobalHookList<GlobalProjectile> s_projectileList;
	private static NPC[] s_npcs = [];
	private static Projectile[] s_projectiles = [];

	private static List<WalkSample>[] s_samples;
	private static Dictionary<Type, long>[] s_attached;

	/// <summary>Which hook and which way this update is for.</summary>
	private static int s_turn;
	private static WalkSample s_now;
	private static double s_clock;
	private static bool s_running;
	private static long s_others;

	/// <summary>Keeps the compiler from leaving out the reads.</summary>
	private static long s_sum;

	public static long Others => Interlocked.Read(ref s_others);

	public static bool IsHooked => s_hooks.Count > 0;

	/// <summary>Why there is no <see cref="Way.Call"/> for NPCs or projectiles, or null.</summary>
	public static string NoNpcCall { get; private set; }

	public static string NoProjectileCall { get; private set; }

	/// <summary>What ended it early, or null.</summary>
	public static string Problem { get; private set; }

	public static MethodInfo[] Methods =>
	[
		typeof(NPCLoader).GetMethod("PostAI", Any, [typeof(NPC)]),
		typeof(NPCLoader).GetMethod("ResetEffects", Any, [typeof(NPC)]),
		typeof(NPCLoader).GetMethod("UpdateLifeRegen", Any, [typeof(NPC), typeof(int).MakeByRefType()]),
		typeof(ProjectileLoader).GetMethod("PreAI", Any, [typeof(Projectile)]),
	];

	public static bool IsNpcs(int hook) => hook != PreAi;

	private static bool Can(int hook, Way way) => way != Way.Call || (IsNpcs(hook) ? NoNpcCall : NoProjectileCall) == null;

	/// <summary>Only where hooks may move.</summary>
	public static void Hook()
	{
		if (IsHooked)
			return;
		s_npcLists = [List<GlobalNPC>(typeof(NPCLoader), "HookPostAI"), List<GlobalNPC>(typeof(NPCLoader), "HookResetEffects"), List<GlobalNPC>(typeof(NPCLoader), "HookUpdateLifeRegen")];
		s_projectileList = List<GlobalProjectile>(typeof(ProjectileLoader), "HookPreAI");
		(s_npcs, s_projectiles) = (new NPC[Main.npc.Length], new Projectile[Main.projectile.Length]);
		NoNpcCall = WhyNoCall(s_npcLists.SelectMany(list => list.Enumerate().ToArray()).Select(global => ((Action<NPC, bool>)global.OnGoToStatue).Method), typeof(GlobalNPC).GetMethod("OnGoToStatue"));
		NoProjectileCall = WhyNoCall(s_projectileList.Enumerate().ToArray().Select(global => ((Action<Projectile>)global.PrepareBombToBlow).Method), typeof(GlobalProjectile).GetMethod("PrepareBombToBlow"));
		// Compiles everything. The empty methods are compiled again after 30 calls, long before anything counts.
		for (int turn = 0; turn < Names.Length * s_ways; turn++) {
			int hook = turn % Names.Length;
			var way = (Way)(turn / Names.Length);
			for (int i = 0, count = Collect(hook); i < (way == Way.Call ? 40 : 1) && Can(hook, way); i++)
				Time(hook, way, count);
		}
		try {
			// Outermost, so that no hook of a mod runs before the first visit.
			var methods = Methods;
			var outermost = new DetourConfig("ZenithFocusLab", int.MaxValue, null, null);
			s_hooks.Add(new Hook(methods[PostAi], BeforePostAi, outermost));
			s_hooks.Add(new Hook(methods[ResetEffects], BeforeResetEffects, outermost));
			s_hooks.Add(new Hook(methods[LifeRegen], BeforeLifeRegen, outermost));
			s_hooks.Add(new Hook(methods[PreAi], BeforePreAi, outermost));
		}
		catch (Exception) {
			Remove();
			throw;
		}

		static GlobalHookList<T> List<T>(Type loader, string name) where T : GlobalType<T> => (GlobalHookList<T>)loader.GetField(name, Any).GetValue(null);
	}

	/// <summary>Whether the method of tModLoader is empty, and is what every one of these instances would run.</summary>
	private static string WhyNoCall(IEnumerable<MethodInfo> called, MethodInfo empty)
	{
		if (empty.GetMethodBody().GetILAsByteArray() is not [0x2A] || DetourManager.GetDetourInfo(empty).IsDetoured)
			return $"{MethodNames.Describe(empty)} is not empty";
		return called.FirstOrDefault(method => method.DeclaringType != empty.DeclaringType) is { } other ? $"{MethodNames.Describe(other)} is code of a mod" : null;
	}

	/// <summary>Where <see cref="Hook"/> may be called. Returns false when another thread also calls them. Then the hooks stay.</summary>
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
		s_hooks.ForEach(hook => hook.Dispose());
		s_hooks.Clear();
		// No entity and no mod has to stay in memory because of us.
		(s_npcLists, s_projectileList, s_npcs, s_projectiles, s_attached) = (null, null, [], [], null);
	}

	public static void Start()
	{
		s_samples = [.. Enumerable.Range(0, Names.Length * s_ways).Select(_ => new List<WalkSample>())];
		s_attached = [.. Names.Select(_ => new Dictionary<Type, long>())];
		(s_turn, s_now, Problem) = (0, default, null);
		s_clock = Enumerable.Range(0, 1000).Average(_ => (double)-(Stopwatch.GetTimestamp() - Stopwatch.GetTimestamp()));
		s_running = true;
	}

	public static void Stop() => s_running = false;

	/// <summary>After an update of the world.</summary>
	public static void NextUpdate()
	{
		if (!s_running)
			return;
		if (s_now.Entities > 0)
			s_samples[s_turn].Add(s_now);
		s_now = default;
		s_turn = (s_turn + 1) % s_samples.Length;
	}

	public static IReadOnlyList<WalkSample> Take(int hook, Way way) => s_samples[(int)way * Names.Length + hook];

	/// <summary>How many instances of each mod an entity has for this hook, the most first.</summary>
	public static List<(string Mod, double PerEntity)> Attached(int hook)
	{
		double entities = Take(hook, Way.ByEntity).Sum(sample => sample.Entities);
		// Mod.Name could be code of the mod. The assembly has the same name.
		return [.. s_attached[hook].GroupBy(each => each.Key.Assembly.GetName().Name, each => each.Value).Select(mod => (mod.Key, mod.Sum() / entities)).OrderByDescending(mod => mod.Item2)];
	}

	// ---- The hooks ----

	private delegate void LifeRegenMethod(NPC npc, ref int damage);

	private static void BeforePostAi(Action<NPC> original, NPC npc)
	{
		Before(PostAi, npc, null);
		original(npc);
	}

	private static void BeforeResetEffects(Action<NPC> original, NPC npc)
	{
		Before(ResetEffects, npc, null);
		original(npc);
	}

	private static void BeforeLifeRegen(LifeRegenMethod original, NPC npc, ref int damage)
	{
		Before(LifeRegen, npc, null);
		original(npc, ref damage);
	}

	private static bool BeforePreAi(Func<Projectile, bool> original, Projectile projectile)
	{
		Before(PreAi, null, projectile);
		return original(projectile);
	}

	private static void Before(int hook, NPC npc, Projectile projectile)
	{
		if (!Program.IsMainThread) {
			Interlocked.Increment(ref s_others);
			return;
		}
		if (!s_running || s_turn % Names.Length != hook)
			return;
		var way = (Way)(s_turn / Names.Length);
		if (!Can(hook, way) || way != Way.Alone && s_now.Entities > 0)
			return;
		try {
			int count = 1;
			if (way != Way.Alone)
				count = Collect(hook);
			else if (IsNpcs(hook))
				s_npcs[0] = npc;
			else
				s_projectiles[0] = projectile;
			var sample = Time(hook, way, count);
			s_now = new WalkSample(s_now.Entities + count, s_now.Instances + sample.Instances, s_now.First + sample.First, s_now.Second + sample.Second);
			if (way == Way.ByEntity)
				CountTypes(hook, count);
		}
		catch (Exception e) {
			// The update has to go on.
			Problem = $"{Names[hook]}, {way}: {e.GetType().Name}: {e.Message}";
			s_running = false;
		}
	}

	/// <summary>
	/// Beforehand, because looking for the active ones reads all others too. The game has just read much of an entity itself
	/// when it calls a hook.
	/// </summary>
	private static int Collect(int hook)
	{
		int count = 0;
		if (IsNpcs(hook)) {
			foreach (var npc in Main.npc) {
				if (npc is { active: true })
					s_npcs[count++] = npc;
			}
		}
		else {
			foreach (var projectile in Main.projectile) {
				if (projectile is { active: true })
					s_projectiles[count++] = projectile;
			}
		}
		return count;
	}

	private static void CountTypes(int hook, int count)
	{
		for (int i = 0; i < count; i++) {
			if (IsNpcs(hook)) {
				foreach (var global in s_npcLists[hook].Enumerate(s_npcs[i]))
					CollectionsMarshal.GetValueRefOrAddDefault(s_attached[hook], global.GetType(), out _)++;
			}
			else {
				foreach (var global in s_projectileList.Enumerate(s_projectiles[i]))
					CollectionsMarshal.GetValueRefOrAddDefault(s_attached[hook], global.GetType(), out _)++;
			}
		}
	}

	// ---- The visits. Compiled once and for good, like the timers ----

	[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
	private static WalkSample Time(int hook, Way way, int count)
	{
		long start = Stopwatch.GetTimestamp();
		long instances = Visit(hook, way, count);
		long middle = Stopwatch.GetTimestamp();
		Visit(hook, way, count);
		return new WalkSample(count, instances, middle - start - s_clock, Stopwatch.GetTimestamp() - middle - s_clock);
	}

	[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
	private static long Visit(int hook, Way way, int count) => way switch {
		Way.ByType => IsNpcs(hook) ? ReadByType(s_npcLists[hook], s_npcs, count) : ReadByType(s_projectileList, s_projectiles, count),
		Way.Call => IsNpcs(hook) ? Call(s_npcLists[hook], s_npcs, count) : Call(s_projectileList, s_projectiles, count),
		_ => IsNpcs(hook) ? Read(s_npcLists[hook], s_npcs, count) : Read(s_projectileList, s_projectiles, count),
	};

	[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
	private static long Read(GlobalHookList<GlobalNPC> list, NPC[] npcs, int count)
	{
		long instances = 0, sum = 0;
		for (int i = 0; i < count; i++) {
			foreach (var global in list.Enumerate(npcs[i])) {
				sum += global.StaticIndex;
				instances++;
			}
		}
		s_sum += sum;
		return instances;
	}

	[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
	private static long Read(GlobalHookList<GlobalProjectile> list, Projectile[] projectiles, int count)
	{
		long instances = 0, sum = 0;
		for (int i = 0; i < count; i++) {
			foreach (var global in list.Enumerate(projectiles[i])) {
				sum += global.StaticIndex;
				instances++;
			}
		}
		s_sum += sum;
		return instances;
	}

	[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
	private static long Call(GlobalHookList<GlobalNPC> list, NPC[] npcs, int count)
	{
		long instances = 0, sum = 0;
		for (int i = 0; i < count; i++) {
			foreach (var global in list.Enumerate(npcs[i])) {
				sum += global.StaticIndex;
				global.OnGoToStatue(npcs[i], false);
				instances++;
			}
		}
		s_sum += sum;
		return instances;
	}

	[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
	private static long Call(GlobalHookList<GlobalProjectile> list, Projectile[] projectiles, int count)
	{
		long instances = 0, sum = 0;
		for (int i = 0; i < count; i++) {
			foreach (var global in list.Enumerate(projectiles[i])) {
				sum += global.StaticIndex;
				global.PrepareBombToBlow(projectiles[i]);
				instances++;
			}
		}
		s_sum += sum;
		return instances;
	}

	// As in EntityGlobalsEnumerator: a type without a slot has one instance for all entities, and an empty slot means that
	// it is not attached to this one.
	[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
	private static long ReadByType(GlobalHookList<GlobalNPC> list, NPC[] npcs, int count)
	{
		long instances = 0, sum = 0;
		foreach (var type in list.Enumerate()) {
			int slot = type.PerEntityIndex;
			for (int i = 0; i < count; i++) {
				ReadOnlySpan<GlobalNPC> own = npcs[i].EntityGlobals;
				if ((slot < 0 ? type : slot < own.Length ? own[slot] : null) is not { } global)
					continue;
				sum += global.StaticIndex;
				instances++;
			}
		}
		s_sum += sum;
		return instances;
	}

	[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
	private static long ReadByType(GlobalHookList<GlobalProjectile> list, Projectile[] projectiles, int count)
	{
		long instances = 0, sum = 0;
		foreach (var type in list.Enumerate()) {
			int slot = type.PerEntityIndex;
			for (int i = 0; i < count; i++) {
				ReadOnlySpan<GlobalProjectile> own = projectiles[i].EntityGlobals;
				if ((slot < 0 ? type : slot < own.Length ? own[slot] : null) is not { } global)
					continue;
				sum += global.StaticIndex;
				instances++;
			}
		}
		s_sum += sum;
		return instances;
	}
}
