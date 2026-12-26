using System;
using Microsoft.Xna.Framework;
using ZenithFocusLoad.Content;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.Utilities;

namespace ZenithFocusLoad;

/// <summary>Keeps entity counts at the knob values, and knows which entities are ours.</summary>
internal static class Spawner
{
	private enum Group : byte { None, ModNpc, VanillaNpc, Target, ModProj, VanillaProj, Child }

	private const int GroupCount = 6;
	private const int MaxPattern = 10;
	private const int Seed = 20261224;
	private const int HugeLife = 20_000_000;

	// Every type below was checked in the installed build's IL for type-specific tile edits, item drops and spawns.
	// AI_003_Fighters types are left out on purpose: they open and break doors.
	private static readonly int[] vanillaNpcs = {
		// AI written inline in NPC.VanillaAI_Inner
		NPCID.CaveBat, NPCID.CursedSkull, NPCID.Wraith, NPCID.EnchantedSword, NPCID.FlyingFish,
		// AI in separate methods: AI_001_Slimes, AI_005_EaterOfSouls (x2), AI_026_Unicorns (x2)
		NPCID.BlueSlime, NPCID.Crimera, NPCID.MeteorHead, NPCID.Unicorn, NPCID.Wolf,
	};

	private static readonly int[] vanillaProjectiles = {
		ProjectileID.Bullet,              // AI_001, extraUpdates 1
		ProjectileID.TopazBolt,           // inline
		ProjectileID.EyeLaser,            // AI_001, extraUpdates 2, hostile
		ProjectileID.LightBeam,           // inline
		ProjectileID.WoodenArrowFriendly, // AI_001
		ProjectileID.FlamingScythe,       // inline, hostile
		ProjectileID.HarpyFeather,        // AI_001, hostile
		ProjectileID.DemonScythe,         // inline
	};

	private static readonly int[] dustTypes = {
		DustID.Torch, DustID.MagicMirror, DustID.Shadowflame, DustID.Smoke, DustID.Electric, DustID.PurpleTorch, DustID.Blood, DustID.Vortex,
	};

	// Smoke puffs, stars and a few flesh pieces: the last ones run the tile collision branch.
	private static readonly int[] goreTypes = { 11, 12, 13, 16, 17, 61, 62, 63, 3, 4, 5, 7 };

	private static readonly Group[] npcGroup = new Group[Main.maxNPCs];
	private static readonly byte[] npcPos = new byte[Main.maxNPCs];
	private static readonly Group[] projGroup = new Group[Main.maxProjectiles];
	private static readonly byte[] projPos = new byte[Main.maxProjectiles];

	private static readonly NPC[] residents = new NPC[Main.maxNPCs];
	private static readonly NPC[] bystander = new NPC[Main.maxNPCs];
	private static readonly (bool all, bool hostiles)[] bystanderFlags = new (bool, bool)[Main.maxNPCs];

	private static UnifiedRandom rng = new(Seed);
	private static Group pendingNpc, pendingProj;
	private static byte pendingPos;
	private static int volleyShot, casterCursor;

	public static int DustAlive { get; private set; }
	public static int GoreAlive { get; private set; }

	private static int[] PatternOf(Group group) => group switch {
		Group.ModNpc => LoadContent.NpcPattern,
		Group.VanillaNpc => vanillaNpcs,
		Group.Target => LoadContent.TargetPattern,
		Group.ModProj => LoadContent.ProjectilePattern,
		_ => vanillaProjectiles,
	};

	private static int Total(Group group) => Knobs.Get(group switch {
		Group.ModNpc => Knob.Npc,
		Group.VanillaNpc => Knob.Vnpc,
		Group.Target => Knob.Target,
		Group.ModProj => Knob.Proj,
		_ => Knob.Vproj,
	});

	private static int Want(Group group, int pos)
	{
		int total = Total(group), length = PatternOf(group).Length;
		return total / length + (pos < total % length ? 1 : 0);
	}

	// ---- ownership ----

	public static bool IsOwned(NPC npc)
		=> (uint)npc.whoAmI < (uint)npcGroup.Length && npcGroup[npc.whoAmI] != Group.None && Main.npc[npc.whoAmI] == npc;

	public static bool IsOwned(Projectile projectile)
		=> (uint)projectile.whoAmI < (uint)projGroup.Length && projGroup[projectile.whoAmI] != Group.None;

