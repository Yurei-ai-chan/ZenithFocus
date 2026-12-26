using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using CalamityHunt.Common.Systems;
using Microsoft.Xna.Framework;
using MonoMod.RuntimeDetour;
using ZenithFocusLab;
using Terraria;
using Terraria.ID;

namespace DrawTests;

/// <summary>/stlab time, on methods whose behaviour and cost are known.</summary>
static class TimeTests
{
    const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    static readonly TimingCost NoCost = new(0, 0);

    /// <summary>Every kind of method there is, with the answer it has to give, timed or not.</summary>
    public static void Every_kind_of_method_still_does_the_same() => TryEveryKind(around: false);

    public static void Also_when_timed_from_outside() => TryEveryKind(around: true);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void TryEveryKind(bool around)
    {
        var kinds = new Kinds(3);
        var small = new SmallStruct { Value = 5 };
        Try("Nothing", () => { Kinds.Nothing(); return Kinds.Runs; }, stays: false);
        Try("Static", () => Kinds.Static(4, "five"));
        Try("Instance", () => kinds.Instance(2.5f));
        Try("ByReference", () => { int a = 1; string b = Kinds.ByReference(ref a, out var c, in small); return (a, b, c); });
        Try("BigStruct", () => Kinds.BigStruct(7));
        Try("Reference", () => { kinds.Reference(1) += 10; return kinds.Reference(1); }, stays: false);
        Try("ReadOnlyReference", () => kinds.ReadOnlyReference());
        Try("ASpan", () => kinds.ASpan().Length);
        Try("Early", () => (Kinds.Early(-1), Kinds.Early(0), Kinds.Early(1), Kinds.Early(20), Kinds.Early(3)));
        Try("StartsWithLoop", () => Kinds.StartsWithLoop(9), calls: 1);
        Try("OwnTry", () => (Kinds.OwnTry("1"), Kinds.OwnTry("x"), Kinds.OwnTry(null)));
        Try("EndsWithHandler", () => { Kinds.EndsWithHandler(0); return Kinds.Runs > 0; });
        Try("Filter", () => (Kinds.Filter(1), Kinds.Filter(2)));
        Try("OnTheStack", () => Kinds.OnTheStack(40));
        Try("Many", () => Kinds.Many(1, 2, 3, 4, 5, 6, 7, 8, 9, "ten"));
        Try("Generic", () => string.Join(",", Kinds.Generic(["a"])));
        Try("get_Property", () => kinds.Property);
        Try(".ctor", () => new Kinds(8).Property);
        Try("Later", () => Kinds.Later(5).Result);
        Try("OneByOne", () => string.Join(",", Kinds.OneByOne(3)));
        Try("Add", () => { var copy = small; copy.Add(4); return copy.Value; }, type: typeof(SmallStruct));

        // As the game calls GlobalProjectile.PreAI: it only knows the base class.
        Base known = new Overriding();
        Try("Decide", () => known.Decide("yes"), type: typeof(Overriding));

        void Try(string name, Func<object> run, bool stays = true, int? calls = null, Type type = null)
        {
            type ??= typeof(Kinds);
            var timer = MethodTimer.For(type.GetMethods(Any).Concat<MethodBase>(type.GetConstructors(Any)).Single(method => method.Name == name));
            object before = run();
            // The hooks around a method are written for certain arguments only.
            bool fits = name is not ("ByReference" or "Reference" or "ReadOnlyReference" or "ASpan" or "Many" or "Add");
            Check.Equal(fits, MethodTimer.CanGoAround(timer.Method), name + " can be timed from outside");
            if (around && !fits)
            {
                Check.Throws<NotSupportedException>(() => timer.Hook(around), name);
                Check.True(!timer.IsHooked, name + " has no hook");
                return;
            }
            timer.Hook(around);
            Check.Equal(around, timer.IsOutside, name + " in the way it was asked for");
            try
            {
                timer.Start();
                object timed = run();
                timer.Stop();
                if (stays)
                    Check.Equal(before, timed, name);
                Check.True(timer.Calls > 0 && (calls == null || timer.Calls == calls) && timer.Nested == 0, $"{name}: {timer.Calls} calls, {timer.Nested} nested");
                long counted = timer.Calls;
                run();
                Check.Equal(counted, timer.Calls, name + " after the end");
            }
            finally
            {
                Check.True(timer.Unhook(), name + " can go");
            }
            ExpectNoHook(timer.Method);
            if (stays)
                Check.Equal(before, run(), name + " afterwards");
        }
    }

    public static void An_exception_passes_through_unchanged() => ThrowThrough(around: false);

    public static void And_from_outside() => ThrowThrough(around: true);

