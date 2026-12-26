// Stand-ins for the few game members SectionSpread and the copied game methods use. They have the names of the real
// ones, so SectionSpread.cs compiles against them unchanged. RealGameTests compares their shape with the installed game.
using System;
using System.Reflection;
using SectionTests;

namespace SectionTests
{
    static class FakeGame
    {
        /// <summary>Goes up when tiles change without being framed.</summary>
        public static int TileVersion;

        /// <summary>The version every tile was last framed with; 0 is never.</summary>
        public static int[,] FramedVersion;

        public static bool EchoShown;
        public static Terraria.ModLoader.Mod NoxusBoss;
        public static Action<int, int> OnReframe;

        // The game's own code, see RealGameTests.
        public static SectionBounds GetSectionBounds;
        public static FourNumbers SectionTileFrame, SectionTileFrameWithCheck;
        public static Func<int, int> GetSectionX, GetSectionY;

        public static void Enter(int width, int height)
        {
            TileVersion = 1;
            FramedVersion = new int[width, height];
            EchoShown = false;
            NoxusBoss = null;
            OnReframe = null;
            (Terraria.Main.maxTilesX, Terraria.Main.maxTilesY) = (width, height);
            (Terraria.Main.screenWidth, Terraria.Main.screenHeight) = (1280, 720);
            (Terraria.Main.offScreenRange, Terraria.Main.drawToScreen) = (192, false);
            (Terraria.Main.mapTime, Terraria.Main.mapTimeMax) = (0, 30);
            (Terraria.Main.gameMenu, Terraria.Main.netMode) = (false, 0);
            Terraria.WorldGen.gen = Terraria.WorldGen.generatingWorld = Terraria.WorldGen.IsGeneratingHardMode = false;
            Terraria.WorldGen.noMapUpdate = false;
            NewSections();
        }

        public static void NewSections()
        {
            Terraria.Main.sectionManager = new((Terraria.Main.maxTilesX - 1) / 200 + 1, (Terraria.Main.maxTilesY - 1) / 150 + 1);
            Terraria.Main.sectionManager.SetAllSectionsLoaded();
        }

        public static void Reframe(int x, int y, bool resetFrame)
        {
            Check.True(resetFrame, "frames are reset");
            Check.True(Terraria.WorldGen.noMapUpdate, "the map is left alone");
            OnReframe?.Invoke(x, y);
            FramedVersion[x, y] = TileVersion;
        }

        /// <summary>Runs whenever a section is marked. The numbers are written out here on purpose.</summary>
        public static void CheckAllFramed(int sectionX, int sectionY)
        {
            int lastX = Math.Min(sectionX * 200 + 200, FramedVersion.GetLength(0) - 2);
            int lastY = Math.Min(sectionY * 150 + 150, FramedVersion.GetLength(1) - 2);
            for (int x = Math.Max(sectionX * 200 - 1, 0); x <= lastX; x++)
            {
                for (int y = Math.Max(sectionY * 150 - 1, 0); y <= lastY; y++)
                {
                    if (FramedVersion[x, y] != TileVersion)
                        throw new InvalidOperationException($"section {sectionX},{sectionY} was marked, but tile {x},{y} is not framed");
                }
            }
        }
    }

    delegate void FourNumbers(int startX, int startY, int endX, int endY);

    delegate void SectionBounds(int startX, int startY, int endX, int endY, out int tileStartX, out int tileEndX, out int tileStartY, out int tileEndY);
}

namespace Microsoft.Xna.Framework
{
    public struct Vector2(float x, float y)
    {
        public float X = x, Y = y;
    }
}

namespace Terraria
{
    public static class Main
    {
        public static int maxTilesX, maxTilesY, screenWidth, screenHeight, offScreenRange, mapTime, mapTimeMax, netMode;
        public static bool gameMenu, drawToScreen;
        public static Microsoft.Xna.Framework.Vector2 screenPosition;
        public static WorldSections sectionManager;
        public static Tilemap tile;

        public static bool ShouldShowInvisibleWalls() => FakeGame.EchoShown;
    }

    public static class WorldGen
    {
        public static volatile bool gen;
        public static bool generatingWorld, IsGeneratingHardMode, noMapUpdate;

        public static void Reframe(int x, int y, bool resetFrame) => FakeGame.Reframe(x, y, resetFrame);

        public static void GetSectionBounds(int startX, int startY, int endX, int endY, out int tileStartX, out int tileEndX, out int tileStartY, out int tileEndY) =>
            FakeGame.GetSectionBounds(startX, startY, endX, endY, out tileStartX, out tileEndX, out tileStartY, out tileEndY);

        public static void SectionTileFrame(int startX, int startY, int endX, int endY) =>
            FakeGame.SectionTileFrame(startX, startY, endX, endY);

        public static void SectionTileFrameWithCheck(int startX, int startY, int endX, int endY) =>
            FakeGame.SectionTileFrameWithCheck(startX, startY, endX, endY);

        public static void RefreshSections(int startX, int startY, int endX, int endY) => throw new NotSupportedException();
    }

    public static class Netplay
    {
        public static int GetSectionX(int x) => FakeGame.GetSectionX(x);

        public static int GetSectionY(int y) => FakeGame.GetSectionY(y);
    }

    public static class TimeLogger
    {
        public static void DetailedDrawReset()
        {
        }

        public static void DetailedDrawTime(int detailedDrawType)
        {
        }
    }

    public class WorldSections(int numSectionsX, int numSectionsY)
    {
        readonly bool[,] _loaded = new bool[numSectionsX, numSectionsY], _framed = new bool[numSectionsX, numSectionsY];
        int _left;

        public bool AnyUnfinishedSections => _left > 0;

        public bool AnyNeedRefresh => false;

        public bool SectionLoaded(int x, int y) => Exists(x, y) && _loaded[x, y];

        public bool SectionFramed(int x, int y) => Exists(x, y) && _framed[x, y];

        public void SetSectionFramed(int x, int y)
        {
            if (!SectionLoaded(x, y) || _framed[x, y])
                return;
            FakeGame.CheckAllFramed(x, y);
            _framed[x, y] = true;
            _left--;
        }

        public void SetAllSectionsLoaded()
        {
            // As in the game: what was loaded before has to be framed again.
            Array.Clear(_framed);
            for (int x = 0; x < numSectionsX; x++)
            {
                for (int y = 0; y < numSectionsY; y++)
                    _loaded[x, y] = true;
            }
            _left = _loaded.Length;
        }

        bool Exists(int x, int y) => x >= 0 && y >= 0 && x < numSectionsX && y < numSectionsY;
    }

    public struct Tilemap
    {
        public Tile this[int x, int y]
        {
            get => default;
            internal set => throw new NotSupportedException("no tile is ever missing");
        }
    }

#pragma warning disable CS0660, CS0661 // Equals and GetHashCode: never compared any other way.
    public struct Tile
    {
        public static bool operator ==(Tile tile, ArgumentException missing) => false;

        public static bool operator !=(Tile tile, ArgumentException missing) => true;
    }
#pragma warning restore
}

namespace Terraria.ID
{
    public static class NetmodeID
    {
        public const int SinglePlayer = 0;
    }
}

namespace Terraria.ModLoader
{
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class NoJITAttribute : Attribute;

    public class Mod
    {
        public Assembly Code { get; init; }
    }

    public static class ModLoader
    {
        public static bool TryGetMod(string name, out Mod result)
        {
            result = name == "NoxusBoss" ? FakeGame.NoxusBoss : null;
            return result != null;
        }
    }
}