	public static bool ComesFromOwned(IEntitySource source) => source is EntitySource_Parent parent && parent.Entity switch {
		NPC npc => IsOwned(npc),
		Projectile projectile => IsOwned(projectile),
		_ => false,
	};

	public static void TagNpc(NPC npc, IEntitySource source)
	{
		int i = npc.whoAmI;
		if ((uint)i >= (uint)npcGroup.Length)
			return;
		npcGroup[i] = pendingNpc != Group.None ? pendingNpc : Session.Active && ComesFromOwned(source) ? Group.Child : Group.None;
		npcPos[i] = pendingPos;
		// Backstop for spawn paths that ignore EditSpawnRate. A boss may use this source for its own parts, a town NPC would be saved.
		if (npcGroup[i] == Group.None && Session.Active && source is EntitySource_SpawnNPC && (!Session.Wild || npc.townNPC))
			npc.active = false;
	}

	public static void TagProjectile(Projectile projectile, IEntitySource source)
	{
		// In single player identity is the slot index, and unlike whoAmI it is already set here.
		int i = projectile.identity;
		if ((uint)i >= (uint)projGroup.Length)
			return;
		projGroup[i] = pendingProj != Group.None ? pendingProj : Session.Active && ComesFromOwned(source) ? Group.Child : Group.None;
		projPos[i] = pendingPos;
		if (projGroup[i] != Group.None)
			projectile.noDropItem = true;
	}

	// ---- lifecycle ----

	/// <summary>Same seed and counters every time, so each run spawns the same sequence.</summary>
	public static void Restart()
	{
		rng = new UnifiedRandom(Seed);
		volleyShot = casterCursor = 0;
	}

	public static void ClearAll()
	{
		for (int i = 0; i < npcGroup.Length; i++) {
			if (npcGroup[i] != Group.None)
				Main.npc[i].active = false;
		}
		for (int i = 0; i < projGroup.Length; i++) {
			if (projGroup[i] != Group.None)
				Main.projectile[i].active = false;
		}
		// Dust and gore carry no source we could check later, and are never saved, so all of it goes.
		foreach (Dust dust in Main.dust)
			dust.active = false;
		foreach (Gore gore in Main.gore)
			gore.active = false;
		ForgetOwnership();
	}

	public static void ForgetOwnership()
	{
		Array.Clear(npcGroup);
		Array.Clear(projGroup);
		pendingNpc = pendingProj = Group.None;
		DustAlive = GoreAlive = 0;
	}

	public static void Unload()
	{
		ForgetOwnership();
		DropBystanders();
		rng = null;
	}

	/// <summary>Remembers the town NPCs that belong to the world.</summary>
	public static void NoteResidents()
	{
		for (int i = 0; i < residents.Length; i++)
			residents[i] = Main.npc[i].active && Main.npc[i].townNPC ? Main.npc[i] : null;
	}

	/// <summary>
	/// Takes every projectile and every NPC that is neither ours nor a resident. Town NPCs that came during the scene go too:
	/// some bosses turn into one when they leave, and it would be saved with the world.
	/// </summary>
	public static void RemoveForeign(bool keepWeapon = false)
	{
		for (int i = 0; i < npcGroup.Length; i++) {
			if (npcGroup[i] == Group.None && Main.npc[i] != residents[i])
				Main.npc[i].active = false;
		}
		for (int i = 0; i < projGroup.Length; i++) {
			if (projGroup[i] == Group.None && !(keepWeapon && Swing.FromPlayer(i)))
				Main.projectile[i].active = false;
		}
	}

	/// <summary>Naturally spawned enemies are not saved, and would add load that differs between runs.</summary>
	public static void RemoveStrayEnemies()
	{
		for (int i = 0; i < Main.maxNPCs; i++) {
			NPC npc = Main.npc[i];
			if (npc.active && !npc.friendly && !npc.townNPC && !npc.CountsAsACritter && npc.type != NPCID.TargetDummy)
				npc.active = false;
		}
	}

	/// <summary>Town NPCs and critters: a death would be saved, and they would skew the hit-check count.</summary>
	private static void ProtectBystander(int i, NPC npc)
	{
		// In a boss scene every other NPC may be part of the fight.
		if (Session.Wild && !npc.townNPC)
			return;
		if (bystander[i] != npc) {
			bystander[i] = npc;
			bystanderFlags[i] = (npc.dontTakeDamage, npc.dontTakeDamageFromHostiles);
		}
		npc.dontTakeDamage = npc.dontTakeDamageFromHostiles = true;
	}

