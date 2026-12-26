using System;
using System.Collections.Generic;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace ZenithFocusLoad;

/// <summary>
/// The four difficulties, set through the game's own property and the Mod.Call of the mods that own them.
/// Calamity corrects pairs that do not fit on its next update: Revengeance belongs to Expert, Death to Master.
/// </summary>
internal static class Difficulty
{
	private const string CalamityName = "CalamityMod", InfernumName = "InfernumMode";

	private static object Call(string mod, params object[] args) => ModLoader.TryGetMod(mod, out Mod found) ? found.Call(args) : null;

	private static void Mark(string name, bool on) => Call(CalamityName, "SetDifficulty", name, on);

	private static bool? Marked(string name) => Call(CalamityName, "GetDifficultyActive", name) as bool?;

	private static bool? Infernum => Call(InfernumName, "GetInfernumActive") as bool?;

	/// <summary>Returns the name of the missing mod, or null when all are there.</summary>
	private static string Missing(string target) => target switch {
		"expert" => null,
		_ when !ModLoader.HasMod(CalamityName) => CalamityName,
		"infernum" when !ModLoader.HasMod(InfernumName) => InfernumName,
		_ => null,
	};

	public static void Set(string target, List<string> reply)
	{
		// The world list refuses a Journey world with another kind of character.
		if (Main.LocalPlayer.difficulty == PlayerDifficultyID.Creative) {
			reply.Add(StlCommand.Failed("GameModeMismatch"));
			return;
		}
		try {
			if (Missing(target) is string mod) {
				reply.Add(StlCommand.Text("DifficultyNoMod", mod, target, Describe()));
				return;
			}
			if (ModLoader.HasMod(InfernumName))
				Call(InfernumName, "SetInfernumActive", false);
			Mark("death", false);
			Mark("revengeance", false);
			Main.GameMode = target == "death" ? GameModeID.Master : GameModeID.Expert;
			if (target != "expert")
				Mark("revengeance", true);
			if (target == "death")
				Mark("death", true);
			if (target == "infernum")
				Call(InfernumName, "SetInfernumActive", true);

			bool right = Main.GameMode == (target == "death" ? GameModeID.Master : GameModeID.Expert)
				&& (Marked("death") ?? false) == (target == "death")
				&& (Marked("revengeance") ?? false) == (target != "expert")
				&& (Infernum ?? false) == (target == "infernum");
			reply.Add(right ? StlCommand.Text("DifficultySet", target, Describe()) : StlCommand.Failed("DifficultyWrong", target, Describe()));
			if (BossRun.Present != null)
				reply.Add(StlCommand.Text("DifficultyBoss"));
		}
		catch (Exception e) {
			reply.Add(StlCommand.Failed("CallFailed", e.GetType().Name, e.Message));
		}
	}

	/// <summary>Read from the game and the mods, not from what was asked for.</summary>
	public static string Describe()
	{
		string text = StlCommand.ModeName();
		try {
			return $"{text}, revengeance {Show(Marked("revengeance"))}, death {Show(Marked("death"))}, infernum {Show(Infernum)}";
		}
		catch (Exception e) {
			return $"{text}, {e.GetType().Name}";
		}

		static string Show(bool? on) => on switch { true => "on", false => "off", _ => "-" };
	}
}
