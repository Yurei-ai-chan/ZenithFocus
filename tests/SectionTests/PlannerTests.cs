using System;
using System.Collections.Generic;
using System.Linq;
using ZenithFocus.Sections;

namespace SectionTests;

/// <summary>Rules of the planner, one at a time.</summary>
static class PlannerTests
{
    const int WorldWidth = 8400, WorldHeight = 2400;

    // ---- Formulas ----

    public static void Visible_tiles_of_a_known_camera()
    {
        Check.Equal(new Area(87, 57, 194, 132), SectionPlanner.VisibleTiles(1600, 1120, 1280, 720, 192, WorldWidth, WorldHeight), "1280x720");
        Check.Equal(new Area(99, 69, 182, 120), SectionPlanner.VisibleTiles(1600, 1120, 1280, 720, 0, WorldWidth, WorldHeight), "drawn straight to the screen");
        Check.Equal(new Area(87, 57, 274, 177), SectionPlanner.VisibleTiles(1600, 1120, 2560, 1440, 192, WorldWidth, WorldHeight), "2560x1440");
    }

    public static void Visible_tiles_stay_four_tiles_inside_the_world()
    {
        Check.Equal(new Area(4, 4, 94, 62), SectionPlanner.VisibleTiles(0, 0, 1280, 720, 192, WorldWidth, WorldHeight), "top left");
        var corner = SectionPlanner.VisibleTiles(WorldWidth * 16 - 1280, WorldHeight * 16 - 720, 1280, 720, 192, WorldWidth, WorldHeight);
        Check.Equal((WorldWidth - 4, WorldHeight - 4), (corner.LastX, corner.LastY), "bottom right");
    }

    public static void Visible_tiles_change_exactly_at_a_tile_border()
    {
        // The last tile in view is (camera + screen + margin) / 16 + 2, rounded down.
        Check.Equal(193, SectionPlanner.VisibleTiles(1599.9f, 1120, 1280, 720, 192, WorldWidth, WorldHeight).LastX, "just before");
        Check.Equal(194, SectionPlanner.VisibleTiles(1600, 1120, 1280, 720, 192, WorldWidth, WorldHeight).LastX, "on the border");
        Check.Equal(86, SectionPlanner.VisibleTiles(1599.9f, 1120, 1280, 720, 192, WorldWidth, WorldHeight).FirstX, "just before, left side");
        Check.Equal(87, SectionPlanner.VisibleTiles(1600, 1120, 1280, 720, 192, WorldWidth, WorldHeight).FirstX, "on the border, left side");
    }

    public static void Tiles_of_a_section_include_the_border()
    {
        Check.Equal(new Area(199, 149, 400, 300), SectionPlanner.TilesOf(1, 1, WorldWidth, WorldHeight), "inside the world");
        Check.Equal(new Area(0, 0, 200, 150), SectionPlanner.TilesOf(0, 0, WorldWidth, WorldHeight), "top left");
        Check.Equal(new Area(8199, 2249, 8398, 2398), SectionPlanner.TilesOf(41, 15, WorldWidth, WorldHeight), "bottom right");
        Check.Equal(new Area(799, 599, 998, 698), SectionPlanner.TilesOf(4, 4, 1000, 700), "a section the world cuts off");
        Check.Equal("201 202 200", string.Join(" ", new[] { 0, 1, 41 }.Select(x => SectionPlanner.ColumnsOf(x, WorldWidth))), "columns");
    }

    // ---- How long until a section is in view ----