    static void ThrowThrough(bool around)
    {
        var thrown = new FormatException();
        using var timed = new Timed(((Action<Exception>)Throw).Method, around);
        for (int i = 1; i <= 3; i++)
        {
            Exception caught = null;
            try
            {
                Throw(thrown);
            }
            catch (FormatException e)
            {
                caught = e;
            }
            Check.True(ReferenceEquals(thrown, caught), "the same object");
            Check.Equal((i, 0), ((int)timed.Timer.Calls, (int)timed.Timer.Nested), "calls: the one before is over");
        }
    }

    public static void Recursion_counts_once()
    {
        using var timed = new Timed(((Func<int, int>)Deeper).Method);
        long start = Stopwatch.GetTimestamp();
        Check.Equal(5, Deeper(5), "result");
        double took = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Check.Equal((1L, 5L), (timed.Timer.Calls, timed.Timer.Nested), "one call with five inside");
        // Each of the six waits for 1 ms. Added up one by one that would be 21.
        Check.True(timed.Timer.RawMilliseconds >= 6 && timed.Timer.RawMilliseconds <= took, $"{timed.Timer.RawMilliseconds} ms of {took}");
        Deeper(0);
        Check.Equal((2L, 5L), (timed.Timer.Calls, timed.Timer.Nested), "a new call from outside");
    }

    public static void Allocated_bytes_are_exact()
    {
        using var timed = new Timed(((Func<int, byte[]>)Allocate).Method);
        long before = GC.GetAllocatedBytesForCurrentThread();
        byte[] bytes = Allocate(1000);
        long once = GC.GetAllocatedBytesForCurrentThread() - before;
        for (int i = 1; i < 100; i++)
            bytes = Allocate(1000);
        Check.True(bytes.Length == 1000 && once >= 1000, $"{once} bytes");
        Check.Equal(100 * once, timed.Timer.Bytes, "only what the method allocates, nothing of ours");
    }

    /// <summary>With fixed numbers, because real ones are never the same twice.</summary>
    public static void Our_share_is_taken_off()
    {
        var cost = new TimingCost(Inside: 0.5, Total: 2);
        Check.Equal(95.0, MethodTimer.WithoutUs(100, 10, 0, cost), "ten calls");
        Check.Equal(35.0, MethodTimer.WithoutUs(100, 10, 30, cost), "with thirty timed calls inside");
        Check.Equal(100.0, MethodTimer.WithoutUs(100, 10, 30, NoCost), "nothing to take off");
    }

    public static void A_known_busy_time_is_found() => Repeat(() =>
    {
        var cost = MethodTimer.MeasureCost();
        using var timed = new Timed(((Action<int>)Busy).Method);
        for (int i = 0; i < 200; i++)
            Busy(100);
        double mean = timed.Timer.Milliseconds(cost) / 200 * 1000, longest = timed.Timer.LongestMs(cost) * 1000;
        // Waiting ends with the first look at the clock after 100 us, and other programs can interrupt it.
        return (mean is > 99.8 and < 110 && longest >= mean, $"{mean:0.00} us instead of 100, longest {longest:0.0}");
    });

    /// <summary>
    /// ZenithFocus has hooks around some methods. From outside they are part of the time, whoever came first, and also those
    /// that another mod wants far outside.
    /// </summary>
    public static void From_outside_the_hooks_of_others_are_included() => Repeat(() =>
    {
        var method = ((Action<int>)Busy).Method;
        TimingCost cost = MethodTimer.MeasureCost(), costOutside = MethodTimer.MeasureCost(around: true);
        using var before = new Hook(method, (Action<int> original, int microseconds) => { original(microseconds); original(microseconds); }, new DetourConfig("OtherMod", 1_000_000));
        double inside = Mean(around: false, cost), outside = Mean(around: true, costOutside);
        return (inside is > 99.8 and < 110 && outside is > 299 and < 330, $"{inside:0.0} us inside instead of 100, {outside:0.0} outside instead of 300");

        double Mean(bool around, TimingCost cost)
        {
            var timer = MethodTimer.For(method);
            timer.Hook(around);
            try
            {
                using var after = new Hook(method, (Action<int> original, int microseconds) => { original(microseconds); Stopwatch wait = Stopwatch.StartNew(); while (wait.Elapsed.TotalMicroseconds < 50) { } });
                timer.Start();
                for (int i = 0; i < 100; i++)
                    Busy(100);
                timer.Stop();
                return timer.Milliseconds(cost) / timer.Calls * 1000;
            }
            finally
            {
                timer.Unhook();
            }
        }
    });

