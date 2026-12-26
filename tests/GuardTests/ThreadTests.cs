using System;
using System.Linq;
using System.Threading;
using MonoMod.RuntimeDetour;
using ZenithFocus.Guard;

namespace GuardTests;

/// <summary>Hooks only move when nobody else can be in the hooked methods.</summary>
static class ThreadTests
{
    static bool _mayMove;

    public static void Patches_start_when_hooks_may_move_for_the_first_time()
    {
        using var fake = Create();
        _mayMove = false;
        fake.Install();
        // tModLoader calls this on its loading thread.
        Elsewhere(fake.Guard.FinishLoading);
        fake.Expect(PatchState.Standby, PatchReason.StillLoading);
        fake.Guard.UpdateHooks();
        fake.Expect(PatchState.Standby, PatchReason.StillLoading);
        Call(fake, dispatched: 1, watched: 0, "still loading");
        Check.True(!fake.Log.Any(line => line.StartsWith("Patches active")), "no summary yet");

        _mayMove = true;
        fake.Guard.UpdateHooks();
        fake.Expect(PatchState.Active, PatchReason.None);
        Call(fake, dispatched: 1, watched: 1, "started");
        Check.Equal(1, fake.Log.Count(line => line.StartsWith("Patches active: 1/1")), "one summary");
        fake.Guard.UpdateHooks();
        Check.Equal(1, fake.Log.Count, "nothing more to do");
    }

    public static void A_hook_that_came_after_the_setup_is_found_before_the_start()
    {
        using var fake = Create();
        _mayMove = false;
        fake.Install();
        fake.Guard.FinishLoading();
        using var foreign = new Hook(FakePatch.NpcCallee.Find(), (Action<FakeNpc> original, FakeNpc npc) => original(npc));
        _mayMove = true;
        fake.Guard.UpdateHooks();
        fake.Expect(PatchState.Removed, PatchReason.ForeignDetour);
        ExpectHooks(0);
    }

    public static void Without_an_installed_patch_loading_still_ends_with_a_summary()
    {
        using var fake = new FakePatch().Install(enabled: false);
        fake.Guard.FinishLoading();
        Check.Equal("Patches active: 0/1. fake: NotInstalled (TurnedOff)", fake.Log.Single(), "log");
    }

    public static void Until_hooks_may_move_only_the_flag_changes()
    {
        using var fake = Create().InstallAndFinish();
        _mayMove = false;
        fake.Guard.SetEnabled(FakePatch.Id, false);
        fake.Guard.UpdateHooks();
        fake.Expect(PatchState.Standby, PatchReason.TurnedOff);
        ExpectHooks(1);
        Call(fake, dispatched: 1, watched: 0, "off, with hooks");
        _mayMove = true;
        fake.Guard.UpdateHooks();
        ExpectHooks(0);

        _mayMove = false;
        fake.Guard.SetEnabled(FakePatch.Id, true);
        fake.Guard.UpdateHooks();
        fake.Expect(PatchState.Standby, PatchReason.None);
        ExpectHooks(0);
        Call(fake, dispatched: 0, watched: 0, "waits for its hooks");
        _mayMove = true;
        fake.Guard.UpdateHooks();
        fake.Expect(PatchState.Active, PatchReason.None);
        ExpectHooks(1);

        _mayMove = false;
        fake.Guard.Block(FakePatch.Id, "SomeMod");
        fake.Guard.UpdateHooks();
        fake.Expect(PatchState.AutoDisabled, PatchReason.DisabledByMod);
        ExpectHooks(1);
        Call(fake, dispatched: 1, watched: 0, "turned off, with hooks");
        _mayMove = true;
        fake.Guard.UpdateHooks();
        fake.Expect(PatchState.Removed, PatchReason.DisabledByMod);
        ExpectHooks(0);
    }

