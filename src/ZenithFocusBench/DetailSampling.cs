using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using MonoMod.RuntimeDetour;
using ZenithFocus.Shared;
using Terraria;
using Terraria.DataStructures;
using Terraria.ModLoader;

namespace ZenithFocusBench
{
	/// <summary>
	/// Splits the AI cost of one update in sixteen, and the first draw after it, also by entity type. The hooks sit on functions called thousands of times per update and cost something
	/// even when not sampling, so they only exist when the setting was on while loading.
	/// </summary>
	internal static class DetailSampling
	{
		public const int SampleEvery = 16;
		private const int CalibrationRounds = 7;
		private const int CalibrationCalls = 20000;
		private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

		private delegate void ProjectileCall(Projectile projectile);
		private delegate void ProjectileHook(ProjectileCall orig, Projectile projectile);
		private delegate bool ProjectileTest(Projectile projectile);
		private delegate bool ProjectileTestHook(ProjectileTest orig, Projectile projectile);
		private delegate void NpcCall(NPC npc);
		private delegate void NpcHook(NpcCall orig, NPC npc);
		private delegate bool NpcTest(NPC npc);
		private delegate bool NpcTestHook(NpcTest orig, NPC npc);
		private delegate void NpcDrawCall(Main self, SpriteBatch batch, NPC npc, bool behindTiles, Vector2 screenPosition);
		private delegate void NpcDrawHook(NpcDrawCall orig, Main self, SpriteBatch batch, NPC npc, bool behindTiles, Vector2 screenPosition);
		private delegate void ProjectileDrawCall(Main self, Projectile projectile);
		private delegate void ProjectileDrawHook(ProjectileDrawCall orig, Main self, Projectile projectile);
		private delegate void HeldProjectileCall(PlayerDrawSet drawInfo, Projectile projectile);
		private delegate void HeldProjectileHook(HeldProjectileCall orig, PlayerDrawSet drawInfo, Projectile projectile);
		private delegate bool? HitTest(Projectile projectile, NPC npc);
		private delegate bool? HitTestHook(HitTest orig, Projectile projectile, NPC npc);

		private sealed class Probe
		{
			public DetailProbe Data;
			public int Depth;
		}

		private static List<Hook> _hooks;
		private static List<string> _problems;
		private static DetailCost _cost;

		private static bool s_sampling;
		private static bool s_drawPending;
		private static bool s_drawing;
		private static int s_sampledDraws;
		private static int s_thread;
		private static uint s_countAtBegin;
		private static int s_sampledUpdates;
		private static Probe s_projectileAI, s_projectilePreAI, s_projectileModAI, s_projectilePostAI, s_projectileDamage;
		private static Probe s_npcAI, s_npcPreAI, s_npcModAI, s_npcPostAI;
		private static Probe s_npcDraw, s_projectileDraw;
		private static TypeLedger s_npcTypes, s_projectileTypes;
		private static long s_projectilePreTrue, s_npcPreTrue, s_canHit, s_expectedProjectile, s_expectedNpc;

		public static bool Enabled { get; private set; }

		/// <summary>An update of the current frame was sampled.</summary>
		public static bool SampledThisFrame;

		public static IReadOnlyList<string> Problems => _problems;

