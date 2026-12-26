using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading.Tasks;
using ZenithFocus.Shared;
using Terraria;
using Terraria.ID;
using Terraria.IO;
using Terraria.ModLoader;
using Terraria.Social;

namespace ZenithFocusBench
{
	/// <summary>
	/// Development only, off unless STB_AUTORUN is set. "record" enters the test world, records and closes the game; "enter" only enters.
	/// Never opens a character or world whose name does not start with STBench.
	/// </summary>
	internal static class AutoRun
	{
		private const string TestName = "STBench";
		/// <summary>
		/// STB_WORLD=large uses a second test world of the largest size, STB_WORLD=pack a third one of that size.
		/// The mods that are loaded when a world is made decide what is in it; "pack" is meant to be made with all of them.
		/// </summary>
		private static readonly string Kind = Environment.GetEnvironmentVariable("STB_WORLD")?.ToLowerInvariant();
		private static readonly bool Large = Kind is "large" or "pack";
		private static readonly string WorldName = Kind switch { "large" => TestName + "-Large", "pack" => TestName + "-Pack", _ => TestName };
		private const string TestSeed = "20260719";
		private const int SettleSeconds = 5;
		private const int RecordSeconds = 20;
		private const int MenuSeconds = 1;
		private const int LoadSeconds = 300;
		private const int DismissSeconds = 3;
		private const int MaxDismissals = 10;

		private enum Step
		{
			Off,
			WaitForMenu,
			WaitForWorldGeneration,
			WaitForWorld,
			Settle,
			Record,
			WaitForFiles,
		}

		private static readonly FieldInfo s_isLoading = typeof(ModLoader).GetField("isLoading", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);

		private static Step s_step;
		private static bool s_recordAndExit;
		private static long s_since;
		private static int s_lastMenu;
		private static int s_dismissals;
		private static Task s_generation;

		public static bool ModsAreLoading => s_isLoading?.GetValue(null) is true;

		public static void Load(string mode)
		{
			s_recordAndExit = string.Equals(mode, "record", StringComparison.OrdinalIgnoreCase);
			if (!s_recordAndExit && !string.Equals(mode, "enter", StringComparison.OrdinalIgnoreCase)) {
				ZenithFocusBench.Warn("STB_AUTORUN must be 'record' or 'enter'; ignored.");
				return;
			}
			s_step = Step.WaitForMenu;
			s_lastMenu = -1;
			s_dismissals = 0;
			ZenithFocusBench.Info("Automatic run is on: " + (s_recordAndExit ? "record" : "enter"));
			// Frames already run while mods load. Without this the first one can come before this method and nothing would wake the steps up.
			Recorder.Attention = true;
		}

		public static void Unload()
		{
			s_step = Step.Off;
			s_generation = null;
		}

		private static bool Elapsed(int seconds) => Stopwatch.GetTimestamp() - s_since >= seconds * Stopwatch.Frequency;

		private static void Go(Step step)
		{
			s_step = step;
			s_since = Stopwatch.GetTimestamp();
		}

		private static void GiveUp(string reason)
		{
			ZenithFocusBench.Warn("Automatic run stopped: " + reason);
			s_step = Step.Off;
		}

		/// <summary>Does not allocate while waiting, because it also runs between recorded frames.</summary>
		public static void OnFrameBoundary()
		{
			if (s_step == Step.Off)
				return;
			Recorder.Attention = true;
			try {
				Advance();
			}
			catch (Exception e) {
				GiveUp(ZenithFocusBench.Describe(e));
			}
		}

