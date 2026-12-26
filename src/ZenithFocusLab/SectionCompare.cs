using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Terraria;
using Terraria.ModLoader;
using Terraria.Utilities;

namespace ZenithFocusLab;

/// <summary>
/// Frames the same sections with the game's own method and with ZenithFocus's small steps, from the same tiles and the
/// same random numbers, and compares every byte of tile data. Only for throwaway worlds: framing can break tiles.
/// </summary>
internal static class SectionCompare
{
	// Framing a tile can reach its neighbours, and breaking one can reach a whole tree or a piece of furniture.
	private const int Margin = 30;

	private static readonly FieldInfo GenRand = typeof(WorldGen).GetField("_genRand", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

	public static string Run(int sections)
	{
		if (!ModLoader.TryGetMod("ZenithFocus", out Mod zenithFocus))
			return "ZenithFocus is not loaded";
		Type spread = zenithFocus.Code.GetType("ZenithFocus.Sections.SectionSpread");
		const BindingFlags Own = BindingFlags.Static | BindingFlags.NonPublic;
		var frameColumns = spread.GetMethod("FrameColumns", Own).CreateDelegate<Action<int, int, int, int>>();
		var columnsOf = spread.GetMethod("ColumnsOf", Own).CreateDelegate<Func<int, int>>();

		// Fixed, so that every mod list compares the same sections. The corners and edges have their own rules.
		var pick = new Random(20261224);
		int lastX = (Main.maxTilesX - 1) / Main.sectionWidth, lastY = (Main.maxTilesY - 1) / Main.sectionHeight;
		var chosen = new List<(int X, int Y)> { (0, 0), (lastX, 0), (0, lastY), (lastX, lastY), (lastX / 2, 0), (lastX / 2, lastY), (0, lastY / 2), (lastX, lastY / 2) };
		while (chosen.Count < sections)
			chosen.Add((pick.Next(lastX + 1), pick.Next(lastY + 1)));

		UnifiedRandom rand = Main.rand;
		long compared = 0, changed = 0, typesChanged = 0, ours = 0, again = 0, otherSeed = 0, queued = 0, queues = 0;
		string first = "";
		try {
			for (int i = 0; i < sections; i++) {
				(int x, int y) = chosen[i];
				var area = new Region(x, y);
				area.LikeAfterLoading();
				byte[] start = area.Read();

				(byte[] Tiles, int[] Queue) Frame(int seed, Action frame)
				{
					area.Write(start);
					// Framing also queues water that may have to flow. A full queue takes no more, so each run needs an empty one.
					Liquid.numLiquid = LiquidBuffer.numLiquidBuffer = 0;
					Seed(seed);
					frame();
					return (area.Read(), Queue());
				}
				void Game() => WorldGen.SectionTileFrame(x, y, x, y);
				void Steps()
				{
					int columns = columnsOf(x);
					for (int done = 0; done < columns;) {
						int count = Math.Min(pick.Next(1, 25), columns - done);
						frameColumns(x, y, done, count);
						done += count;
					}
				}

				// Each goes first in half of the sections, in case one run leaves something behind for the next.
				var early = i % 2 == 0 ? default : Frame(1, Steps);
				var game = Frame(1, Game);
				var steps = i % 2 == 0 ? Frame(1, Steps) : early;
				long wrong = Differences(game.Tiles, steps.Tiles);
				ours += wrong;
				if (wrong > 0 && first == "")
					first = $"; first in section ({x},{y}), {area.Describe(game.Tiles, steps.Tiles)}";
				if (!game.Queue.AsSpan().SequenceEqual(steps.Queue))
					queues++;
				again += Differences(game.Tiles, Frame(1, Game).Tiles);
				// Has to differ, or this comparison could not see a difference at all.
				otherSeed += Differences(game.Tiles, Frame(2, Game).Tiles);

				compared += area.Tiles;
				changed += Differences(start, game.Tiles);
				typesChanged += area.TypeChanges(start, game.Tiles);
				queued += game.Queue.Length / 2;
				area.Write(game.Tiles);
			}
		}
		finally {
			Main.rand = rand;
		}
		return $"{sections} sections, {compared} tiles; framing changed {changed} of them, broke or turned {typesChanged} and queued {queued} for water. "
			+ $"Different from the game: small steps {ours} tiles and {queues} water queues, the game a second time {again}, another random seed {otherSeed}{first}";
	}

	/// <summary>Where water will be checked, in order.</summary>
	private static int[] Queue()
	{
		var queue = new List<int>();
		for (int i = 0; i < Liquid.numLiquid; i++)
			queue.AddRange([Main.liquid[i].x, Main.liquid[i].y]);
		for (int i = 0; i < LiquidBuffer.numLiquidBuffer; i++)
			queue.AddRange([Main.liquidBuffer[i].x, Main.liquidBuffer[i].y]);
		return [.. queue];
	}

	private static void Seed(int seed)
	{
		_ = WorldGen.genRand;
		GenRand.SetValue(null, new UnifiedRandom(seed));
		Main.rand = new UnifiedRandom(seed);
	}

	private static long Differences(byte[] a, byte[] b)
	{
		long different = 0;
		for (int i = 0; i < a.Length; i += Region.TileSize) {
			if (!a.AsSpan(i, Region.TileSize).SequenceEqual(b.AsSpan(i, Region.TileSize)))
				different++;
		}
		return different;
	}

	/// <summary>All data of the tiles in and around one section.</summary>
	private readonly struct Region
	{
		private static readonly int TypeSize = Marshal.SizeOf<TileTypeData>(), WallSize = Marshal.SizeOf<WallTypeData>(), LiquidSize = Marshal.SizeOf<LiquidData>(),
			StateSize = Marshal.SizeOf<TileWallWireStateData>(), LightSize = Marshal.SizeOf<TileWallBrightnessInvisibilityData>();

		public static readonly int TileSize = TypeSize + WallSize + LiquidSize + StateSize + LightSize;

		private readonly int left, top, right, bottom;

		public Region(int sectionX, int sectionY)
		{
			left = Math.Max(sectionX * Main.sectionWidth - Margin, 0);
			top = Math.Max(sectionY * Main.sectionHeight - Margin, 0);
			right = Math.Min((sectionX + 1) * Main.sectionWidth + Margin, Main.maxTilesX - 1);
			bottom = Math.Min((sectionY + 1) * Main.sectionHeight + Margin, Main.maxTilesY - 1);
		}

		public int Tiles => (right - left + 1) * (bottom - top + 1);

		/// <summary>A world file has no frames for walls and for tiles that can work them out themselves.</summary>
		public void LikeAfterLoading()
		{
			for (int x = left; x <= right; x++) {
				for (int y = top; y <= bottom; y++) {
					Tile tile = Main.tile[x, y];
					if (tile.HasTile && !Main.tileFrameImportant[tile.TileType])
						tile.TileFrameX = tile.TileFrameY = -1;
					tile.WallFrameX = tile.WallFrameY = 0;
				}
			}
		}

		public byte[] Read()
		{
			var data = new byte[Tiles * TileSize];
			Span<byte> rest = data;
			for (int x = left; x <= right; x++) {
				for (int y = top; y <= bottom; y++) {
					Tile tile = Main.tile[x, y];
					MemoryMarshal.Write(rest, in tile.Get<TileTypeData>());
					rest = rest[TypeSize..];
					MemoryMarshal.Write(rest, in tile.Get<WallTypeData>());
					rest = rest[WallSize..];
					MemoryMarshal.Write(rest, in tile.Get<LiquidData>());
					rest = rest[LiquidSize..];
					MemoryMarshal.Write(rest, in tile.Get<TileWallWireStateData>());
					rest = rest[StateSize..];
					MemoryMarshal.Write(rest, in tile.Get<TileWallBrightnessInvisibilityData>());
					rest = rest[LightSize..];
				}
			}
			return data;
		}

		public void Write(byte[] data)
		{
			ReadOnlySpan<byte> rest = data;
			for (int x = left; x <= right; x++) {
				for (int y = top; y <= bottom; y++) {
					Tile tile = Main.tile[x, y];
					tile.Get<TileTypeData>() = MemoryMarshal.Read<TileTypeData>(rest);
					rest = rest[TypeSize..];
					tile.Get<WallTypeData>() = MemoryMarshal.Read<WallTypeData>(rest);
					rest = rest[WallSize..];
					tile.Get<LiquidData>() = MemoryMarshal.Read<LiquidData>(rest);
					rest = rest[LiquidSize..];
					tile.Get<TileWallWireStateData>() = MemoryMarshal.Read<TileWallWireStateData>(rest);
					rest = rest[StateSize..];
					tile.Get<TileWallBrightnessInvisibilityData>() = MemoryMarshal.Read<TileWallBrightnessInvisibilityData>(rest);
					rest = rest[LightSize..];
				}
			}
		}

		public long TypeChanges(byte[] a, byte[] b)
		{
			long different = 0;
			for (int i = 0; i < a.Length; i += TileSize) {
				if (!a.AsSpan(i, TypeSize).SequenceEqual(b.AsSpan(i, TypeSize)))
					different++;
			}
			return different;
		}

		public string Describe(byte[] a, byte[] b)
		{
			for (int i = 0; i < a.Length; i += TileSize) {
				if (!a.AsSpan(i, TileSize).SequenceEqual(b.AsSpan(i, TileSize))) {
					int index = i / TileSize, height = bottom - top + 1;
					return $"tile ({left + index / height},{top + index % height}): {Convert.ToHexString(a, i, TileSize)} / {Convert.ToHexString(b, i, TileSize)}";
				}
			}
			return "";
		}
	}
}

/// <summary>Whether an update sees the same screen as the drawing after it. The section spreading relies on that.</summary>
public sealed class ViewCheck : ModSystem
{
	internal static bool On;

	private static int s_width, s_height, s_updates, s_draws, s_other;
	private static string s_first = "";

	public override void PostUpdateEverything()
	{
		if (On)
			(s_width, s_height, s_updates) = (Main.screenWidth, Main.screenHeight, s_updates + 1);
	}

	public override void Load() => On_Main.DrawBackground += (orig, self) => {
		if (On && s_updates > 0) {
			s_draws++;
			if (Main.screenWidth != s_width || Main.screenHeight != s_height) {
				s_other++;
				s_first = $", for example {s_width}x{s_height} and {Main.screenWidth}x{Main.screenHeight}";
			}
		}
		orig(self);
	};

	internal static string Take()
	{
		string text = $"zoom {Main.GameZoomTarget:0.00}, UI scale {Main.UIScale:0.00}: {s_updates} updates, {s_draws} draws, {s_other} draws with another screen size than the update before{s_first}";
		(s_updates, s_draws, s_other, s_first) = (0, 0, 0, "");
		return text;
	}
}
