using System;
using System.Linq;
using System.Threading;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using ZenithFocus.Guard;

namespace GuardTests;

/// <summary>Hooks are only in place while their patch runs. They come and go while a world is open.</summary>
static class SwitchTests
{
    static int _foreignCalls;

    public static void Hooks_leave_when_a_patch_stops_and_return_when_it_may_run()
    {
        using var fake = new FakePatch().InstallAndFinish();
        Pause(PatchReason.TurnedOff, stop: () => fake.Guard.SetEnabled(FakePatch.Id, false), go: () => fake.Guard.SetEnabled(FakePatch.Id, true));
        Pause(PatchReason.TurnedOff, stop: () => fake.Guard.ApplySettings(_ => false), go: () => fake.Guard.ApplySettings(_ => true));
        Pause(PatchReason.Multiplayer, stop: () => fake.Guard.SetMultiplayer(true), go: () => fake.Guard.SetMultiplayer(false));

        void Pause(PatchReason reason, Action stop, Action go)
        {
            stop();
            fake.Expect(PatchState.Standby, reason);
            Call(fake, watched: 0, "stops at once");
            fake.Guard.UpdateHooks();
            fake.Expect(PatchState.Standby, reason);
            ExpectHooks(0);
            Call(fake, dispatched: 0, watched: 0, "the original without us");
            Check.Equal(false, fake.Guard.NeedsReloadToEnable(FakePatch.Id), "no reload needed");

            go();
            fake.Expect(PatchState.Standby, PatchReason.None);
            Call(fake, dispatched: 0, watched: 0, "does not start without its hooks");
            fake.Guard.UpdateHooks();
            fake.Expect(PatchState.Active, PatchReason.None);
            ExpectHooks(1);
            Call(fake, watched: 1, "runs again");
        }
    }

    public static void Off_and_on_many_times()
    {
        using var fake = new FakePatch(redirects: [Reviewed()]).Install(allowUnverified: true);
        fake.Guard.FinishLoading();
        using var known = new ILHook(FakePatch.NpcTarget.Find(), KnownEdit);
        for (int i = 0; i < 100; i++)
        {
            fake.Guard.SetEnabled(FakePatch.Id, false);
            fake.Guard.UpdateHooks();
            fake.Expect(PatchState.Standby, PatchReason.TurnedOff);
            Check.Equal(1, HooksOn(FakePatch.NpcTarget), "only theirs");
            fake.Guard.SetEnabled(FakePatch.Id, true);
            fake.Guard.UpdateHooks();
            fake.Expect(PatchState.Active, PatchReason.None);
            Check.Equal(2, HooksOn(FakePatch.NpcTarget), "ours is back, once");
            _foreignCalls = 0;
            Call(fake, watched: 1, "runs again");
            Check.Equal(1, _foreignCalls, "their edit stays");
        }
        int lines = fake.Log.Count;
        using (new Hook(FakePatch.NpcCallee.Find(), ForeignWrapper))
            fake.Expect(PatchState.AutoDisabled, PatchReason.ForeignDetour);
        Check.Equal(lines + 1, fake.Log.Count, "noticed once, not once per round");
    }

    public static void Off_and_on_again_before_the_hooks_are_out_changes_nothing()
    {
        using var fake = new FakePatch().InstallAndFinish();
        fake.Guard.SetEnabled(FakePatch.Id, false);
        fake.Guard.SetEnabled(FakePatch.Id, true);
        fake.Expect(PatchState.Active, PatchReason.None);
        int lines = fake.Log.Count;
        fake.Guard.UpdateHooks();
        fake.Expect(PatchState.Active, PatchReason.None);
        ExpectHooks(1);
        Check.Equal(lines, fake.Log.Count, "nothing to do");
    }