	public static void ReleaseBystanders()
	{
		for (int i = 0; i < bystander.Length; i++) {
			if (bystander[i] is NPC npc && Main.npc[i] == npc)
				(npc.dontTakeDamage, npc.dontTakeDamageFromHostiles) = bystanderFlags[i];
			bystander[i] = null;
		}
	}

	public static void DropBystanders()
	{
		Array.Clear(bystander);
		Array.Clear(residents);
	}

	// ---- NPCs ----

	public static void FillNpcs()
	{
		Span<int> have = stackalloc int[GroupCount * MaxPattern];
		Vector2 anchor = Main.LocalPlayer.Center;
		for (int i = 0; i < npcGroup.Length; i++) {
			NPC npc = Main.npc[i];
			Group group = npcGroup[i];
			if (!npc.active) {
				npcGroup[i] = Group.None;
				continue;
			}
			if (group == Group.None) {
				ProtectBystander(i, npc);
				continue;
			}

			Upkeep(npc, group, anchor);
			if (group == Group.Child)
				continue;
			ref int count = ref have[(int)group * MaxPattern + npcPos[i]];
			if (count >= Want(group, npcPos[i])) {
				npc.active = false;
				npcGroup[i] = Group.None;
			}
			else {
				count++;
			}
		}

		for (Group group = Group.ModNpc; group <= Group.Target; group++) {
			int length = PatternOf(group).Length;
			for (int pos = 0; pos < length; pos++) {
				for (int n = have[(int)group * MaxPattern + pos]; n < Want(group, pos); n++) {
					if (!SpawnNpc(group, pos, n, anchor))
						return;
				}
			}
		}
	}

	private static void Upkeep(NPC npc, Group group, Vector2 anchor)
	{
		// Between half and full life: health bars draw and nothing ever dies.
		if (npc.life < npc.lifeMax / 2)
			npc.life = npc.lifeMax - 1;
		npc.timeLeft = 10000;
		if (group == Group.Target)
			return;
		// Vanilla AIs drift off; a respawn would cost more than moving them back.
		if (Math.Abs(npc.Center.X - anchor.X) > 1500f || Math.Abs(npc.Center.Y - anchor.Y) > 1000f) {
			npc.Center = SkyPoint(anchor);
			npc.velocity = Vector2.Zero;
		}
	}

	private static bool SpawnNpc(Group group, int pos, int ordinal, Vector2 anchor)
	{
		if (!Session.MaySpawn)
			return false;
		Vector2 at = group == Group.Target
			? anchor + new Vector2(-585f + ordinal % 10 * 130f, -110f - ordinal / 10 * 90f)
			: SkyPoint(anchor);
		int slot;
		pendingNpc = group;
		pendingPos = (byte)pos;
		try {
			slot = NPC.NewNPC(new EntitySource_Misc("ZenithFocusLoad"), (int)at.X, (int)at.Y, PatternOf(group)[pos], Target: Main.myPlayer);
		}
		finally {
			pendingNpc = Group.None;
		}
		if ((uint)slot >= (uint)npcGroup.Length)
			return false;

		NPC npc = Main.npc[slot];
		npc.lifeMax = HugeLife;
		npc.life = HugeLife - 1;
		npc.value = 0f;
		npc.npcSlots = 0f;
		return true;
	}

	/// <summary>The normal spawn path without the announcement. Slot 0 is skipped as vanilla does: many AIs read index 0 as "none".</summary>
	public static NPC SpawnBoss(int type, Vector2 at)
	{
		if (!Session.MaySpawn)
			return null;
		int slot = NPC.NewNPC(new EntitySource_BossSpawn(Main.LocalPlayer), (int)at.X, (int)at.Y, type, Start: 1, Target: Main.myPlayer);
		if ((uint)slot >= (uint)npcGroup.Length)
			return null;
		Main.npc[slot].timeLeft *= 20;
		return Main.npc[slot];
	}