		public static void Install()
		{
			_hooks = new List<Hook>();
			_problems = new List<string>();
			CreateProbes(1, 1);
			Calibrate();

			var outermost = new DetourConfig(nameof(ZenithFocusBench), int.MaxValue, null, null);
			// Small callees first, for the same reason as in PhaseHooks.
			Add(typeof(ProjectileLoader), "PreAI", (ProjectileTestHook)ProjectilePreAI, outermost);
			Add(typeof(ProjectileLoader), "AI", (ProjectileHook)ProjectileModAI, outermost);
			Add(typeof(ProjectileLoader), "PostAI", (ProjectileHook)ProjectilePostAI, outermost);
			Add(typeof(ProjectileLoader), "ProjectileAI", (ProjectileHook)ProjectileAI, outermost);
			Add(typeof(NPCLoader), "PreAI", (NpcTestHook)NpcPreAI, outermost);
			Add(typeof(NPCLoader), "AI", (NpcHook)NpcModAI, outermost);
			Add(typeof(NPCLoader), "PostAI", (NpcHook)NpcPostAI, outermost);
			Add(typeof(NPCLoader), "NPCAI", (NpcHook)NpcAI, outermost);
			Add(typeof(CombinedHooks), "CanHitNPCWithProj", (HitTestHook)CanHitNPCWithProj, outermost);
			Add(typeof(Projectile), "Damage", (ProjectileHook)ProjectileDamage, outermost);

			// Everything drawn for one entity goes through these two, whichever list it was in. DrawNPC and DrawProj miss held projectiles
			// and calls from other mods. DrawNPCDirect is far too long to be inlined.
			Add(typeof(Main), "DrawNPCDirect", (NpcDrawHook)NpcDraw, outermost);
			Add(typeof(Main), "DrawProj_Inner", (ProjectileDrawHook)ProjectileDraw, outermost);
			// DrawProj_Inner is short: after a mod reload its callers may exist with a copy of it inside, which no hook can see.
			// Hooking them as well makes them compile again.
			Add(typeof(Main), "DrawProjDirect", (On_Main.hook_DrawProjDirect)PassDrawProjDirect, outermost);
			Add(typeof(Main), "DrawProj", (On_Main.hook_DrawProj)PassDrawProj, outermost);
			Add(typeof(PlayerDrawLayers), "DrawHeldProj", (HeldProjectileHook)PassHeldProjectile, outermost);
			Enabled = true;
		}

		/// <summary>
		/// Call after PhaseHooks. The first hook compiles DoDraw again, and the main thread keeps running it while mods load: a small function
		/// hooked later could already be copied into it, and hooking DoDraw once more would not undo that.
		/// </summary>
		public static void InstallDrawRoot() =>
			Add(typeof(Main), "DoDraw", (On_Main.hook_DoDraw)DoDraw, new DetourConfig(nameof(ZenithFocusBench), int.MaxValue, null, null));

		public static void Uninstall()
		{
			Enabled = false;
			s_sampling = s_drawPending = s_drawing = false;
			if (_hooks != null) {
				for (int i = _hooks.Count - 1; i >= 0; i--)
					_hooks[i].Dispose();
			}
			_hooks = null;
			_problems = null;
			s_projectileAI = s_projectilePreAI = s_projectileModAI = s_projectilePostAI = s_projectileDamage = null;
			s_npcAI = s_npcPreAI = s_npcModAI = s_npcPostAI = null;
			s_npcDraw = s_projectileDraw = null;
			s_npcTypes = s_projectileTypes = null;
		}

		private static void Add(Type type, string name, Delegate hook, DetourConfig config)
		{
			try {
				MethodInfo method = type.GetMethod(name, Any) ?? throw new MissingMethodException(type.Name, name);
				_hooks.Add(new Hook(method, hook, config));
			}
			catch (Exception e) {
				string message = "詳細取樣的量測點 `" + type.Name + "." + name + "` 沒有裝上，相關數字不可信。";
				_problems.Add(message);
				ZenithFocusBench.Warn("Detailed measuring point " + type.Name + "." + name + " was not installed: " + ZenithFocusBench.Describe(e));
			}
		}

		private static void CreateProbes(int npcTypes, int projectileTypes)
		{
			var open = new TypeLedger.OpenCalls();
			s_npcTypes = new TypeLedger(npcTypes, open);
			s_projectileTypes = new TypeLedger(projectileTypes, open);
			s_npcDraw = new Probe();
			s_projectileDraw = new Probe();
			s_projectileAI = new Probe();
			s_projectilePreAI = new Probe();
			s_projectileModAI = new Probe();
			s_projectilePostAI = new Probe();
			s_projectileDamage = new Probe();
			s_npcAI = new Probe();
			s_npcPreAI = new Probe();
			s_npcModAI = new Probe();
			s_npcPostAI = new Probe();
			s_projectilePreTrue = s_npcPreTrue = s_canHit = s_expectedProjectile = s_expectedNpc = 0;
			s_sampledUpdates = s_sampledDraws = 0;
			s_drawPending = false;
		}

		public static void Reset()
		{
			if (!Enabled)
				return;
			CreateProbes(NPCLoader.NPCCount, ProjectileLoader.ProjectileCount);
			s_thread = Environment.CurrentManagedThreadId;
		}

