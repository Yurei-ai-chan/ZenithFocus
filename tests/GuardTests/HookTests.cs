using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using MonoMod.Utils;
using ZenithFocus.Guard;

namespace GuardTests;

/// <summary>The guard with real MonoMod hooks on fake game classes.</summary>
static class HookTests
{
    static int _foreignCalls;
    static int _originalCallsSeenByForeignEdit;

    public static void Fake_loader_keeps_a_bool_on_the_stack_like_the_real_one()
    {
        using var copy = new DynamicMethodDefinition(FakePatch.ProjectileTarget.Find());
        Check.True(copy.Definition.Body.Instructions.Any(i => i.OpCode == OpCodes.Dup), "expected the dup shape");
    }

    public static void Install_switch_and_remove()
    {
        using var fake = new FakePatch();
        CallBoth(expectedDispatches: 0, fake);

        fake.Install();
        fake.Expect(PatchState.Standby, PatchReason.StillLoading);
        CallBoth(2, fake);
        Check.Equal(0, fake.Watched, "standby must use the original path");

        fake.Guard.FinishLoading();
        fake.Expect(PatchState.Active, PatchReason.None);
        CallBoth(2, fake);
        Check.Equal(1, fake.Watched, "active path used");

        fake.Guard.ApplySettings(_ => false);
        fake.Expect(PatchState.Standby, PatchReason.TurnedOff);
        CallBoth(2, fake);
        Check.Equal(1, fake.Watched, "switched off");
        Check.Equal(false, fake.Guard.NeedsReloadToEnable(FakePatch.Id), "hooks are still there");

        Check.Equal(true, fake.Guard.SetEnabled(FakePatch.Id, true), "known id");
        Check.Equal(false, fake.Guard.SetEnabled("no-such-id", true), "unknown id");
        fake.Expect(PatchState.Active, PatchReason.None);
        fake.Guard.SetEnabled(FakePatch.Id, false);
        fake.Expect(PatchState.Standby, PatchReason.TurnedOff);

        fake.Guard.ApplySettings(_ => true);
        fake.Expect(PatchState.Active, PatchReason.None);

        fake.Guard.UpdateHooks();
        fake.Expect(PatchState.Active, PatchReason.None);
        CallBoth(2, fake);
    }

    public static void Can_be_installed_again_after_removal()
    {
        for (int i = 0; i < 5; i++)
        {
            using (var fake = new FakePatch().InstallAndFinish())
                CallBoth(2, fake);
            ExpectNoHooks();
        }
    }

    public static void Off_and_safe_mode_install_nothing()
    {
        using (var off = new FakePatch().Install(enabled: false))
        {
            off.Guard.FinishLoading();
            off.Expect(PatchState.NotInstalled, PatchReason.TurnedOff);
            Check.Equal(true, off.Guard.NeedsReloadToEnable(FakePatch.Id), "needs a reload");
            off.Guard.ApplySettings(_ => true);
            off.Expect(PatchState.NotInstalled, PatchReason.TurnedOff);
            ExpectNoHooks();
        }
        using var safe = new FakePatch().Install(safeMode: true);
        safe.Guard.FinishLoading();
        safe.Expect(PatchState.NotInstalled, PatchReason.SafeMode);
        Check.Equal(false, safe.Guard.NeedsReloadToEnable(FakePatch.Id), "a reload alone does not help");
        ExpectNoHooks();
        CallBoth(0, safe);
    }

    public static void Unknown_fingerprint_needs_permission()
    {
        CallRedirect Unverified() => new(FakePatch.NpcTarget, FakePatch.NpcCallee, FakePatch.NpcDispatcher, "0000");
        using (var refused = new FakePatch(redirects: [Unverified()]).Install())
        {
            refused.Expect(PatchState.NotInstalled, PatchReason.UnknownFingerprint);
            ExpectNoHooks();
        }
        using var allowed = new FakePatch(redirects: [Unverified()]).Install(allowUnverified: true);
        allowed.Guard.FinishLoading();
        allowed.Expect(PatchState.Active, PatchReason.None);
    }