    public static void Sections_come_into_view_exactly_with_their_first_tile()
    {
        var view = new Area(400, 300, 599, 449);
        Check.Equal(0f, SectionPlanner.UpdatesUntilVisible(view, 2, 2, 0, 0), "filled exactly");
        Check.Equal(2f, SectionPlanner.UpdatesUntilVisible(view, 3, 2, 0, 0), "one tile to the right, standing still");
        Check.Equal(2f, SectionPlanner.UpdatesUntilVisible(view, 1, 2, 0, 0), "one tile to the left");
        Check.Equal(2f, SectionPlanner.UpdatesUntilVisible(view, 2, 3, 0, 0), "one tile below");
        Check.Equal(2f, SectionPlanner.UpdatesUntilVisible(view, 2, 1, 0, 0), "one tile above");
        Check.Equal(0f, SectionPlanner.UpdatesUntilVisible(view with { LastX = 600 }, 3, 2, 0, 0), "right, touched");
        Check.Equal(0f, SectionPlanner.UpdatesUntilVisible(view with { FirstX = 399 }, 1, 2, 0, 0), "left, touched");
        Check.Equal(0f, SectionPlanner.UpdatesUntilVisible(view with { LastY = 450 }, 2, 3, 0, 0), "below, touched");
        Check.Equal(0f, SectionPlanner.UpdatesUntilVisible(view with { FirstY = 299 }, 2, 1, 0, 0), "above, touched");
    }

    public static void Speed_counts_only_towards_a_section_and_never_below_the_minimum()
    {
        var view = new Area(500, 320, 589, 439);
        Check.Equal(11f / 1.25f, SectionPlanner.UpdatesUntilVisible(view, 3, 2, 1.25f, 0), "flying towards it");
        Check.Equal(11f / 0.5f, SectionPlanner.UpdatesUntilVisible(view, 3, 2, -1.25f, 0), "flying away from it");
        Check.Equal(101f / 1.25f, SectionPlanner.UpdatesUntilVisible(view, 1, 2, -1.25f, 0), "the left side");
        Check.Equal(11f / 0.5f, SectionPlanner.UpdatesUntilVisible(view, 3, 2, 0.1f, 0), "creeping");
        Check.Equal(21f / 1.25f, SectionPlanner.UpdatesUntilVisible(view, 2, 1, 0, -1.25f), "upwards");
        // A corner section needs both sides to arrive.
        Check.Equal(11f / 0.5f, SectionPlanner.UpdatesUntilVisible(view, 3, 3, 0, 1.25f), "corner, only falling");
        Check.Equal(11f / 1.25f, SectionPlanner.UpdatesUntilVisible(view, 3, 3, 1.25f, 1.25f), "corner, diagonal");
    }

    // ---- Camera ----

    public static void Speed_follows_the_camera_smoothly()
    {
        var planner = new SectionPlanner(WorldWidth, WorldHeight);
        planner.MoveCamera(50000, 9000);
        Check.Equal((0f, 0f), (planner.SpeedX, planner.SpeedY), "the first position is no movement");
        Move(planner, 1, 20, -10);
        Check.True(planner.SpeedX is > 0 and < 1.25f, "not all at once");
        Move(planner, 40, 20, -10);
        Check.Near(1.25, planner.SpeedX, 0.01, "tiles per update");
        Check.Near(-0.625, planner.SpeedY, 0.01, "upwards is negative");
        Move(planner, 40, 0, 0);
        Check.Near(0, planner.SpeedX, 0.01, "standing still");

        // One draw every two updates moves the camera only every other time.
        for (int i = 0; i < 40; i++)
        {
            Move(planner, 1, 40, 0);
            Move(planner, 1, 0, 0);
        }
        Check.Near(1.25, planner.SpeedX, 0.2, "average of a camera that moves in jumps");
    }

    public static void A_teleport_is_no_speed()
    {
        var planner = new SectionPlanner(WorldWidth, WorldHeight);
        planner.MoveCamera(50000, 9000);
        Move(planner, 1, 640, 0);
        Check.True(planner.SpeedX > 0, "40 tiles are still a movement");
        Move(planner, 1, 656, 0);
        Check.Equal((0f, 0f), (planner.SpeedX, planner.SpeedY), "41 tiles are not");
        Move(planner, 20, 20, 20);
        Move(planner, 1, 480, 480);
        Check.Equal((0f, 0f), (planner.SpeedX, planner.SpeedY), "30 tiles on both axes are 42 tiles");
        Move(planner, 1, 20, 0);
        Check.True(planner.SpeedX > 0, "measured from the new place on");
    }

    // ---- Order and budget ----

