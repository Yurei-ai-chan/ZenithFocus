using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime;
using System.Threading.Tasks;
using ZenithFocus;
using Terraria;
using Terraria.Audio;
using Terraria.ModLoader;

namespace ZenithFocusLab;

/// <summary>One-off experiments. Not shipped, and nothing else depends on it.</summary>
public sealed class ZenithFocusLab : Mod
{
	private static GCLatencyMode s_original;

	public override void Load() => s_original = GCSettings.LatencyMode;

	public override void Unload()
	{
		GCSettings.LatencyMode = s_original;
		// Normally there are none any more, see ThreadSystem.ClearWorld. Doing it twice is harmless.
		RemoveHooks();
	}

	/// <summary>Only where hooks may move.</summary>
	internal static void RemoveHooks()
	{
		PixelCompare.Stop();
		SectionTimer.Stop();
		SoundTimer.Stop();
		ThreadCount.Remove();
		TimeSystem.Stop();
	}

	internal static void Restore() => GCSettings.LatencyMode = s_original;
}

/// <summary>Times the work the game does when a 200 x 150 tile section comes into view for the first time after entering a world.</summary>
internal static class SectionTimer
{
	private static readonly List<(int X, int Y, int Sections, double Ms)> calls = new(1024);
	private static bool on;

	/// <summary>Returns false when the hook cannot be moved now.</summary>
	public static bool Start()
	{
		if (on)
			return true;
		if (!HookMoment.IsSafe)
			return false;
		on = ThreadCount.SectionsAreTimed = true;
		On_WorldGen.SectionTileFrame += Time;
		return true;
	}

	/// <summary>Only where hooks may move.</summary>
	public static void Stop()
	{
		if (on)
			On_WorldGen.SectionTileFrame -= Time;
		on = ThreadCount.SectionsAreTimed = false;
	}

	private static void Time(On_WorldGen.orig_SectionTileFrame orig, int startX, int startY, int endX, int endY)
	{
		ThreadCount.CountSection();
		long start = Stopwatch.GetTimestamp();
		orig(startX, startY, endX, endY);
		calls.Add((startX, startY, (endX - startX + 1) * (endY - startY + 1), Stopwatch.GetElapsedTime(start).TotalMilliseconds));
	}

	/// <summary>As after loading a world: everything there, nothing framed.</summary>
	public static void Forget()
	{
		Main.sectionManager = new WorldSections(Main.maxTilesX / Main.sectionWidth, Main.maxTilesY / Main.sectionHeight);
		Main.sectionManager.SetAllSectionsLoaded();
	}

	public static string Take()
	{
		string text = $"{calls.Count} calls, {calls.Sum(c => c.Ms):0} ms in all: " + string.Join("; ", calls.OrderByDescending(c => c.Ms).Take(40).Select(c => $"({c.X},{c.Y}) {c.Ms:0.0}"));
		calls.Clear();
		return text;
	}
}

/// <summary>Times how long the game stands still to start a sound, which includes reading the file the first time.</summary>
internal static class SoundTimer
{
	private static readonly List<(ulong Update, string Path, double Ms)> calls = new(1024);
	private static bool on;

	/// <summary>Returns false when the hook cannot be moved now.</summary>
	public static bool Start()
	{
		if (on)
			return true;
		if (!HookMoment.IsSafe)
			return false;
		on = true;
		On_ActiveSound.Play += Time;
		return true;
	}

	/// <summary>Only where hooks may move.</summary>
	public static void Stop()
	{
		if (on)
			On_ActiveSound.Play -= Time;
		on = false;
	}

	private static void Time(On_ActiveSound.orig_Play orig, ActiveSound self)
	{
		long start = Stopwatch.GetTimestamp();
		orig(self);
		double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
		if (ms >= 1)
			calls.Add((Main.GameUpdateCount, self.Style.SoundPath, ms));
	}

