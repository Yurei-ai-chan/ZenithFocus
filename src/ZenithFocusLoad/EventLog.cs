using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace ZenithFocusLoad;

/// <summary>
/// Remembers when many things appeared at once and when the boss changed its attack, plus one row of counts per update,
/// so a single slow frame can be matched with its cause. Rows stay in arrays made up front and reach the disk only after the scene.
/// </summary>
internal static class EventLog
{
	private const int MaxEvents = 16384;
	private const int MaxCounts = 5 * 60 * 60;
	/// <summary>A field that held still this long is a state. One that changes sooner is a timer.</summary>
	private const int SteadyUpdates = 10;
	private const int BossFields = 8;

	private enum Kind : byte { Npc, Projectile, Dust, Infernum, Luminance, Calamity, Attack }

	private static readonly string[] kindNames =
		{ "npc", "projectile", "dust", "infernum_particles", "luminance_particles", "calamity_particles", "attack" };

	private struct Event
	{
		public uint Update;
		public long Time;
		public Kind Kind;
		public byte Field;
		public int Added, Total, Type, Before, After;
		public float Life, Ai0, Ai1, Ai2, Ai3;
		public Type ModType;
	}

	private struct Count
	{
		public uint Update;
		public long Time;
		public float Life, Ai0;
		/// <summary>Middle of the player in tiles, and speed in pixels per update.</summary>
		public float X, Y, SpeedX, SpeedY;
		public int Npcs, Projectiles, Dust, Infernum, Luminance, Calamity, Gore, Gc0, Gc1, Gc2;
	}

	/// <summary>How many of each type appeared in the current update.</summary>
	private sealed class Tally(int types)
	{
		private readonly int[] byType = new int[types];
		private readonly int[] seen = new int[types];
		private int seenCount;

		public int Total { get; private set; }

		public void Add(int type)
		{
			if ((uint)type >= (uint)byType.Length)
				return;
			if (byType[type]++ == 0)
				seen[seenCount++] = type;
			Total++;
		}

		public int Top()
		{
			int top = 0;
			for (int i = 0; i < seenCount; i++) {
				if (byType[seen[i]] > byType[top])
					top = seen[i];
			}
			return top;
		}

		public void Clear()
		{
			while (seenCount > 0)
				byType[seen[--seenCount]] = 0;
			Total = 0;
		}
	}

	/// <summary>The list another mod keeps its own particles in.</summary>
	private sealed class ParticleList(Kind kind, string mod, string type, string field)
	{
		private FieldInfo found;
		private IList list;

		public Kind Kind => kind;
		public string Mod => mod;
		public bool Found => found != null;
		public int Last;

		public void Find()
		{
			if (type != null && ModLoader.TryGetMod(mod, out Mod owner))
				found = owner.Code?.GetType(type)?.GetField(field, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
		}

		public void Attach() => list = found?.GetValue(null) as IList;

		public void Drop() => (found, list) = (null, null);

		public int Count => list?.Count ?? -1;

		/// <summary>The most common type among the newest entries, by majority vote. New particles are added at the end.</summary>
		public Type Newest(int added)
		{
			Type leader = null;
			int votes = 0;
			for (int i = Math.Max(0, list.Count - added); i < list.Count; i++) {
				Type entry = list[i]?.GetType();
				if (votes == 0)
					leader = entry;
				votes += entry == leader ? 1 : -1;
			}
			return leader;
		}
	}

	// Infernum has no list of its own in 2.0.1.35: its particle classes extend Calamity's and live in Calamity's list.
	private static readonly ParticleList[] particles = {
		new(Kind.Infernum, "InfernumMode", null, null),
		new(Kind.Luminance, "Luminance", "Luminance.Core.Graphics.ParticleManager", "ActiveParticles"),
		new(Kind.Calamity, "CalamityMod", "CalamityMod.Particles.GeneralParticleHandler", "activeParticles"),
	};

	private static Event[] events;
	private static Count[] counts;
	private static int eventCount, countCount, lostEvents;
	private static Tally npcs, projectiles, dusts;
	private static bool[] dustWas;
	private static int[] dustType;
	private static readonly int[] gcLast = new int[3];
	private static bool primed;

	private static NPC boss;
	private static readonly int[] fieldLast = new int[BossFields];
	private static readonly int[] fieldSteady = new int[BossFields];

	private static int projectileLimit, dustLimit, npcLimit;

	public static bool On => events != null;

	/// <summary>What the last write to disk did, for the reply of the command that caused it.</summary>
	public static string Written { get; set; }

	private static string Folder => Environment.GetEnvironmentVariable("STB_CONTROL");

	// ---- switch ----

	/// <summary>Looked up once, after every mod has loaded.</summary>
	public static void FindParticles()
	{
		foreach (ParticleList list in particles)
			list.Find();
	}