    public static void Short_methods_from_outside_come_out_right_too() => Repeat(() =>
    {
        const int Calls = 20_000;
        double without = Median(() => LoopWork(Calls, 200)) / Calls;
        var cost = MethodTimer.MeasureCost(around: true);
        var timer = MethodTimer.For(((Func<int, int>)Work).Method);
        timer.Hook(around: true);
        try
        {
            double mean = Median(() =>
            {
                timer.Start();
                LoopWork(Calls, 200);
                return timer.Milliseconds(cost) * 1e6;
            }) / Calls;
            return (Math.Abs(mean - without) < 12 + without * 0.1, $"{without:0} ns alone, {mean:0} timed from outside; our share is {MethodTimer.ToMs(cost.Inside) * 1e6:0} ns in it, {MethodTimer.ToMs(cost.Total) * 1e6:0} in all");
        }
        finally
        {
            timer.Unhook();
        }
    });

    /// <summary>The same loop without hooks says what is right. Here our share is larger than the method.</summary>
    public static void Short_methods_come_out_right_too() => Repeat(() =>
    {
        const int Calls = 20_000;
        string all = "";
        bool good = true;
        foreach (int rounds in new[] { 20, 200 })
        {
            double without = Median(() => LoopWork(Calls, rounds)) / Calls;
            var cost = MethodTimer.MeasureCost();
            using var timed = new Timed(((Func<int, int>)Work).Method);
            double mean = Median(() =>
            {
                timed.Timer.Start();
                LoopWork(Calls, rounds);
                return timed.Timer.Milliseconds(cost) * 1e6;
            }) / Calls;
            double raw = timed.Timer.RawMilliseconds * 1e6 / Calls;
            all += $"{without:0} ns alone, {mean:0} timed ({raw:0} with our share); ";
            // The loop around it takes a few ns as well.
            good &= Math.Abs(mean - without) < 12 + without * 0.1 && raw > mean;
        }
        return (good, all);
    });

    /// <summary>What happens when a method and another one that it calls often are timed together.</summary>
    public static void The_cost_of_timing_inside_is_taken_off_the_caller() => Repeat(() =>
    {
        const int Calls = 300;
        double without = Median(() => LoopOuter(Calls)) / Calls;
        var cost = MethodTimer.MeasureCost();
        using var outer = new Timed(((Func<int>)Outer).Method);
        using var inner = new Timed(((Func<int, int>)Work).Method);
        double raw = 0, mean = Median(() =>
        {
            outer.Timer.Start();
            inner.Timer.Start();
            LoopOuter(Calls);
            raw = outer.Timer.RawMilliseconds * 1e6 / Calls;
            return outer.Timer.Milliseconds(cost) * 1e6;
        }) / Calls;
        Check.Equal((300L, 30_000L), (outer.Timer.Calls, inner.Timer.Calls), "calls");
        // A hundred calls inside.
        return (Math.Abs(mean - without) < 1500 + without * 0.15 && raw - without > 2000, $"{without:0} ns alone, {mean:0} timed ({raw:0} with our share)");
    });

    public static void Our_share_is_printed_for_the_report()
    {
        var cost = MethodTimer.MeasureCost();
        double inside = MethodTimer.ToMs(cost.Inside) * 1e6, total = MethodTimer.ToMs(cost.Total) * 1e6;
        Console.WriteLine($"      our own share: {inside:0.0} ns inside a call, {total:0.0} ns in all");
        Check.True(inside > 1 && total >= inside && total < 2000, $"{inside} and {total}");
        ExpectNoHook(typeof(MethodTimer).GetMethod("Empty", Any));
    }

    public static void Another_thread_is_counted_and_keeps_the_hook()
    {
        using var menu = new Menu();
        var timer = MethodTimer.For(((Action)Shared).Method);
        var lines = new List<string>();
        var run = new MethodRun([timer.Method], seconds: 0.1);
        while (run.Update(lines.Add, lines.Add))
        {
            Shared();
            var thread = new Thread(Shared);
            thread.Start();
            thread.Join();
            run.CountUpdate();
        }
        Check.True(timer.IsHooked, "stays");
        Check.True(lines[1].Contains("Shared: 1.0 calls per update") && lines[1].Contains(" calls from other threads (calls from other threads are only counted"), "only the main thread is timed: " + lines[1]);
        Check.True(lines[^1].Contains("Shared stays until mods are reloaded"), lines[^1]);
        long others = timer.Others;
        timer.Start();
        Shared();
        Check.Equal((1L, others), (timer.Calls, timer.Others), "and can be used again");
        MethodTimer.RemoveAll();
        Check.True(!timer.IsHooked, "when mods are unloaded");
        ExpectNoHook(timer.Method);
        Shared();
        Check.Equal(1L, timer.Calls, "nobody counts");
    }