	public static string Take()
	{
		string text = $"{calls.Count} sounds took 1 ms or more, {calls.Sum(c => c.Ms):0} ms in all: " + string.Join("; ", calls.OrderByDescending(c => c.Ms).Take(40).Select(c => $"@{c.Update} {c.Path} {c.Ms:0.0}"));
		calls.Clear();
		return text;
	}
}

/// <summary>
/// /stlab batch: full collections stop the game until they are done.
/// /stlab concurrent: back to what the game started with.
/// /stlab sections: starts timing section framing, and prints what was timed so far. /stlab forget: marks every section as not framed.
/// /stlab sounds: starts timing the start of sounds, and prints the slow ones so far.
/// /stlab compare: frames 60 sections with the game and with ZenithFocus, and compares the tiles.
/// /stlab view: checks that updates and drawing see the same screen size. /stlab zoom: switches between two zoom levels.
/// /stlab frameall: frames every section that is not framed yet, and says how long that took.
/// /stlab pixels (patch id) [frames] [broken] [steady]: draws frames with the patch off and on and compares them, 50 unless told otherwise.
/// With "broken" the patch skips too much on purpose, and the comparison has to notice. With "steady" what the patch hooks
/// cannot change random numbers, dust and gore, with the patch or without, so what still differs comes from something else.
/// /stlab time (Type::Method) [more of them] [seconds]: times every call, and counts calls and allocated bytes, for 5 s unless
/// told otherwise. The end of the type's name is enough, as in EGlobalProjectile::PreAI.
/// /stlab types [seconds]: which types of projectiles and NPCs take most time with their AI, and whether that is their own or
/// the hooks of mods for every type. For 10 s unless told otherwise.
/// /stlab walk [seconds]: how much of the time of four hooks is only waiting for the memory of the globals. Reads one field of
/// each instance and calls none. For 5 s unless told otherwise.
/// /stlab hooks NPC.PostAI [seconds]: how long each mod's override of that hook takes, and what is left of the whole for the
/// way to them. Also for Projectile, Player and System. For 10 s unless told otherwise. Most hooks need a game started with STLAB_HOOKS=1.
/// /stlab layers [seconds]: which layer of the interface takes how much time and memory per frame, and whose it is. For 10 s
/// unless told otherwise.
/// /stlab scenes [seconds]: what every ModSceneEffect takes per update, its music, background and screen effects, and what
/// other mods' hooks around them take. For 10 s unless told otherwise.
/// /stlab threads: from which threads the methods were called whose hooks come and go, since the mods were loaded.
/// /stlab threads off stops counting, and on starts it again. all also counts Projectile.Colliding, which slows the game down.
/// /stlab arena: starts counting the particles of the Supreme Calamitas arena, and prints how many were off the screen so far.
/// /stlab collect: one full collection, started from another thread so that it lands anywhere in a frame.
/// </summary>
public sealed class LabCommand : ModCommand
{
	internal const string NotNow = "not now: another thread is changing the world or calls a hooked method, and moving a hook could crash the game";

	public override string Command => "stlab";

	public override CommandType Type => CommandType.Chat;

	private static float zoom, scale;

