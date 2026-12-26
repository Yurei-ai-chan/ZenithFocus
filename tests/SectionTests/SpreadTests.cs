using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using ZenithFocus.Sections;
using Terraria;
using Terraria.ModLoader;

namespace SectionTests;

/// <summary>
/// SectionSpread itself, on a game that only remembers what was framed. FakeGame checks on its own that a section is
/// marked only after each of its tiles was framed in its current version.
/// </summary>
static class SpreadTests
{
    const int WorldWidth = 2000, WorldHeight = 1200;

    public static void Everything_near_gets_framed_and_marked()
    {
        Enter();
        Main.mapTime = 0;
        RunUntilIdle();
        for (int x = 0; x < 10; x++)
        {
            for (int y = 0; y < 8; y++)
            {
                // The view covers section 4,3 and touches nothing else.
                bool expected = Math.Abs(x - 4) <= 2 && Math.Abs(y - 3) <= 2 && (x, y) != (4, 3);
                Check.Equal(expected, Main.sectionManager.SectionFramed(x, y), $"section {x},{y}");
            }
        }
        Check.Equal((24, 0), (SectionSpread.Finished, SectionSpread.LeftToGame), "counters");
        Check.Equal(40, Main.mapTime, "map updates put off");
        Check.True(!WorldGen.noMapUpdate, "map updates allowed again");
        Check.True(SectionSpread.TotalMs > 0 && SectionSpread.LongestMs > 0 && SectionSpread.LongestMs <= SectionSpread.TotalMs, "times");
    }

    public static void Work_is_split_over_updates()
    {
        Enter();
        SlowColumns(0.2);
        SectionSpread.Update();
        Check.Equal(0, SectionSpread.Finished, "a section takes longer than one update");
        // At least one column per update, however slow the machine is.
        for (int i = 0; i < 202; i++)
            SectionSpread.Update();
        Check.True(SectionSpread.Finished > 0, "and is finished by later ones");
    }

    public static void The_map_flag_gets_its_old_value_back()
    {
        Enter();
        foreach (bool before in new[] { true, false })
        {
            WorldGen.noMapUpdate = before;
            SectionSpread.FrameColumns(3, 3, 5, 2);
            Check.Equal(before, WorldGen.noMapUpdate, "after framing");
        }
    }

    public static void Nothing_happens_when_it_must_not()
    {
        var cases = new (string What, Action<bool> Set)[]
        {
            ("main menu", on => Main.gameMenu = on),
            ("multiplayer client", on => Main.netMode = on ? 1 : 0),
            ("generating", on => WorldGen.gen = on),
            ("generating a world", on => WorldGen.generatingWorld = on),
            ("hardmode conversion", on => WorldGen.IsGeneratingHardMode = on),
            ("switched off", on => SectionSpread.SetActive(!on)),
        };
        foreach (var (what, set) in cases)
        {
            Enter();
            int calls = CountCalls();
            set(true);
            SectionSpread.Update();
            Check.Equal(0, s_calls - calls, what);
            set(false);
            SectionSpread.Update();
            Check.True(s_calls > calls, what + ", afterwards");
        }
    }

    public static void Half_done_sections_start_over_when_tiles_were_replaced()
    {
        // FakeGame throws when a section is marked with tiles of an old version.
        var cases = new (string What, Action Replace)[]
        {
            ("new section manager", FakeGame.NewSections),
            ("same manager, everything to be framed again", () => Main.sectionManager.SetAllSectionsLoaded()),
            ("echo coating shown", () => FakeGame.EchoShown = true),
            ("hardmode conversion", () =>
            {
                WorldGen.IsGeneratingHardMode = true;
                SectionSpread.Update();
                WorldGen.IsGeneratingHardMode = false;
            }),
        };
        foreach (var (what, replace) in cases)
        {
            Enter();
            Main.sectionManager.SetSectionFramedByGame(4, 3);
            SlowColumns(0.2);
            for (int i = 0; i < 3; i++)
                SectionSpread.Update();
            Check.Equal(0, SectionSpread.Finished, what + ": still in the first section");
            FakeGame.TileVersion++;
            replace();
            FakeGame.OnReframe = null;
            RunUntilIdle();
            Check.True(SectionSpread.Finished >= 24, $"{what}: {SectionSpread.Finished} finished");
        }
    }

    public static void An_exception_is_reported_once_and_ends_it()
    {
        Enter();
        var reported = new List<Exception>();
        SectionSpread.Failed = reported.Add;
        FakeGame.OnReframe = (_, _) => throw new InvalidOperationException("another mod's hook");
        SectionSpread.Update();
        Check.Equal(1, reported.Count, "reported");
        Check.Equal(typeof(InvalidOperationException), reported[0].GetType(), "the original exception");
        Check.True(!WorldGen.noMapUpdate, "map updates allowed again");
        SectionSpread.Update();
        Check.Equal(1, reported.Count, "not tried again");
    }