    public static void Wrong_target_shape_is_refused()
    {
        var twice = new MethodSpec(typeof(FakeNpc), nameof(FakeNpc.CallsInnerTwice), false, typeof(void));
        Refuse(PatchReason.EditSiteNotUnique, new(twice, FakePatch.NpcCallee, FakePatch.NpcDispatcher));
        Refuse(PatchReason.EditSiteNotUnique, new(FakePatch.NpcTarget, FakePatch.ProjectileCallee, ProjectileDispatcher()));

        Refuse(PatchReason.TargetMissing, new(new(typeof(FakeNpc), "Gone", false, typeof(void)), FakePatch.NpcCallee, FakePatch.NpcDispatcher));
        Refuse(PatchReason.TargetMissing, new(FakePatch.NpcTarget with { ReturnType = typeof(int) }, FakePatch.NpcCallee, FakePatch.NpcDispatcher));
        Refuse(PatchReason.TargetMissing, new(FakePatch.NpcTarget with { IsStatic = true }, FakePatch.NpcCallee, FakePatch.NpcDispatcher));
        Refuse(PatchReason.TargetMissing, new(FakePatch.NpcTarget with { Parameters = [typeof(int)] }, FakePatch.NpcCallee, FakePatch.NpcDispatcher));
        // A dispatcher that does not fit the stack must never get into the IL.
        Refuse(PatchReason.TargetMissing, new(FakePatch.NpcTarget, FakePatch.NpcCallee, ProjectileDispatcher()));

        static void Refuse(PatchReason reason, CallRedirect redirect)
        {
            using var fake = new FakePatch(redirects: [redirect]).Install(allowUnverified: true);
            fake.Expect(PatchState.NotInstalled, reason);
            ExpectNoHooks();
        }
    }

    public static void Second_redirect_failing_leaves_nothing_behind()
    {
        using var fake = new FakePatch(redirects:
        [
            new(FakePatch.NpcTarget, FakePatch.NpcCallee, FakePatch.NpcDispatcher),
            new(FakePatch.NpcTarget, FakePatch.NpcCallee, FakePatch.NpcDispatcher),
        ]).Install(allowUnverified: true);
        fake.Expect(PatchState.NotInstalled, PatchReason.CheckFailed);
        ExpectNoHooks();
    }

    public static void Known_conflicting_mod_blocks_installation()
    {
        using var fake = new FakePatch(conflicts: ["OtherMod", "BadMod"]).Install(loadedMod: "BadMod");
        fake.Expect(PatchState.NotInstalled, PatchReason.ConflictingMod);
        Check.Equal("BadMod", fake.Status.Detail, "detail");
        ExpectNoHooks();
    }

    public static void Disable_request_wins_over_enable_at_any_time()
    {
        using (var early = new FakePatch())
        {
            Check.True(early.Guard.Block(FakePatch.Id, "SomeMod"), "known id");
            early.Install();
            early.Guard.FinishLoading();
            early.Expect(PatchState.NotInstalled, PatchReason.DisabledByMod);
        }
        using (var loading = new FakePatch().Install())
        {
            loading.Guard.Block(FakePatch.Id, "SomeMod");
            loading.Guard.FinishLoading();
            loading.Expect(PatchState.Removed, PatchReason.DisabledByMod);
            ExpectNoHooks();
        }
        using var late = new FakePatch().InstallAndFinish();
        late.Guard.Block(FakePatch.Id, "SomeMod");
        late.Expect(PatchState.AutoDisabled, PatchReason.DisabledByMod);
        late.Guard.ApplySettings(_ => true);
        late.Guard.SetMultiplayer(true);
        late.Guard.SetMultiplayer(false);
        late.Expect(PatchState.AutoDisabled, PatchReason.DisabledByMod);
        Check.Equal(false, late.Guard.Block("no-such-id", "SomeMod"), "unknown id");
    }

    public static void Multiplayer_only_pauses_a_patch()
    {
        using (var fake = new FakePatch().InstallAndFinish())
        {
            fake.Guard.SetMultiplayer(true);
            fake.Expect(PatchState.Standby, PatchReason.Multiplayer);
            fake.Guard.UpdateHooks();
            fake.Expect(PatchState.Standby, PatchReason.Multiplayer);
            ExpectNoHooks();
            fake.Guard.SetMultiplayer(false);
            fake.Guard.UpdateHooks();
            fake.Expect(PatchState.Active, PatchReason.None);
            CallBoth(2, fake);
        }
        using var allowed = new FakePatch(allowedInMultiplayer: true).InstallAndFinish();
        allowed.Guard.SetMultiplayer(true);
        allowed.Expect(PatchState.Active, PatchReason.None);
    }