    public static void Two_rings_around_the_view_are_considered()
    {
        var planner = new SectionPlanner(WorldWidth, WorldHeight);
        Check.Equal(new Area(18, 5, 22, 9), planner.Look(new Area(4000, 1050, 4199, 1199)), "inside the world");
        Check.Equal(new Area(0, 0, 2, 2), planner.Look(new Area(4, 4, 94, 62)), "top left");
        Check.Equal(new Area(39, 13, 41, 15), planner.Look(new Area(8300, 2300, 8396, 2396)), "bottom right");
        Check.Equal(new Area(0, 0, 4, 4), new SectionPlanner(1000, 700).Look(new Area(300, 200, 500, 400)), "a small world");
    }

    public static void Soonest_needed_comes_first()
    {
        var planner = new SectionPlanner(WorldWidth, WorldHeight);
        var view = new Area(4010, 1080, 4180, 1170);
        planner.MoveCamera(0, 0);
        Move(planner, 60, 0, 20);
        var plan = PlanAll(planner, view);
        var waits = plan.Select(section => SectionPlanner.UpdatesUntilVisible(view, section.X, section.Y, planner.SpeedX, planner.SpeedY)).ToList();
        Check.Equal(24, plan.Count, "two rings without the section in view");
        Check.True(waits.SequenceEqual(waits.Order()), "ordered by wait");
        Check.True(waits[0] > 0, "the section in view is left to the game");
        // 11 tiles to the left, 30 above and 20 to the right are nearer or as near, but the camera is falling.
        Check.Equal((19, 7), plan[0], "nearest");
        Check.Equal((20, 8), plan[1], "below, 30 tiles away at 1.25 tiles per update");
    }

    public static void The_budget_is_what_the_most_urgent_sections_need()
    {
        // One section costs 202 x 0.15 ms until something was measured. 10 tiles at 0.5 tiles per update are 20 updates.
        Check.Near(202 * 0.15 / 20 * 1.25, Budget(new Area(4010, 1060, 4190, 1190), (21, 7)), 0.02, "one section");
        Check.Near(0.5, Budget(new Area(4010, 1060, 4190, 1190), (22, 7)), 0.02, "never less than 0.5 ms");
        Check.Near(4, Budget(new Area(4010, 1060, 4197, 1190), (21, 7)), 0.02, "never more than 4 ms");
        // Nothing alone would be urgent, but all of it is needed at the same moment.
        Check.Near(3 * 202 * 0.15 / 40 * 1.25, Budget(new Area(4020, 1060, 4180, 1180), (21, 7), (20, 8), (21, 8)), 0.03, "three at once");
    }

    public static void The_most_urgent_section_is_finished_two_updates_before()
    {
        // Both are one tile away, which is two updates while standing still.
        var planner = new SectionPlanner(WorldWidth, WorldHeight);
        var view = new Area(4010, 1060, 4199, 1199);
        Check.Equal((202, 1), OneUpdate(planner, view, (21, 7), (20, 8)), "the first one completely, the other one has another update");
        planner.SeeFramed(21, 7);
        Check.Equal((202, 2), OneUpdate(planner, view, (20, 8)), "the other one in the next update");
        planner.SeeFramed(20, 8);
        Check.Equal(4, OneUpdate(planner, view with { LastX = 4197 }, (22, 7)).Columns, "no hurry: 0.5 ms");
    }

    public static void At_the_last_moment_every_section_is_finished()
    {
        var planner = new SectionPlanner(WorldWidth, WorldHeight);
        planner.MoveCamera(50000, 9000);
        Move(planner, 60, 20, 20);
        // 1 tile at 1.25 tiles per update: the next draw shows all of them.
        Check.Equal((3 * 202, 3), OneUpdate(planner, new Area(4010, 1060, 4199, 1199), (21, 7), (20, 8), (21, 8)), "columns");
    }