    public static void Names_are_found_the_way_the_profiler_prints_them()
    {
        Type[] types = [typeof(Kinds), typeof(SmallStruct), typeof(Kinds.Nested), typeof(OtherKinds.Kinds), typeof(Box<>), typeof(Derived)];
        Check.Equal("Static", Find("DrawTests.TimeTests+Kinds::Static"), "in full");
        Check.Equal("Static", Find("drawtests.timetests+kinds::static"), "the game makes commands small");
        Check.Equal("Static", Find("DrawTests.TimeTests/Kinds::Static"), "as Cecil writes it");
        Check.Equal("Add", Find("SmallStruct::Add"), "the end is enough");
        Check.Equal(".ctor", Find("TimeTests+Kinds::.ctor"), "constructor");
        Check.Equal("InNested", Find("Nested::InNested"), "nested");
        Check.Equal("Kinds::Static: Kinds can be DrawTests.TimeTests+Kinds or DrawTests.TimeTests+OtherKinds+Kinds", "Kinds::Static: " + Find("Kinds::Static"), "two of them");
        Check.Equal("put one of these numbers behind Overloaded: #1 (Int32), #2 (String), #3 (Int32&)", Find("Nested::Overloaded"), "overloads");
        Check.Equal("put one of these numbers behind Overloaded: #1 (Int32), #2 (String), #3 (Int32&)", Find("Nested::Overloaded#4"), "too many");
        Check.Equal("Overloaded", Find("Nested::Overloaded#2"), "the second");
        Check.Equal("DrawTests.TimeTests+Kinds+Nested::Overloaded(String)", MethodNames.Describe(MethodNames.Find("Nested::Overloaded#2", types, out _)), "with its parameters");
        Check.Equal("DrawTests.TimeTests+Derived does not have its own InBase. That code is in DrawTests.TimeTests+Base", Find("Derived::InBase"), "inherited");
        Check.Equal("DrawTests.TimeTests+Derived has no method Nowhere", Find("Derived::Nowhere"), "typing error");
        Check.Equal("no type Nobody in the game or a loaded mod", Find("Nobody::Nowhere"), "typing error in the type");
        Check.Equal("Kinds.Static: write it as Type::Method, as the profiler does", Find("Kinds.Static"), "without colons");
        Check.True(Find("Derived::OfAnyType").Contains("is generic"), "generic method");
        Check.True(Find("Box`1::Get").Contains("is generic"), "generic owner");
        Check.True(Find("Derived::Abstract").Contains("no code of its own"), "abstract");
        Check.True(MethodNames.Find("MethodTimer::Enter", [typeof(MethodTimer)], out string problem) == null && problem.Contains("used by the measurement itself"), "our own: " + problem);

        string Find(string text) => MethodNames.Find(text, types, out string problem)?.Name ?? problem;
    }

    public static void Methods_that_need_a_missing_mod_are_refused()
    {
        Check.True(MethodNames.Find("Keeper::Take", [CheckpointTests.TypeWithMissingMod()], out string problem) == null, "found");
        Check.True(problem.StartsWith("Keeper::Take needs a mod that is not there, so it cannot run: ") && problem.Contains("ModThatIsGone"), problem);
    }

