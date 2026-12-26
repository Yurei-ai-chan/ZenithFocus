using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameInput;
using Terraria.ID;
using Terraria.IO;
using Terraria.ModLoader;

namespace ZenithFocusLoad;

// These stay registered even when the 32 load globals are switched off. They override only rare hooks,
// except CanCutTiles, which is the only place a vanilla projectile can be kept from breaking grass and pots.

public sealed class GuardNpc : GlobalNPC
{
	public override void OnSpawn(NPC npc, IEntitySource source)
	{
		Spawner.TagNpc(npc, source);
		EventLog.NoteNpc(npc.type);
	}

	public override void EditSpawnRate(Player player, ref int spawnRate, ref int maxSpawns)
	{
		if (Session.Active && !Farm.On)
			maxSpawns = 0;
	}

	// NPCLoot counts kills for achievements, bestiary and banners before PreKill runs, so death must be stopped here.
	public override bool CheckDead(NPC npc)
	{
		if (!Spawner.IsOwned(npc))
			return true;
		npc.life = npc.lifeMax;
		return false;
	}
}

public sealed class GuardProjectile : GlobalProjectile
{
	public override void OnSpawn(Projectile projectile, IEntitySource source)
	{
		Spawner.TagProjectile(projectile, source);
		Swing.Tag(projectile, source);
		EventLog.NoteProjectile(projectile.type);
		// Lands as a tile, which would be saved with the world.
		if (Session.Active && ProjectileID.Sets.IsAGravestone[projectile.type])
			projectile.active = false;
	}

	public override bool? CanCutTiles(Projectile projectile) => Session.Wild || Spawner.IsOwned(projectile) ? false : null;
}

public sealed class GuardItem : GlobalItem
{
	public override void OnSpawn(Item item, IEntitySource source)
	{
		if (Farm.Loot && source is EntitySource_Loot)
			return;
		if (Session.Wild || Session.Active && Spawner.ComesFromOwned(source))
			item.active = false;
	}

	// The inventory of the scene is thrown away, and the item with it.
	public override bool CanPickup(Item item, Player player) => !Gear.Borrowed;

	public override void UseAnimation(Item item, Player player) => Swing.NoteUse(item, player);
}

public sealed class LoadPlayer : ModPlayer
{
	public override void ModifyMaxStats(out StatModifier health, out StatModifier mana)
	{
		health = mana = StatModifier.Default;
		if (Swing.On && Player.whoAmI == Main.myPlayer)
			mana.Base = Math.Max(0, Swing.ManaMax - Player.statManaMax);
	}

	public override void SetControls()
	{
		if (Player.whoAmI == Main.myPlayer)
			Swing.Press(Player);
	}

	public override bool PreItemCheck()
	{
		if (Player.whoAmI == Main.myPlayer)
			Swing.Press(Player);
		return true;
	}

	public override bool CanBeHitByNPC(NPC npc, ref int cooldownSlot) => !Session.Active;

	public override bool CanBeHitByProjectile(Projectile proj) => !Session.Active;

	public override bool ImmuneTo(PlayerDeathReason damageSource, int cooldownCounter, bool dodgeable) => Protects(Player);

	public override bool PreKill(double damage, int hitDirection, bool pvp, ref bool playSound, ref bool genDust, ref PlayerDeathReason damageSource)
	{
		if (!Protects(Player))
			return true;
		Player.statLife = Player.statLifeMax2;
		playSound = genDust = false;
		return false;
	}

	public override void PostUpdate()
	{
		if (!Protects(Player))
			return;
		Player.statLife = Player.statLifeMax2;
		Player.breath = Player.breathMax;
		Flight.Step(Player);
	}

	public static bool Protects(Player player) => Session.Active && player.whoAmI == Main.myPlayer;
}

/// <summary>Always-on detours that keep a running scene out of the save files, the boss alive and the player unharmed.</summary>
internal static class SafetyHooks
{
	public static void Install()
	{
		On_WorldGen.SaveAndQuit += StopBeforeSaving;
		On_Main.DoUpdate_AutoSave += SkipAutoSave;
		On_NPC.NPCLoot += SkipLoot;
		On_NPC.SetEventFlagCleared += SkipEventFlag;
		On_NPC.StrikeNPC_HitInfo_bool_bool += CushionHit;
		On_NPC.checkDead += RefuseDeath;
		On_Player.Hurt_HurtInfo_bool += SkipHurt;
		On_Player.KillMe += SkipDeath;
		On_Player.KillMeForGood += SkipDeletion;
		On_Player.SavePlayer += SkipPlayerSave;
		On_Player.PickTile += SkipPickTile;
		On_Player.PickWall += SkipPickWall;
		On_Projectile.ExplodeTiles += SkipExplosion;
		On_PlayerInput.SetZoom_MouseInWorld += KeepAim;
	}