    public static void Exception_passes_through_unchanged_and_runs_once()
    {
        using var fake = new FakePatch().InstallAndFinish();
        var thrown = new InvalidOperationException("C:\\Users\\someone\\secret.txt");
        var npc = new FakeNpc { Throws = thrown };
        Exception caught = null;
        try
        {
            npc.VanillaAI();
        }
        catch (Exception e)
        {
            caught = e;
        }
        Check.True(ReferenceEquals(thrown, caught), "the same exception object must arrive");
        Check.True(caught.StackTrace.Contains("VanillaAI_Inner"), "the original stack must be kept");
        Check.Equal(1, npc.InnerCalls, "original runs once");
        Check.Equal(1, npc.Cleanups, "the caller's finally still runs");
        fake.Expect(PatchState.AutoDisabled, PatchReason.PatchException);
        Check.Equal(nameof(InvalidOperationException), fake.Status.Detail, "detail");
        Check.Equal(1, fake.Log.Count(line => line.Contains("VanillaAI_Inner")), "stack logged once");
        Check.True(!fake.Log.Any(line => line.Contains("someone") || line.Contains(":\\")), "no paths in the log");

        npc.Throws = null;
        npc.VanillaAI();
        Check.Equal(2, npc.InnerCalls, "works afterwards");
        Check.Equal(1, fake.Watched, "never the patched path again");

        fake.Guard.UpdateHooks();
        fake.Expect(PatchState.Removed, PatchReason.PatchException);
        ExpectNoHooks();
    }

    public static void Broken_log_does_not_replace_the_exception()
    {
        using var fake = new FakePatch().InstallAndFinish();
        fake.LogThrows = true;
        var thrown = new FormatException();
        Exception caught = null;
        try
        {
            new FakeNpc { Throws = thrown }.VanillaAI();
        }
        catch (Exception e)
        {
            caught = e;
        }
        fake.LogThrows = false;
        Check.True(ReferenceEquals(thrown, caught), "the same exception object must arrive");
        fake.Expect(PatchState.AutoDisabled, PatchReason.PatchException);
    }

    public static void Exception_in_standby_is_not_ours()
    {
        using var fake = new FakePatch().Install();
        try
        {
            new FakeNpc { Throws = new InvalidOperationException() }.VanillaAI();
        }
        catch (InvalidOperationException)
        {
        }
        fake.Expect(PatchState.Standby, PatchReason.StillLoading);
    }

    public static void Foreign_edit_before_install_is_refused()
    {
        using var foreign = new ILHook(FakePatch.NpcTarget.Find(), ForeignEdit);
        using var fake = new FakePatch().Install();
        fake.Expect(PatchState.NotInstalled, PatchReason.ForeignIlEdit);
        Check.Equal("FakeNpc.VanillaAI <- GuardTests", fake.Status.Detail, "names the owner");
        CallBoth(0, fake);
    }

    public static void Foreign_edit_after_install_sees_original_code_and_turns_us_off()
    {
        using var fake = new FakePatch().InstallAndFinish();
        _foreignCalls = _originalCallsSeenByForeignEdit = 0;
        using (var foreign = new ILHook(FakePatch.NpcTarget.Find(), ForeignEdit))
        {
            Check.Equal(1, _originalCallsSeenByForeignEdit, "the other mod must find the call it looks for");
            fake.Expect(PatchState.AutoDisabled, PatchReason.ForeignIlEdit);

            int dispatchedBefore = fake.Dispatched;
            var npc = new FakeNpc();
            npc.VanillaAI();
            Check.Equal(1, npc.InnerCalls, "original runs once");
            Check.Equal(1, _foreignCalls, "the other mod's edit works");
            Check.Equal(dispatchedBefore, fake.Dispatched, "we are out of the way");
        }
        fake.Guard.ApplySettings(_ => true);
        fake.Expect(PatchState.AutoDisabled, PatchReason.ForeignIlEdit);
        fake.Guard.UpdateHooks();
        fake.Expect(PatchState.Removed, PatchReason.ForeignIlEdit);
        ExpectNoHooks();
    }

    public static void Another_mods_failing_edit_stays_their_problem()
    {
        using var fake = new FakePatch().InstallAndFinish();
        Exception caught = null;
        try
        {
            using var foreign = new ILHook(FakePatch.NpcTarget.Find(), _ => throw new FormatException());
        }
        catch (Exception e)
        {
            caught = e;
        }
        Check.True(caught is FormatException, "they get their own exception");
        fake.Expect(PatchState.Active, PatchReason.None);
        CallBoth(2, fake);
        Check.Equal(1, HooksOn(FakePatch.NpcTarget), "only our hook is left");
    }