	/// <summary>Returns false when there is no folder to write to.</summary>
	public static bool Enable(int projectile, int dust, int npc)
	{
		if (string.IsNullOrWhiteSpace(Folder))
			return false;
		(projectileLimit, dustLimit, npcLimit) = (projectile, dust, npc);
		if (On)
			return true;

		int dustTypes = DustID.Count;
		while (DustLoader.GetDust(dustTypes) != null)
			dustTypes++;
		npcs = new Tally(NPCLoader.NPCCount);
		projectiles = new Tally(ProjectileLoader.ProjectileCount);
		dusts = new Tally(dustTypes);
		dustWas = new bool[Main.maxDust];
		dustType = new int[Main.maxDust];
		counts = new Count[MaxCounts];
		events = new Event[MaxEvents];
		foreach (ParticleList list in particles)
			list.Attach();
		return true;
	}

	public static void Disable()
	{
		Flush();
		events = null;
		counts = null;
		npcs = projectiles = dusts = null;
		(dustWas, dustType, boss) = (null, null, null);
		primed = false;
	}

	public static void Unload()
	{
		Disable();
		foreach (ParticleList list in particles)
			list.Drop();
	}

	// ---- collecting ----

	public static void NoteNpc(int type) => npcs?.Add(type);

	public static void NoteProjectile(int type) => projectiles?.Add(type);

	/// <summary>End of every update. Nothing here allocates or touches the disk.</summary>
	public static void Commit()
	{
		if (!On)
			return;
		if (!Session.Active) {
			npcs.Clear();
			projectiles.Clear();
			boss = null;
			primed = false;
			return;
		}

		NPC present = BossRun.Present;
		var now = new Count { Update = Main.GameUpdateCount, Time = Stopwatch.GetTimestamp(), Life = -1f };
		Player player = Main.LocalPlayer;
		(now.X, now.Y, now.SpeedX, now.SpeedY) = (player.Center.X / 16f, player.Center.Y / 16f, player.velocity.X, player.velocity.Y);
		if (present != null)
			(now.Life, now.Ai0) = (BossRun.LifePercent(present), present.ai[0]);
		for (int i = 0; i < Main.maxNPCs; i++)
			now.Npcs += Main.npc[i].active ? 1 : 0;
		for (int i = 0; i < Main.maxProjectiles; i++)
			now.Projectiles += Main.projectile[i].active ? 1 : 0;
		for (int i = 0; i < Main.maxGore; i++)
			now.Gore += Main.gore[i].active ? 1 : 0;
		// Dust has no spawn hook. A slot that turned active, or changed its type, is new.
		for (int i = 0; i < dustWas.Length; i++) {
			Dust dust = Main.dust[i];
			if (dust.active) {
				now.Dust++;
				if (!dustWas[i] || dustType[i] != dust.type)
					dusts.Add(dust.type);
			}
			(dustWas[i], dustType[i]) = (dust.active, dust.type);
		}
		now.Gc0 = Collections(0);
		now.Gc1 = Collections(1);
		now.Gc2 = Collections(2);

		Check(Kind.Npc, npcs, npcLimit, now.Npcs, in now, present);
		Check(Kind.Projectile, projectiles, projectileLimit, now.Projectiles, in now, present);
		Check(Kind.Dust, dusts, dustLimit, now.Dust, in now, present);
		foreach (ParticleList list in particles) {
			int count = list.Count, added = count - list.Last;
			list.Last = count;
			if (primed && added > dustLimit)
				Add(new Event { Kind = list.Kind, Added = added, Total = count, ModType = list.Newest(added) }, in now, present);
			switch (list.Kind) {
				case Kind.Infernum: now.Infernum = count; break;
				case Kind.Luminance: now.Luminance = count; break;
				default: now.Calamity = count; break;
			}
		}
		CheckAttack(present, in now);
		if (countCount < counts.Length)
			counts[countCount++] = now;
		// The first update of a scene only sets the starting point.
		primed = true;
	}

	private static int Collections(int generation)
	{
		int count = GC.CollectionCount(generation), added = count - gcLast[generation];
		gcLast[generation] = count;
		return primed ? added : 0;
	}

	private static void Check(Kind kind, Tally tally, int limit, int total, in Count now, NPC present)
	{
		if (primed && tally.Total > limit)
			Add(new Event { Kind = kind, Added = tally.Total, Total = total, Type = tally.Top() }, in now, present);
		tally.Clear();
	}

