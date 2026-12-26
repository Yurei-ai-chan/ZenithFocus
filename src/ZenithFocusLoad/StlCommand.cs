using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader;

namespace ZenithFocusLoad;

public sealed class StlCommand : ModCommand
{
	public override string Command => "stl";

	public override CommandType Type => CommandType.Chat;

	// Without this tModLoader lowercases the arguments, and mod names and Mod.Call messages are case sensitive.
	public override bool IsCaseSensitive => true;

	public override string Usage => Text("Usage");

	public override string Description => Text("Description");

	public override void Action(CommandCaller caller, string input, string[] args)
	{
		// The raw input, because the split arguments have lost their quotes.
		foreach (string line in Run(input[(input.IndexOf(' ') is var space and >= 0 ? space : input.Length)..]))
			caller.Reply(line, Color.LightSkyBlue);
	}

	/// <summary>Runs one command line, without the leading /stl.</summary>
	internal static List<string> Run(string line)
	{
		List<Token> tokens = Token.Split(line);
		string[] args = tokens.Select(token => token.Text).ToArray();
		var reply = new List<string>();
		switch (args.FirstOrDefault()?.ToLowerInvariant()) {
			case "set" when args.Length == 3 && Knobs.TryParse(args[1].ToLowerInvariant(), out Knob knob) && int.TryParse(args[2], out int value):
				if (Allowed(reply)) {
					if (Session.Label == "")
						Session.Label = "custom";
					int stored = Knobs.Set(knob, value);
					reply.Add(Text(stored == value ? "Set" : "SetClamped", Knobs.Names[(int)knob], stored));
					if (knob == Knob.Global && !Settings.RegisterGlobals)
						reply.Add(Text("GlobalsOff"));
				}
				break;
			case "level" when args.Length == 2 && int.TryParse(args[1], out int level) && level >= 0 && level < Knobs.LevelCount:
				if (Allowed(reply)) {
					Session.NewScene();
					Knobs.SetLevel(level);
					Session.Label = $"level {level}";
					reply.Add(Text("Started", Session.Label));
					Log();
				}
				break;
			case "scene" when args.Length is 2 or 3:
				RunScene(args, reply);
				break;
			case "bosses" when args.Length is 1 or 2:
				reply.AddRange(BossRun.List(args.ElementAtOrDefault(1)));
				if (reply.Count == 0)
					reply.Add(Text("NoBosses"));
				break;
			case "boss" when args.Length is >= 2 and <= 4:
				RunBoss(args, reply);
				break;
			case "farm" when args.Length == 2 && args[1].ToLowerInvariant() is "fight" or "pile" or "loot":
				RunFarm(args[1].ToLowerInvariant(), reply);
				break;
			case "spot" when args.Length == 2:
				if (AllowedNew(reply))
					reply.Add(Session.GoTo(args[1]) ? Spot.Describe() : Failed("SpotNone", args[1], string.Join(", ", Spot.Names)));
				break;
			case "move" when args.Length == 2:
				if (PermittedNew(reply)) {
					Session.Stop();
					reply.Add(Spot.Move(args[1]) ? Text("Moved", args[1]) : Failed("SpotNone", args[1], "campfire"));
				}
				break;
			case "subworld" when args.Length == 2:
				RunSubworld(args[1], reply);
				break;
			case "time" when args.Length == 2 && args[1].ToLowerInvariant() is "noon" or "night":
				if (Permitted(reply)) {
					Session.Night = args[1].ToLowerInvariant() == "night";
					Session.HoldSky();
					reply.Add(Text(Session.Night ? "TimeNight" : "TimeNoon"));
				}
				break;
			case "gamemode" when args.Length == 2 && int.TryParse(args[1], out int mode) && mode is >= 0 and <= 3:
				if (Permitted(reply))
					SetGameMode(mode, reply);
				break;
			case "call" when args.Length >= 3:
				if (Permitted(reply))
					reply.Add(ForeignCall.Run(args[1], tokens.Skip(2)));
				break;
			case "hp":
				SetHeldLife(args, reply);
				break;
			case "weapon":
				RunWeapon(args, reply);
				break;
			case "equip":
				RunEquip(args, reply);
				break;
			case "loadout":
				RunLoadout(args, reply);
				break;
			case "difficulty":
				if (args.Length != 2 || args[1].ToLowerInvariant() is not ("expert" or "revengeance" or "death" or "infernum"))
					reply.Add(Failed("Usage"));
				else if (PermittedNew(reply))
					Difficulty.Set(args[1].ToLowerInvariant(), reply);
				break;
			case "events":
				RunEvents(args, reply);
				break;
			case "reframe" when args.Length == 1:
				// As after entering the world again: every section is there, none has had its tiles framed.
				if (Permitted(reply)) {
					Main.sectionManager = new WorldSections(Main.maxTilesX / Main.sectionWidth, Main.maxTilesY / Main.sectionHeight);
					Main.sectionManager.SetAllSectionsLoaded();
					reply.Add(Text("Reframe"));
				}
				break;
			case "clear" when args.Length == 1:
				Session.Stop();
				reply.Add(Text("Cleared"));
				AddWritten(reply);
				break;
			case "status" when args.Length == 1:
				AddStatus(reply);
				break;
			default:
				reply.Add(Text("Usage"));
				reply.Add(Text("KnobList", string.Join(' ', Knobs.Names)));
				break;
		}
		return reply;
	}

