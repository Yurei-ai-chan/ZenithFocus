using System;

namespace ZenithFocus.Sections;

/// <summary>A rectangle of tiles or of sections. Both ends are included.</summary>
internal readonly record struct Area(int FirstX, int FirstY, int LastX, int LastY);

/// <summary>One column of tiles in one section, counted from 0 at the left border.</summary>
internal readonly record struct SectionColumn(int SectionX, int SectionY, int Column);

/// <summary>
/// Decides which columns of which sections to frame in an update. It does not touch the game: the caller reports the
/// camera, the state of the sections nearby and the time every column took.
/// </summary>
internal sealed class SectionPlanner
{
    // Constants in the game's code, not settings.
    public const int SectionWidth = 200, SectionHeight = 150;

    /// <summary>How many sections beyond the view are looked at, in every direction.</summary>
    const int Rings = 2;

    // Tiles per update. The player can turn at any time, so no side is ever treated as safe.
    const float SlowestApproach = 0.5f;
    const float TeleportDistance = 40;
    const float SpeedWeight = 0.2f;

    // Updates. The camera seen here is the one of the previous draw, so a wait of 1 is already the last chance.
    // Two sections often come into view together: one is finished early, so that they do not end up in one update.
    const float FinishFirst = 2, FinishAny = 1;
    const float FarOff = 240;

    // Milliseconds.
    const double SlowGame = 18;
    const double IntervalWeight = 0.05;
    const double Pause = 250;
    const double SmallestBudget = 0.5, LargestBudget = 4;
    const double Headroom = 1.25;
    const double CostWeight = 0.1;

    readonly int _worldWidth, _worldHeight, _sectionsX, _sectionsY;

    // Per section, row by row.
    readonly int[] _columnsDone;
    readonly bool[] _framed;

    // The sections to work on in this update, soonest needed first.
    readonly float[] _waits;
    readonly int[] _queue;
    int _count, _next;
    double _budget;

    Area _visible;
    float _cameraX = float.NaN, _cameraY;
    double _interval = 1000.0 / 60;
    // A section full of tiles takes about 30 ms. Corrected with the first columns.
    double _msPerColumn = 0.15;

    public SectionPlanner(int worldWidth, int worldHeight)
    {
        (_worldWidth, _worldHeight) = (worldWidth, worldHeight);
        (_sectionsX, _sectionsY) = ((worldWidth - 1) / SectionWidth + 1, (worldHeight - 1) / SectionHeight + 1);
        _columnsDone = new int[_sectionsX * _sectionsY];
        _framed = new bool[_columnsDone.Length];
        _waits = new float[_columnsDone.Length];
        _queue = new int[_columnsDone.Length];
    }

    /// <summary>Every section of the world.</summary>
    public Area AllSections => new(0, 0, _sectionsX - 1, _sectionsY - 1);

    /// <summary>Smoothed, in tiles per update.</summary>
    public float SpeedX { get; private set; }

    public float SpeedY { get; private set; }

    /// <summary>Sections completed here, so the game did not have to.</summary>
    public int Finished { get; private set; }

    /// <summary>Sections the game framed itself.</summary>
    public int LeftToGame { get; private set; }

    // ---- Formulas of the game ----

    /// <summary>TileDrawing.GetScreenDrawArea. Same operations in the same order, because the rounding matters.</summary>
    public static Area VisibleTiles(float screenX, float screenY, int screenWidth, int screenHeight, int offScreenRange, int worldWidth, int worldHeight)
    {
        float margin = offScreenRange;
        return new(
            Math.Max((int)((screenX - margin) / 16f - 1f), 4),
            Math.Max((int)((screenY - margin) / 16f - 1f), 4),
            Math.Min((int)((screenX + screenWidth + margin) / 16f) + 2, worldWidth - 4),
            Math.Min((int)((screenY + screenHeight + margin) / 16f) + 5, worldHeight - 4));
    }

    /// <summary>The tiles WorldGen.SectionTileFrame frames: WorldGen.GetSectionBounds and one more tile on every side.</summary>
    public static Area TilesOf(int sectionX, int sectionY, int worldWidth, int worldHeight) => new(
        Math.Min(Math.Max(sectionX * SectionWidth, 1), worldWidth - 2) - 1,
        Math.Min(Math.Max(sectionY * SectionHeight, 1), worldHeight - 2) - 1,
        Math.Min((sectionX + 1) * SectionWidth, worldWidth - 2),
        Math.Min((sectionY + 1) * SectionHeight, worldHeight - 2));

    public static int ColumnsOf(int sectionX, int worldWidth)
    {
        var tiles = TilesOf(sectionX, 0, worldWidth, SectionHeight);
        return tiles.LastX - tiles.FirstX + 1;
    }

    // ---- Once per update, in this order ----

    public void CountInterval(double ms)
    {
        if (ms > Pause)
        {
            // A pause, not a slow game. Whatever happened meanwhile was not seen here.
            ForgetProgress();
            return;
        }
        _interval += (ms - _interval) * IntervalWeight;
    }

