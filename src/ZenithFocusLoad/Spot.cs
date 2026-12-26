using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.Core;

namespace ZenithFocusLoad;

/// <summary>
/// Moves the scene to the place a boss belongs to, because many bosses follow other rules elsewhere. The place is looked for in the
/// world by its tiles or walls. Underground a room is cleared for the fight, as players do; the tiles come back when the scene ends.
/// </summary>
internal static class Spot
{
	private const int Room = 60, RoomHalfHeight = 24;
	private const int WindowX = 100, WindowY = 50;
	private const int BeachWidth = 380;

	private readonly record struct Cell(int X, int Y, TileTypeData Type, WallTypeData Wall, TileWallWireStateData State, LiquidData Liquid);

	/// <summary>
	/// Where to look. Tiles count, walls too. Flood fills the cleared room with water, Wall stands behind the whole room,
	/// Rim lines it with the tile, for places that are known by how many of it are near.
	/// </summary>
	private readonly record struct Search(string Tiles, bool Deep, bool Edge = false, bool Flood = false, int Wall = -1, bool Rim = false, bool Hell = false, int Least = 150);

	private static readonly Dictionary<string, Search> Searches = new(StringComparer.OrdinalIgnoreCase) {
		["sulphur"] = new("CalamityMod/SulphurousSand CalamityMod/SulphurousSandstone", false, Edge: true),
		["snow"] = new("SnowBlock IceBlock", false),
		["desert"] = new("Sand HardenedSand Sandstone", false),
		["jungle"] = new("JungleGrass Mud", false),
		["evil"] = new("CorruptGrass Ebonstone CrimsonGrass Crimstone Ebonsand Crimsand", false),
		["jungle-deep"] = new("JungleGrass Mud", true),
		["mushroom"] = new("MushroomGrass", true, Rim: true, Least: 20),
		["dungeon"] = new("BlueDungeonBrick GreenDungeonBrick PinkDungeonBrick", true, Wall: WallID.BlueDungeonUnsafe),
		["temple"] = new("LihzahrdBrick", true, Wall: WallID.LihzahrdBrickUnsafe),
		["abyss4"] = new("CalamityMod/Voidstone", true, Edge: true, Flood: true),
		["crags"] = new("CalamityMod/BrimstoneSlag CalamityMod/ScorchedRemains", true, Hell: true),
	};

	private static readonly List<Cell> cleared = new();
	private static Vector2 origin;

	public static string Name { get; private set; }

	public static IEnumerable<string> Names => Searches.Keys.Concat(new[] { "ocean", "hell", "profaned", "sky", "campfire", "npc:<mod/name>", "room:<name>" });

	/// <summary>The point the player flies around.</summary>
	public static Vector2 Origin => Name == null ? Session.Home : origin;

	/// <summary>Returns false when this world has no such place.</summary>
	public static bool Go(string name)
	{
		Reset();
		Point? found = name.ToLowerInvariant() switch {
			"ocean" => Ocean(),
			"hell" => new Point(Main.maxTilesX / 2, Main.UnderworldLayer + 90),
			"sky" => new Point(Main.maxTilesX / 2, 120),
			"profaned" => Profaned(),
			"campfire" => Campfire(),
			_ when name.StartsWith("room:", StringComparison.OrdinalIgnoreCase) => BossRoom(name[5..]),
			_ when name.StartsWith("npc:", StringComparison.OrdinalIgnoreCase) => Present(name[4..]),
			_ => Searches.TryGetValue(name, out Search search) ? search.Deep ? Deep(search) : Surface(search) : null,
		};
		if (found is not Point tile)
			return false;
		Name = name.ToLowerInvariant();
		origin = tile.ToWorldCoordinates();
		Flight.Rewind();
		Flight.Place(Main.LocalPlayer, origin - new Vector2(0f, Flight.Rise), Vector2.Zero);
		return true;
	}

	/// <summary>
	/// Puts the player there outside of a scene, so that the next scene begins and ends there. For the arrival in the Lost Colosseum:
	/// who stays beside its portal is sent back after a moment.
	/// </summary>
	public static bool Move(string name)
	{
		if ((name.ToLowerInvariant() == "campfire" ? Campfire() : BossRoom(name)) is not Point tile)
			return false;
		Flight.Place(Main.LocalPlayer, tile.ToWorldCoordinates() - new Vector2(0f, 48f), Vector2.Zero);
		return true;
	}

	public static void Reset()
	{
		Name = null;
		foreach (Cell cell in cleared) {
			Tile tile = Main.tile[cell.X, cell.Y];
			(tile.Get<TileTypeData>(), tile.Get<WallTypeData>(), tile.Get<TileWallWireStateData>(), tile.Get<LiquidData>()) = (cell.Type, cell.Wall, cell.State, cell.Liquid);
		}
		cleared.Clear();
	}

