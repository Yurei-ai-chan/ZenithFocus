using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace ZenithFocusLoad;

/// <summary>One real boss from any loaded mod. Its life is held or lowered on a schedule, and it is called again when it leaves by itself.</summary>
internal static class BossRun
{
	private const int RespawnDelay = 60;
	private const int ShortStay = 1200;
	private const int MaxShortStays = 5;

	private static int type;
	private static NPC boss;
	private static int age, wait, shortStays;

	// The held life goes from one percentage to the other during the first "ramp" updates of every stay.
	private static float from, to;
	private static int ramp;
	private static bool released, struck;

	public static bool Running => type != 0;

	/// <summary>Where the life is held now.</summary>
	public static float Percent => age >= ramp ? to : MathHelper.Lerp(from, to, (float)age / ramp);

	public static int Respawns { get; private set; }

	/// <summary>Why the last run ended by itself. Outlives the session so a script can still read it from the status.</summary>
	public static string Notice { get; set; }

	private static bool Alive => boss != null && boss.active && Main.npc[boss.whoAmI] == boss;

	// Worms and some multi-part bosses keep the shared life on another NPC.
	private static NPC Body => BodyOf(boss);

	private static NPC BodyOf(NPC npc)
		=> (uint)npc.realLife < (uint)Main.maxNPCs && Main.npc[npc.realLife].active ? Main.npc[npc.realLife] : npc;

	private static int Target(NPC body) => Math.Max(1, (int)(body.lifeMax * (double)Percent / 100));

	/// <summary>The boss died its normal death at the end of a run to 0.</summary>
	public static bool Ended => released && !Alive;

	private static bool Holding => Running && !released && Alive;

	/// <summary>The boss of the run, or any other boss in the world.</summary>
	public static NPC Present
	{
		get {
			if (Running && Alive)
				return boss;
			for (int i = 0; i < Main.maxNPCs; i++) {
				if (Main.npc[i].active && Main.npc[i].boss)
					return Main.npc[i];
			}
			return null;
		}
	}

	public static float LifePercent(NPC npc) => 100f * BodyOf(npc).life / Math.Max(1, BodyOf(npc).lifeMax);

	// ---- names ----

	public static string NameOf(int npcType)
		=> npcType < NPCID.Count ? "Terraria/" + NPCID.Search.GetName(npcType) : NPCLoader.GetNPC(npcType).FullName;

	public static IEnumerable<string> List(string mod) => ContentSamples.NpcsByNetId
		.Where(pair => pair.Key > 0 && pair.Value.boss)
		.Select(pair => NameOf(pair.Key))
		.Where(name => mod == null || name.StartsWith(mod + "/", StringComparison.OrdinalIgnoreCase))
		.OrderBy(name => name, StringComparer.OrdinalIgnoreCase);

	/// <summary>Any NPC except town NPCs, because some bosses never set the boss flag. Returns 0 when there is no match.</summary>
	public static int Find(string name)
	{
		for (int i = 1; i < NPCLoader.NPCCount; i++) {
			if (NameOf(i).Equals(name, StringComparison.OrdinalIgnoreCase))
				return ContentSamples.NpcsByNetId[i].townNPC ? 0 : i;
		}
		return 0;
	}

	// ---- run ----

	/// <summary>An end of 0 lets the boss die its normal death there, and it is not called again.</summary>
	public static bool Start(int npcType, float start, float end, int updates)
	{
		Reset();
		type = npcType;
		(from, to, ramp) = (start, end, updates);
		Spawner.RemoveForeign(keepWeapon: true);
		Flight.Rewind();
		Spawn();
		return boss != null;
	}

	/// <summary>Moves the held life of the boss that is here, at once and without calling it again.</summary>
	public static void Hold(float percent)
	{
		(from, to, ramp) = (percent, percent, 0);
		released = struck = false;
	}

	public static void Reset()
	{
		type = ramp = 0;
		released = struck = false;
		boss = null;
		age = wait = shortStays = Respawns = 0;
	}

	private static void Spawn()
	{
		age = 0;
		boss = Spawner.SpawnBoss(type, Main.LocalPlayer.Center + new Vector2(500f, -350f));
		// Under Infernum this one only wanders at first and leaves when it does not rain. Its summoning item sets the same value.
		if (Alive && ModLoader.HasMod("InfernumMode") && Body.ModNPC?.FullName == "CalamityMod/StormWeaverHead")
			Body.ai[1] = 3f;
	}

	/// <summary>Before the NPC loop: notices that the boss is gone and calls it again after a second.</summary>
	public static void Update()
	{
		if (!Running)
			return;
		if (Alive) {
			if (++age >= ShortStay)
				shortStays = 0;
			LetDie();
			return;
		}
		if (released)
			return;
		if (wait == 0) {
			if (age < ShortStay && ++shortStays > MaxShortStays) {
				Notice = StlCommand.Text("BossGaveUp", NameOf(type), shortStays);
				Main.NewText(Notice, Color.Orange);
				Session.Stop();
				return;
			}
			wait = RespawnDelay;
			return;
		}
		if (--wait > 0)
			return;
		// Segments and hands can outlive the body and would pile up.
		Spawner.RemoveForeign(keepWeapon: true);
		Respawns++;
		Spawn();
	}

	/// <summary>One ordinary hit at one life, once the boss can be hit, so that its own death code decides what happens next.</summary>
	private static void LetDie()
	{
		if (to > 0f || age < ramp)
			return;
		released = true;
		if (struck || Body.dontTakeDamage)
			return;
		struck = true;
		Body.SimpleStrikeNPC(1000, 1);
	}

	/// <summary>After the NPC loop and after the projectile loop: the AI or a debuff may have moved the life.</summary>
	public static void HoldLife()
	{
		if (Holding)
			Body.life = Target(Body);
	}

	/// <summary>
	/// Raises the life by the damage about to land, so it ends exactly on the target. Life must never touch zero:
	/// bosses start death animations from HitEffect and CheckDead. Returns false when the hit has to be dropped.
	/// </summary>
	public static bool Cushion(NPC npc, NPC.HitInfo hit)
	{
		if (!Holding || BodyOf(npc) != Body)
			return true;
		if (hit.InstantKill)
			return false;
		Body.life = (int)Math.Min(int.MaxValue, (long)Target(Body) + hit.Damage);
		return true;
	}

	/// <summary>For AIs that zero their own life and then ask to die.</summary>
	public static bool RefuseDeath(NPC npc)
	{
		if (!Holding || npc.life > 0 || npc != boss && npc != Body)
			return false;
		npc.life = Target(npc);
		return true;
	}

	public static string Describe()
	{
		if (!Alive)
			return StlCommand.Text(released ? "StatusBossDead" : "StatusBossGone", NameOf(type), Respawns);
		NPC body = Body;
		if (released)
			return StlCommand.Text("StatusBossDying", NameOf(type), body.life, body.lifeMax);
		string text = StlCommand.Text("StatusBoss", NameOf(type), body.life, body.lifeMax, Percent.ToString("0.#"), Respawns);
		return age >= ramp ? text : text + StlCommand.Text("StatusRamp", from, to, age / 60, ramp / 60);
	}
}