		private static void Advance()
		{
			switch (s_step) {
				case Step.WaitForMenu:
					// The game was told to enter a world by itself.
					if (!Main.gameMenu) {
						Go(Step.Settle);
						return;
					}
					WaitForMenu();
					return;

				case Step.WaitForWorldGeneration:
					if (!s_generation.IsCompleted)
						return;
					s_generation = null;
					Main.LoadWorlds();
					WorldFileData created = FindWorld();
					if (created == null)
						GiveUp("the test world could not be created");
					else
						EnterWorld(created);
					return;

				case Step.WaitForWorld:
					if (!Main.gameMenu && Main.LocalPlayer.active)
						Go(Step.Settle);
					else if (Elapsed(LoadSeconds))
						GiveUp("the test world did not open");
					return;

				case Step.Settle:
					if (!Elapsed(SettleSeconds))
						return;
					if (!s_recordAndExit) {
						ZenithFocusBench.Info("Automatic run: in the world.");
						s_step = Step.Off;
						return;
					}
					string problem = Recorder.TryStart("autorun", "");
					if (problem != null)
						GiveUp("recording did not start (" + problem + ")");
					else
						Go(Step.Record);
					return;

				case Step.Record:
					if (Recorder.State == RecorderState.Armed)
						s_since = Stopwatch.GetTimestamp();
					else if (Recorder.State != RecorderState.Recording)
						Go(Step.WaitForFiles);
					else if (Elapsed(RecordSeconds)) {
						Recorder.TryStop(StopReason.AutoRun);
						Go(Step.WaitForFiles);
					}
					return;

				case Step.WaitForFiles:
					if (Recorder.State != RecorderState.Idle)
						return;
					s_step = Step.Off;
					GameExit.Request();
					return;
			}
		}

		private static void WaitForMenu()
		{
			if (Main.menuMode != s_lastMenu || ModsAreLoading) {
				s_lastMenu = Main.menuMode;
				s_since = Stopwatch.GetTimestamp();
				return;
			}
			if (Main.menuMode == 0) {
				if (Elapsed(MenuSeconds) && !Program.LaunchParameters.ContainsKey("-skipselect"))
					PickPlayer();
				return;
			}
			// A fresh folder starts with "welcome" and "what's new" pages that wait for a click.
			if (Elapsed(DismissSeconds)) {
				if (++s_dismissals > MaxDismissals) {
					GiveUp("the main menu did not come up (menu " + Main.menuMode + ")");
					return;
				}
				Main.menuMode = 0;
			}
		}

		private static void PickPlayer()
		{
			Main.LoadPlayers();
			PlayerFileData player = FindPlayer();
			if (player == null) {
				CreatePlayer();
				Main.LoadPlayers();
				player = FindPlayer();
			}
			if (player == null) {
				GiveUp("the test character could not be created");
				return;
			}
			Main.menuMultiplayer = false;
			Main.menuServer = false;
			// Also loads the world list.
			Main.SelectPlayer(player);
			WorldFileData world = FindWorld();
			if (world != null)
				EnterWorld(world);
			else
				CreateWorld();
		}

		private static PlayerFileData FindPlayer()
		{
			foreach (PlayerFileData data in Main.PlayerList)
				if (!data.IsCloudSave && data.Player != null && data.Player.loadStatus == StatusID.Ok && data.Name.StartsWith(TestName, StringComparison.Ordinal))
					return data;
			return null;
		}

		private static WorldFileData FindWorld()
		{
			foreach (WorldFileData data in Main.WorldList)
				if (!data.IsCloudSave && data.IsValid && data.Name == WorldName)
					return data;
			return null;
		}

		private static void CreatePlayer()
		{
			var cloud = SocialAPI.Cloud;
			bool cloudByDefault = cloud != null && cloud.EnabledByDefault;
			// Keep the test character off the player's Steam cloud.
			if (cloudByDefault)
				cloud.EnabledByDefault = false;
			try {
				PlayerFileData.CreateAndSave(new Player { name = TestName });
			}
			finally {
				if (cloudByDefault)
					cloud.EnabledByDefault = true;
			}
			ZenithFocusBench.Info("Automatic run: created the test character.");
		}

		private static void CreateWorld()
		{
			Main.maxTilesX = Large ? 8400 : 4200;
			Main.maxTilesY = Large ? 2400 : 1200;
			WorldGen.setWorldSize();
			Main.GameMode = 0;
			WorldGen.WorldGenParam_Evil = -1;
			Main.worldName = WorldName;
			Main.ActiveWorldFileData = WorldFile.CreateMetadata(WorldName, cloudSave: false, Main.GameMode);
			// The same world on every machine.
			Main.ActiveWorldFileData.SetSeed(TestSeed);
			Main.menuMode = 10;
			s_generation = WorldGen.CreateNewWorld();
			Go(Step.WaitForWorldGeneration);
			ZenithFocusBench.Info("Automatic run: creating the test world.");
		}

		private static void EnterWorld(WorldFileData world)
		{
			world.SetAsActive();
			Main.clrInput();
			Main.menuMode = 10;
			WorldGen.playWorld();
			Go(Step.WaitForWorld);
		}
	}
}