    /// <summary>At 0.15 ms per column. Returns the columns framed now and the sections finished so far.</summary>
    static (int Columns, int Finished) OneUpdate(SectionPlanner planner, Area view, params (int X, int Y)[] unframed)
    {
        planner.Look(view);
        foreach (var (x, y) in unframed)
            planner.SeeUnframed(x, y);
        planner.Plan();
        int columns = 0;
        for (; planner.TryNext(columns * 0.15, out _); columns++)
            planner.ColumnDone(0.15);
        return (columns, planner.Finished);
    }

    public static void A_slow_game_gets_no_work_that_can_wait()
    {
        var far = new Area(4010, 1060, 4078, 1190);
        var planner = new SectionPlanner(WorldWidth, WorldHeight);
        Intervals(planner, 200, 18.5);
        Check.Equal(244f, SectionPlanner.UpdatesUntilVisible(far, 21, 7, 0, 0), "far off");
        Check.True(!StartsWork(planner, far), "slow, and nothing is near");
        Check.True(StartsWork(planner, far with { LastX = 4081 }), "slow, but one is within 240 updates");
        Intervals(planner, 200, 16.7);
        Check.True(StartsWork(planner, far), "not slow any more");
        planner.CountInterval(5000);
        Check.True(StartsWork(planner, far), "a pause is not a slow game");

        static bool StartsWork(SectionPlanner planner, Area view)
        {
            planner.Look(view);
            planner.SeeUnframed(21, 7);
            planner.Plan();
            return planner.TryNext(0, out _);
        }
    }

    public static void Measured_costs_replace_the_first_guess()
    {
        var planner = new SectionPlanner(WorldWidth, WorldHeight);
        var view = new Area(4010, 1060, 4159, 1190);
        for (int i = 0; i < 60; i++)
        {
            planner.Look(view);
            planner.SeeUnframed(21, 7);
            planner.Plan();
            Check.True(planner.TryNext(0, out _), "work left");
            planner.ColumnDone(0.5);
        }
        planner.Look(view);
        planner.SeeUnframed(21, 7);
        planner.Plan();
        // 41 tiles at 0.5 tiles per update, 142 columns to go.
        Check.Near(142 * 0.5 / 82 * 1.25, BudgetOf(planner), 0.03, "budget from measured columns");
    }

    // ---- Progress ----

    public static void A_section_is_done_after_its_last_column_and_not_before()
    {
        foreach (var (x, y, columns) in new[] { (0, 0, 201), (20, 7, 202), (41, 15, 200) })
        {
            var planner = new SectionPlanner(WorldWidth, WorldHeight);
            var view = new Area(Math.Clamp(x * 200 - 250, 4, 8396), Math.Clamp(y * 150, 4, 2396), Math.Clamp(x * 200 - 100, 4, 8396), Math.Clamp(y * 150 + 100, 4, 2396));
            if (x == 0)
                view = new Area(300, 4, 400, 100);
            for (int column = 0; column < columns; column++)
            {
                // One column per update, so the progress has to survive between updates.
                planner.Look(view);
                planner.SeeUnframed(x, y);
                planner.Plan();
                Check.True(planner.TryNext(0, out var next), "work left");
                Check.Equal(new SectionColumn(x, y, column), next, "no column is skipped or repeated");
                Check.Equal(column == columns - 1, planner.ColumnDone(0.1), $"section {x},{y} done after column {column}");
            }
            Check.Equal((1, 0), (planner.Finished, planner.LeftToGame), "counted once");
            planner.Look(view);
            planner.SeeFramed(x, y);
            planner.Plan();
            Check.True(!planner.TryNext(0, out _), "nothing left");
            Check.Equal((1, 0), (planner.Finished, planner.LeftToGame), "our own section is not counted for the game");
        }
    }

    public static void Sections_the_game_framed_are_counted_once()
    {
        var planner = new SectionPlanner(WorldWidth, WorldHeight);
        planner.SkipFramed(20, 7);
        Advance(planner, 10);
        for (int i = 0; i < 3; i++)
        {
            planner.SeeFramed(20, 7);
            planner.SeeFramed(21, 7);
        }
        Check.Equal((0, 1), (planner.Finished, planner.LeftToGame), "one was framed before, one by the game");
    }