		public static DetailResult TakeResult()
		{
			if (!Enabled)
				return null;
			return new DetailResult {
				SampleEvery = SampleEvery,
				SampledUpdates = s_sampledUpdates,
				Cost = _cost,
				Projectiles = new DetailGroup {
					Outer = s_projectileAI.Data, PreAI = s_projectilePreAI.Data, AI = s_projectileModAI.Data, PostAI = s_projectilePostAI.Data,
					PreAITrue = s_projectilePreTrue, ExpectedCalls = s_expectedProjectile,
				},
				Npcs = new DetailGroup {
					Outer = s_npcAI.Data, PreAI = s_npcPreAI.Data, AI = s_npcModAI.Data, PostAI = s_npcPostAI.Data,
					PreAITrue = s_npcPreTrue, ExpectedCalls = s_expectedNpc,
				},
				ProjectileDamage = s_projectileDamage.Data,
				CanHitCalls = s_canHit,
				SampledDraws = s_sampledDraws,
				NpcDraw = s_npcDraw.Data,
				ProjectileDraw = s_projectileDraw.Data,
				Types = TypeNames.Collect(s_npcTypes, s_projectileTypes),
			};
		}

		// ---- Called by the recorder. No allocation below this line. ----

		public static void BeginUpdate()
		{
			if (!Enabled)
				return;
			s_countAtBegin = Main.GameUpdateCount;
			s_sampling = s_countAtBegin % SampleEvery == 0;
		}

		public static void EndUpdate()
		{
			if (!s_sampling)
				return;
			s_sampling = false;
			// Most calls of DoUpdate return early when the screen runs faster than the game.
			if (Main.GameUpdateCount == s_countAtBegin)
				return;
			// A mod may run several game updates inside one call to catch up; all of them were measured.
			s_sampledUpdates += (int)(Main.GameUpdateCount - s_countAtBegin);
			s_drawPending = true;
			SampledThisFrame = true;
		}

		public static void BeforeProjectiles()
		{
			if (!s_sampling)
				return;
			Projectile[] list = Main.projectile;
			for (int i = 0; i < list.Length - 1; i++)
				if (list[i].active) {
					s_expectedProjectile += list[i].extraUpdates + 1;
					s_projectileTypes.CountPresent(list[i].type);
				}
		}

		public static void BeforeNpcs()
		{
			if (!s_sampling)
				return;
			NPC[] list = Main.npc;
			for (int i = 0; i < list.Length - 1; i++)
				if (list[i].active) {
					s_expectedNpc++;
					s_npcTypes.CountPresent(list[i].type);
				}
		}