    public static void A_hook_added_while_ours_are_out_is_noticed()
    {
        Noticed(PatchReason.ForeignIlEdit, () => new ILHook(FakePatch.NpcTarget.Find(), ForeignEdit));
        Noticed(PatchReason.ForeignIlEdit, () => new ILHook(FakePatch.NpcCallee.Find(), ForeignEdit));
        Noticed(PatchReason.ForeignDetour, () => new Hook(FakePatch.NpcCallee.Find(), ForeignWrapper));

        static void Noticed(PatchReason reason, Func<IDisposable> change)
        {
            using var fake = Paused();
            using (change())
            {
                fake.Expect(PatchState.AutoDisabled, reason);
                fake.Guard.SetMultiplayer(false);
                fake.Guard.UpdateHooks();
                fake.Expect(PatchState.Removed, reason);
                _foreignCalls = 0;
                Call(fake, dispatched: 0, watched: 0, "the original with their change");
                Check.Equal(1, _foreignCalls, "their change works");
            }
            // It stays off, also when the other hook is gone.
            fake.Guard.ApplySettings(_ => true);
            fake.Guard.UpdateHooks();
            fake.Expect(PatchState.Removed, reason);
            ExpectHooks(0);
        }
    }

    public static void A_hook_whose_event_got_lost_is_found_before_the_patch_starts_again()
    {
        using var fake = Paused();
        Action<DetourInfo> failing = _ => throw new ArgumentException("like MonoModHooks.GetDetourList");
        using var foreign = new Hook(FakePatch.NpcCallee.Find(), ForeignWrapper, applyByDefault: false);
        DetourManager.DetourApplied += failing;
        ApplyWithoutEvent(foreign.Apply);
        DetourManager.DetourApplied -= failing;
        fake.Expect(PatchState.Standby, PatchReason.Multiplayer);
        fake.Guard.SetMultiplayer(false);
        fake.Guard.UpdateHooks();
        fake.Expect(PatchState.AutoDisabled, PatchReason.ForeignDetour);
        Check.Equal(0, HooksOn(FakePatch.NpcTarget), "ours never came back");
        fake.Guard.UpdateHooks();
        fake.Expect(PatchState.Removed, PatchReason.ForeignDetour);
    }

    public static void A_reviewed_edit_may_come_first_later_or_while_ours_is_out()
    {
        using (new ILHook(FakePatch.NpcTarget.Find(), KnownEdit))
        using (var fake = Install())
            Works(fake);
        using (var fake = Install())
        using (new ILHook(FakePatch.NpcTarget.Find(), KnownEdit))
        {
            Works(fake);
            fake.Guard.SetMultiplayer(true);
            fake.Guard.UpdateHooks();
            using var another = new ILHook(FakePatch.NpcTarget.Find(), Edits.KnownEdit);
            fake.Guard.SetMultiplayer(false);
            fake.Guard.UpdateHooks();
            Works(fake);
        }
        ExpectHooks(0);

        static FakePatch Install()
        {
            var fake = new FakePatch(redirects: [Reviewed()]).Install(allowUnverified: true);
            fake.Guard.FinishLoading();
            return fake;
        }

        static void Works(FakePatch fake)
        {
            fake.Expect(PatchState.Active, PatchReason.None);
            Check.True(fake.Guard.RecheckHooks(), "still clean");
            _foreignCalls = 0;
            Call(fake, watched: 1, "ours works");
            Check.Equal(1, _foreignCalls, "theirs works");
        }
    }

    /// <summary>The name is the one we know, but the code is not the code that was read.</summary>
    public static void A_reviewed_edit_that_was_changed_counts_as_foreign()
    {
        using (new ILHook(FakePatch.NpcTarget.Find(), Updated.KnownEdit))
        using (var refused = new FakePatch(redirects: [Reviewed()]).Install(allowUnverified: true))
        {
            refused.Expect(PatchState.NotInstalled, PatchReason.UncheckedModVersion);
            Check.Equal("GuardTests", refused.Guard.GetStatus(FakePatch.Id).Value.Detail, "names the mod");
            Check.Equal(1, HooksOn(FakePatch.NpcTarget), "only theirs");
        }

        using var fake = new FakePatch(redirects: [Reviewed()]).Install(allowUnverified: true);
        fake.Guard.FinishLoading();
        using (new ILHook(FakePatch.NpcTarget.Find(), Updated.KnownEdit))
        {
            fake.Expect(PatchState.AutoDisabled, PatchReason.UncheckedModVersion);
            Check.Equal("GuardTests", fake.Guard.GetStatus(FakePatch.Id).Value.Detail, "names the mod");
            _foreignCalls = 0;
            Call(fake, dispatched: 0, watched: 0, "the original at once");
            Check.Equal(1, _foreignCalls, "their edit works");
            fake.Guard.UpdateHooks();
            Check.Equal(1, HooksOn(FakePatch.NpcTarget), "only theirs");
        }
    }