    public static void It_says_what_may_be_missing()
    {
        Check.True(MethodNames.MayBeInlined(typeof(Base).GetMethod("InBase")), "a short one");
        Check.True(!MethodNames.MayBeInlined(typeof(Kinds).GetMethod("OwnTry", Any)), "exception handling");
        Check.True(!MethodNames.MayBeInlined(((Action<int>)Busy).Method), "NoInlining");
        Check.True(MethodNames.OnlyStarts(typeof(Kinds).GetMethod("Later", Any)) && MethodNames.OnlyStarts(typeof(Kinds).GetMethod("OneByOne", Any)), "the work is somewhere else");
        Check.True(!MethodNames.OnlyStarts(typeof(Kinds).GetMethod("Static", Any)), "an ordinary one");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ZenithFocuss_own_methods_are_left_alone()
    {
        using var game = new IdleOutlineTests.OutlineGame();
        var target = typeof(TileEdgeHighlight).GetMethod("CombineTileTargets", Any);
        Check.Equal("idle-outline", string.Join(", ", PatchSwitch.Watching(game.Guard, target)), "hooked");
        Check.Equal("", string.Join(", ", PatchSwitch.Watching(game.Guard, ((Action<int>)Busy).Method)), "not its business");
        Check.Equal("stand-in Active, idle-outline Active", PatchSwitch.Statuses(game.Guard), "statuses");
        // This is why.
        var timer = MethodTimer.For(target);
        timer.Hook();
        Check.True(PatchSwitch.Statuses(game.Guard).Contains("idle-outline AutoDisabled (ForeignIlEdit"), PatchSwitch.Statuses(game.Guard));
        timer.Unhook();
        Check.Equal("", string.Join(", ", PatchSwitch.Watching(game.Guard, target)), "off for good, nothing to lose");
    }

    public static void What_goes_wrong_is_in_the_log_with_its_place()
    {
        using var menu = new Menu();
        var method = typeof(Kinds).GetMethod("ByReference", Any);
        List<string> said = [], logged = [];
        Check.True(!new MethodRun([method], 0.1, new Dictionary<MethodBase, string> { [method] = "some-patch" }).Update(said.Add, logged.Add), "goes on");
        Check.Equal("time: cannot measure DrawTests.TimeTests+Kinds::ByReference, NotSupportedException: it takes or returns references, or too many arguments", string.Join("|", said), "said");
        Check.True(logged.Count == 1 && logged[0].StartsWith("time: System.NotSupportedException: ") && logged[0].Contains("at ZenithFocusLab.MethodTimer.Hook("), string.Join("|", logged));
        ExpectNoHook(method);
    }

    /// <summary>What the patch hooks is timed from outside, what it only counts on is left out, and the others are timed.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ZenithFocuss_patches_stay_on_and_do_not_stop_the_others()
    {
        using var game = new IdleOutlineTests.OutlineGame();
        using var menu = new Menu();
        Type[] types = [typeof(TileEdgeHighlight), typeof(TimeTests)];
        var run = MethodRun.Create(["TileEdgeHighlight::CombineTileTargets", "Nobody::Nowhere", "TileEdgeHighlight::PostUpdateDusts", "TimeTests::Busy"], types, game.Guard, 0.3, out string problem);
        // A patch gives up as well when somebody hooks what it calls in place of the original.
        var callee = typeof(Terraria.Graphics.TileBatch).GetMethod("Begin", Type.EmptyTypes);
        Check.Equal("idle-outline", string.Join(",", PatchSwitch.Watching(game.Guard, callee, hookAround: true).Where(id => id == "idle-outline")), "the method that is replaced");
        string leftOut = "no type Nobody in the game or a loaded mod. CalamityHunt.Common.Systems.TileEdgeHighlight::PostUpdateDusts is watched by idle-outline, which would turn itself off for good. /stlab hooks System.PostUpdateDusts times it without touching it";
        Check.Equal(leftOut, problem, "left out");
        var lines = new List<string>();
        while (run.Update(lines.Add, lines.Add))
        {
            game.Draw(1);
            Busy(10);
            run.CountUpdate();
            Check.Equal("stand-in Active, idle-outline Active", PatchSwitch.Statuses(game.Guard), "nothing turns itself off");
        }
        Check.True(lines[1].Contains("CombineTileTargets: 1.0 calls per update") && lines[1].Contains("timed from outside, so idle-outline of ZenithFocus and all other hooks around it are INCLUDED"), lines[1]);
        Check.True(lines[2].Contains("TimeTests::Busy: 1.0 calls per update") && !lines[2].Contains("outside"), lines[2]);
        Check.Equal("time: LEFT OUT: " + leftOut, lines[3], "in the result too");
        Check.Equal("stand-in Active, idle-outline Active", PatchSwitch.Statuses(game.Guard), "afterwards");
        Check.True(MethodRun.Create(["Nobody::Nowhere"], types, game.Guard, 1, out problem) == null && problem.StartsWith("no type Nobody"), "nothing left to time");
        ExpectNoHook(((Action<int>)Busy).Method);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void A_whole_run_counts_updates_and_frames_and_leaves_nothing_behind()
    {
        using var menu = new Menu();
        MethodBase[] methods = [((Action<int>)Busy).Method, ((Func<int, byte[]>)Allocate).Method, ((Func<int, int>)Deeper).Method];
        var lines = new List<string>();
        var run = new MethodRun(methods, seconds: 0.3);
        long start = Stopwatch.GetTimestamp();
        int updates = 0;
        while (run.Update(lines.Add, lines.Add))
        {
            Busy(100);
            Busy(100);
            Allocate(1000);
            Allocate(1000);
            run.CountUpdate();
            Frame();
            Frame();
            updates++;
            Check.True(Stopwatch.GetElapsedTime(start).TotalSeconds < 20, "it ends");
        }
        foreach (string line in lines)
            Console.WriteLine("      " + line);
        Check.Equal(5, lines.Count, "lines");
        int counted = int.Parse(lines[0].Split(' ')[1]);
        Check.True(counted > 10 && counted < updates, $"{counted} of {updates} updates, the first ones do not count");
        Check.True(lines[0].Contains($" {counted * 2} frames in "), "frames");
        Check.True(lines[1].Contains("TimeTests::Busy: 2.0 calls per update, 1.0 per frame. ") && lines[1].Contains(" 0 bytes each. "), "busy");
        Check.True(lines[2].Contains("TimeTests::Allocate: 2.0 calls per update, 1.0 per frame. ") && lines[2].Contains(" 1024 bytes each. "), "allocating");
        Check.True(lines[3].Contains("TimeTests::Deeper: never called"), "not called");
        foreach (var method in methods)
            ExpectNoHook(method);
        Check.True(FrameEvent() == null, "nobody counts frames");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void When_the_world_goes_away_the_hooks_wait_for_the_title_screen()
    {
        using var menu = new Menu();
        var method = ((Action<int>)Busy).Method;
        var lines = new List<string>();
        var run = new MethodRun([method], seconds: 60);
        Check.True(run.Update(lines.Add, lines.Add), "running");
        Main.menuMode = 10;
        run.Cancel();
        Check.True(run.Update(lines.Add, lines.Add) && DetourManager.GetDetourInfo(method).ILHooks.Any(), "saving the world");
        Check.Equal("time: nothing was measured, the world went away", string.Join(" | ", lines), "said once");
        Main.menuMode = MenuID.Title;
        Check.True(!run.Update(lines.Add, lines.Add), "over");
        ExpectNoHook(method);
        Check.Equal(1, lines.Count, "no more to say");

        Main.menuMode = 10;
        Check.True(!new MethodRun([method], 1).Update(lines.Add, lines.Add), "never starts there");
        ExpectNoHook(method);
        Main.menuMode = MenuID.Title;

        run = new MethodRun([method], seconds: 60);
        Check.True(run.Update(lines.Add, lines.Add), "running");
        run.Abort();
        MethodTimer.RemoveAll();
        ExpectNoHook(method);
        Check.True(FrameEvent() == null, "mods are unloaded in the middle of it");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void When_one_method_cannot_be_edited_no_hook_stays()
    {
        using var menu = new Menu();
        var lines = new List<string>();
        var fine = ((Action<int>)Busy).Method;
        Check.True(!new MethodRun([fine, typeof(Derived).GetMethod("Abstract")], 1).Update(lines.Add, lines.Add), "over at once");
        Check.True(lines.Count == 2 && lines[0].StartsWith("time: cannot measure DrawTests.TimeTests+Derived::Abstract, ") && lines[1].Contains("   at "), string.Join("|", lines));
        ExpectNoHook(fine);
        Check.True(FrameEvent() == null, "nobody counts frames");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void A_method_that_is_running_is_refused()
    {
        using var menu = new Menu();
        var lines = new List<string>();
        var method = ((Func<Action, bool>)RunInside).Method;
        RunInside(() => Check.True(!new MethodRun([method], 1).Update(lines.Add, lines.Add), "refused"));
        ExpectNoHook(method);
        Check.True(lines.Single().Contains("TimeTests::RunInside is running right now"), lines[0]);
        // With hooks it runs under another name.
        using (new Timed(method))
            RunInside(() => Check.True(TimeRun.IsRunning(method), "as an edited copy"));
        using (new Hook(method, (Func<Action, bool> original, Action inside) => original(inside)))
            RunInside(() => Check.True(TimeRun.IsRunning(method), "behind a hook"));
        Check.True(!TimeRun.IsRunning(method), "over");
    }

    /// <summary>The edit has to fit whatever a compiler or another mod produces. This tries it on code nobody wrote for it.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void It_fits_methods_all_over_the_game()
    {
        const int Wanted = 150;
        Type[] types = typeof(Main).Assembly.GetTypes();
        var names = types.SelectMany(type => type.GetMethods(Any).GroupBy(method => method.Name).SelectMany(group => Enumerable.Range(1, group.Count()).Select(number => $"{type.FullName}::{group.Key}#{number}"))).ToArray();
        var random = new Random(11);
        int done = 0;
        var failed = new List<string>();
        while (done < Wanted)
        {
            string name = names[random.Next(names.Length)];
            if (MethodNames.Find(name, types, out _) is not { } method)
                continue;
            try
            {
                // MonoMod itself cannot edit one in a thousand.
                using var nothing = new ILHook(method, _ => { });
            }
            catch (Exception)
            {
                continue;
            }
            var timer = MethodTimer.For(method);
            try
            {
                timer.Hook();
            }
            catch (Exception e)
            {
                failed.Add($"{name}: {e.GetType().Name} {e.Message}");
            }
            timer.Unhook();
            done++;
        }
        Check.Equal("", string.Join("\n", failed), $"failed of {names.Length} methods, {Wanted} tried");
    }

    /// <summary>The two methods this was made for.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void It_fits_the_methods_of_CalamityEntropy()
    {
        if (Mods.Find("CalamityEntropy") is not { } mod)
        {
            Console.WriteLine("      SKIPPED: CalamityEntropy is not installed");
            return;
        }
        var types = new[] { "CalamityEntropy.Common.EGlobalProjectile", "CalamityEntropy.Content.Buffs.DotBuff" }.Select(name => mod.GetType(name, true)).ToArray();
        // As typed into the chat.
        var preAi = MethodNames.Find("eglobalprojectile::preai", types, out string problem) ?? throw new Exception(problem);
        var byType = MethodNames.Find("dotbuff::instancebytype", types, out problem) ?? throw new Exception(problem);
        Check.Equal((false, false), (MethodNames.MayBeInlined(preAi), MethodNames.MayBeInlined(byType)), "no caller has a copy of them");
        using var one = new Timed(preAi);
        using var two = new Timed(byType);
        // No buffs are loaded here, so it returns an empty dictionary. PreAI needs a world and is only compiled.
        object result = byType.Invoke(null, null);
        Check.Equal((1L, 0), (two.Timer.Calls, ((System.Collections.ICollection)result).Count), "called");
        Check.True(two.Timer.Bytes > 50, $"{two.Timer.Bytes} bytes for a new dictionary");
    }

    // ---- What is timed ----

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void Busy(int microseconds)
    {
        long end = Stopwatch.GetTimestamp() + microseconds * Stopwatch.Frequency / 1_000_000;
        while (Stopwatch.GetTimestamp() < end)
        {
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Throw(Exception e) => throw e;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Deeper(int levels)
    {
        Busy(1000);
        return levels == 0 ? 0 : 1 + Deeper(levels - 1);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static byte[] Allocate(int size) => new byte[size];

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Shared()
    {
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool RunInside(Action action)
    {
        action();
        return true;
    }

    // Each step needs the result of the one before, so the time grows with the number of rounds.
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    static int Work(int rounds)
    {
        int value = rounds;
        for (int i = 0; i < rounds; i++)
            value = value * 31 + (value >> 7);
        return value;
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    static int Outer()
    {
        int sum = 0;
        for (int i = 0; i < 100; i++)
            sum += Work(100);
        return sum;
    }

    /// <summary>In nanoseconds.</summary>
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    static double LoopWork(int calls, int rounds)
    {
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < calls; i++)
            Work(rounds);
        return MethodTimer.ToMs(Stopwatch.GetTimestamp() - start) * 1e6;
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    static double LoopOuter(int calls)
    {
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < calls; i++)
            Outer();
        return MethodTimer.ToMs(Stopwatch.GetTimestamp() - start) * 1e6;
    }

    static double Median(Func<double> measure) => Enumerable.Range(0, 7).Select(_ => measure()).Order().ElementAt(3);

    /// <summary>Other programs disturb measurements, but not ten times in a row.</summary>
    internal static void Repeat(Func<(bool Good, string What)> measure)
    {
        string what = "";
        for (int i = 0; i < 10; i++)
        {
            (bool good, what) = measure();
            if (!good)
                continue;
            Console.WriteLine("      " + what);
            return;
        }
        throw new Exception(what);
    }

    internal static void ExpectNoHook(MethodBase method) => Check.True(!DetourManager.GetDetourInfo(method).IsDetoured, "nothing left on " + method.Name);

    static FieldInfo FrameField() => typeof(Main).GetField("OnPostDraw", BindingFlags.Static | BindingFlags.NonPublic);

    static Action<GameTime> FrameEvent() => (Action<GameTime>)FrameField().GetValue(null);

    internal static void Frame() => FrameEvent()?.Invoke(null);

    /// <summary>The title screen, where hooks may move.</summary>
    internal sealed class Menu : IDisposable
    {
        readonly (bool, int) _before = (Main.gameMenu, Main.menuMode);

        public Menu() => (Main.gameMenu, Main.menuMode) = (true, MenuID.Title);

        public void Dispose() => (Main.gameMenu, Main.menuMode) = _before;
    }

    sealed class Timed : IDisposable
    {
        public readonly MethodTimer Timer;

        public Timed(MethodBase method, bool around = false)
        {
            Timer = MethodTimer.For(method);
            Timer.Hook(around);
            Timer.Start();
        }

        public void Dispose()
        {
            Timer.Stop();
            Check.True(Timer.Unhook(), "hook out");
            ExpectNoHook(Timer.Method);
        }
    }

    /// <summary>Installed mods that can use each other, as in the game.</summary>
    internal static class Mods
    {
        static readonly Dictionary<string, Assembly> Loaded = [];

        /// <summary>As if no mod had any other.</summary>
        public static bool Alone;

        // Only looks among what is there. Asking the runtime to load it would come back here, forever.
        static Mods() => AppDomain.CurrentDomain.AssemblyResolve += (_, wanted) =>
        {
            string name = new AssemblyName(wanted.Name).Name;
            if (Alone)
                return null;
            // Those of InstalledMods can be unloaded, and the runtime does not let others refer to them.
            return AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(loaded => !loaded.IsCollectible && loaded.GetName().Name == name) ?? Find(name);
        };

        public static Assembly Find(string name) => Loaded.TryGetValue(name, out var known) ? known : Loaded[name] = RealGame.Mod(name);
    }

    struct SmallStruct
    {
        public int Value;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Add(int more) => Value += more;
    }

    static class OtherKinds
    {
        public static class Kinds
        {
            public static int Static() => 0;
        }
    }

    sealed class Overriding : Base
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override bool Decide(string answer) => answer == "yes";
    }

    abstract class Base
    {
        public virtual bool Decide(string answer) => false;

        public int InBase() => 1;
    }

    abstract class Derived : Base
    {
        public static T OfAnyType<T>(T value) => value;

        public abstract void Abstract();
    }

    sealed class Box<T>
    {
        public T Get() => default;
    }

    [method: MethodImpl(MethodImplOptions.NoInlining)]
    sealed class Kinds(int start)
    {
        public static int Runs;

        readonly int[] _values = [start, start + 1];
        Vector4 _vector = new(start);

        public static class Nested
        {
            public static int InNested() => 1;
            public static void Overloaded(int value) => _ = value;
            public static void Overloaded(string value) => _ = value;
            public static void Overloaded(ref int value) => value++;
        }

        public int Property
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get => _values[0];
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Nothing() => Runs++;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static string Static(int number, string text) => number + text;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public float Instance(float factor) => _values[1] * factor;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static string ByReference(ref int a, out decimal c, in SmallStruct small)
        {
            a += small.Value;
            c = a * 2;
            return "x" + a;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static (Vector4, decimal, string) BigStruct(int value) => (new Vector4(value), value * 1.5m, "big");

        [MethodImpl(MethodImplOptions.NoInlining)]
        public ref int Reference(int index) => ref _values[index];

        [MethodImpl(MethodImplOptions.NoInlining)]
        public ref readonly Vector4 ReadOnlyReference() => ref _vector;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public Span<int> ASpan() => _values;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static string Early(int value)
        {
            if (value < 0)
                return "negative";
            switch (value)
            {
                case 0:
                    return "zero";
                case 1:
                    return "one";
                case 2:
                case 3:
                    break;
                default:
                    for (int i = 0; i < value; i++)
                    {
                        if (i * i > value)
                            return "square " + i;
                    }
                    break;
            }
            return "end";
        }

        // The jump back goes to the first instruction.
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int StartsWithLoop(int value)
        {
            do
                value -= 2;
            while (value > 0);
            return value;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int OwnTry(string text)
        {
            try
            {
                if (text == null)
                    return -2;
                return int.Parse(text);
            }
            catch (FormatException)
            {
                return -1;
            }
            finally
            {
                Runs++;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void EndsWithHandler(int value)
        {
            try
            {
                Runs += 10 / value;
            }
            catch (DivideByZeroException)
            {
                Runs++;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static string Filter(int value)
        {
            try
            {
                throw new InvalidOperationException(value.ToString());
            }
            catch (InvalidOperationException e) when (e.Message == "1")
            {
                return "first";
            }
            catch (Exception)
            {
                return "second";
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int OnTheStack(int length)
        {
            Span<int> numbers = stackalloc int[length];
            for (int i = 0; i < length; i++)
                numbers[i] = i;
            int sum = 0;
            foreach (int number in numbers)
                sum += number;
            return sum;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static string Many(byte a, short b, int c, long d, float e, double f, uint g, ushort h, sbyte i, string j) => $"{a}{b}{c}{d}{e}{f}{g}{h}{i}{j}";

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static List<KeyValuePair<string, int>> Generic(string[] names) => names.Select(name => KeyValuePair.Create(name, name.Length)).ToList();

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static async Task<int> Later(int value)
        {
            await Task.Yield();
            return value;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static IEnumerable<int> OneByOne(int count)
        {
            for (int i = 0; i < count; i++)
                yield return i;
        }
    }
}