	/// <summary>For when the world is already gone.</summary>
	public static void Forget()
	{
		Name = null;
		cleared.Clear();
	}

	/// <summary>What the game and the mods say about the place, which decides the rules of the boss.</summary>
	public static string Describe()
	{
		Player player = Main.LocalPlayer;
		var zones = typeof(Player).GetProperties(BindingFlags.Instance | BindingFlags.Public)
			.Where(p => p.Name.StartsWith("Zone", StringComparison.Ordinal) && p.PropertyType == typeof(bool) && p.GetIndexParameters().Length == 0 && (bool)p.GetValue(player))
			.Select(p => p.Name[4..])
			.Concat(ModContent.GetContent<ModBiome>().Where(player.InModBiome).Select(biome => biome.FullName));
		Point at = player.Center.ToTileCoordinates();
		return StlCommand.Text("StatusSpot", string.Join(" ", new[] { Subworlds.Current, Name }.Where(part => part != null).DefaultIfEmpty("-")), at.X, at.Y, string.Join(", ", zones));
	}

	// ---- search ----

	private static HashSet<int> Types(string names) => names.Split(' ').Select(name
		=> !name.Contains('/') ? TileID.Search.GetId(name) : ModContent.TryFind(name, out ModTile tile) ? tile.Type : -1).Where(type => type >= 0).ToHashSet();

	/// <summary>The middle of the stretch with the most such tiles near the surface, at the first ground or liquid under the open sky.</summary>
	private static Point? Surface(Search search)
	{
		HashSet<int> types = Types(search.Tiles);
		int top = (int)(Main.worldSurface * 0.4), bottom = (int)Main.worldSurface + 20, from = search.Edge ? 50 : BeachWidth + 50;
		var column = new int[Main.maxTilesX];
		for (int x = from; x < Main.maxTilesX - from; x += 2) {
			for (int y = top; y < bottom; y += 2) {
				if (Main.tile[x, y].HasTile && types.Contains(Main.tile[x, y].TileType))
					column[x]++;
			}
		}
		(int best, int middle) = (0, 0);
		for (int x = from; x < Main.maxTilesX - from - WindowX * 2; x += 10) {
			int sum = column.AsSpan(x, WindowX * 2).ToArray().Sum();
			if (sum > best)
				(best, middle) = (sum, x + WindowX);
		}
		return best < search.Least ? null : new Point(middle, Ground(middle));
	}

	/// <summary>Looks upwards for 40 free tiles in a row, so that caves and floating islands do not count.</summary>
	private static int Ground(int x)
	{
		for (int y = (int)Main.worldSurface, free = 0; y > 60; y--) {
			Tile tile = Main.tile[x, y];
			free = tile.LiquidAmount > 0 || tile.HasTile && Main.tileSolid[tile.TileType] ? 0 : free + 1;
			if (free == 40)
				return y + 39;
		}
		return (int)Main.worldSurface;
	}

	private static Point? Ocean()
	{
		// The other side may be the Sulphurous Sea.
		HashSet<int> sulphur = Types("CalamityMod/SulphurousSand CalamityMod/SulphurousSandstone");
		int left = 0, right = 0;
		for (int x = 50; x < BeachWidth; x += 3) {
			for (int y = (int)(Main.worldSurface * 0.4); y < Main.worldSurface; y += 3) {
				left += Is(x, y) ? 1 : 0;
				right += Is(Main.maxTilesX - x, y) ? 1 : 0;
			}
		}
		int at = left <= right ? 180 : Main.maxTilesX - 180;
		return new Point(at, Ground(at));

		bool Is(int x, int y) => Main.tile[x, y].HasTile && sulphur.Contains(Main.tile[x, y].TileType);
	}

	/// <summary>The arena that Infernum builds in the underworld when the world is made.</summary>
	private static Point? Profaned()
	{
		return StaticValue("InfernumMode", "WorldSaveSystem", "ProvidenceArena") is Rectangle { Width: > 0 } area ? area.Center : null;
	}

	private static Point? Campfire() => Subworlds.Current?.EndsWith("/LostColosseum") != true ? null : StaticValue("InfernumMode", "LostColosseum", "CampfirePosition") as Point?;