		private static bool Sampling {
			[MethodImpl(MethodImplOptions.AggressiveInlining)]
			get => s_sampling && Environment.CurrentManagedThreadId == s_thread;
		}

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		private static long Open(Probe probe)
		{
			probe.Data.Calls++;
			probe.Depth++;
			return Stopwatch.GetTimestamp();
		}

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		private static long Close(Probe probe, long start)
		{
			long ticks = Stopwatch.GetTimestamp() - start;
			// A nested call of the same function is already inside the outer one's time.
			if (--probe.Depth == 0)
				probe.Data.Ticks += ticks;
			return ticks;
		}

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		private static void ProjectileAI(ProjectileCall orig, Projectile projectile)
		{
			if (!Sampling) {
				orig(projectile);
				return;
			}
			TypeLedger.Scope scope = s_projectileTypes.Enter(TypePart.Ai, projectile, projectile.type);
			long start = Open(s_projectileAI);
			try {
				orig(projectile);
			}
			finally {
				s_projectileTypes.Exit(scope, Close(s_projectileAI, start));
			}
		}

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		private static bool ProjectilePreAI(ProjectileTest orig, Projectile projectile)
		{
			if (!Sampling)
				return orig(projectile);
			s_projectileTypes.CountInner(projectile, projectile.type);
			long start = Open(s_projectilePreAI);
			bool result = false;
			try {
				result = orig(projectile);
			}
			finally {
				Close(s_projectilePreAI, start);
			}
			if (result)
				s_projectilePreTrue++;
			return result;
		}

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		private static void ProjectileModAI(ProjectileCall orig, Projectile projectile)
		{
			if (!Sampling) {
				orig(projectile);
				return;
			}
			TypeLedger.Scope scope = s_projectileTypes.Enter(TypePart.ModAi, projectile, projectile.type);
			long start = Open(s_projectileModAI);
			try {
				orig(projectile);
			}
			finally {
				s_projectileTypes.Exit(scope, Close(s_projectileModAI, start));
			}
		}

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		private static void ProjectilePostAI(ProjectileCall orig, Projectile projectile)
		{
			if (!Sampling) {
				orig(projectile);
				return;
			}
			s_projectileTypes.CountInner(projectile, projectile.type);
			long start = Open(s_projectilePostAI);
			try {
				orig(projectile);
			}
			finally {
				Close(s_projectilePostAI, start);
			}
		}

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		private static void ProjectileDamage(ProjectileCall orig, Projectile projectile)
		{
			if (!Sampling) {
				orig(projectile);
				return;
			}
			TypeLedger.Scope scope = s_projectileTypes.Enter(TypePart.Damage, projectile, projectile.type);
			long start = Open(s_projectileDamage);
			try {
				orig(projectile);
			}
			finally {
				s_projectileTypes.Exit(scope, Close(s_projectileDamage, start));
			}
		}

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		private static bool? CanHitNPCWithProj(HitTest orig, Projectile projectile, NPC npc)
		{
			if (Sampling) {
				s_canHit++;
				s_projectileTypes.CountHit(projectile, projectile.type);
			}
			return orig(projectile, npc);
		}

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		private static void NpcAI(NpcCall orig, NPC npc)
		{
			if (!Sampling) {
				orig(npc);
				return;
			}
			TypeLedger.Scope scope = s_npcTypes.Enter(TypePart.Ai, npc, npc.type);
			long start = Open(s_npcAI);
			try {
				orig(npc);
			}
			finally {
				s_npcTypes.Exit(scope, Close(s_npcAI, start));
			}
		}

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		private static bool NpcPreAI(NpcTest orig, NPC npc)
		{
			if (!Sampling)
				return orig(npc);
			s_npcTypes.CountInner(npc, npc.type);
			long start = Open(s_npcPreAI);
			bool result = false;
			try {
				result = orig(npc);
			}
			finally {
				Close(s_npcPreAI, start);
			}
			if (result)
				s_npcPreTrue++;
			return result;
		}

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		private static void NpcModAI(NpcCall orig, NPC npc)
		{
			if (!Sampling) {
				orig(npc);
				return;
			}
			TypeLedger.Scope scope = s_npcTypes.Enter(TypePart.ModAi, npc, npc.type);
			long start = Open(s_npcModAI);
			try {
				orig(npc);
			}
			finally {
				s_npcTypes.Exit(scope, Close(s_npcModAI, start));
			}
		}

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		private static void NpcPostAI(NpcCall orig, NPC npc)
		{
			if (!Sampling) {
				orig(npc);
				return;
			}
			s_npcTypes.CountInner(npc, npc.type);
			long start = Open(s_npcPostAI);
			try {
				orig(npc);
			}
			finally {
				Close(s_npcPostAI, start);
			}
		}

		private static bool Drawing {
			[MethodImpl(MethodImplOptions.AggressiveInlining)]
			get => s_drawing && Environment.CurrentManagedThreadId == s_thread;
		}

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		private static void DoDraw(On_Main.orig_DoDraw orig, Main self, GameTime gameTime)
		{
			if (!s_drawPending || Environment.CurrentManagedThreadId != s_thread) {
				orig(self, gameTime);
				return;
			}
			// A screen faster than 60 Hz draws the same update again; those draws are not measured.
			s_drawPending = false;
			s_sampledDraws++;
			s_drawing = true;
			try {
				orig(self, gameTime);
			}
			finally {
				s_drawing = false;
			}
		}

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		private static void NpcDraw(NpcDrawCall orig, Main self, SpriteBatch batch, NPC npc, bool behindTiles, Vector2 screenPosition)
		{
			// The bestiary and the credits draw NPCs that are not in the world.
			if (!Drawing || (uint)npc.whoAmI >= (uint)Main.npc.Length || Main.npc[npc.whoAmI] != npc) {
				orig(self, batch, npc, behindTiles, screenPosition);
				return;
			}
			TypeLedger.Scope scope = s_npcTypes.Enter(TypePart.Draw, npc, npc.type);
			long start = Open(s_npcDraw);
			try {
				orig(self, batch, npc, behindTiles, screenPosition);
			}
			finally {
				s_npcTypes.Exit(scope, Close(s_npcDraw, start));
			}
		}

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		private static void ProjectileDraw(ProjectileDrawCall orig, Main self, Projectile projectile)
		{
			if (!Drawing || (uint)projectile.whoAmI >= (uint)Main.projectile.Length || Main.projectile[projectile.whoAmI] != projectile) {
				orig(self, projectile);
				return;
			}
			TypeLedger.Scope scope = s_projectileTypes.Enter(TypePart.Draw, projectile, projectile.type);
			long start = Open(s_projectileDraw);
			try {
				orig(self, projectile);
			}
			finally {
				s_projectileTypes.Exit(scope, Close(s_projectileDraw, start));
			}
		}