    /// <summary>Somebody read it, but not well enough.</summary>
    public static void A_reviewed_edit_that_leaves_us_no_single_call_is_noticed()
    {
        using (new ILHook(FakePatch.NpcTarget.Find(), CallTwice.KnownEdit))
        using (var refused = new FakePatch(redirects: [Reviewed()]).Install(allowUnverified: true))
        {
            refused.Expect(PatchState.NotInstalled, PatchReason.CheckFailed);
            Check.Equal(1, HooksOn(FakePatch.NpcTarget), "only theirs");
        }

        using var fake = new FakePatch(redirects: [Reviewed()]).Install(allowUnverified: true);
        fake.Guard.FinishLoading();
        // MonoMod runs edits with a priority first, no matter when they were added.
        using (new ILHook(FakePatch.NpcTarget.Find(), CallTwice.KnownEdit, new DetourConfig("early", priority: 1)))
        {
            fake.Expect(PatchState.AutoDisabled, PatchReason.EditSiteNotUnique);
            int before = fake.Dispatched;
            var npc = new FakeNpc();
            npc.VanillaAI();
            Check.Equal((2, 0), (npc.InnerCalls, fake.Dispatched - before), "their version of the original runs");
        }
        fake.Guard.UpdateHooks();
        ExpectHooks(0);

        using (var unaware = new FakePatch(redirects: [Reviewed()]).Install(allowUnverified: true))
        using (var edit = new ILHook(FakePatch.NpcTarget.Find(), CallTwice.KnownEdit, new DetourConfig("early", priority: 1), applyByDefault: false))
        {
            unaware.Guard.FinishLoading();
            Action<ILHookInfo> failing = _ => throw new ArgumentException("like MonoModHooks.GetDetourList");
            DetourManager.ILHookApplied += failing;
            ApplyWithoutEvent(edit.Apply);
            DetourManager.ILHookApplied -= failing;
            unaware.Expect(PatchState.Active, PatchReason.None);
            Check.Equal(false, unaware.Guard.RecheckHooks(), "found without the event");
            unaware.Expect(PatchState.AutoDisabled, PatchReason.EditSiteNotUnique);
        }

        using var paused = new FakePatch(redirects: [Reviewed()]).Install(allowUnverified: true);
        paused.Guard.SetMultiplayer(true);
        paused.Guard.FinishLoading();
        using (new ILHook(FakePatch.NpcTarget.Find(), CallTwice.KnownEdit))
        {
            paused.Expect(PatchState.Standby, PatchReason.Multiplayer);
            paused.Guard.SetMultiplayer(false);
            paused.Guard.UpdateHooks();
            paused.Expect(PatchState.AutoDisabled, PatchReason.CheckFailed);
            paused.Guard.UpdateHooks();
            Check.Equal(1, HooksOn(FakePatch.NpcTarget), "only theirs");
        }
    }

    public static void A_failing_patch_gets_rid_of_its_hooks_in_the_world()
    {
        using var fake = new FakePatch().InstallAndFinish();
        try
        {
            new FakeNpc { Throws = new FormatException() }.VanillaAI();
        }
        catch (FormatException)
        {
        }
        fake.Expect(PatchState.AutoDisabled, PatchReason.PatchException);
        ExpectHooks(1);
        fake.Guard.UpdateHooks();
        fake.Expect(PatchState.Removed, PatchReason.PatchException);
        ExpectHooks(0);
        fake.Guard.ApplySettings(_ => true);
        fake.Guard.UpdateHooks();
        fake.Expect(PatchState.Removed, PatchReason.PatchException);
        ExpectHooks(0);
    }

    public static void Nothing_moves_while_mods_load()
    {
        using var fake = new FakePatch().Install();
        fake.Guard.SetMultiplayer(true);
        fake.Guard.SetMultiplayer(false);
        fake.Guard.UpdateHooks();
        fake.Expect(PatchState.Standby, PatchReason.StillLoading);
        ExpectHooks(1);

        // Turned off by the time loading ends.
        fake.Guard.ApplySettings(_ => false);
        fake.Guard.UpdateHooks();
        ExpectHooks(1);
        fake.Guard.FinishLoading();
        fake.Expect(PatchState.Standby, PatchReason.TurnedOff);
        ExpectHooks(0);
    }

