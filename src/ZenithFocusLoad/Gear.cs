using System;
using System.Collections.Generic;
using System.Linq;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace ZenithFocusLoad;

/// <summary>What the test character wears during a scene. The character's own items are set aside untouched and put back afterwards.</summary>
internal static class Gear
{
	private const int Head = 0, Body = 1, Legs = 2, FirstAccessory = 3, LastAccessory = 9;

	private static Snapshot saved;

	public static bool Borrowed => saved != null;

	/// <summary>Sets the character's items aside. Everything the scene uses up, breaks or swaps is a copy.</summary>
	public static void Borrow() => saved ??= new Snapshot(Main.LocalPlayer);

	/// <summary>Works on the player it was taken from, so it is safe even when the world is already gone.</summary>
	public static void GiveBack()
	{
		saved?.Restore();
		saved = null;
	}

	// ---- names ----

	public static string NameOf(int type)
		=> type >= ItemID.Count ? ItemLoader.GetItem(type).FullName : ItemID.Search.TryGetName(type, out string name) ? "Terraria/" + name : "";

	/// <summary>Returns 0 when there is no such item.</summary>
	public static int Find(string name)
	{
		for (int i = 1; i < ItemLoader.ItemCount; i++) {
			if (NameOf(i).Equals(name, StringComparison.OrdinalIgnoreCase))
				return i;
		}
		return 0;
	}

	// ---- wearing ----

	public static bool Wearable(Item item) => item.accessory || item.headSlot > 0 || item.bodySlot > 0 || item.legSlot > 0;

	/// <summary>Returns the localization key of the reason when the item could not be put on.</summary>
	public static string Wear(Item item)
	{
		Player player = Main.LocalPlayer;
		int slot = !item.accessory ? item.headSlot > 0 ? Head : item.bodySlot > 0 ? Body : Legs : 0;
		for (int i = FirstAccessory; item.accessory && i <= LastAccessory; i++) {
			if (!player.IsItemSlotUnlockedAndUsable(i))
				continue;
			// The game never lets two of the same accessory stack.
			if (player.armor[i].type == item.type)
				return "WornTwice";
			if (slot == 0 && player.armor[i].IsAir)
				slot = i;
		}
		if (item.accessory && slot == 0)
			return "NoFreeSlot";
		if (item.accessory && !ItemLoader.CanEquipAccessory(player, item, slot, false))
			return "NotAllowed";
		player.armor[slot] = item;
		return null;
	}

	/// <summary>Empties the armor and accessory slots. Vanity and dyes stay.</summary>
	public static void Undress()
	{
		for (int i = Head; i <= LastAccessory; i++)
			Main.LocalPlayer.armor[i] = new Item();
	}

	public static string Describe()
		=> string.Join(", ", Main.LocalPlayer.armor.Take(LastAccessory + 1).Where(item => !item.IsAir).Select(item => NameOf(item.type).Split('/')[^1]));

	// ---- built-in sets ----

	private readonly record struct Loadout(string Worn, string Weapon, string Spare);

	// Names without a slash are from CalamityMod. Weapon and spare may bring their own ammo or accessory.
	private static readonly Dictionary<string, Loadout> Loadouts = new(StringComparer.OrdinalIgnoreCase) {
		["eol-ranged"] = new(
			"HydrothermicHeadRanged HydrothermicArmor HydrothermicSubligar DeadshotBrooch SandSharkToothNecklace AngelTreads Terraria/ReconScope Terraria/BetsyWings",
			"NullificationPistol",
			"Terraria/DD2BetsyBow Terraria/VenomArrow"),
		["eol-magic"] = new(
			"HydrothermicHeadMagic HydrothermicArmor HydrothermicSubligar SigilofCalamitas SandSharkToothNecklace AngelTreads Terraria/BetsyWings",
			"Hematemesis",
			"PlagueStaff"),
		["dog-ranged"] = new(
			"BloodflareHeadRanged BloodflareBodyArmor BloodflareCuisses QuiverofNihility ReaperToothNecklace ElysianWings Terraria/ReconScope",
			"Monsoon Terraria/WoodenArrow",
			"PristineFury"),
		["dog-magic"] = new(
			"BloodflareHeadMagic BloodflareBodyArmor BloodflareCuisses SigilofCalamitas ReaperToothNecklace ElysianWings",
			"PhantasmalFury",
			"ShadowboltStaff"),
		["scal-ranged"] = new(
			"AuricTeslaHeadRanged AuricTeslaBodyArmor AuricTeslaCuisses QuiverofNihility ReaperToothNecklace SeraphTracers",
			"AcesHigh",
			"Svantechnical"),
		["scal-magic"] = new(
			"AuricTeslaHeadMagic AuricTeslaBodyArmor AuricTeslaCuisses SigilofCalamitas EtherealTalisman SeraphTracers",
			"VoidVortex TheAmalgam",
			"PrimordialAncient"),
		["vanilla"] = new(
			"Terraria/SolarFlareHelmet Terraria/SolarFlareBreastplate Terraria/SolarFlareLeggings Terraria/WingsSolar Terraria/FireGauntlet Terraria/CelestialShell Terraria/AnkhShield Terraria/WarriorEmblem",
			"Terraria/Zenith",
			"Terraria/Phantasm Terraria/MoonlordArrow"),
	};

	public static IEnumerable<string> LoadoutNames => Loadouts.Keys;

	/// <summary>Full item names of a built-in set, or null when there is no such set.</summary>
	public static string[] LoadoutItems(string name, bool spare)
		=> !Loadouts.TryGetValue(name, out Loadout set) ? null : $"{set.Worn} {(spare ? set.Spare : set.Weapon)}".Split(' ')
			.Select(item => item.Contains('/') ? item : "CalamityMod/" + item).ToArray();

	// ---- the character's own things ----

	private sealed class Snapshot
	{
		private readonly Player player;
		private readonly List<(Item[] live, Item[] kept)> items = new();
		private readonly List<(bool[] live, bool[] kept)> hidden = new();
		private readonly Item mouse, trash;
		private readonly int loadout, selected, mana;

		public Snapshot(Player player)
		{
			this.player = player;
			(mouse, trash) = (Main.mouseItem, player.trashItem);
			(loadout, selected, mana) = (player.CurrentLoadoutIndex, player.selectedItem, player.statMana);
			Keep(player.inventory);
			Keep(player.armor);
			Keep(player.dye);
			Keep(player.miscEquips);
			Keep(player.miscDyes);
			hidden.Add((player.hideVisibleAccessory, (bool[])player.hideVisibleAccessory.Clone()));
			foreach (EquipmentLoadout other in player.Loadouts) {
				Keep(other.Armor);
				Keep(other.Dye);
				hidden.Add((other.Hide, (bool[])other.Hide.Clone()));
			}
			// An item held by the cursor would be used instead of the weapon. Slot 58 mirrors it.
			Main.mouseItem = new Item();
			player.inventory[58] = new Item();
			player.trashItem = trash.Clone();
		}

		private void Keep(Item[] live)
		{
			items.Add((live, (Item[])live.Clone()));
			for (int i = 0; i < live.Length; i++)
				live[i] = live[i].Clone();
		}

		public void Restore()
		{
			foreach ((Item[] live, Item[] kept) in items)
				kept.CopyTo(live, 0);
			foreach ((bool[] live, bool[] kept) in hidden)
				kept.CopyTo(live, 0);
			(Main.mouseItem, player.trashItem) = (mouse, trash);
			(player.CurrentLoadoutIndex, player.selectedItem, player.statMana) = (loadout, selected, mana);
			Swing.LetGo(player);
		}
	}
}