	/// <summary>Runs after the NPC loop because some AIs write dontTakeDamage themselves.</summary>
	public static void MarkHittable()
	{
		int percent = Knobs.Get(Knob.Hit), index = 0;
		for (int i = 0; i < npcGroup.Length; i++) {
			NPC npc = Main.npc[i];
			if (!npc.active)
				continue;
			switch (npcGroup[i]) {
				case Group.None:
					ProtectBystander(i, npc);
					break;
				case Group.Target:
					npc.dontTakeDamage = false;
					break;
				case Group.Child:
					npc.dontTakeDamage = true;
					break;
				default:
					// Spreads the hittable share evenly over the slots.
					npc.dontTakeDamage = index * percent / 100 == (index + 1) * percent / 100;
					index++;
					break;
			}
		}
	}

	// ---- projectiles ----

	public static void FillProjectiles()
	{
		Span<int> have = stackalloc int[GroupCount * MaxPattern];
		int alive = 0, sub = Knobs.Get(Knob.Sub);
		for (int i = 0; i < projGroup.Length; i++) {
			Projectile projectile = Main.projectile[i];
			Group group = projGroup[i];
			if (!projectile.active) {
				projGroup[i] = Group.None;
				continue;
			}
			alive++;
			if (group is Group.None or Group.Child)
				continue;
			ref int count = ref have[(int)group * MaxPattern + projPos[i]];
			if (count >= Want(group, projPos[i])) {
				projectile.active = false;
				projGroup[i] = Group.None;
				alive--;
				continue;
			}
			count++;
			if (projectile.type == LoadContent.Bolt && projectile.extraUpdates != sub) {
				projectile.timeLeft = projectile.timeLeft / projectile.MaxUpdates * (sub + 1);
				projectile.extraUpdates = sub;
			}
		}

		for (Group group = Group.ModProj; group <= Group.VanillaProj; group++) {
			int length = PatternOf(group).Length;
			for (int pos = 0; pos < length; pos++) {
				for (int n = have[(int)group * MaxPattern + pos]; n < Want(group, pos); n++) {
					// With no free slot NewProjectile overwrites the oldest projectile, which may not be ours.
					if (alive >= Main.maxProjectiles - 10 || !SpawnProjectile(group, pos))
						return;
					alive++;
				}
			}
		}
	}

	private static bool SpawnProjectile(Group group, int pos)
	{
		if (!Session.MaySpawn)
			return false;
		int type = PatternOf(group)[pos];
		Vector2 anchor = Main.LocalPlayer.Center;
		IEntitySource source = null;
		Vector2 at, velocity;
		int life = rng.Next(120, 240), damage = 20;

		if (type == LoadContent.Ring) {
			// Twelve shots make one ring, then the next caster takes over.
			NPC caster = volleyShot % 12 == 0 ? NextCaster() : CurrentCaster();
			at = caster?.Center ?? anchor + new Vector2(0f, -350f);
			source = caster?.GetSource_FromAI();
			velocity = (MathHelper.TwoPi / 12f * volleyShot + volleyShot / 12 * 0.13f).ToRotationVector2() * 3f;
			volleyShot++;
			life = rng.Next(180, 300);
		}
		else if (group == Group.VanillaProj && ContentSamples.ProjectilesByType[type].hostile) {
			at = SkyPoint(anchor);
			velocity = (anchor - at).SafeNormalize(Vector2.UnitY).RotatedBy(rng.NextDouble() - 0.5) * 7f;
		}
		else {
			at = SkyPoint(anchor);
			velocity = ((float)rng.NextDouble() * MathHelper.TwoPi).ToRotationVector2() * 8f;
			if (type == LoadContent.Glow)
				damage = 0;
		}

		int slot;
		pendingProj = group;
		pendingPos = (byte)pos;
		try {
			slot = Projectile.NewProjectile(source ?? new EntitySource_Misc("ZenithFocusLoad"), at, velocity, type, damage, 1f, Main.myPlayer);
		}
		finally {
			pendingProj = Group.None;
		}
		if ((uint)slot >= (uint)projGroup.Length)
			return false;

		Projectile projectile = Main.projectile[slot];
		if (type == LoadContent.Bolt)
			projectile.extraUpdates = Knobs.Get(Knob.Sub);
		// timeLeft counts down once per sub-update.
		projectile.timeLeft = life * (projectile.extraUpdates + 1);
		projectile.noDropItem = true;
		return true;
	}

	private static NPC CurrentCaster()
		=> npcGroup[casterCursor] == Group.ModNpc && Main.npc[casterCursor].active ? Main.npc[casterCursor] : null;