    public static void A_call_from_another_thread_keeps_the_hooks_where_they_are()
    {
        using var fake = new FakePatch().InstallAndFinish();
        int lines = fake.Log.Count;
        Call(fake, dispatched: 1, watched: 1, "own thread");
        Check.Equal(false, fake.Status.HooksStay, "nothing special about that");

        Elsewhere(() => Call(fake, dispatched: 1, watched: 1, "other thread"));
        Elsewhere(() => Call(fake, dispatched: 1, watched: 1, "other thread again"));
        Check.Equal(true, fake.Status.HooksStay, "noticed");
        Check.Equal("Active", fake.Status.ToString(), "the text for other mods stays the same");
        Check.Equal(lines + 1, fake.Log.Count, "said once");

        for (int i = 0; i < 3; i++)
        {
            fake.Guard.SetEnabled(FakePatch.Id, false);
            fake.Guard.UpdateHooks();
            fake.Expect(PatchState.Standby, PatchReason.TurnedOff);
            ExpectHooks(1);
            Call(fake, dispatched: 1, watched: 0, "off by its flag");
            fake.Guard.SetEnabled(FakePatch.Id, true);
            fake.Expect(PatchState.Active, PatchReason.None);
            fake.Guard.UpdateHooks();
            ExpectHooks(1);
            Call(fake, dispatched: 1, watched: 1, "on by its flag");
        }
        Check.Equal(lines + 1, fake.Log.Count, "nothing was moved");

        fake.Guard.Block(FakePatch.Id, "SomeMod");
        fake.Guard.UpdateHooks();
        fake.Expect(PatchState.AutoDisabled, PatchReason.DisabledByMod);
        ExpectHooks(1);
        Call(fake, dispatched: 1, watched: 0, "off for good, and the hooks still stay");

        // The code behind them goes away.
        fake.Dispose();
        ExpectHooks(0);
    }

    public static void Verify_mode_does_not_move_its_hooks_either()
    {
        using var fake = new FakeFilter(mayMoveHooks: () => _mayMove);
        _mayMove = true;
        fake.InstallAndFinish();
        Check.Equal(true, fake.Guard.SetVerifying(FakeFilter.Id, true), "on");
        _mayMove = false;
        Check.Equal((true, false), (fake.Guard.SetVerifying(FakeFilter.Id, false), FakeFilter.VerifyFlag), "off by its flag");
        Check.Equal(1, HooksOn(FakeFilter.TouchesSpec), "its hook stays");
        Check.Equal((false, false), (fake.Guard.SetVerifying(FakeFilter.Id, true), FakeFilter.VerifyFlag), "not now");
        _mayMove = true;
        Check.Equal(true, fake.Guard.SetVerifying(FakeFilter.Id, true), "on again");
        fake.Guard.KeepHooks(fake.Patch);
        Check.Equal(true, fake.Guard.SetVerifying(FakeFilter.Id, false), "off again");
        Check.Equal(1, HooksOn(FakeFilter.TouchesSpec), "stays from now on");
        Check.Equal(false, fake.Guard.SetVerifying(FakeFilter.Id, true), "never again");
        fake.Dispose();
        Check.Equal(0, HooksOn(FakeFilter.TouchesSpec), "gone with the patch");
    }

    /// <summary>What /stlab threads asks for.</summary>
    public static void The_guard_names_the_methods_whose_hooks_move()
    {
        using var fake = new FakePatch();
        Check.Equal("", Names(), "not installed");
        fake.InstallAndFinish();
        Check.Equal("fake VanillaAI, fake ProjectileAI", Names(), "installed");

        string Names() => string.Join(", ", fake.Guard.GetHookedMethods().Select(each => $"{each.Patch} {each.Method.Name}"));
    }

    static FakePatch Create()
    {
        _mayMove = true;
        return new FakePatch(mayMoveHooks: () => _mayMove);
    }

    static void Elsewhere(Action action)
    {
        Exception thrown = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                thrown = e;
            }
        });
        thread.Start();
        thread.Join();
        if (thrown != null)
            throw thrown;
    }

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
}
