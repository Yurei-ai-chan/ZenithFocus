using System;
using System.Linq;
using System.Reflection;
using Terraria;
using Terraria.GameContent.ItemDropRules;
using Terraria.ID;
using Terraria.ModLoader;

namespace ZenithFocusLoad;

/// <summary>
/// A blood moon in a hardmode world with the spawn booster of LuiAFK (Ultimate Battler): its own item lies in the inventory and its own
/// switch is on, so enemies spawn through the game's normal code, as often and as many as that mod asks for. "pile" uses no weapon,
/// "loot" also drops what the killed enemies drop. Kills count nowhere, as in every scene.
/// </summary>
internal static class Farm
{
	private const string Booster = "miningcracks_take_on_luiafk";
	private const int BoosterSlot = 10;
	private const long BattlerSwitch = 1;

	private static readonly bool[] itemsBefore = new bool[Main.maxItems];
	private static bool hardModeBefore;
	private static object switchesBefore;

	public static string Kind { get; private set; }

	public static bool On => Kind != null;

	public static bool Loot => Kind == "loot";

	/// <summary>Returns false when LuiAFK is not there or looks different than expected.</summary>
	public static bool Start(string kind)
	{
		int item = Gear.Find(Booster + "/UltimateBattler");
		if (item == 0 || Switches(out ModPlayer owner) is not FieldInfo switches)
			return false;
		if (!On) {
			hardModeBefore = Main.hardMode;
			switchesBefore = switches.GetValue(owner);
			for (int i = 0; i < itemsBefore.Length; i++)
				itemsBefore[i] = Main.item[i].active;
		}
		Kind = kind;
		Main.hardMode = true;
		Main.LocalPlayer.inventory[BoosterSlot] = new Item(item);
		switches.SetValue(owner, Enum.ToObject(switches.FieldType, Convert.ToInt64(switches.GetValue(owner)) | BattlerSwitch));
		if (kind == "pile")
			Swing.Stop();
		return true;
	}

	public static void Stop()
	{
		if (!On)
			return;
		Kind = null;
		Main.hardMode = hardModeBefore;
		if (Switches(out ModPlayer owner) is FieldInfo switches)
			switches.SetValue(owner, switchesBefore);
		for (int i = 0; i < itemsBefore.Length; i++) {
			if (!itemsBefore[i])
				Main.item[i].active = false;
		}
	}

	/// <summary>For when the world is already gone.</summary>
	public static void Forget() => Kind = null;

	private static FieldInfo Switches(out ModPlayer owner)
	{
		owner = ModContent.TryFind(Booster, "LuiafkPlayer", out ModPlayer template) ? Main.LocalPlayer.GetModPlayer(template) : null;
		return owner?.GetType().GetField("uiBuffs", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) is { FieldType.IsEnum: true } field ? field : null;
	}

	/// <summary>Only the drop table: no kill counts, banners, achievements or defeat flags.</summary>
	public static void Drop(NPC npc) => Main.ItemDropSolver.TryDropping(new DropAttemptInfo {
		player = Main.LocalPlayer,
		npc = npc,
		IsExpertMode = Main.expertMode,
		IsMasterMode = Main.masterMode,
		IsInSimulation = false,
		rng = Main.rand,
	});

	public static string Describe()
	{
		var enemies = Main.npc.Take(Main.maxNPCs).Where(npc => npc.active && !npc.friendly && !npc.townNPC).ToList();
		string kinds = string.Join(", ", enemies.GroupBy(npc => npc.type).OrderByDescending(group => group.Count()).Take(12).Select(group => $"{BossRun.NameOf(group.Key)} {group.Count()}"));
		return StlCommand.Text("StatusFarm", Kind, enemies.Count, Main.item.Take(Main.maxItems).Count(item => item.active), Main.bloodMoon, Main.hardMode, kinds);
	}
}