	private static NPC NextCaster()
	{
		for (int step = 1; step <= npcGroup.Length; step++) {
			casterCursor = (casterCursor + 1) % npcGroup.Length;
			if (CurrentCaster() is NPC npc)
				return npc;
		}
		return null;
	}

	/// <summary>A point in the air around the player.</summary>
	private static Vector2 SkyPoint(Vector2 anchor)
		=> anchor + new Vector2(rng.Next(-800, 801), rng.Next(-520, -60));

	// ---- dust and gore ----

	public static void FillDust()
	{
		// Quality settings can cap dust below the knob; the game kills everything above the cap.
		int want = Math.Min(Knobs.Get(Knob.Dust), Main.maxDustToDraw);
		if (want <= 0) {
			DustAlive = 0;
			return;
		}

		int alive = 0;
		for (int i = 0; i < Main.maxDust; i++) {
			if (Main.dust[i].active)
				alive++;
		}

		// NewDust refuses some calls when the array is more than half full.
		int missing = want - alive, tries = Math.Min(missing * 2, 1500);
		while (missing > 0 && tries-- > 0 && Session.MaySpawn) {
			int type = rng.Next(4) == 0 ? LoadContent.Spark : dustTypes[rng.Next(dustTypes.Length)];
			var at = new Vector2(Main.screenPosition.X + rng.Next(Main.screenWidth), Main.screenPosition.Y + rng.Next(Main.screenHeight));
			int slot = Dust.NewDust(at, 8, 8, type, rng.Next(-20, 21) * 0.1f, rng.Next(-20, 21) * 0.1f, 100, default, 1f + rng.Next(80) * 0.01f);
			if (slot >= Main.maxDust)
				continue;
			Main.dust[slot].noGravity = (tries & 1) == 0;
			missing--;
			alive++;
		}
		DustAlive = alive;
	}

	public static void FillGore()
	{
		int want = Knobs.Get(Knob.Gore), alive = 0;
		if (want > 0) {
			for (int i = 0; i < Main.maxGore; i++) {
				if (Main.gore[i].active)
					alive++;
			}
			while (alive < want && Session.MaySpawn) {
				var at = new Vector2(Main.screenPosition.X + rng.Next(Main.screenWidth), Main.screenPosition.Y + rng.Next(Main.screenHeight / 2));
				var velocity = new Vector2(rng.Next(-30, 31) * 0.1f, rng.Next(-40, 1) * 0.1f);
				if (Gore.NewGore(new EntitySource_Misc("ZenithFocusLoad"), at, velocity, goreTypes[rng.Next(goreTypes.Length)]) >= Main.maxGore)
					break;
				alive++;
			}
		}
		GoreAlive = alive;
	}

	// ---- status ----

	public static (int modNpc, int vanillaNpc, int target, int modProj, int vanillaProj, int child) CountOwned()
	{
		Span<int> n = stackalloc int[GroupCount + 1];
		for (int i = 0; i < npcGroup.Length; i++) {
			if (Main.npc[i].active)
				n[(int)npcGroup[i]]++;
		}
		for (int i = 0; i < projGroup.Length; i++) {
			if (Main.projectile[i].active)
				n[(int)projGroup[i]]++;
		}
		return (n[(int)Group.ModNpc], n[(int)Group.VanillaNpc], n[(int)Group.Target], n[(int)Group.ModProj], n[(int)Group.VanillaProj], n[(int)Group.Child]);
	}

	/// <summary>What the live entities should produce: AI calls per update, and hit checks before immunity is taken off.</summary>
	public static (int hittable, int projectileUpdates, long hitChecks) Estimate()
	{
		int hittable = 0, updates = 0, damaging = 0;
		for (int i = 0; i < Main.maxNPCs; i++) {
			if (Main.npc[i].active && !Main.npc[i].dontTakeDamage)
				hittable++;
		}
		for (int i = 0; i < Main.maxProjectiles; i++) {
			Projectile projectile = Main.projectile[i];
			if (!projectile.active)
				continue;
			updates += projectile.extraUpdates + 1;
			if (projectile.owner == Main.myPlayer && projectile.damage > 0)
				damaging += projectile.extraUpdates + 1;
		}
		return (hittable, updates, (long)damaging * hittable);
	}
}