    public static void Half_done_sections_start_over_when_tiles_may_have_changed()
    {
        var planner = new SectionPlanner(WorldWidth, WorldHeight);
        Advance(planner, 10);
        Check.Equal(10, NextColumn(planner), "kept between updates");
        planner.CountInterval(249);
        Check.Equal(10, NextColumn(planner), "kept in a slow update");
        planner.CountInterval(251);
        Check.Equal(0, NextColumn(planner), "after a pause");
        Advance(planner, 10);
        planner.ForgetProgress();
        Check.Equal(0, NextColumn(planner), "when told so");
        Advance(planner, 10);
        planner.SeeFramed(19, 7);
        planner.SeeUnframed(19, 7);
        Check.Equal(0, NextColumn(planner), "when a framed section is not framed any more");

        static int NextColumn(SectionPlanner planner)
        {
            planner.Look(new Area(4010, 1060, 4159, 1190));
            planner.SeeUnframed(21, 7);
            planner.Plan();
            Check.True(planner.TryNext(0, out var next), "work left");
            return next.Column;
        }
    }

    public static void A_section_in_view_is_only_touched_when_it_was_started()
    {
        var planner = new SectionPlanner(WorldWidth, WorldHeight);
        planner.Look(new Area(4010, 1060, 4210, 1190));
        planner.SeeUnframed(21, 7);
        planner.Plan();
        Check.True(!planner.TryNext(0, out _), "not started: the game frames it right after this");

        Advance(planner, 150);
        planner.Look(new Area(4010, 1060, 4210, 1190));
        planner.SeeUnframed(21, 7);
        planner.Plan();
        int columns = 0;
        for (; planner.TryNext(1000, out _); columns++)
            planner.ColumnDone(0.15);
        Check.Equal(52, columns, "started: the rest costs less than the game's fresh start");
    }

    // ---- Helpers ----

    static void Move(SectionPlanner planner, int updates, float pixelsX, float pixelsY)
    {
        if (!s_cameras.TryGetValue(planner, out var camera))
            camera = pixelsX == 0 && pixelsY != 0 ? (0, 0) : (50000, 9000);
        for (int i = 0; i < updates; i++)
        {
            camera = (camera.X + pixelsX, camera.Y + pixelsY);
            planner.MoveCamera(camera.X, camera.Y);
        }
        s_cameras[planner] = camera;
    }

    static readonly Dictionary<SectionPlanner, (float X, float Y)> s_cameras = [];

    static List<(int X, int Y)> PlanAll(SectionPlanner planner, Area view)
    {
        var near = planner.Look(view);
        for (int y = near.FirstY; y <= near.LastY; y++)
        {
            for (int x = near.FirstX; x <= near.LastX; x++)
                planner.SeeUnframed(x, y);
        }
        planner.Plan();
        var order = new List<(int, int)>();
        while (planner.TryNext(0, out var next))
        {
            if (planner.ColumnDone(0))
                order.Add((next.SectionX, next.SectionY));
        }
        return order;
    }

    static double Budget(Area view, params (int X, int Y)[] unframed)
    {
        var planner = new SectionPlanner(WorldWidth, WorldHeight);
        planner.Look(view);
        foreach (var (x, y) in unframed)
            planner.SeeUnframed(x, y);
        planner.Plan();
        return BudgetOf(planner);
    }

    static double BudgetOf(SectionPlanner planner)
    {
        double spent = 0;
        while (planner.TryNext(spent, out _))
            spent += 0.01;
        return spent;
    }

    static void Intervals(SectionPlanner planner, int count, double ms)
    {
        for (int i = 0; i < count; i++)
            planner.CountInterval(ms);
    }

    /// <summary>Frames that many columns of section 21,7, one per update.</summary>
    static void Advance(SectionPlanner planner, int columns)
    {
        for (int i = 0; i < columns; i++)
        {
            planner.Look(new Area(4010, 1060, 4159, 1190));
            planner.SeeUnframed(21, 7);
            planner.Plan();
            Check.True(planner.TryNext(0, out _), "work left");
            planner.ColumnDone(0.15);
        }
    }
}
