using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.GameContent.Events;
using Terraria.ID;

namespace ZenithFocusLoad;

/// <summary>Owns the one switch that lets anything happen, plus the world state we freeze and give back.</summary>
internal static class Session
{
	public const string NamePrefix = "STBench";
	private const double Noon = 27000;
	private const double Midnight = 16200;

	private static WorldState saved;

	public static bool Active { get; private set; }

	public static string Label { get; set; } = "";

	/// <summary>Fixed time of every scene. Kept across scenes, back to noon on clear.</summary>
	public static bool Night { get; set; }

	/// <summary>
	/// A real boss or a real weapon is or was in this scene. Mods often spawn without a usable source, so marks are not enough:
	/// the cleanup takes every projectile and every NPC except the town NPCs that were there before.
	/// </summary>
	public static bool Wild { get; private set; }

	/// <summary>Where the player stood when the session began.</summary>
	public static Vector2 Home => saved.PlayerPosition;

	/// <summary>Localization key of the reason, or null when allowed. Checked for every command, every update and every spawn.</summary>
	public static string DenyReason()
	{
		if (Main.gameMenu || Main.dedServ)
			return "DenyNoWorld";
		if (Main.netMode != NetmodeID.SinglePlayer)
			return "DenyMultiplayer";
		// The file data is what gets saved, the live names are what the player sees. Both must match.
		bool worldOk = Subworlds.Current != null ? Ok(Subworlds.MainName) : Ok(Main.worldName) && Ok(Main.ActiveWorldFileData?.Name);
		if (!worldOk || !Ok(Main.LocalPlayer?.name) || !Ok(Main.ActivePlayerFileData?.Name))
			return "DenyName";
		// "For the worthy" lets some vanilla AIs spawn extra NPCs and explosives.
		if (Main.getGoodWorld)
			return "DenySeed";
		return null;

		static bool Ok(string name) => name != null && name.StartsWith(NamePrefix, StringComparison.Ordinal);
	}

	public static bool MaySpawn => Active && DenyReason() == null;

	/// <summary>Freezes the world and allows spawning. Returns a deny reason or null.</summary>
	public static string Start()
	{
		string deny = DenyReason();
		if (deny != null || Active)
			return deny;
		if (EventRunning())
			return "DenyEvent";

		saved = WorldState.Capture();
		Active = true;
		Spawner.NoteResidents();
		Spawner.RemoveStrayEnemies();
		return null;
	}

	/// <summary>Empties the world for the next scene but keeps it frozen.</summary>
	public static void NewScene()
	{
		ClearScene();
		Knobs.Reset();
		Spawner.Restart();
	}

	public static bool StartBoss(int npcType, float start, float end, int updates)
	{
		Wild = true;
		return BossRun.Start(npcType, start, end, updates);
	}

	/// <summary>Takes the player to the place a boss belongs to, see <see cref="Spot"/>.</summary>
	public static bool GoTo(string spot)
	{
		BorrowPlayer();
		return Spot.Go(spot);
	}

	/// <summary>Enemies of a blood moon that spawn by themselves, see <see cref="Farm"/>.</summary>
	public static bool StartFarm(string kind)
	{
		BorrowPlayer();
		Night = true;
		bool started = Farm.Start(kind);
		HoldSky();
		return started;
	}

	/// <summary>Before any change to what the player wears, carries or does.</summary>
	public static void BorrowPlayer()
	{
		Wild = true;
		Gear.Borrow();
	}

	private static void ClearScene()
	{
		BossRun.Reset();
		Farm.Stop();
		Spot.Reset();
		Swing.Reset();
		if (Wild)
			Spawner.RemoveForeign();
		Spawner.ClearAll();
		if (Wild || Flight.Used)
			saved.ReturnPlayer();
		Gear.GiveBack();
		Flight.Reset();
		Wild = false;
	}

	/// <summary>Removes everything we made and restores what we changed. Safe to call at any time.</summary>
	public static void Stop()
	{
		if (Active) {
			ClearScene();
			Spawner.ReleaseBystanders();
			saved.Restore();
			Active = false;
		}
		Forget();
		EventLog.Flush();
	}

	/// <summary>For when the world is already gone: drop our state without writing any of it back. The player object outlives the world.</summary>
	public static void Forget()
	{
		Active = Wild = Night = false;
		Label = "";
		Knobs.Reset();
		BossRun.Reset();
		Farm.Forget();
		Spot.Forget();
		Swing.Reset();
		Gear.GiveBack();
		Flight.Reset();
		Spawner.ForgetOwnership();
		Spawner.DropBystanders();
		AllocLoad.Clear();
		Camera.Reset();
	}

