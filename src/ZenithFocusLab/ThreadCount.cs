using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using MonoMod.RuntimeDetour;
using ZenithFocus;
using Terraria;

namespace ZenithFocusLab;

/// <summary>
/// Counts from which threads the methods are called whose hooks ZenithFocus and this mod move during the game. When a hook
/// goes in or out while another thread calls the same method, the game can crash. These hooks go in when the mods are
/// loaded and do not depend on the patches, so they count while a patch is on and while it is off.
/// </summary>
/// <remarks>
/// One costs about 45 ns per call. Projectile.Colliding is called far more often without hit-filter, which would then look
/// better than it is in every recording. So that one is only counted after /stlab threads all. Only verify mode hooks it.
/// </remarks>
internal static class ThreadCount
{
	/// <summary>One method. The hook counts and calls the method.</summary>
	private sealed class Counter(string method, Delegate hook)
	{
		private long main, others, mainBefore, othersBefore;

		public string Method => method;

		/// <summary>Null while nothing is counted.</summary>
		public Hook Installed { get; private set; }

		public void Start(MethodInfo target) => Installed ??= new Hook(target, hook);

		public void Stop()
		{
			Installed?.Dispose();
			Installed = null;
		}

		/// <summary>Where the first call from another thread came from.</summary>
		public string First { get; private set; }

		public long Others => Interlocked.Read(ref others);

		public void Count()
		{
			if (Program.IsMainThread)
				main++;
			else if (Interlocked.Increment(ref others) == 1)
				First = new StackTrace(2, fNeedFileInfo: false).ToString();
		}

		/// <summary>The second pair is since the last time this was called.</summary>
		public string Take(out bool called)
		{
			long nowMain = main, nowOthers = Others;
			called = nowMain + nowOthers > mainBefore + othersBefore;
			string text = $"{nowMain} calls from the main thread, {nowOthers} from others; since the last time {nowMain - mainBefore} and {nowOthers - othersBefore}";
			(mainBefore, othersBefore) = (nowMain, nowOthers);
			return text;
		}
	}

