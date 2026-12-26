using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace ZenithFocus.Sections;

/// <summary>
/// The game frames a section of 200 x 150 tiles in one go when it first comes into view. This does the same work in
/// small steps before that. Nothing is hooked: a section that is not ready in time is still framed by the game.
/// </summary>
// NoJIT: see NullProbe.
[NoJIT]
internal static class SectionSpread
{
    public const string Id = "section-spread";

    static volatile bool _active;

    static SectionPlanner _planner;
    static WorldSections _sections;
    static int _worldWidth, _worldHeight;
    static bool _echoShown;
    static long _lastUpdate;
    static Func<bool> _tilesDisabled;

    /// <summary>Called when an update threw. The exception must not travel on: the game did not ask for this work yet.</summary>
    public static Action<Exception> Failed;

    // ---- Since entering the world, or since switched on in it ----

    public static int Finished => _planner?.Finished ?? 0;

    public static int LeftToGame => _planner?.LeftToGame ?? 0;

    public static double TotalMs { get; private set; }

    public static double LongestMs { get; private set; }

    /// <summary>NoxusBoss is loaded, but not in a version that tells when it disables tiles. Nothing is done then.</summary>
    public static bool BlockedByNoxusBoss { get; private set; }

    public static void SetActive(bool active) => _active = active;

    /// <summary>Call at the end of every update.</summary>
    public static void Update()
    {
        if (!_active)
        {
            // Starts over when switched on again, but the counters stay readable until then.
            _sections = null;
            return;
        }
        try
        {
            Run();
        }
        catch (Exception e)
        {
            _active = false;
            _sections = null;
            Failed?.Invoke(e);
        }
    }

    /// <summary>For unloading. Keeping the delegate would keep the other mod in memory.</summary>
    public static void Reset()
    {
        _active = false;
        _planner = null;
        _sections = null;
        _tilesDisabled = null;
        Failed = null;
        TotalMs = LongestMs = 0;
        BlockedByNoxusBoss = false;
    }

    // Not inlined: a game member that no longer exists throws when this is compiled, and Update has to catch that.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run()
    {
        long start = Stopwatch.GetTimestamp();
        if (!MayFrame())
        {
            _planner?.ForgetProgress();
            return;
        }
        if (_sections != Main.sectionManager || _worldWidth != Main.maxTilesX || _worldHeight != Main.maxTilesY)
            StartWorld(start);

        // Echo coated tiles are framed differently while they are shown. The game notices the change itself, but
        // only for sections that are marked as framed.
        bool echoShown = Main.ShouldShowInvisibleWalls();
        if (echoShown != _echoShown)
        {
            _echoShown = echoShown;
            _planner.ForgetProgress();
        }

        _planner.CountInterval(Stopwatch.GetElapsedTime(_lastUpdate, start).TotalMilliseconds);
        _lastUpdate = start;
        _planner.MoveCamera(Main.screenPosition.X, Main.screenPosition.Y);
        var near = _planner.Look(SectionPlanner.VisibleTiles(Main.screenPosition.X, Main.screenPosition.Y,
            Main.screenWidth, Main.screenHeight, Main.drawToScreen ? 0 : Main.offScreenRange, _worldWidth, _worldHeight));
        for (int y = near.FirstY; y <= near.LastY; y++)
        {
            for (int x = near.FirstX; x <= near.LastX; x++)
            {
                if (_sections.SectionFramed(x, y))
                    _planner.SeeFramed(x, y);
                else if (_sections.SectionLoaded(x, y))
                    _planner.SeeUnframed(x, y);
            }
        }
        _planner.Plan();

        double spent = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        while (_planner.TryNext(spent, out var next))
        {
            FrameColumns(next.SectionX, next.SectionY, next.Column, 1);
            double before = spent;
            spent = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (_planner.ColumnDone(spent - before))
            {
                _sections.SetSectionFramed(next.SectionX, next.SectionY);
                // As the game does: puts off the next map update, which is also slow.
                Main.mapTime = Main.mapTimeMax + 10;
            }
        }
        TotalMs += spent;
        LongestMs = Math.Max(LongestMs, spent);
    }

    /// <summary>
    /// What WorldGen.SectionTileFrame does to these columns: the same calls in the same order. Marking the section as
    /// framed is left to the caller. A section has <see cref="ColumnsOf"/> columns, numbered from 0.
    /// </summary>
    internal static void FrameColumns(int sectionX, int sectionY, int firstColumn, int count)
    {
        var tiles = SectionPlanner.TilesOf(sectionX, sectionY, Main.maxTilesX, Main.maxTilesY);
        int left = tiles.FirstX + firstColumn;
        bool noMapUpdate = WorldGen.noMapUpdate;
        WorldGen.noMapUpdate = true;
        try
        {
            // The game also replaces missing tiles here. In tModLoader no tile is ever missing.
            for (int x = left; x < left + count; x++)
            {
                for (int y = tiles.FirstY; y <= tiles.LastY; y++)
                    WorldGen.Reframe(x, y, true);
            }
        }
        finally
        {
            WorldGen.noMapUpdate = noMapUpdate;
        }
    }

    internal static int ColumnsOf(int sectionX) => SectionPlanner.ColumnsOf(sectionX, Main.maxTilesX);

    static void StartWorld(long now)
    {
        (_sections, _worldWidth, _worldHeight) = (Main.sectionManager, Main.maxTilesX, Main.maxTilesY);
        _planner = new SectionPlanner(_worldWidth, _worldHeight);
        _echoShown = Main.ShouldShowInvisibleWalls();
        _lastUpdate = now;
        TotalMs = LongestMs = 0;
        var all = _planner.AllSections;
        for (int y = 0; y <= all.LastY; y++)
        {
            for (int x = 0; x <= all.LastX; x++)
            {
                if (_sections.SectionFramed(x, y))
                    _planner.SkipFramed(x, y);
            }
        }
    }

    static bool MayFrame()
    {
        if (Main.gameMenu || Main.netMode != NetmodeID.SinglePlayer)
            return false;
        // Hardmode conversion changes tiles on another thread.
        if (WorldGen.gen || WorldGen.generatingWorld || WorldGen.IsGeneratingHardMode)
            return false;
        // NoxusBoss skips Reframe while it disables tiles. A section marked as framed then would keep wrong tiles.
        _tilesDisabled ??= FindTilesDisabled();
        return !_tilesDisabled();
    }

    static Func<bool> FindTilesDisabled()
    {
        if (!ModLoader.TryGetMod("NoxusBoss", out var noxusBoss))
            return static () => false;
        var found = TilesDisabledIn(noxusBoss.Code);
        BlockedByNoxusBoss = found == null;
        return found ?? (static () => true);
    }

    internal static Func<bool> TilesDisabledIn(Assembly noxusBoss)
    {
        const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var getter = noxusBoss.GetType("NoxusBoss.Core.World.TileDisabling.TileDisablingSystem")
            ?.GetProperty("TilesAreUninteractable", AnyStatic)?.GetMethod;
        return getter?.ReturnType == typeof(bool) ? getter.CreateDelegate<Func<bool>>() : null;
    }
}