	private static void RunScene(string[] args, List<string> reply)
	{
		string scene = args[1].ToLowerInvariant();
		int amount = 0;
		if (scene is not ("s0" or "s1" or "s2" or "s3" or "s4") || args.Length == 3 && (!int.TryParse(args[2], out amount) || amount <= 0)) {
			reply.Add(Text("Usage"));
			return;
		}
		// s0 is allowed anywhere, but outside a test world it must not even freeze the time.
		if (scene == "s0" && Session.DenyReason() != null) {
			Session.Stop();
			reply.Add(Text("PlainIdle"));
			return;
		}
		if (!Allowed(reply))
			return;

		Session.NewScene();
		switch (scene) {
			case "s1":
				Knobs.Set(Knob.Vnpc, amount > 0 ? amount : 150);
				break;
			case "s2":
				int total = amount > 0 ? amount : 500;
				Knobs.Set(Knob.Target, 50);
				Knobs.Set(Knob.Vproj, total * 2 / 5);
				Knobs.Set(Knob.Proj, total - total * 2 / 5);
				Knobs.Set(Knob.Sub, 2);
				break;
			case "s3":
				Knobs.Set(Knob.Dust, amount > 0 ? amount : 4000);
				Knobs.Set(Knob.Gore, amount > 0 ? amount / 10 : 400);
				break;
			case "s4":
				Knobs.Set(Knob.Pan, amount > 0 ? amount : 12);
				break;
		}
		Session.Label = scene;
		reply.Add(Text("Started", scene));
		Log();
	}

