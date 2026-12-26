using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;

namespace ZenithFocusLoad;

/// <summary>
/// Holds the use button for the player, so a real weapon runs through the game's own item code and every mod hook in it.
/// Also owns the mouse position during an update, because weapons and their projectiles aim at it.
/// </summary>
internal static class Swing
{
	/// <summary>Channelled weapons are let go once in this many updates, because some only fire on release.</summary>
	public const int DefaultHold = 300;

	/// <summary>A new character has 20 mana, less than one use of most late weapons.</summary>
	public const int ManaMax = 200;

	private const int WeaponSlot = 0, AmmoSlot = 54;
	private const int ReleaseGap = 10;
	private const int Window = 300;
	private const float ScreenMargin = 40f;

	private static readonly bool[] mine = new bool[Main.maxProjectiles];
	private static readonly byte[] uses = new byte[Window];

	private static int weapon, ammo, hold, clock;
	private static bool pressed, updating;
	private static Vector2 aim;
	private static (int x, int y, bool left) realMouse;

	public static bool On => weapon != 0;

	public static float UsesPerSecond
	{
		get {
			int sum = 0;
			foreach (byte n in uses)
				sum += n;
			return clock == 0 ? 0f : sum * 60f / Math.Min(clock, Window);
		}
	}

	// ---- control ----

	public static bool IsAmmo(Item item) => item.ammo > 0 && (item.useStyle == ItemUseStyleID.None || item.createTile >= TileID.Dirt);

	public static bool IsWeapon(Item item)
		=> item.damage > 0 && item.useStyle != ItemUseStyleID.None && item.createTile < TileID.Dirt && item.createWall < 0;

	/// <summary>An ammo type of 0 picks the plainest ammo the weapon takes. A hold of 0 never lets go.</summary>
	public static void Start(int weaponType, int ammoType, int holdUpdates)
	{
		Stop();
		weapon = weaponType;
		ammo = ammoType != 0 ? ammoType : PlainAmmo(ContentSamples.ItemsByType[weaponType].useAmmo);
		hold = holdUpdates;
		clock = 0;
		Array.Clear(uses);
	}

	public static void Stop()
	{
		if (!On)
			return;
		EndUpdate();
		weapon = ammo = 0;
		LetGo(Main.LocalPlayer);
	}

	public static void Reset()
	{
		Stop();
		Array.Clear(mine);
	}

	public static void LetGo(Player player)
	{
		player.itemAnimation = player.itemTime = player.reuseDelay = 0;
		player.channel = player.controlUseItem = false;
		player.releaseUseItem = true;
	}

	private static int PlainAmmo(int kind)
	{
		if (kind <= 0)
			return 0;
		// Most ammo groups are named after their first item.
		if (ContentSamples.ItemsByType.TryGetValue(kind, out Item first) && first.ammo == kind)
			return kind;
		foreach (Item item in ContentSamples.ItemsByType.Values) {
			if (item.ammo == kind)
				return item.type;
		}
		return 0;
	}

	// ---- one update ----

	public static void BeginUpdate(Player player)
	{
		if (!On)
			return;
		Supply(player.inventory, WeaponSlot, weapon);
		if (ammo != 0)
			Supply(player.inventory, AmmoSlot, ammo);

		Item item = player.inventory[WeaponSlot];
		if (item.channel)
			pressed = hold == 0 || clock % (hold + ReleaseGap) < hold;
		else
			// Without auto reuse the game wants to see the button up before the next press.
			pressed = item.autoReuse || player.itemAnimation == 0;
		uses[clock++ % Window] = 0;

		aim = FindAim(player);
		realMouse = (Main.mouseX, Main.mouseY, Main.mouseLeft);
		updating = true;
		PointMouse();
	}

	/// <summary>
	/// From SetControls, so hooks before the item code see the button, and again right before the item code:
	/// SetControls is skipped while the window has no focus, and hotbar keys can change the slot in between.
	/// </summary>
	public static void Press(Player player)
	{
		if (!On)
			return;
		player.selectedItem = WeaponSlot;
		player.selectItemOnNextUse = player.delayUseItem = false;
		player.controlUseItem = Main.mouseLeft = pressed;
		player.controlUseTile = player.controlThrow = player.mouseInterface = false;
		player.statMana = player.statManaMax2;
		PointMouse();
	}