    public static void Switching_on_again_starts_new_counters()
    {
        Enter();
        RunUntilIdle();
        SectionSpread.SetActive(false);
        SectionSpread.Update();
        Check.Equal(24, SectionSpread.Finished, "still readable while off");
        Main.sectionManager.SetSectionFramedByGame(4, 3);
        SectionSpread.SetActive(true);
        SectionSpread.Update();
        Check.Equal((0, 0), (SectionSpread.Finished, SectionSpread.LeftToGame), "what happened while off is nobody's");
    }

    public static void Sections_of_the_game_are_noticed()
    {
        Enter();
        SectionSpread.Update();
        Main.sectionManager.SetSectionFramedByGame(4, 3);
        SectionSpread.Update();
        Check.Equal(1, SectionSpread.LeftToGame, "the section in view");
    }

    public static void NoxusBoss_decides_when_tiles_are_disabled()
    {
        Enter();
        FakeGame.NoxusBoss = new Mod { Code = typeof(SpreadTests).Assembly };
        int calls = CountCalls();
        NoxusBoss.Core.World.TileDisabling.TileDisablingSystem.TilesAreUninteractable = true;
        SectionSpread.Update();
        Check.Equal(0, s_calls - calls, "while tiles are disabled");
        NoxusBoss.Core.World.TileDisabling.TileDisablingSystem.TilesAreUninteractable = false;
        SectionSpread.Update();
        Check.True(s_calls > calls, "afterwards");
        Check.True(!SectionSpread.BlockedByNoxusBoss, "not blocked");
    }

    public static void An_unknown_NoxusBoss_means_never()
    {
        Enter();
        FakeGame.NoxusBoss = new Mod { Code = typeof(object).Assembly };
        int calls = CountCalls();
        SectionSpread.Update();
        SectionSpread.Update();
        Check.Equal(0, s_calls - calls, "work");
        Check.True(SectionSpread.BlockedByNoxusBoss, "and the status says why");
        SectionSpread.Reset();
        Check.True(!SectionSpread.BlockedByNoxusBoss, "forgotten on unload");
    }

    public static void No_allocation_after_the_first_update()
    {
        Enter();
        SectionSpread.Update();
        // Flying, so that sections are finished, framed by the game and newly planned all the time.
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 400; i++)
        {
            SectionSpread.Update();
            Main.screenPosition.X += 20;
        }
        Check.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before, "bytes");
        Check.True(SectionSpread.Finished > 24, "sections were finished meanwhile");
    }

    public static void Reset_forgets_the_delegates()
    {
        Enter();
        SectionSpread.Failed = _ => { };
        SectionSpread.Update();
        SectionSpread.Reset();
        foreach (var field in typeof(SectionSpread).GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public))
        {
            if (!field.FieldType.IsValueType && !field.IsLiteral)
                Check.Equal(null, field.GetValue(null), field.Name);
        }
    }

    // ---- Helpers ----

    static int s_calls;

    static void Enter()
    {
        SectionSpread.Reset();
        FakeGame.Enter(WorldWidth, WorldHeight);
        // The middle of section 4,3: 107 x 66 tiles in view.
        Main.screenPosition = new(860 * 16, 495 * 16);
        SectionSpread.SetActive(true);
        SectionSpread.Failed = e => throw new Exception("reported: " + e.Message, e);
    }

    static int CountCalls()
    {
        FakeGame.OnReframe = (_, _) => s_calls++;
        return s_calls;
    }

    static void SlowColumns(double ms) => FakeGame.OnReframe = (_, y) =>
    {
        if (y % 150 != 0)
            return;
        for (long start = Stopwatch.GetTimestamp(); Stopwatch.GetElapsedTime(start).TotalMilliseconds < ms;)
        {
        }
    };

    static void RunUntilIdle()
    {
        for (int i = 0; i < 2000; i++)
            SectionSpread.Update();
    }

    /// <summary>Marks a section the way the game does it: its tiles are framed at once.</summary>
    static void SetSectionFramedByGame(this WorldSections sections, int x, int y)
    {
        for (int tileX = x * 200 - 1; tileX <= x * 200 + 200; tileX++)
        {
            for (int tileY = y * 150 - 1; tileY <= y * 150 + 150; tileY++)
                FakeGame.FramedVersion[tileX, tileY] = FakeGame.TileVersion;
        }
        sections.SetSectionFramed(x, y);
    }
}