    /// <summary>Position in pixels.</summary>
    public void MoveCamera(float x, float y)
    {
        float movedX = (x - _cameraX) / 16, movedY = (y - _cameraY) / 16;
        (_cameraX, _cameraY) = (x, y);
        // Written so that the first position, which has nothing to compare with, also ends up here.
        if (!(movedX * movedX + movedY * movedY <= TeleportDistance * TeleportDistance))
        {
            (SpeedX, SpeedY) = (0, 0);
            return;
        }
        SpeedX += (movedX - SpeedX) * SpeedWeight;
        SpeedY += (movedY - SpeedY) * SpeedWeight;
    }

    /// <summary>Starts the plan and returns the sections whose state <see cref="Plan"/> needs to know.</summary>
    public Area Look(Area visibleTiles)
    {
        _visible = visibleTiles;
        _count = _next = 0;
        return new(
            Math.Max(visibleTiles.FirstX / SectionWidth - Rings, 0),
            Math.Max(visibleTiles.FirstY / SectionHeight - Rings, 0),
            Math.Min(visibleTiles.LastX / SectionWidth + Rings, _sectionsX - 1),
            Math.Min(visibleTiles.LastY / SectionHeight + Rings, _sectionsY - 1));
    }

    public void SeeFramed(int sectionX, int sectionY)
    {
        int index = sectionY * _sectionsX + sectionX;
        if (_framed[index])
            return;
        _framed[index] = true;
        _columnsDone[index] = 0;
        LeftToGame++;
    }

    public void SeeUnframed(int sectionX, int sectionY)
    {
        int index = sectionY * _sectionsX + sectionX;
        if (_framed[index])
        {
            // Somebody asked for everything to be framed again, so the tiles may be different ones now.
            _framed[index] = false;
            ForgetProgress();
        }
        float wait = UpdatesUntilVisible(_visible, sectionX, sectionY, SpeedX, SpeedY);
        // The game frames what is in view right after this. Doing it here is only cheaper when a part is done already.
        if (wait == 0 && _columnsDone[index] == 0)
            return;
        _waits[_count] = wait;
        _queue[_count++] = index;
    }

    public void Plan()
    {
        Array.Sort(_waits, _queue, 0, _count);
        if (_count > 0 && _waits[0] > FarOff && _interval > SlowGame)
            _count = 0;

        double work = 0, needed = 0;
        for (int i = 0; i < _count; i++)
        {
            work += (ColumnsOf(_queue[i] % _sectionsX, _worldWidth) - _columnsDone[_queue[i]]) * _msPerColumn;
            needed = Math.Max(needed, work / Math.Max(_waits[i], 1));
        }
        _budget = Math.Clamp(needed * Headroom, SmallestBudget, LargestBudget);
    }

    /// <summary>The next column to frame, or false when this update has done its share.</summary>
    public bool TryNext(double spentMs, out SectionColumn column)
    {
        column = default;
        if (_next == _count)
            return false;
        bool mustFinish = _waits[_next] <= (_next == 0 ? FinishFirst : FinishAny);
        if (!mustFinish && spentMs >= _budget)
            return false;
        int index = _queue[_next];
        column = new(index % _sectionsX, index / _sectionsX, _columnsDone[index]);
        return true;
    }

    /// <summary>Call after framing what <see cref="TryNext"/> returned. True when that was the section's last column.</summary>
    public bool ColumnDone(double ms)
    {
        _msPerColumn += (ms - _msPerColumn) * CostWeight;
        int index = _queue[_next];
        if (++_columnsDone[index] < ColumnsOf(index % _sectionsX, _worldWidth))
            return false;
        _columnsDone[index] = 0;
        _framed[index] = true;
        _next++;
        Finished++;
        return true;
    }

    // ---- Anything else ----

    /// <summary>For sections that were framed before this planner existed: they count for neither side.</summary>
    public void SkipFramed(int sectionX, int sectionY) => _framed[sectionY * _sectionsX + sectionX] = true;

    /// <summary>Half done sections start over. For when their tiles may have changed without being framed.</summary>
    public void ForgetProgress() => Array.Clear(_columnsDone);

    /// <summary>0 when the section is in view.</summary>
    public static float UpdatesUntilVisible(Area visible, int sectionX, int sectionY, float speedX, float speedY)
    {
        int left = sectionX * SectionWidth, top = sectionY * SectionHeight;
        return Math.Max(
            Wait(visible.FirstX, visible.LastX, left, left + SectionWidth - 1, speedX),
            Wait(visible.FirstY, visible.LastY, top, top + SectionHeight - 1, speedY));
    }

    static float Wait(int viewFirst, int viewLast, int first, int last, float speed)
    {
        if (first > viewLast)
            return (first - viewLast) / Math.Max(speed, SlowestApproach);
        if (last < viewFirst)
            return (viewFirst - last) / Math.Max(-speed, SlowestApproach);
        return 0;
    }
}