	private static void CheckAttack(NPC present, in Count now)
	{
		bool fresh = present != boss;
		boss = present;
		for (int i = 0; present != null && i < BossFields; i++) {
			int value = (int)(i < 4 ? present.ai[i] : present.localAI[i - 4]);
			if (fresh)
				fieldSteady[i] = 0;
			else if (value == fieldLast[i])
				fieldSteady[i]++;
			else {
				if (fieldSteady[i] >= SteadyUpdates)
					Add(new Event { Kind = Kind.Attack, Field = (byte)i, Before = fieldLast[i], After = value }, in now, present);
				fieldSteady[i] = 0;
			}
			fieldLast[i] = value;
		}
	}

	private static void Add(Event row, in Count now, NPC present)
	{
		if (eventCount >= events.Length) {
			lostEvents++;
			return;
		}
		(row.Update, row.Time, row.Life) = (now.Update, now.Time, now.Life);
		if (present != null)
			(row.Ai0, row.Ai1, row.Ai2, row.Ai3) = (present.ai[0], present.ai[1], present.ai[2], present.ai[3]);
		events[eventCount++] = row;
	}

	// ---- writing ----

	/// <summary>Appends what was collected and starts over. Called when a scene ends, never during one.</summary>
	public static void Flush()
	{
		if (!On || eventCount + countCount == 0)
			return;
		try {
			var text = new StringBuilder();
			for (int i = 0; i < eventCount; i++) {
				ref Event e = ref events[i];
				bool attack = e.Kind == Kind.Attack, some = e.Life >= 0f;
				string name = attack ? $"{(e.Field < 4 ? "ai" : "localAI")}[{e.Field % 4}] {e.Before}>{e.After}" : e.ModType?.FullName ?? NameOf(e.Kind, e.Type);
				text.AppendLine(string.Create(CultureInfo.InvariantCulture,
					$"{e.Update},{e.Time},{kindNames[(int)e.Kind]},{e.Added},{e.Total},{Number(e.Life, some)},{Number(e.Ai0, some)},{Number(e.Ai1, some)},{Number(e.Ai2, some)},{Number(e.Ai3, some)},{name}"));
			}
			Append("stl-events.csv", "update,timestamp,kind,added,total,boss_life_pct,ai0,ai1,ai2,ai3,top_type", text);

			text.Clear();
			for (int i = 0; i < countCount; i++) {
				ref Count c = ref counts[i];
				bool some = c.Life >= 0f;
				text.AppendLine(string.Create(CultureInfo.InvariantCulture,
					$"{c.Update},{c.Time},{Number(c.Life, some)},{Number(c.Ai0, some)},{c.Npcs},{c.Projectiles},{c.Dust},{Number(c.Infernum, c.Infernum >= 0)},{Number(c.Luminance, c.Luminance >= 0)},{Number(c.Calamity, c.Calamity >= 0)},{c.Gore},{c.Gc0},{c.Gc1},{c.Gc2},{c.X:0.#},{c.Y:0.#},{c.SpeedX:0.#},{c.SpeedY:0.#}"));
			}
			Append("stl-counts.csv", "update,timestamp,boss_life_pct,ai0,npcs,projectiles,dust,infernum_particles,luminance_particles,calamity_particles,gore,gc0,gc1,gc2,player_tile_x,player_tile_y,speed_x,speed_y", text);
			Written = StlCommand.Text("EventsWritten", eventCount, countCount, lostEvents, countCount == counts.Length ? StlCommand.Text("EventsFull") : "");
		}
		catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
			// The message of these holds the path.
			Written = StlCommand.Failed("EventsNotWritten", e.GetType().Name);
		}
		// The rows can point at types of other mods.
		Array.Clear(events, 0, eventCount);
		eventCount = countCount = lostEvents = 0;
	}

	private static string Number(float value, bool known) => known ? value.ToString("0.###", CultureInfo.InvariantCulture) : "";

	private static void Append(string file, string header, StringBuilder rows)
	{
		string path = Path.Combine(Folder, file);
		File.AppendAllText(path, (File.Exists(path) ? "" : header + Environment.NewLine) + rows);
	}

	private static string NameOf(Kind kind, int type) => kind switch {
		Kind.Npc => BossRun.NameOf(type),
		Kind.Projectile => type >= ProjectileID.Count ? ProjectileLoader.GetProjectile(type).FullName : "Terraria/" + ProjectileID.Search.GetName(type),
		_ => type >= DustID.Count ? DustLoader.GetDust(type).FullName : DustID.Search.TryGetName(type, out string name) ? "Terraria/" + name : "Terraria/Dust" + type,
	};

	public static string Describe()
	{
		static string Names(IEnumerable<ParticleList> lists) => string.Join(", ", lists.Select(list => list.Mod).DefaultIfEmpty("-"));
		return StlCommand.Text("StatusEvents", eventCount, countCount, MaxCounts, Names(particles.Where(list => list.Found)), Names(particles.Where(list => !list.Found)));
	}
}