	// A new patch needs a line here and a hook below. Until then the first line of the report says "threads UNKNOWN".
	private static readonly Counter s_damage = new("Projectile.Damage", CountDamage);
	private static readonly Counter s_colliding = new("Projectile.Colliding", CountColliding);
	private static readonly Counter s_npcAi = new("NPC.VanillaAI", CountNpcAi);
	private static readonly Counter s_projectileAi = new("ProjectileLoader.ProjectileAI", CountProjectileAi);
	private static readonly Counter s_outline = new("TileEdgeHighlight.CombineTileTargets", CountOutline);
	private static readonly Counter s_arena = new("ScalArenaMetaball.DrawInstances", CountArena);
	private static readonly Counter s_shadow = new("ShadowIllusionDrawSystem.<DrawShadowProjectiles>g__hasInfernumGlobalProj|19_0", CountShadow);
	private static readonly Counter s_music = new("BaseMusicSceneEffect.SetSceneEffect", CountMusic);
	private static readonly Counter s_lumenyl = new("TileLightingSystem.UpdateUI", CountLumenyl);
	private static readonly Counter s_hiddenPlayer = new("PlayerPostProcessingShaderSystem.UpdateTargets", CountHiddenPlayer);
	private static readonly Counter s_goozma = new("LobotomizeAstrageldon.PreAI", CountGoozma);
	private static readonly Counter s_oldDuke = new("FUCKYOUOLDDUKESystem.KillOldDukeWrapper", CountOldDuke);
	private static readonly Counter s_bossNumbers = new("CalamityGlobalNPC.ResetEffects", CountBossNumbers);
	private static readonly Counter s_mapIcons = new("DoGPhase1HeadBehaviorOverride.RedefineMapSlotConditions", CountMapIcons);
	private static readonly Counter s_cooldowns = new("GlobalNPCOverrides.PreAI", CountCooldowns);
	private static readonly Counter s_immune = new("DoGPhase1BodyBehaviorOverride.KillUnbalancedDebuffs", CountImmune);
	private static readonly Counter s_draw = new("Main.DoDraw", CountDraw);
	private static readonly Counter s_section = new("WorldGen.SectionTileFrame", null);
	private static readonly Counter s_touhouMusic = new("BaseBossScene.SetSceneEffect", CountTouhouMusic);
	private static readonly Counter s_colosseum = new("LostColosseum_Aftermath.IsSceneEffectActive", CountColosseum);
	private static readonly Counter s_shields = new("WelkingShieldGProj.PreAI", CountShields);
	private static readonly Counter s_bodyDraw = new("DoGPhase1BodyBehaviorOverride.PreDraw", CountBodyDraw);
	private static readonly Counter s_tailDraw = new("DoGPhase1TailBehaviorOverride.PreDraw", CountTailDraw);
	private static readonly Counter s_rainSheets = new("LoopingTextureForeground.Draw", CountRainSheets);
	private static readonly Counter s_rainDrops = new("NuclearTorrentForeground.PostDraw", CountRainDrops);
	private static readonly Counter s_growth = new("WorldGen.UpdateWorld_Inner", CountGrowth);
	private static readonly Counter s_calamityGrowth = new("WorldMiscUpdateSystem.HandleTileGrowth", CountCalamityGrowth);
	private static readonly Counter s_musicFlags = new("MusicFlags.PreUpdate", CountMusicFlags);
	private static readonly Counter s_quests = new("QLPlayer.PostUpdate", CountQuests);
	private static readonly Counter s_entropyBuffs = new("CEDoTGlobalNPC.PostAI", CountEntropyBuffs);
	private static readonly Counter s_overhaulBuffs = new("OniMeiNPCEffects.PostAI", CountOverhaulBuffs);
	private static readonly Counter s_buffDamage = new("EDamageOverTimeNPC.UpdateLifeRegen", CountBuffDamage);
	private static readonly Counter[] s_all = [s_damage, s_colliding, s_npcAi, s_projectileAi, s_outline, s_arena, s_shadow, s_music, s_lumenyl, s_hiddenPlayer,
		s_goozma, s_oldDuke, s_bossNumbers, s_mapIcons, s_cooldowns, s_immune,
		s_touhouMusic, s_colosseum, s_shields, s_bodyDraw, s_tailDraw, s_rainSheets, s_rainDrops,
		s_growth, s_calamityGrowth, s_musicFlags, s_quests, s_entropyBuffs, s_overhaulBuffs, s_buffDamage, s_draw];

	/// <summary>Methods that only one other method calls, which is counted. ZenithFocus would take a hook on them for a foreign one.</summary>
	private static readonly Dictionary<string, string> s_onlyFrom = new() { ["Projectile.Damage_GetHitbox"] = "Projectile.Damage" };

	private static (string Patch, MethodInfo Method)[] s_moved = [];

	/// <summary>Where hooks may move, and after all mods have set up their patches.</summary>
	/// <param name="moved">The methods whose hooks come and go, and the patches they belong to.</param>
	public static void Install(IEnumerable<(string Patch, MethodInfo Method)> moved)
	{
		s_moved = moved.ToArray();
		Start(all: false);
	}

	private static void Start(bool all)
	{
		foreach (var counter in s_all) {
			if ((all || counter != s_colliding) && Array.Find(s_moved, each => NameOf(each.Method) == counter.Method).Method is { } method)
				counter.Start(method);
		}
	}

	/// <summary>
	/// Starts or stops counting; what was counted stays. Returns false when hooks cannot be moved now, or not any more
	/// because another thread calls one of the methods.
	/// </summary>
	/// <param name="all">Projectile.Colliding too.</param>
	public static bool Set(bool on, bool all = false)
	{
		if (!HookMoment.IsSafe || s_all.Any(counter => counter.Others > 0))
			return false;
		if (on)
			Start(all);
		else
			Remove();
		return true;
	}

	public static void Remove() => Array.ForEach(s_all, counter => counter.Stop());

	/// <summary>Whether /stlab sections has its hook in place, which then does the counting.</summary>
	public static bool SectionsAreTimed { get; set; }