	public static void Tick()
	{
		if (!Active)
			return;
		if (DenyReason() != null) {
			Stop();
			return;
		}
		HoldSky();

		// Some mods set these fields directly instead of calling Hurt or KillMe.
		Player player = Main.LocalPlayer;
		player.dead = player.ghost = false;
		player.respawnTimer = 0;
		player.statLife = player.statLifeMax2;
		Swing.BeginUpdate(player);
	}

	/// <summary>Called several times per update, because other mods change time and weather from their own hooks and AIs.</summary>
	public static void HoldSky()
	{
		if (!Active)
			return;
		Main.dayTime = !Night;
		Main.time = Night ? Midnight : Noon;
		Main.eclipse = Main.slimeRain = false;
		Main.bloodMoon = Farm.On;
		Main.raining = false;
		Main.rainTime = 0;
		Main.maxRaining = Main.oldMaxRaining = Main.cloudAlpha = 0f;
		Main.windSpeedTarget = Main.windSpeedCurrent = 0f;
		Sandstorm.Happening = false;
		Sandstorm.Severity = Sandstorm.IntendedSeverity = 0f;
		// Keeps new town NPCs from moving in; that would be saved with the world.
		Main.checkForSpawns = 0;
	}

	private static bool EventRunning()
	{
		if (Main.invasionType != 0 || Main.pumpkinMoon || Main.snowMoon || DD2Event.Ongoing || NPC.LunarApocalypseIsUp)
			return true;
		// A boss that waits in its own subworld from the beginning goes with the other enemies there.
		if (Subworlds.Current != null)
			return false;
		for (int i = 0; i < Main.maxNPCs; i++) {
			if (Main.npc[i].active && Main.npc[i].boss)
				return true;
		}
		return false;
	}

	private struct WorldState
	{
		private bool dayTime, bloodMoon, eclipse, slimeRain, raining, sandstorm;
		private double time, rainTime;
		private float maxRaining, oldMaxRaining, cloudAlpha, windTarget, windCurrent, sandSeverity, sandIntended;
		private int playerLife;
		private int[] buffTypes, buffTimes;

		public Vector2 PlayerPosition { get; private set; }

		public static WorldState Capture() => new() {
			dayTime = Main.dayTime,
			time = Main.time,
			bloodMoon = Main.bloodMoon,
			eclipse = Main.eclipse,
			slimeRain = Main.slimeRain,
			raining = Main.raining,
			rainTime = Main.rainTime,
			maxRaining = Main.maxRaining,
			oldMaxRaining = Main.oldMaxRaining,
			cloudAlpha = Main.cloudAlpha,
			windTarget = Main.windSpeedTarget,
			windCurrent = Main.windSpeedCurrent,
			sandstorm = Sandstorm.Happening,
			sandSeverity = Sandstorm.Severity,
			sandIntended = Sandstorm.IntendedSeverity,
			playerLife = Main.LocalPlayer.statLife,
			buffTypes = (int[])Main.LocalPlayer.buffType.Clone(),
			buffTimes = (int[])Main.LocalPlayer.buffTime.Clone(),
			PlayerPosition = Main.LocalPlayer.position,
		};

		/// <summary>Buffs are saved with the character, and bosses hand them out without a hit.</summary>
		public readonly void ReturnPlayer()
		{
			Player player = Main.LocalPlayer;
			Flight.Place(player, PlayerPosition, Vector2.Zero);
			buffTypes.CopyTo(player.buffType, 0);
			buffTimes.CopyTo(player.buffTime, 0);
		}

		public readonly void Restore()
		{
			Main.dayTime = dayTime;
			Main.time = time;
			Main.bloodMoon = bloodMoon;
			Main.eclipse = eclipse;
			Main.slimeRain = slimeRain;
			Main.raining = raining;
			Main.rainTime = rainTime;
			Main.maxRaining = maxRaining;
			Main.oldMaxRaining = oldMaxRaining;
			Main.cloudAlpha = cloudAlpha;
			Main.windSpeedTarget = windTarget;
			Main.windSpeedCurrent = windCurrent;
			Sandstorm.Happening = sandstorm;
			Sandstorm.Severity = sandSeverity;
			Sandstorm.IntendedSeverity = sandIntended;
			if (playerLife > 0)
				Main.LocalPlayer.statLife = playerLife;
		}
	}
}
