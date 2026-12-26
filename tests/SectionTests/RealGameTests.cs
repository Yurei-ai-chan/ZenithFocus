using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using ZenithFocus.Guard;
using ZenithFocus.Sections;
using Terraria;

namespace SectionTests;

/// <summary>
/// Compares the copied formulas with the installed tModLoader.dll. The game's own IL runs here, but on the stand-ins
/// of FakeGame.cs (see <see cref="RealGame.Copy"/>).
/// </summary>
static class RealGameTests
{
    delegate void DrawArea(object self, Vector2 position, Vector2 offset, out int firstTileX, out int lastTileX, out int firstTileY, out int lastTileY);

    /// <summary>tModLoader 1.4.4.9, build 2026.10.3.1. After a change here, compare the formulas again before updating.</summary>
    public static void The_methods_we_copy_are_unchanged()
    {
        var expected = new (string Type, string Method, string Fingerprint)[]
        {
            ("Terraria.WorldGen", "SectionTileFrame", "50538021A49CF31B34A6D35E84F9459D"),
            ("Terraria.WorldGen", "GetSectionBounds", "3D23B9634EFCFC0F7D30238914A15631"),
            ("Terraria.WorldGen", "SectionTileFrameWithCheck", "C9893232BB47C0CF7081BDA549B5B4A5"),
            ("Terraria.WorldGen", "Reframe", "329D879D86D481B3E5F653D3D082A66C"),
            ("Terraria.GameContent.Drawing.TileDrawing", "GetScreenDrawArea", "2A833B5BCFA0BEB85519DE01633207D6"),
            ("Terraria.GameContent.Drawing.TileDrawing", "EnsureWindGridSize", "F63BD39B5AB7C867C35046E12BE9FAA4"),
            ("Terraria.WorldSections", "SetSectionFramed", "E7F123A82164C46658391EC52130C3A3"),
        };
        string changed = string.Join("; ", expected
            .Select(method => (method, Found: IlFingerprint.Compute(RealGame.Method(method.Type, method.Method))))
            .Where(pair => pair.Found != pair.method.Fingerprint)
            .Select(pair => $"{pair.method.Method} is {pair.Found}"));
        Check.Equal("", changed, "changed methods");
    }

    public static void The_stand_ins_look_like_the_game()
    {
        var standIns = typeof(FakeGame).Assembly.GetTypes()
            .Where(type => type.IsPublic && type.Namespace is { } name && (name.StartsWith("Terraria") || name.StartsWith("Microsoft.Xna"))).ToList();
        Check.True(standIns.Count >= 10, "stand-ins found");
        // Mod.Code has a different setter; everything else is compared.
        Check.Equal("", string.Join("; ", standIns.Where(type => type != typeof(Terraria.ModLoader.Mod)).Select(RealGame.Differences).Where(text => text != "")), "differences");
        Check.True(RealGame.Type("Terraria.ModLoader.Mod").GetProperty("Code") != null, "Mod.Code");
    }

    public static void A_tile_is_never_missing()
    {
        var comparison = RealGame.Type("Terraria.Tile").GetMethod("op_Equality", [RealGame.Type("Terraria.Tile"), typeof(ArgumentException)]);
        // ldc.i4.0, ret
        Check.Equal("162A", Convert.ToHexString(comparison.GetMethodBody().GetILAsByteArray()), "tile == null");
    }

    public static void Visible_tiles_match_the_game()
    {
        UseGameCode();
        var drawArea = RealGame.Copy<DrawArea>("Terraria.GameContent.Drawing.TileDrawing", "GetScreenDrawArea");
        var random = new Random(1);
        FakeGame.Enter(8400, 2400);
        Main.sectionManager = new(0, 0);
        for (int i = 0; i < 200_000; i++)
        {
            (Main.screenWidth, Main.screenHeight) = random.Next(3) switch { 0 => (1280, 720), 1 => (2560, 1440), _ => (1920, 1200) };
            Main.offScreenRange = random.Next(3) switch { 0 => 0, 1 => 192, _ => 200 };
            // Half of the positions are exact pixels, where rounding decides; some lie beyond the edge of the world.
            float x = random.NextSingle() * 137_000 - 1000, y = random.NextSingle() * 40_000 - 1000;
            if (i % 2 == 0)
                (x, y) = (MathF.Round(x), MathF.Round(y));
            drawArea(null, new Vector2(x, y), new Vector2(Main.offScreenRange, Main.offScreenRange), out int firstX, out int lastX, out int firstY, out int lastY);
            Check.Equal(new Area(firstX, firstY, lastX, lastY),
                SectionPlanner.VisibleTiles(x, y, Main.screenWidth, Main.screenHeight, Main.offScreenRange, 8400, 2400), $"camera {x},{y}");
        }
    }