	/// <summary>
	/// Where hooks may move. Takes out the counters that run inside of the AIs, because /stlab types would time them too.
	/// Returns what puts them back. When another thread was seen they stay.
	/// </summary>
	public static Action PauseAis()
	{
		Counter[] paused = s_npcAi.Others + s_projectileAi.Others > 0 ? [] : [.. new[] { s_npcAi, s_projectileAi }.Where(counter => counter.Installed != null)];
		Array.ForEach(paused, counter => counter.Stop());
		return () => Array.ForEach(paused, counter => counter.Start(Array.Find(s_moved, each => NameOf(each.Method) == counter.Method).Method));
	}

	public static void CountSection() => s_section.Count();

	/// <summary>
	/// tools/ab-run.ps1 reads this. No hook should be moved unless the first line starts with "threads OK". The others are
	/// "threads STOP", "threads UNKNOWN" for a patch that has no counter yet, and "threads OFF" while nothing is counted.
	/// </summary>
	public static List<string> Report()
	{
		var lines = new List<string>();
		var calledElsewhere = new List<string>();
		var idle = new List<string>();
		var unknown = new List<string>();
		var details = new List<string>();
		foreach (var group in s_moved.Select(each => (each.Patch, NameOf(each.Method))).Append(("ZenithFocusLab", s_section.Method)).GroupBy(each => each.Item2, each => each.Item1)) {
			var counter = group.Key == s_section.Method ? s_section : Array.Find(s_all, counter => counter.Method == group.Key);
			if (counter == s_section && !SectionsAreTimed)
				continue;
			string name = $"{group.Key} ({string.Join(", ", group)})";
			if (counter == null) {
				if (s_onlyFrom.TryGetValue(group.Key, out string caller))
					details.Add($"{name}: only called by {caller}");
				else
					unknown.Add(name);
				continue;
			}
			string note = counter == s_colliding && counter.Installed == null ? " (only counted after /stlab threads all)" : "";
			details.Add($"{name}: {counter.Take(out bool called)}{note}");
			if (!called)
				idle.Add(group.Key);
			if (counter.Others == 0)
				continue;
			calledElsewhere.Add(group.Key);
			details.Add("the first one from another thread came from " + string.Join(" < ", (counter.First ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Take(8)));
		}
		lines.Add(calledElsewhere.Count > 0 ? "threads STOP: other threads call " + string.Join(", ", calledElsewhere)
			: unknown.Count > 0 ? "threads UNKNOWN: ThreadCount has no counter for " + string.Join(", ", unknown)
			: Array.TrueForAll(s_all, counter => counter.Installed == null) ? "threads OFF: nothing is counted until /stlab threads on"
			: "threads OK: all counted calls came from the main thread");
		if (idle.Count > 0)
			lines.Add("not called since the last time, so this says nothing about: " + string.Join(", ", idle));
		lines.AddRange(details);
		return lines;
	}

	private static string NameOf(MethodInfo method) => $"{method.DeclaringType.Name}.{method.Name}";

	// ---- The hooks ----

	private static void CountDamage(Action<Projectile> original, Projectile projectile)
	{
		s_damage.Count();
		original(projectile);
	}

	// ZenithFocus knows this one by its name.
	private static bool CountColliding(Func<Projectile, Rectangle, Rectangle, bool> original, Projectile projectile, Rectangle hitbox, Rectangle target)
	{
		s_colliding.Count();
		return original(projectile, hitbox, target);
	}

	private static void CountNpcAi(Action<NPC> original, NPC npc)
	{
		s_npcAi.Count();
		original(npc);
	}

	private static void CountProjectileAi(Action<Projectile> original, Projectile projectile)
	{
		s_projectileAi.Count();
		original(projectile);
	}

	private static void CountOutline(Action<object, On_Main.orig_UpdateAtmosphereTransparencyToSkyColor> original, object system, On_Main.orig_UpdateAtmosphereTransparencyToSkyColor next)
	{
		s_outline.Count();
		original(system, next);
	}

	private static void CountArena(Action<object> original, object arena)
	{
		s_arena.Count();
		original(arena);
	}

	private static bool CountShadow(Func<Projectile, bool> original, Projectile projectile)
	{
		s_shadow.Count();
		return original(projectile);
	}

	private static bool CountMusic(Func<object, Player, bool> original, object music, Player player)
	{
		s_music.Count();
		return original(music, player);
	}

	private static void CountLumenyl(Action<object, GameTime> original, object system, GameTime time)
	{
		s_lumenyl.Count();
		original(system, time);
	}

	private static void CountHiddenPlayer(Action original)
	{
		s_hiddenPlayer.Count();
		original();
	}

	private static bool CountTouhouMusic(Func<object, Player, bool> original, object music, Player player)
	{
		s_touhouMusic.Count();
		return original(music, player);
	}

	private static bool CountColosseum(Func<object, Player, bool> original, object music, Player player)
	{
		s_colosseum.Count();
		return original(music, player);
	}

	private static bool CountShields(Func<object, Projectile, bool> original, object part, Projectile projectile)
	{
		s_shields.Count();
		return original(part, projectile);
	}

	private static bool CountBodyDraw(Func<object, NPC, SpriteBatch, Color, bool> original, object handler, NPC npc, SpriteBatch batch, Color light)
	{
		s_bodyDraw.Count();
		return original(handler, npc, batch, light);
	}

	private static bool CountTailDraw(Func<object, NPC, SpriteBatch, Color, bool> original, object handler, NPC npc, SpriteBatch batch, Color light)
	{
		s_tailDraw.Count();
		return original(handler, npc, batch, light);
	}

	private static void CountRainSheets(Action<object> original, object rain)
	{
		s_rainSheets.Count();
		original(rain);
	}

	private static void CountGrowth(Action original)
	{
		s_growth.Count();
		original();
	}

	private static void CountCalamityGrowth(Action original)
	{
		s_calamityGrowth.Count();
		original();
	}

	private static void CountMusicFlags(Action<object> original, object player)
	{
		s_musicFlags.Count();
		original(player);
	}

	private static void CountQuests(Action<object> original, object player)
	{
		s_quests.Count();
		original(player);
	}

	private static void CountEntropyBuffs(Action<object, NPC> original, object part, NPC npc)
	{
		s_entropyBuffs.Count();
		original(part, npc);
	}

	private static void CountOverhaulBuffs(Action<object, NPC> original, object part, NPC npc)
	{
		s_overhaulBuffs.Count();
		original(part, npc);
	}

	private delegate void LifeRegen(object part, NPC npc, ref int damage);

	private static void CountBuffDamage(LifeRegen original, object part, NPC npc, ref int damage)
	{
		s_buffDamage.Count();
		original(part, npc, ref damage);
	}

	private static void CountRainDrops(Action<object> original, object rain)
	{
		s_rainDrops.Count();
		original(rain);
	}

	private static bool CountGoozma(Func<object, NPC, bool> original, object handler, NPC npc)
	{
		s_goozma.Count();
		return original(handler, npc);
	}

	private static bool CountOldDuke(Func<object, NPC, bool> original, object system, NPC npc)
	{
		s_oldDuke.Count();
		return original(system, npc);
	}

	private static void CountBossNumbers(Action<object, NPC> original, object part, NPC npc)
	{
		s_bossNumbers.Count();
		original(part, npc);
	}

	private delegate void MapIcon(object handler, NPC npc, ref int index);

	private static void CountMapIcons(MapIcon original, object handler, NPC npc, ref int index)
	{
		s_mapIcons.Count();
		original(handler, npc, ref index);
	}

	private static bool CountCooldowns(Func<object, NPC, bool> original, object part, NPC npc)
	{
		s_cooldowns.Count();
		return original(part, npc);
	}

	private static void CountImmune(Action<NPC> original, NPC npc)
	{
		s_immune.Count();
		original(npc);
	}

	private static void CountDraw(Action<Main, GameTime> original, Main game, GameTime time)
	{
		s_draw.Count();
		original(game, time);
	}
}