    public static void What_was_off_at_load_still_needs_a_reload()
    {
        using var fake = new FakePatch().Install(enabled: false);
        fake.Guard.FinishLoading();
        fake.Guard.ApplySettings(_ => true);
        fake.Guard.UpdateHooks();
        fake.Expect(PatchState.NotInstalled, PatchReason.TurnedOff);
        ExpectHooks(0);
        Check.Equal(true, fake.Guard.NeedsReloadToEnable(FakePatch.Id), "needs a reload");
    }

    public static void A_patch_without_hooks_can_be_off_for_a_moment()
    {
        bool active = false;
        using var guard = new PatchManager(_ => { }, _ => { });
        guard.Register(new Patch("no-hooks", [], value => active = value) { Dependencies = [new Dependency(FakePatch.NpcTarget)] });
        guard.ApplySettings(_ => true);
        guard.Install(new InstallOptions(false, true, _ => false));
        guard.FinishLoading();
        for (int i = 0; i < 3; i++)
        {
            guard.ApplySettings(_ => false);
            guard.UpdateHooks();
            Check.Equal((false, false, "Standby (TurnedOff)"), (active, guard.NeedsReloadToEnable("no-hooks"), Status()), "off");
            guard.ApplySettings(_ => true);
            guard.UpdateHooks();
            Check.Equal((true, "Active"), (active, Status()), "on");
        }
        guard.ApplySettings(_ => false);
        guard.UpdateHooks();
        using (new ILHook(FakePatch.NpcTarget.Find(), ForeignEdit))
            Check.Equal("AutoDisabled (ForeignIlEdit: FakeNpc.VanillaAI <- GuardTests)", Status(), "watches while it is off");

        string Status() => guard.GetStatus("no-hooks").Value.ToString();
    }

    public static void Stopping_ends_verify_mode()
    {
        using var fake = new FakeFilter().InstallAndFinish();
        Check.True(fake.Guard.SetVerifying(FakeFilter.Id, true), "verify mode");
        fake.Guard.SetEnabled(FakeFilter.Id, false);
        Check.Equal(false, fake.Guard.SetVerifying(FakeFilter.Id, true), "nothing runs, so there is nothing to verify");
        fake.Guard.UpdateHooks();
        Check.Equal((false, 0), (FakeFilter.VerifyFlag, HooksOn(FakeFilter.TouchesSpec)), "verify mode is over");
        Check.Equal(false, fake.Guard.SetVerifying(FakeFilter.Id, true), "not without the other hooks");
        fake.Guard.SetEnabled(FakeFilter.Id, true);
        fake.Guard.UpdateHooks();
        Check.Equal((false, 0), (FakeFilter.VerifyFlag, HooksOn(FakeFilter.TouchesSpec)), "and does not come back by itself");
        fake.Expect(PatchState.Active, PatchReason.None);
    }

    public static void Losing_a_hook_still_counts_after_a_pause()
    {
        using var fake = new FakePatch().InstallAndFinish();
        fake.Guard.SetMultiplayer(true);
        fake.Guard.UpdateHooks();
        fake.Guard.SetMultiplayer(false);
        fake.Guard.UpdateHooks();
        fake.Expect(PatchState.Active, PatchReason.None);
        DetourManager.GetDetourInfo(FakePatch.NpcTarget.Find()).ILHooks.Single().Undo();
        fake.Expect(PatchState.AutoDisabled, PatchReason.HookLost);
    }

    public static void Nothing_starts_after_dispose()
    {
        using var fake = Paused();
        fake.Guard.SetMultiplayer(false);
        fake.Dispose();
        fake.Guard.UpdateHooks();
        ExpectHooks(0);
        Check.Equal(false, fake.FlagIsSet, "flag");
    }