	/// <summary>The game recalculates the mouse from the real one whenever it changes the zoom.</summary>
	public static void AfterZoom()
	{
		if (updating)
			PointMouse();
	}

	public static void EndUpdate()
	{
		if (!updating)
			return;
		updating = false;
		(Main.mouseX, Main.mouseY, Main.mouseLeft) = realMouse;
	}

	private static void Supply(Item[] inventory, int slot, int type)
	{
		if (inventory[slot].type != type || inventory[slot].stack <= 0)
			inventory[slot] = new Item(type);
		inventory[slot].stack = inventory[slot].maxStack;
	}

	public static void NoteUse(Item item, Player player)
	{
		if (On && clock > 0 && player.whoAmI == Main.myPlayer && item == player.inventory[WeaponSlot])
			uses[(clock - 1) % Window]++;
	}

	// ---- aim ----

	private static Vector2 FindAim(Player player)
	{
		Vector2 from = player.Center;
		NPC nearest = null;
		float best = float.MaxValue;
		for (int i = 0; i < Main.maxNPCs; i++) {
			NPC npc = Main.npc[i];
			if (!npc.CanBeChasedBy())
				continue;
			float distance = npc.DistanceSQ(from);
			if (distance < best)
				(nearest, best) = (npc, distance);
		}
		if (nearest != null)
			return nearest.Center;
		return from + (player.velocity.LengthSquared() > 1f ? Vector2.Normalize(player.velocity) : new Vector2(player.direction, 0f)) * 400f;
	}

	/// <summary>Writes the mouse so that Main.MouseWorld is the target, or the last visible point on the way to it: a real cursor cannot leave the screen.</summary>
	private static void PointMouse()
	{
		Vector2 from = Main.LocalPlayer.Center, way = aim - from;
		Vector2 half = new Vector2(Main.screenWidth, Main.screenHeight) / 2f;
		Vector2 middle = Main.screenPosition + half, reach = half / Main.GameViewMatrix.Zoom - new Vector2(ScreenMargin);
		float part = Math.Min(Part(from.X - middle.X, way.X, reach.X), Part(from.Y - middle.Y, way.Y, reach.Y));
		Vector2 at = from + way * part - Main.screenPosition;
		Main.mouseX = (int)at.X;
		Main.mouseY = (int)(Main.LocalPlayer.gravDir == -1f ? Main.screenHeight - at.Y : at.Y);

		// How much of the way stays inside. With the player off screen, as in a camera pan, there is nothing to clip.
		static float Part(float start, float way, float reach)
			=> Math.Abs(start) >= reach || Math.Abs(start + way) <= reach ? 1f : (reach - Math.Sign(way) * start) / Math.Abs(way);
	}

	// ---- projectiles ----

	/// <summary>Marks projectiles that come from the player, their items, buffs and minions, or from such a projectile.</summary>
	public static void Tag(Projectile projectile, IEntitySource source)
	{
		int i = projectile.identity;
		if ((uint)i < (uint)mine.Length)
			mine[i] = Session.Active && source switch {
				EntitySource_Parent { Entity: Player } => true,
				EntitySource_Parent { Entity: Projectile parent } => (uint)parent.whoAmI < (uint)mine.Length && mine[parent.whoAmI],
				EntitySource_Parent => false,
				_ => projectile.friendly && !projectile.hostile,
			};
	}

	public static bool FromPlayer(int slot) => mine[slot] && !Spawner.IsOwned(Main.projectile[slot]);

	public static string Describe()
	{
		Player player = Main.LocalPlayer;
		int load = 0, real = 0, minions = 0;
		for (int i = 0; i < mine.Length; i++) {
			Projectile projectile = Main.projectile[i];
			if (!projectile.active || projectile.owner != Main.myPlayer)
				continue;
			if (Spawner.IsOwned(projectile))
				load++;
			else if (mine[i]) {
				real++;
				if (projectile.minion || projectile.sentry)
					minions++;
			}
		}
		string used = On ? StlCommand.Text("StatusWeapon", Gear.NameOf(weapon), ammo == 0 ? "-" : Gear.NameOf(ammo), UsesPerSecond.ToString("0.0")) : StlCommand.Text("StatusNoWeapon");
		return used + "\n" + StlCommand.Text("StatusProjectiles", load, real, minions, player.slotsMinions.ToString("0.#"), player.maxMinions);
	}
}