    public static void Foreign_edit_while_loading_ends_removed()
    {
        using var fake = new FakePatch().Install();
        using var foreign = new ILHook(FakePatch.NpcTarget.Find(), ForeignEdit);
        fake.Guard.FinishLoading();
        fake.Expect(PatchState.Removed, PatchReason.ForeignIlEdit);
        Check.Equal(1, HooksOn(FakePatch.NpcTarget), "only the other mod's hook is left");
    }

    public static void Any_hook_on_the_original_turns_us_off()
    {
        using (var fake = new FakePatch().InstallAndFinish())
        {
            using var foreign = new Hook(FakePatch.NpcCallee.Find(), ForeignWrapper);
            fake.Expect(PatchState.AutoDisabled, PatchReason.ForeignDetour);
            _foreignCalls = 0;
            CallBoth(2, fake);
            Check.Equal(1, _foreignCalls, "their hook still runs");
        }
        using (var fake = new FakePatch().InstallAndFinish())
        {
            using var foreign = new ILHook(FakePatch.ProjectileCallee.Find(), ForeignEdit);
            fake.Expect(PatchState.AutoDisabled, PatchReason.ForeignIlEdit);
        }
        using var early = new Hook(FakePatch.NpcCallee.Find(), ForeignWrapper);
        using var refused = new FakePatch().Install();
        refused.Expect(PatchState.NotInstalled, PatchReason.ForeignDetour);
    }

    public static void Recheck_finds_a_hook_whose_event_was_lost()
    {
        using var fake = new FakePatch().InstallAndFinish();
        Action<DetourInfo> failing = _ => throw new ArgumentException("like MonoModHooks.GetDetourList");
        using var foreign = new Hook(FakePatch.NpcCallee.Find(), ForeignWrapper, applyByDefault: false);
        DetourManager.DetourApplied += failing;
        try
        {
            foreign.Apply();
        }
        catch (ArgumentException)
        {
        }
        finally
        {
            DetourManager.DetourApplied -= failing;
        }
        Check.True(foreign.IsApplied, "the hook is in place although its event failed");
        fake.Expect(PatchState.Active, PatchReason.None);
        Check.Equal(false, fake.Guard.RecheckHooks(), "recheck reports it");
        fake.Expect(PatchState.AutoDisabled, PatchReason.ForeignDetour);
    }

    public static void Plain_hook_on_the_caller_is_fine()
    {
        using var fake = new FakePatch().InstallAndFinish();
        using var foreign = new Hook(FakePatch.NpcTarget.Find(), ForeignWrapper);
        fake.Expect(PatchState.Active, PatchReason.None);
        Check.True(fake.Guard.RecheckHooks(), "still clean");
        _foreignCalls = 0;
        CallBoth(2, fake);
        Check.Equal(1, _foreignCalls, "their hook runs around ours");
    }

    public static void Losing_our_own_hook_turns_us_off()
    {
        using var fake = new FakePatch().InstallAndFinish();
        // What tModLoader does to every hook of a mod before calling Mod.Unload.
        foreach (var method in new[] { FakePatch.NpcTarget, FakePatch.ProjectileTarget })
            DetourManager.GetDetourInfo(method.Find()).ILHooks.Single().Undo();
        fake.Expect(PatchState.AutoDisabled, PatchReason.HookLost);
        fake.Dispose();
        ExpectNoHooks();
        fake.Dispose();
    }

    public static void Nothing_reacts_after_dispose()
    {
        var fake = new FakePatch().InstallAndFinish();
        fake.Dispose();
        Check.Equal(false, fake.FlagIsSet, "flag");
        int lines = fake.Log.Count;
        using (new ILHook(FakePatch.NpcTarget.Find(), ForeignEdit))
        using (new Hook(FakePatch.NpcCallee.Find(), ForeignWrapper))
        {
        }
        fake.Guard.ApplySettings(_ => true);
        fake.Guard.SetMultiplayer(true);
        fake.Guard.SetMultiplayer(false);
        fake.Guard.RecheckHooks();
        fake.Guard.UpdateHooks();
        Check.Equal(false, fake.FlagIsSet, "flag stays off");
        Check.Equal(lines, fake.Log.Count, "events are unsubscribed");
        ExpectNoHooks();
    }