	private static void RunBoss(string[] args, List<string> reply)
	{
		// "40" holds, "100-10 90" lowers the life over 90 seconds. Only the end of a run may be 0, which lets the boss die.
		string[] range = args.Length > 2 ? args[2].Split('-') : new[] { "100" };
		float end = 0f;
		int seconds = 0;
		if (!TryPercent(range[0], out float start) || start < 1f || args.Length > 2 && range.Length != args.Length - 2
			|| range.Length == 2 && (!TryPercent(range[1], out end) || !int.TryParse(args[3], out seconds) || seconds is < 1 or > 3600)) {
			reply.Add(Text("Usage"));
			return;
		}
		if (range.Length == 1)
			end = start;
		int type = BossRun.Find(args[1]);
		if (type == 0) {
			reply.Add(Text("BossUnknown", args[1]));
			return;
		}
		if (!Allowed(reply))
			return;

		// The knobs stay, so a boss can be put on top of a level and the other way round.
		Session.Label = $"boss {BossRun.NameOf(type)} {start:0.#}{(seconds > 0 ? $"-{end:0.#}% {seconds}s" : "%")}";
		reply.Add(Text(Session.StartBoss(type, start, end, seconds * 60) ? "Started" : "BossFailed", Session.Label));
		if (type == NPCID.HallowBoss && !Session.Night)
			reply.Add(Text("EmpressDay"));
		Log();
	}

	private static void RunSubworld(string name, List<string> reply)
	{
		if (!PermittedNew(reply))
			return;
		// Everything goes back before the world is saved and left.
		Session.Stop();
		reply.Add(name.ToLowerInvariant() == "exit" ? Subworlds.Exit() ? Text("SubworldLeft") : Failed("SubworldNot") : Subworlds.Enter(name) ? Text("SubworldEntered", name) : Failed("SubworldNone", name));
	}

	private static void RunFarm(string kind, List<string> reply)
	{
		if (!AllowedNew(reply))
			return;
		Session.Label = "farm " + kind;
		reply.Add(Session.StartFarm(kind) ? Text("Started", Session.Label) : Failed("FarmNoMod"));
		Log();
	}

	private static bool TryPercent(string text, out float percent)
		=> float.TryParse(text.TrimEnd('%'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out percent) && percent is >= 0f and <= 100f;

	private static void SetHeldLife(string[] args, List<string> reply)
	{
		if (args.Length != 2 || !TryPercent(args[1], out float percent)) {
			reply.Add(Failed("Usage"));
			return;
		}
		if (!PermittedNew(reply))
			return;
		if (!BossRun.Running || BossRun.Ended) {
			reply.Add(Failed("NoBossRun"));
			return;
		}
		BossRun.Hold(percent);
		reply.Add(BossRun.Describe());
	}

	private static void RunWeapon(string[] args, List<string> reply)
	{
		if (args.Length == 1) {
			reply.Add(Failed("Usage"));
			return;
		}
		if (args.Length == 2 && args[1].ToLowerInvariant() == "off") {
			if (PermittedNew(reply)) {
				Swing.Stop();
				reply.Add(Text("WeaponOff"));
			}
			return;
		}
		int hold = Swing.DefaultHold;
		IEnumerable<string> names = args.Skip(1);
		if (args.Length > 2 && int.TryParse(args[^1], out int updates)) {
			hold = Math.Max(0, updates);
			names = names.SkipLast(1);
		}
		if (Equip(names, hold, false, reply, item => Swing.IsWeapon(item) || Swing.IsAmmo(item)))
			reply.Add(Swing.Describe());
	}

	private static void RunEquip(string[] args, List<string> reply)
	{
		if (args.Length == 1) {
			reply.Add(Failed("Usage"));
			return;
		}
		if (args.Length == 2 && args[1].ToLowerInvariant() == "clear") {
			if (AllowedNew(reply)) {
				Session.BorrowPlayer();
				Gear.Undress();
				reply.Add(Text("Undressed"));
			}
			return;
		}
		if (Equip(args.Skip(1), Swing.DefaultHold, false, reply, Gear.Wearable))
			reply.Add(Text("StatusWorn", Gear.Describe()));
	}

	private static void RunLoadout(string[] args, List<string> reply)
	{
		bool spare = args.Length == 3 && args[2].ToLowerInvariant() == "alt";
		string[] items = args.Length == 2 || spare ? Gear.LoadoutItems(args[1], spare) : null;
		if (items == null) {
			reply.Add(Failed("LoadoutUnknown", string.Join(", ", Gear.LoadoutNames)));
			return;
		}
		if (Equip(items, Swing.DefaultHold, true, reply, _ => true)) {
			reply.Add(Text("StatusWorn", Gear.Describe()));
			reply.Add(Swing.Describe());
		}
	}

	/// <summary>Puts everything it can find where it belongs and lists the rest. Returns false when nothing was changed.</summary>
	private static bool Equip(IEnumerable<string> names, int hold, bool undress, List<string> reply, Predicate<Item> fits)
	{
		var found = new List<Item>();
		var problems = new List<string>();
		foreach (string name in names) {
			int type = Gear.Find(name);
			Item item = type == 0 ? null : new Item(type);
			if (item == null)
				problems.Add(Text("ItemUnknown", name));
			else if (!fits(item) || !Gear.Wearable(item) && !Swing.IsWeapon(item) && !Swing.IsAmmo(item))
				problems.Add(Text("ItemUnfit", name));
			else
				found.Add(item);
		}
		Item weapon = found.Find(Swing.IsWeapon), ammo = found.Find(Swing.IsAmmo);
		if (ammo != null && weapon != null && weapon.useAmmo != ammo.ammo) {
			problems.Add(Text("AmmoUnfit", Gear.NameOf(ammo.type), Gear.NameOf(weapon.type)));
			ammo = null;
		}
		bool any = weapon != null || found.Exists(Gear.Wearable);
		if (!any && problems.Count == 0)
			problems.Add(Text("NoWeaponNamed"));
		if (any && !AllowedNew(reply))
			return false;
		if (any) {
			if (Session.Label == "")
				Session.Label = "gear";
			Session.BorrowPlayer();
			if (undress) {
				Swing.Stop();
				Gear.Undress();
			}
			foreach (Item item in found.Where(item => item != weapon && Gear.Wearable(item))) {
				if (Gear.Wear(item) is string reason)
					problems.Add(Text(reason, Gear.NameOf(item.type)));
			}
			if (weapon != null)
				Swing.Start(weapon.type, ammo?.type ?? 0, hold);
		}
		if (problems.Count > 0)
			reply.Add(Text("Failed", string.Join(" ", problems)));
		return any;
	}

	private static void RunEvents(string[] args, List<string> reply)
	{
		string way = args.ElementAtOrDefault(1)?.ToLowerInvariant();
		var limits = new[] { 20, 200, 10 };
		bool good = way == "off" && args.Length == 2 || way == "on" && args.Length <= 5;
		for (int i = 2; good && i < args.Length; i++)
			good = int.TryParse(args[i], out limits[i - 2]) && limits[i - 2] >= 0;
		if (!good) {
			reply.Add(Failed("Usage"));
			return;
		}
		if (!PermittedNew(reply))
			return;
		if (way == "off") {
			EventLog.Disable();
			reply.Add(Text("EventsOff"));
			AddWritten(reply);
		}
		else {
			reply.Add(EventLog.Enable(limits[0], limits[1], limits[2]) ? Text("EventsOn", limits[0], limits[1], limits[2]) : Failed("EventsNoFolder"));
			if (EventLog.On)
				reply.Add(EventLog.Describe());
		}
	}

	private static void AddWritten(List<string> reply)
	{
		if (EventLog.Written != null)
			reply.Add(EventLog.Written);
		EventLog.Written = null;
	}

	private static void SetGameMode(int mode, List<string> reply)
	{
		// The world list refuses such a pair, so after a save this character could not enter the world again.
		if (mode == GameModeID.Creative != (Main.LocalPlayer.difficulty == PlayerDifficultyID.Creative)) {
			reply.Add(Text("GameModeMismatch"));
			return;
		}
		Main.GameMode = mode;
		reply.Add(Text("GameModeSet", ModeName()));
	}

	internal static string ModeName() => $"{Main.GameMode} ({Text("GameMode" + Main.GameMode)})";

	/// <summary>The name check alone, for commands that change things without starting a scene.</summary>
	private static bool Permitted(List<string> reply) => Report(Session.DenyReason(), reply);

	private static bool Allowed(List<string> reply)
	{
		if (!Report(Session.Start(), reply))
			return false;
		BossRun.Notice = null;
		return true;
	}

	// The commands added for scripts start every failure with the same word.
	private static bool PermittedNew(List<string> reply) => ReportNew(Session.DenyReason(), reply);

	private static bool AllowedNew(List<string> reply)
	{
		if (!ReportNew(Session.Start(), reply))
			return false;
		BossRun.Notice = null;
		return true;
	}

	private static bool ReportNew(string deny, List<string> reply)
	{
		if (deny != null)
			reply.Add(Failed(deny, Session.NamePrefix));
		return deny == null;
	}

	private static bool Report(string deny, List<string> reply)
	{
		if (deny != null)
			reply.Add(Text(deny, Session.NamePrefix));
		return deny == null;
	}

	private static void AddStatus(List<string> reply)
	{
		string deny = Session.DenyReason();
		reply.Add(deny != null ? Text(deny, Session.NamePrefix) : Text(Session.Active ? "StatusActive" : "StatusIdle", Session.Label));
		reply.Add(Text("StatusLoadTime", HotHooks.Installed, Settings.RegisterGlobals ? LoadGlobals.ClassCount : 0, Knobs.Get(Knob.Global)));
		if (BossRun.Notice != null)
			reply.Add(BossRun.Notice);
		if (deny == null)
			reply.Add(Text("StatusWorld", Text(Session.Night ? "TimeNight" : "TimeNoon"), Difficulty.Describe()));
		if (EventLog.On)
			reply.Add(EventLog.Describe());
		// What the game wants to play now and what it plays, as its own numbers. They stay the same until mods are reloaded.
		reply.Add($"music {Main.newMusic} playing {Main.curMusic}");
		if (!Session.Active)
			return;

		if (BossRun.Running)
			reply.Add(BossRun.Describe());
		reply.Add(Spot.Describe());
		if (Farm.On)
			reply.Add(Farm.Describe());
		reply.Add(Text("StatusWorn", Gear.Describe()));
		reply.Add(Swing.Describe());
		var have = Spawner.CountOwned();
		var expected = Spawner.Estimate();
		reply.Add(string.Join("  ",
			Pair(Knob.Npc, have.modNpc), Pair(Knob.Vnpc, have.vanillaNpc), Pair(Knob.Target, have.target),
			Pair(Knob.Proj, have.modProj), Pair(Knob.Vproj, have.vanillaProj), $"child {have.child}"));
		reply.Add(string.Join("  ",
			Pair(Knob.Dust, Spawner.DustAlive), Pair(Knob.Gore, Spawner.GoreAlive),
			Pair(Knob.Restart, DrawLoad.LastRestarts), Pair(Knob.Immediate, DrawLoad.LastImmediates),
			Value(Knob.Alloc), Value(Knob.Sub), Value(Knob.Hit), Value(Knob.Pan), Value(Knob.Fly), Value(Knob.Dash), $"dust cap {Main.maxDustToDraw}"));
		reply.Add(Text("StatusChecks", expected.hitChecks, expected.hittable, expected.projectileUpdates));

		static string Pair(Knob knob, int actual) => $"{Knobs.Names[(int)knob]} {actual}/{Knobs.Get(knob)}";
		static string Value(Knob knob) => $"{Knobs.Names[(int)knob]} {Knobs.Get(knob)}";
	}

	private static void Log() => ModContent.GetInstance<ZenithFocusLoad>().Logger.Info($"Load started: {Session.Label}");

	internal static string Failed(string key, params object[] args) => Text("Failed", Text(key, args));

	internal static string Text(string key, params object[] args) => Language.GetTextValue($"Mods.ZenithFocusLoad.Commands.{key}", args);
}