	private static object StaticValue(string mod, string type, string property)
		=> ModLoader.TryGetMod(mod, out Mod found) ? AssemblyManager.GetLoadableTypes(found.Code).FirstOrDefault(t => t.Name == type)
			?.GetProperty(property, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(null) : null;

	/// <summary>
	/// The middle of a boss room in the dungeon subworld of CalamityOverhaul. Each kind of room has a class NameWatcher with a list
	/// of the rooms in this world and a class Name or NameRoom with their size.
	/// </summary>
	private static Point? BossRoom(string name)
	{
		const BindingFlags any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
		if (!ModLoader.TryGetMod("CalamityOverhaul", out Mod mod))
			return null;
		Type[] types = AssemblyManager.GetLoadableTypes(mod.Code);
		var rooms = types.FirstOrDefault(t => t.Name == name + "Watcher")?.GetFields(any)
			.Where(field => field.IsStatic && typeof(System.Collections.IList).IsAssignableFrom(field.FieldType))
			.Select(field => field.GetValue(null) as System.Collections.IList).FirstOrDefault(list => list is { Count: > 0 });
		if (rooms?[0].GetType().GetField("Origin", any)?.GetValue(rooms[0]) is not Point corner)
			return null;
		Type size = types.FirstOrDefault(t => t.Name == name + "Room") ?? types.FirstOrDefault(t => t.Name == name);
		int Half(string side) => size?.GetField(side, any)?.GetValue(null) is int length ? length / 2 : 20;
		return new Point(corner.X + Half("Width"), corner.Y + Half("Height") + (int)(Flight.Rise / 16f));
	}

	/// <summary>Where such an NPC is now: some boss rooms are marked by a sleeping form of the boss.</summary>
	private static Point? Present(string name)
	{
		int type = BossRun.Find(name);
		NPC npc = type == 0 ? null : Main.npc.Take(Main.maxNPCs).FirstOrDefault(n => n.active && n.type == type);
		// The path of the player goes around a point above the origin.
		return npc == null ? null : (npc.Center + new Vector2(0f, Flight.Rise - 100f)).ToTileCoordinates();
	}

	private static Point? Deep(Search search)
	{
		HashSet<int> types = Types(search.Tiles);
		int top = search.Hell ? Main.UnderworldLayer : (int)Main.worldSurface + 60, bottom = search.Hell ? Main.maxTilesY - 40 : Main.UnderworldLayer - 40;
		int from = search.Edge ? 60 : BeachWidth;
		(int best, Point middle) = (0, default);
		for (int x = from; x < Main.maxTilesX - from - WindowX; x += 20) {
			for (int y = top; y < bottom - WindowY; y += 15) {
				int score = 0;
				for (int i = x; i < x + WindowX; i += 3) {
					for (int j = y; j < y + WindowY; j += 3) {
						Tile tile = Main.tile[i, j];
						if (tile.HasTile && types.Contains(tile.TileType) || search.Wall >= 0 && tile.WallType == search.Wall)
							score++;
					}
				}
				if (score > best)
					(best, middle) = (score, new Point(x + WindowX / 2, y + WindowY / 2));
			}
		}
		if (best < search.Least)
			return null;
		Clear(middle, search, types.First());
		// The path of the player goes around a point above the origin.
		return new Point(middle.X, middle.Y + (int)(Flight.Rise / 16f));
	}

	/// <summary>Ordinary blocks only: chests, altars and the like stay. Walls stay too, some places are known by them.</summary>
	private static void Clear(Point middle, Search search, int rimTile)
	{
		for (int x = middle.X - Room; x <= middle.X + Room; x++) {
			for (int y = middle.Y - RoomHalfHeight; y <= middle.Y + RoomHalfHeight; y++) {
				if (!WorldGen.InWorld(x, y, 20))
					continue;
				Tile tile = Main.tile[x, y];
				bool block = tile.HasTile && Main.tileSolid[tile.TileType] && !Main.tileFrameImportant[tile.TileType];
				if (tile.HasTile && !block)
					continue;
				cleared.Add(new Cell(x, y, tile.Get<TileTypeData>(), tile.Get<WallTypeData>(), tile.Get<TileWallWireStateData>(), tile.Get<LiquidData>()));
				tile.HasTile = false;
				if (search.Wall >= 0 && tile.WallType == WallID.None)
					tile.WallType = (ushort)search.Wall;
				if (search.Flood) {
					tile.LiquidType = LiquidID.Water;
					tile.LiquidAmount = byte.MaxValue;
				}
				if (search.Rim && (Math.Abs(x - middle.X) == Room || Math.Abs(y - middle.Y) == RoomHalfHeight)) {
					tile.ResetToType((ushort)rimTile);
					// A full block with neighbors on all sides.
					(tile.TileFrameX, tile.TileFrameY) = (18, 18);
				}
			}
		}
	}
}