    public static void Sections_in_view_are_the_ones_the_game_frames()
    {
        UseGameCode();
        var framed = new HashSet<(int, int)>();
        FakeGame.SectionTileFrame = (startX, startY, _, _) => framed.Add((startX, startY));
        var random = new Random(2);
        FakeGame.Enter(8400, 2400);
        for (int i = 0; i < 20_000; i++)
        {
            int x = random.Next(4, 8397), y = random.Next(4, 2397);
            var view = new Area(x, y, Math.Min(x + random.Next(80, 400), 8396), Math.Min(y + random.Next(50, 300), 2396));
            framed.Clear();
            WorldGen.SectionTileFrameWithCheck(view.FirstX, view.FirstY, view.LastX, view.LastY);
            for (int sectionX = 0; sectionX < 42; sectionX++)
            {
                for (int sectionY = 0; sectionY < 16; sectionY++)
                    Check.Equal(framed.Contains((sectionX, sectionY)), SectionPlanner.UpdatesUntilVisible(view, sectionX, sectionY, 0, 0) == 0, $"{view}, section {sectionX},{sectionY}");
            }
        }
    }

    public static void Columns_are_framed_in_the_order_of_the_game()
    {
        UseGameCode();
        // Worlds that end on a section border, just after one, and in the middle of a section.
        foreach (var (width, height) in new[] { (800, 600), (801, 601), (802, 603), (950, 700) })
        {
            FakeGame.Enter(width, height);
            var all = new SectionPlanner(width, height).AllSections;
            for (int x = 0; x <= all.LastX; x++)
            {
                for (int y = 0; y <= all.LastY; y++)
                {
                    var game = Record(() => WorldGen.SectionTileFrame(x, y, x, y));
                    int columns = SectionSpread.ColumnsOf(x);
                    Check.True(game.SequenceEqual(Record(() => SectionSpread.FrameColumns(x, y, 0, columns))), $"{width}x{height}, section {x},{y} in one go");
                    Check.True(game.SequenceEqual(Record(() =>
                    {
                        for (int column = 0; column < columns; column++)
                            SectionSpread.FrameColumns(x, y, column, 1);
                    })), $"{width}x{height}, section {x},{y} column by column");
                }
            }
        }

        static List<(int, int)> Record(Action action)
        {
            var calls = new List<(int, int)>(31_000);
            FakeGame.OnReframe = (x, y) => calls.Add((x, y));
            action();
            return calls;
        }
    }

    public static void A_flight_together_with_the_game()
    {
        UseGameCode();
        var drawArea = RealGame.Copy<DrawArea>("Terraria.GameContent.Drawing.TileDrawing", "GetScreenDrawArea");
        var frame = FakeGame.SectionTileFrame;
        int byGame = 0;
        FakeGame.SectionTileFrame = (startX, startY, endX, endY) =>
        {
            byGame++;
            frame(startX, startY, endX, endY);
        };
        FakeGame.Enter(4200, 1200);
        SectionSpread.Reset();
        SectionSpread.SetActive(true);
        SectionSpread.Failed = e => throw new Exception("reported: " + e.Message, e);
        Main.screenPosition = new(300 * 16, 60 * 16);
        for (int update = 0; update < 2400; update++)
        {
            SectionSpread.Update();
            // Down to the bottom, then along it, with one jump.
            Main.screenPosition.X += 20;
            if (update < 700)
                Main.screenPosition.Y += 20;
            if (update == 1200)
                Main.screenPosition.X += 700 * 16;
            drawArea(null, Main.screenPosition, new Vector2(192, 192), out _, out _, out _, out _);
        }
        SectionSpread.Update();
        Check.Equal(byGame, SectionSpread.LeftToGame, "sections framed by the game");
        Check.True(byGame is >= 2 and <= 8, $"{byGame} sections framed by the game: the first view and the one after the jump");
        Check.True(SectionSpread.Finished > 50, $"{SectionSpread.Finished} finished ahead of time");
    }

    /// <summary>Lets the stand-ins of the methods below run the code of the installed game.</summary>
    static void UseGameCode()
    {
        FakeGame.GetSectionBounds = RealGame.Copy<SectionBounds>("Terraria.WorldGen", "GetSectionBounds");
        FakeGame.SectionTileFrame = RealGame.Copy<FourNumbers>("Terraria.WorldGen", "SectionTileFrame");
        FakeGame.SectionTileFrameWithCheck = RealGame.Copy<FourNumbers>("Terraria.WorldGen", "SectionTileFrameWithCheck");
        FakeGame.GetSectionX = RealGame.Copy<Func<int, int>>("Terraria.Netplay", "GetSectionX");
        FakeGame.GetSectionY = RealGame.Copy<Func<int, int>>("Terraria.Netplay", "GetSectionY");
    }
}