		private static void PassDrawProj(On_Main.orig_DrawProj orig, Main self, int i) => orig(self, i);

		private static void PassDrawProjDirect(On_Main.orig_DrawProjDirect orig, Main self, Projectile projectile) => orig(self, projectile);

		private static void PassHeldProjectile(HeldProjectileCall orig, PlayerDrawSet drawInfo, Projectile projectile) => orig(drawInfo, projectile);

		// ---- Calibration: the real hook bodies on functions that do nothing. ----

		private static int s_sink;

		[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
		private static void Plain(Projectile projectile) => s_sink++;

		[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
		private static void Measured(Projectile projectile) => s_sink++;

		[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
		private static bool? Counted(Projectile projectile, NPC npc)
		{
			s_sink++;
			return null;
		}

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		private static void Calibrate()
		{
			_cost = default;
			try {
				using var measured = new Hook(typeof(DetailSampling).GetMethod(nameof(Measured), Any), (ProjectileHook)ProjectileAI);
				using var counted = new Hook(typeof(DetailSampling).GetMethod(nameof(Counted), Any), (HitTestHook)CanHitNPCWithProj);
				// The game does not run entity updates while mods load, so borrowing the live flags is safe.
				s_thread = Environment.CurrentManagedThreadId;
				// The hooks read its type. No constructor: that would run the game's own setup code this early.
				var dummy = (Projectile)RuntimeHelpers.GetUninitializedObject(typeof(Projectile));
				long plain = long.MaxValue, pass = long.MaxValue, full = long.MaxValue, inside = long.MaxValue, count = long.MaxValue;
				for (int round = 0; round < CalibrationRounds; round++) {
					s_sampling = false;
					long start = Stopwatch.GetTimestamp();
					for (int i = 0; i < CalibrationCalls; i++)
						Plain(dummy);
					plain = Math.Min(plain, Stopwatch.GetTimestamp() - start);

					start = Stopwatch.GetTimestamp();
					for (int i = 0; i < CalibrationCalls; i++)
						Measured(dummy);
					pass = Math.Min(pass, Stopwatch.GetTimestamp() - start);

					s_sampling = true;
					s_projectileAI.Data = default;
					start = Stopwatch.GetTimestamp();
					for (int i = 0; i < CalibrationCalls; i++)
						Measured(dummy);
					full = Math.Min(full, Stopwatch.GetTimestamp() - start);
					inside = Math.Min(inside, s_projectileAI.Data.Ticks);

					start = Stopwatch.GetTimestamp();
					for (int i = 0; i < CalibrationCalls; i++)
						Counted(dummy, null);
					count = Math.Min(count, Stopwatch.GetTimestamp() - start);
				}
				_cost.Full = Per(full - plain);
				_cost.Inside = Math.Min(_cost.Full, Per(inside - plain));
				_cost.Pass = Per(pass - plain);
				_cost.Count = Per(count - plain);
			}
			catch (Exception e) {
				_problems.Add("詳細取樣的成本校正失敗，「扣除後」等於沒有扣除。");
				ZenithFocusBench.Warn("Calibration of the detailed hooks failed: " + ZenithFocusBench.Describe(e));
			}
			finally {
				s_sampling = false;
				CreateProbes(1, 1);
			}
		}

		private static double Per(long ticks) => Math.Max(0, ClockCalibration.ToNs(ticks, CalibrationCalls));
	}
}