	public override void Action(CommandCaller caller, string input, string[] args)
	{
		if (args is ["pixels", var id, .. var options]) {
			int frames = options.Select(option => int.TryParse(option, out int number) ? number : 0).FirstOrDefault(number => number > 0, 50);
			Begin(caller, "pixels", () => PixelCompare.Start(id, frames, options.Contains("broken"), options.Contains("steady")));
			return;
		}
		if (args is ["time" or "types" or "walk" or "hooks" or "layers" or "scenes", .. var rest]) {
			Begin(caller, args[0], () => args[0] switch { "time" => TimeSystem.StartMethods(rest), "types" => TimeSystem.StartTypes(rest), "walk" => TimeSystem.StartWalk(rest), "layers" => TimeSystem.StartLayers(rest), "scenes" => TimeSystem.StartScenes(rest), _ => TimeSystem.StartHooks(rest) });
			return;
		}
		if (args is ["threads", .. var change]) {
			if (change is ["on" or "all" or "off"] && !ThreadCount.Set(change[0] != "off", change[0] == "all"))
				Refuse(caller, "threads", NotNow);
			ThreadCount.Report().ForEach(line => caller.Reply(line));
			return;
		}
		switch (args.Length == 1 ? args[0] : "") {
			case "batch":
				GCSettings.LatencyMode = GCLatencyMode.Batch;
				break;
			case "concurrent":
				ZenithFocusLab.Restore();
				break;
			case "sections":
				if (SectionTimer.Start())
					caller.Reply(SectionTimer.Take());
				else
					Refuse(caller, args[0], NotNow);
				return;
			case "sounds":
				if (SoundTimer.Start())
					caller.Reply(SoundTimer.Take());
				else
					Refuse(caller, args[0], NotNow);
				return;
			case "frameall":
				// What Calamity's StutterFix option does when the player enters a world.
				long began = Stopwatch.GetTimestamp();
				WorldGen.SectionTileFrameWithCheck(0, 0, Main.maxTilesX, Main.maxTilesY);
				caller.Reply($"framed every remaining section in {Stopwatch.GetElapsedTime(began).TotalSeconds:0.00} s");
				return;
			case "compare":
				try {
					caller.Reply(SectionCompare.Run(60));
				}
				catch (Exception e) {
					Refuse(caller, args[0], Describe(e));
				}
				return;
			case "arena":
				caller.Reply(ArenaCount.Take());
				return;
			case "view":
				ViewCheck.On = true;
				caller.Reply(ViewCheck.Take());
				return;
			case "zoom":
				// Values players use on large screens. The second call goes back, so that the profile keeps its settings.
				(Main.GameZoomTarget, Main.UIScale, zoom, scale) = zoom == 0 ? (1.5f, 1.25f, Main.GameZoomTarget, Main.UIScale) : (zoom, scale, 0, 0);
				return;
			case "forget":
				SectionTimer.Forget();
				caller.Reply("every section will be framed again");
				return;
			case "collect":
				Task.Run(() => GC.Collect(2, GCCollectionMode.Forced, blocking: false));
				return;
		}
		// The index tells which collection was the last one of that kind.
		GCMemoryInfo background = GC.GetGCMemoryInfo(GCKind.Background), blocking = GC.GetGCMemoryInfo(GCKind.FullBlocking);
		caller.Reply($"mode {GCSettings.LatencyMode}, last background #{background.Index}, last full blocking #{blocking.Index}, heap {GC.GetGCMemoryInfo(GCKind.Any).HeapSizeBytes / 1048576} MB, gen2 {GC.CollectionCount(2)}");
	}

	/// <summary>For what takes some time. The result comes later, in the chat and in the log, but only when it has begun.</summary>
	private void Begin(CommandCaller caller, string command, Func<string> start)
	{
		object before = Running;
		string answer;
		try {
			answer = start();
		}
		catch (Exception e) {
			answer = Describe(e);
		}
		if (Running != before)
			caller.Reply(answer);
		else
			Refuse(caller, command, answer);
	}

	private static object Running => (object)PixelCompare.Current ?? TimeSystem.Current;

	/// <summary>
	/// Whoever waits for a result, or only reads the log, has to see that there will be none. ZenithFocusBench and the scripts
	/// in tools look for this beginning.
	/// </summary>
	private void Refuse(CommandCaller caller, string command, string why)
	{
		if (!why.StartsWith(Failed))
			why = Failed + why;
		caller.Reply(why);
		Mod.Logger.Warn($"{command}: {why}");
	}

	private const string Failed = "failed: ";

	/// <summary>If the exception went on, the game would only answer with the usage line.</summary>
	internal static string Describe(Exception e) => $"{Failed}{e.GetType().Name}: {e.Message} {e.StackTrace?.Split('\n')[0].Trim()}";
}