	public static void Uninstall()
	{
		On_WorldGen.SaveAndQuit -= StopBeforeSaving;
		On_Main.DoUpdate_AutoSave -= SkipAutoSave;
		On_NPC.NPCLoot -= SkipLoot;
		On_NPC.SetEventFlagCleared -= SkipEventFlag;
		On_NPC.StrikeNPC_HitInfo_bool_bool -= CushionHit;
		On_NPC.checkDead -= RefuseDeath;
		On_Player.Hurt_HurtInfo_bool -= SkipHurt;
		On_Player.KillMe -= SkipDeath;
		On_Player.KillMeForGood -= SkipDeletion;
		On_Player.SavePlayer -= SkipPlayerSave;
		On_Player.PickTile -= SkipPickTile;
		On_Player.PickWall -= SkipPickWall;
		On_Projectile.ExplodeTiles -= SkipExplosion;
		On_PlayerInput.SetZoom_MouseInWorld -= KeepAim;
	}

	// ModSystem.PreSaveAndQuit only runs from the in-game menu; this also covers other callers.
	private static void StopBeforeSaving(On_WorldGen.orig_SaveAndQuit orig, Action callback)
	{
		Session.Stop();
		orig(callback);
	}

	// An autosave would store the frozen time and weather, and add a stall to the recording.
	private static void SkipAutoSave(On_Main.orig_DoUpdate_AutoSave orig)
	{
		if (!Session.Active)
			orig();
	}

	// Drops, kill counts, achievements, defeat flags and every mod's OnKill all hang off this method.
	private static void SkipLoot(On_NPC.orig_NPCLoot orig, NPC self)
	{
		if (!Session.Active)
			orig(self);
		else if (Farm.Loot)
			Farm.Drop(self);
	}

	// Some mods set their defeat flag from a death animation instead.
	private static void SkipEventFlag(On_NPC.orig_SetEventFlagCleared orig, ref bool eventFlag, int gameEventId)
	{
		if (!Session.Active)
			orig(ref eventFlag, gameEventId);
	}

	private static int CushionHit(On_NPC.orig_StrikeNPC_HitInfo_bool_bool orig, NPC self, NPC.HitInfo hit, bool fromNet, bool noPlayerInteraction)
		=> BossRun.Cushion(self, hit) ? orig(self, hit, fromNet, noPlayerInteraction) : 0;

	private static void RefuseDeath(On_NPC.orig_checkDead orig, NPC self)
	{
		if (!BossRun.RefuseDeath(self))
			orig(self);
	}

	// ImmuneTo only covers the overloads that take a damage source. Mods can also pass a finished HurtInfo.
	private static void SkipHurt(On_Player.orig_Hurt_HurtInfo_bool orig, Player self, Player.HurtInfo info, bool quiet)
	{
		if (!LoadPlayer.Protects(self))
			orig(self, info, quiet);
	}

	private static void SkipDeath(On_Player.orig_KillMe orig, Player self, PlayerDeathReason damageSource, double dmg, int hitDirection, bool pvp)
	{
		if (LoadPlayer.Protects(self))
			self.statLife = self.statLifeMax2;
		else
			orig(self, damageSource, dmg, hitDirection, pvp);
	}

	// Other mods can save at any time. The normal save comes after the scene has given everything back.
	private static void SkipPlayerSave(On_Player.orig_SavePlayer orig, PlayerFileData playerFile, bool skipMapSave)
	{
		if (!Session.Active)
			orig(playerFile, skipMapSave);
	}

	// Terrain is saved with the world, so weapons must not dig.
	private static void SkipPickTile(On_Player.orig_PickTile orig, Player self, int x, int y, int pickPower)
	{
		if (!Swing.On)
			orig(self, x, y, pickPower);
	}

	private static void SkipPickWall(On_Player.orig_PickWall orig, Player self, int x, int y, int damage)
	{
		if (!Swing.On)
			orig(self, x, y, damage);
	}

	private static void SkipExplosion(On_Projectile.orig_ExplodeTiles orig, Projectile self, Vector2 compareSpot, int radius, int minI, int maxI, int minJ, int maxJ, bool wallSplode)
	{
		if (!Session.Wild)
			orig(self, compareSpot, radius, minI, maxI, minJ, maxJ, wallSplode);
	}

	private static void KeepAim(On_PlayerInput.orig_SetZoom_MouseInWorld orig)
	{
		orig();
		Swing.AfterZoom();
	}

	// Deletes a hardcore character's file.
	private static void SkipDeletion(On_Player.orig_KillMeForGood orig, Player self)
	{
		if (!LoadPlayer.Protects(self))
			orig(self);
	}
}