    public static void Dispatch_does_not_allocate()
    {
        using var fake = new FakePatch().InstallAndFinish();
        var npc = new FakeNpc();
        var projectile = new FakeProjectile { AiType = 5 };
        Loop(npc, projectile, 1000);
        // The runtime itself allocates a little while it re-optimises a loop, so take the best of a few rounds.
        long least = long.MaxValue;
        for (int round = 0; round < 5; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            Loop(npc, projectile, 10000);
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        Check.Equal(0L, least, "allocated bytes");
        Check.Equal(51000, fake.Watched, "measured the active path");

        static void Loop(FakeNpc npc, FakeProjectile projectile, int count)
        {
            for (int i = 0; i < count; i++)
            {
                npc.VanillaAI();
                FakeProjectileLoader.ProjectileAI(projectile);
            }
        }
    }

    /// <summary>
    /// The conditions change on other threads. The calls come from the thread that puts hooks in, also those of other
    /// mods: see PatchManager.UpdateHooks.
    /// </summary>
    public static void Every_call_runs_the_original_once_while_everything_changes()
    {
        for (int round = 0; round < 10; round++)
        {
            using var fake = new FakePatch().InstallAndFinish();
            var npc = new FakeNpc();
            int calls = 0;
            bool stop = false;
            var togglers = new Action<int>[]
            {
                i => fake.Guard.ApplySettings(_ => i % 2 == 0),
                i => fake.Guard.SetMultiplayer(i % 3 == 0),
                _ => fake.Guard.RecheckHooks(),
            }.Select(toggle => new Thread(() =>
            {
                for (int i = 0; !Volatile.Read(ref stop); i++)
                    toggle(i);
            })).ToList();
            togglers.ForEach(thread => thread.Start());

            Call(200);
            using (new ILHook(FakePatch.NpcTarget.Find(), ForeignEdit))
            {
                Check.Equal(PatchState.AutoDisabled, fake.Status.State, "off as soon as the other hook call returns");
                Check.Equal(false, fake.FlagIsSet, "flag");
                Call(200);
            }
            Call(200);
            fake.Guard.UpdateHooks();
            Call(200);
            Volatile.Write(ref stop, true);
            togglers.ForEach(thread => thread.Join());

            fake.Expect(PatchState.Removed, PatchReason.ForeignIlEdit);
            Check.Equal((calls, calls), (npc.InnerCalls, npc.Cleanups), "one original call per call");
            ExpectNoHooks();

            void Call(int times)
            {
                for (int i = 0; i < times; i++, calls++)
                {
                    npc.VanillaAI();
                    if (i % 20 == 0)
                        Thread.Yield();
                }
            }
        }
    }

    static void CallBoth(int expectedDispatches, FakePatch fake)
    {
        int before = fake.Dispatched;
        var npc = new FakeNpc();
        npc.VanillaAI();
        Check.Equal((1, 1), (npc.InnerCalls, npc.Cleanups), "npc");
        var projectile = new FakeProjectile { AiType = 7 };
        FakeProjectileLoader.ProjectileAI(projectile);
        Check.Equal((1, 7, 1, 1), (projectile.InnerCalls, projectile.TypeSeenByAi, projectile.Type, projectile.AfterCalls), "projectile");
        Check.Equal(expectedDispatches, fake.Dispatched - before, "dispatches");
    }

    static int HooksOn(MethodSpec method)
    {
        var info = DetourManager.GetDetourInfo(method.Find());
        return info.ILHooks.Count() + info.Detours.Count();
    }

    static void ExpectNoHooks()
    {
        foreach (var method in new[] { FakePatch.NpcTarget, FakePatch.NpcCallee, FakePatch.ProjectileTarget, FakePatch.ProjectileCallee })
            Check.Equal(0, HooksOn(method), "hooks left on " + method);
    }

    static MethodInfo ProjectileDispatcher() =>
        typeof(FakePatch).GetMethod("ProjectileAi", BindingFlags.NonPublic | BindingFlags.Static);

    static void ForeignEdit(ILContext il)
    {
        _originalCallsSeenByForeignEdit = il.Instrs.Count(i => i.MatchCallOrCallvirt(FakePatch.NpcCallee.Find()));
        new ILCursor(il).EmitCall(((Action)CountForeignCall).Method);
    }

    static void CountForeignCall() => Interlocked.Increment(ref _foreignCalls);

    static void ForeignWrapper(Action<FakeNpc> orig, FakeNpc npc)
    {
        CountForeignCall();
        orig(npc);
    }
}