    /// <summary>
    /// All calls come from the thread that moves the hooks. With callers on other threads this test crashed now and then,
    /// and so does MonoMod alone: see PatchManager.UpdateHooks.
    /// </summary>
    public static void Every_call_runs_the_original_once_while_hooks_come_and_go()
    {
        using var fake = new FakePatch().InstallAndFinish();
        var npc = new FakeNpc();
        int calls = 0;
        bool stop = false;
        // Anyone may change the conditions at any time.
        var threads = Enumerable.Range(0, 2).Select(index => new Thread(() =>
        {
            for (int i = index; !Volatile.Read(ref stop); i++)
            {
                fake.Guard.SetEnabled(FakePatch.Id, i % 2 == 0);
                fake.Guard.RecheckHooks();
            }
        })).ToList();
        threads.ForEach(thread => thread.Start());
        for (int i = 0; i < 300; i++)
        {
            fake.Guard.SetMultiplayer(i % 3 == 0);
            fake.Guard.UpdateHooks();
            for (int call = 0; call < 20; call++, calls++)
                npc.VanillaAI();
            Thread.Yield();
        }
        Volatile.Write(ref stop, true);
        threads.ForEach(thread => thread.Join());
        Check.Equal((calls, calls), (npc.InnerCalls, npc.Cleanups), "one original call per call");
        Check.Equal(false, fake.Status.HooksStay, "nobody else called it");

        fake.Guard.SetMultiplayer(false);
        fake.Guard.SetEnabled(FakePatch.Id, true);
        fake.Guard.UpdateHooks();
        fake.Expect(PatchState.Active, PatchReason.None);
        ExpectHooks(1);
    }

    static CallRedirect Reviewed() =>
        new(FakePatch.NpcTarget, FakePatch.NpcCallee, FakePatch.NpcDispatcher) 
        {
            AllowedEdits =
            [
                Review.Of(((Delegate)KnownEdit).Method), Review.Of(((Delegate)Edits.KnownEdit).Method), Review.Of(((Delegate)CallTwice.KnownEdit).Method),
                new("GuardTests", "GuardTests.SwitchTests+Updated", "KnownEdit", "fingerprint of the old version"),
            ],
        };

    /// <summary>A patch that runs in single player only, during a multiplayer game.</summary>
    static FakePatch Paused()
    {
        var fake = new FakePatch().InstallAndFinish();
        fake.Guard.SetMultiplayer(true);
        fake.Guard.UpdateHooks();
        ExpectHooks(0);
        return fake;
    }

    static void ApplyWithoutEvent(Action apply)
    {
        try
        {
            apply();
        }
        catch (ArgumentException)
        {
        }
    }

    static void Call(FakePatch fake, int watched, string what) => Call(fake, 1, watched, what);

    static void Call(FakePatch fake, int dispatched, int watched, string what)
    {
        var before = (fake.Dispatched, fake.Watched);
        var npc = new FakeNpc();
        npc.VanillaAI();
        Check.Equal((1, 1), (npc.InnerCalls, npc.Cleanups), what + ": original");
        Check.Equal((dispatched, watched), (fake.Dispatched - before.Dispatched, fake.Watched - before.Watched), what);
    }

    static void ExpectHooks(int each)
    {
        foreach (var method in new[] { FakePatch.NpcTarget, FakePatch.ProjectileTarget })
            Check.Equal(each, HooksOn(method), "hooks on " + method);
    }

    static int HooksOn(MethodSpec method)
    {
        var info = DetourManager.GetDetourInfo(method.Find());
        return info.ILHooks.Count() + info.Detours.Count();
    }

    // ---- What other mods do ----

    static void ForeignEdit(ILContext il) => new ILCursor(il).EmitCall(((Action)Count).Method);

    static void KnownEdit(ILContext il) => ForeignEdit(il);

    static class Edits
    {
        public static void KnownEdit(ILContext il)
        {
        }
    }

    static class Updated
    {
        public static void KnownEdit(ILContext il) => ForeignEdit(il);
    }

    static class CallTwice
    {
        public static void KnownEdit(ILContext il)
        {
            var cursor = new ILCursor(il);
            cursor.GotoNext(MoveType.After, i => i.MatchCallOrCallvirt(FakePatch.NpcCallee.Find()));
            cursor.EmitLdarg0();
            cursor.EmitCall(FakePatch.NpcCallee.Find());
        }
    }

    static void ForeignWrapper(Action<FakeNpc> orig, FakeNpc npc)
    {
        Count();
        orig(npc);
    }

    static void Count() => Interlocked.Increment(ref _foreignCalls);
}
