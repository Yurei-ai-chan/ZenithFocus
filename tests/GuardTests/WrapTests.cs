using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using ZenithFocus.Guard;

namespace GuardTests;

/// <summary>Same shape as Projectile.Damage: asks a question, then relies on another method.</summary>
sealed class FakeShot
{
    public int Hits;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Damage(int target)
    {
        if (FakeQuestions.CanHit(this, target) && Touches(target))
            Hits++;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool Touches(int target) => target > 0;
}

static class FakeQuestions
{
    public static int Asked;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool CanHit(FakeShot shot, int target)
    {
        Asked++;
        return target != 13;
    }
}

/// <summary>Two wraps, a dependency, and a third wrap in verify mode. See Adapters/V144/HitFilter.</summary>
sealed class FakeFilter : IDisposable
{
    public const string Id = "fake-filter";

    static volatile bool _active;
    static volatile bool _verifying;
    public static int Damages, Skipped, Checked;

    public static readonly MethodSpec DamageSpec = new(typeof(FakeShot), "Damage", false, typeof(void), typeof(int));
    public static readonly MethodSpec TouchesSpec = new(typeof(FakeShot), "Touches", false, typeof(bool), typeof(int));
    public static readonly MethodSpec CanHitSpec = new(typeof(FakeQuestions), "CanHit", true, typeof(bool), typeof(FakeShot), typeof(int));
    public static readonly MethodInfo CanHitHook = ((Func<Func<FakeShot, int, bool>, FakeShot, int, bool>)CanHit).Method;

    public readonly List<string> Log = [];
    public readonly PatchManager Guard;
    public readonly Patch Patch;
    public readonly Dependency Touching;

    public FakeFilter(Wrap[] wraps = null, Dependency[] dependencies = null, Wrap[] verifyWraps = null, Func<bool> mayMoveHooks = null)
    {
        Damages = Skipped = Checked = 0;
        Guard = new PatchManager(Log.Add, Log.Add, mayMoveHooks);
        Touching = new Dependency(TouchesSpec, Print(TouchesSpec)) { AllowedHooks = WrapTests.ReviewedHooks };
        Patch = new Patch(Id, [], active => _active = active)
        {
            Wraps = wraps ??
            [
                new Wrap(CanHitSpec, CanHitHook, Print(CanHitSpec)),
                new Wrap(DamageSpec, ((Action<Action<FakeShot, int>, FakeShot, int>)Damage).Method, Print(DamageSpec)),
            ],
            Dependencies = dependencies ?? [Touching],
            VerifyWraps = verifyWraps ?? [new Wrap(TouchesSpec, ((Func<Func<FakeShot, int, bool>, FakeShot, int, bool>)Touches).Method, Print(TouchesSpec))],
            SetVerifying = verifying => _verifying = verifying,
        };
        Guard.Register(Patch);
    }

    public static bool VerifyFlag => _verifying;

    public PatchStatus Status => Guard.GetStatus(Id).Value;

    public FakeFilter Install(bool allowUnverified = false)
    {
        Guard.ApplySettings(_ => true);
        Guard.Install(new InstallOptions(false, allowUnverified, _ => false));
        return this;
    }

    public FakeFilter InstallAndFinish()
    {
        Install();
        Guard.FinishLoading();
        Expect(PatchState.Active, PatchReason.None);
        return this;
    }

    public void Expect(PatchState state, PatchReason reason)
    {
        Check.Equal((state, reason), (Status.State, Status.Reason), "status");
        Check.Equal(state == PatchState.Active, _active, "flag");
    }

    public void Dispose() => Guard.Dispose();

    static string Print(MethodSpec method) => IlFingerprint.Compute(method.Find());

    static void Damage(Action<FakeShot, int> original, FakeShot shot, int target)
    {
        Damages++;
        original(shot, target);
    }

    static bool CanHit(Func<FakeShot, int, bool> original, FakeShot shot, int target)
    {
        if (!_active || _verifying || target > 0)
            return original(shot, target);
        Skipped++;
        return false;
    }

    static bool Touches(Func<FakeShot, int, bool> original, FakeShot shot, int target)
    {
        Checked++;
        return original(shot, target);
    }
}

/// <summary>Plain hooks around whole methods, methods a patch only relies on, and verify mode.</summary>
static class WrapTests
{
    static int _foreignCalls;

    public static void Wraps_go_in_work_and_leave_nothing_behind()
    {
        using var fake = new FakeFilter();
        Shoot(asked: 3, hits: 1);
        Check.Equal(0, FakeFilter.Damages, "not hooked yet");

        fake.Install();
        fake.Expect(PatchState.Standby, PatchReason.StillLoading);
        Shoot(asked: 3, hits: 1);
        Check.Equal((3, 0), (FakeFilter.Damages, FakeFilter.Skipped), "standby runs the original");

        fake.Guard.FinishLoading();
        fake.Expect(PatchState.Active, PatchReason.None);
        Shoot(asked: 2, hits: 1);
        Check.Equal((6, 1), (FakeFilter.Damages, FakeFilter.Skipped), "active");

        fake.Guard.SetEnabled(FakeFilter.Id, false);
        fake.Expect(PatchState.Standby, PatchReason.TurnedOff);
        Shoot(asked: 3, hits: 1);

        fake.Guard.UpdateHooks();
        fake.Expect(PatchState.Standby, PatchReason.TurnedOff);
        ExpectNoHooks();
        Shoot(asked: 3, hits: 1);
        Check.Equal(9, FakeFilter.Damages, "unhooked");

        fake.Guard.SetEnabled(FakeFilter.Id, true);
        fake.Guard.UpdateHooks();
        fake.Expect(PatchState.Active, PatchReason.None);
        Shoot(asked: 2, hits: 1);
        Check.Equal(12, FakeFilter.Damages, "hooked again");
    }

    public static void Wrong_shape_or_code_is_refused()
    {
        Refuse(PatchReason.TargetMissing, new Wrap(FakeFilter.CanHitSpec with { Name = "Gone" }, FakeFilter.CanHitHook));
        Refuse(PatchReason.TargetMissing, new Wrap(FakeFilter.CanHitSpec with { ReturnType = typeof(int) }, FakeFilter.CanHitHook));
        // Hooks that do not fit: another method's hook, no original in front, an original with other arguments, an instance method.
        Refuse(PatchReason.TargetMissing, new Wrap(FakeFilter.DamageSpec, FakeFilter.CanHitHook));
        Refuse(PatchReason.TargetMissing, new Wrap(FakeFilter.CanHitSpec, FakeFilter.CanHitSpec.Find()));
        Refuse(PatchReason.TargetMissing, new Wrap(FakeFilter.CanHitSpec, ((Func<Func<int, FakeShot, bool>, FakeShot, int, bool>)Swapped).Method));
        Refuse(PatchReason.TargetMissing, new Wrap(FakeFilter.CanHitSpec, typeof(WrongHook).GetMethod("CanHit")));
        Refuse(PatchReason.UnknownFingerprint, new Wrap(FakeFilter.CanHitSpec, FakeFilter.CanHitHook, "0000"), allowUnverified: false);

        using (var fake = new FakeFilter(dependencies: [new Dependency(FakeFilter.TouchesSpec, "0000")]).Install())
            fake.Expect(PatchState.NotInstalled, PatchReason.UnknownFingerprint);
        using (var fake = new FakeFilter(dependencies: [new Dependency(FakeFilter.TouchesSpec with { IsStatic = true })]).Install())
            fake.Expect(PatchState.NotInstalled, PatchReason.TargetMissing);
        using (var fake = new FakeFilter(verifyWraps: [new Wrap(FakeFilter.DamageSpec, FakeFilter.CanHitHook)]).Install(allowUnverified: true))
            fake.Expect(PatchState.NotInstalled, PatchReason.TargetMissing);
        ExpectNoHooks();

        static bool Swapped(Func<int, FakeShot, bool> original, FakeShot shot, int target) => false;

        static void Refuse(PatchReason reason, Wrap wrap, bool allowUnverified = true)
        {
            using var fake = new FakeFilter(wraps: [wrap]).Install(allowUnverified);
            fake.Expect(PatchState.NotInstalled, reason);
            ExpectNoHooks();
        }
    }

    public static void Other_mods_may_hook_and_edit_a_wrapped_method()
    {
        foreach (bool foreignFirst in new[] { true, false })
        {
            using var fake = new FakeFilter();
            if (!foreignFirst)
                fake.InstallAndFinish();
            using (new Hook(FakeFilter.CanHitSpec.Find(), ForeignCanHit))
            using (new ILHook(FakeFilter.CanHitSpec.Find(), ForeignEdit))
            {
                if (foreignFirst)
                    fake.InstallAndFinish();
                fake.Expect(PatchState.Active, PatchReason.None);
                Check.True(fake.Guard.RecheckHooks(), "still clean");
                _foreignCalls = 0;
                Shoot(asked: 2, hits: 1);
                Check.Equal(foreignFirst ? 4 : 5, _foreignCalls, "their hook and their edit both run");
            }
            fake.Expect(PatchState.Active, PatchReason.None);
        }
        ExpectNoHooks();
    }

    public static void A_dependency_only_allows_the_listed_changes()
    {
        Allowed(() => new Hook(FakeFilter.TouchesSpec.Find(), KnownHook));
        Refused(PatchReason.ForeignDetour, "FakeShot.Touches <- GuardTests", () => new Hook(FakeFilter.TouchesSpec.Find(), ForeignCanHit));
        Refused(PatchReason.ForeignIlEdit, "FakeShot.Touches <- GuardTests", () => new ILHook(FakeFilter.TouchesSpec.Find(), ForeignEdit));
        Refused(PatchReason.UncheckedModVersion, "GuardTests", () => new Hook(FakeFilter.TouchesSpec.Find(), Updated.KnownHook));
        // An edit is never fine, not even under the name of a hook that is.
        Refused(PatchReason.ForeignIlEdit, "FakeShot.Touches <- GuardTests", () => new ILHook(FakeFilter.TouchesSpec.Find(), Edits.KnownHook));

        static void Allowed(Func<IDisposable> change)
        {
            using (change())
            using (new FakeFilter().InstallAndFinish())
            {
            }
            using var fake = new FakeFilter().InstallAndFinish();
            using (change())
                Check.True(fake.Guard.RecheckHooks(), "still clean");
            fake.Expect(PatchState.Active, PatchReason.None);
        }

        static void Refused(PatchReason reason, string detail, Func<IDisposable> change)
        {
            using (change())
            using (var early = new FakeFilter().Install())
            {
                early.Expect(PatchState.NotInstalled, reason);
                Check.Equal(detail, early.Status.Detail, "names method and mod");
            }
            using (var loading = new FakeFilter().Install())
            using (change())
            {
                loading.Guard.FinishLoading();
                loading.Expect(PatchState.Removed, reason);
            }
            using var late = new FakeFilter().InstallAndFinish();
            using (change())
            {
                late.Expect(PatchState.AutoDisabled, reason);
                Check.Equal(detail, late.Status.Detail, "names method and mod");
                Shoot(asked: 3, hits: 1);
            }
            late.Guard.UpdateHooks();
            ExpectNoHooks();
        }
    }

    public static void An_allowed_hook_can_be_taken_off_the_list_before_loading_ends()
    {
        using var fake = new FakeFilter().Install();
        using var known = new Hook(FakeFilter.TouchesSpec.Find(), KnownHook);
        fake.Expect(PatchState.Standby, PatchReason.StillLoading);
        fake.Touching.AllowedHooks = [];
        fake.Guard.FinishLoading();
        fake.Expect(PatchState.Removed, PatchReason.ForeignDetour);
    }

    public static void Losing_a_wrap_turns_the_patch_off()
    {
        using var fake = new FakeFilter().InstallAndFinish();
        DetourManager.GetDetourInfo(FakeFilter.CanHitSpec.Find()).Detours.Single().Undo();
        fake.Expect(PatchState.AutoDisabled, PatchReason.HookLost);
        fake.Dispose();
        ExpectNoHooks();
        fake.Dispose();
    }

    public static void Verify_mode_brings_its_own_hook_and_takes_it_away()
    {
        using var fake = new FakeFilter();
        Check.Equal(false, fake.Guard.SetVerifying(FakeFilter.Id, true), "not installed");
        fake.InstallAndFinish();
        Check.Equal(false, fake.Guard.SetVerifying("no-such-id", true), "unknown id");
        Check.Equal(0, HooksOn(FakeFilter.TouchesSpec), "no extra hook yet");

        for (int round = 0; round < 3; round++)
        {
            // Asking twice must not add a second hook.
            Check.True(fake.Guard.SetVerifying(FakeFilter.Id, true) && fake.Guard.SetVerifying(FakeFilter.Id, true), "on");
            Check.Equal((true, 1), (FakeFilter.VerifyFlag, HooksOn(FakeFilter.TouchesSpec)), "extra hook in place");
            fake.Expect(PatchState.Active, PatchReason.None);
            Check.True(fake.Guard.RecheckHooks(), "our own hook on our own dependency is fine");
            FakeFilter.Checked = 0;
            Shoot(asked: 3, hits: 1);
            Check.Equal(2, FakeFilter.Checked, "extra hook runs");

            Check.True(fake.Guard.SetVerifying(FakeFilter.Id, false) && fake.Guard.SetVerifying(FakeFilter.Id, false), "off");
            Check.Equal((false, 0), (FakeFilter.VerifyFlag, HooksOn(FakeFilter.TouchesSpec)), "extra hook gone");
            fake.Expect(PatchState.Active, PatchReason.None);
            Shoot(asked: 2, hits: 1);
        }

        fake.Guard.SetVerifying(FakeFilter.Id, true);
        using (new Hook(FakeFilter.TouchesSpec.Find(), ForeignCanHit))
            fake.Expect(PatchState.AutoDisabled, PatchReason.ForeignDetour);
        Check.Equal(false, FakeFilter.VerifyFlag, "verify mode ends with the patch");
        Check.Equal(false, fake.Guard.SetVerifying(FakeFilter.Id, true), "a patch that is off has nothing to verify");
        fake.Guard.UpdateHooks();
        ExpectNoHooks();
    }

    public static void A_patch_without_verify_mode_says_so()
    {
        using var fake = new FakePatch().InstallAndFinish();
        Check.Equal(false, fake.Guard.SetVerifying(FakePatch.Id, true), "cannot verify");
    }

    public static void A_patch_can_turn_itself_off()
    {
        using var fake = new FakeFilter().InstallAndFinish();
        fake.Guard.SetVerifying(FakeFilter.Id, true);
        fake.Guard.TurnOff(fake.Patch, PatchReason.CheckFailed, "projectile 1, NPC 2");
        fake.Expect(PatchState.AutoDisabled, PatchReason.CheckFailed);
        Check.Equal(false, FakeFilter.VerifyFlag, "verify mode ends with the patch");
        fake.Guard.TurnOff(fake.Patch, PatchReason.CheckFailed, "another");
        Check.Equal("projectile 1, NPC 2", fake.Status.Detail, "the first reason stays");
        fake.Guard.ApplySettings(_ => true);
        fake.Expect(PatchState.AutoDisabled, PatchReason.CheckFailed);
        Check.True(fake.Guard.SetVerifying(FakeFilter.Id, false), "can still be switched off");
        Check.Equal(0, HooksOn(FakeFilter.TouchesSpec), "extra hook gone");
    }

    public static void Nothing_reacts_after_dispose()
    {
        var fake = new FakeFilter().InstallAndFinish();
        fake.Guard.SetVerifying(FakeFilter.Id, true);
        fake.Dispose();
        ExpectNoHooks();
        int lines = fake.Log.Count;
        using (new Hook(FakeFilter.TouchesSpec.Find(), ForeignCanHit))
        using (new ILHook(FakeFilter.TouchesSpec.Find(), ForeignEdit))
        {
        }
        fake.Guard.RecheckHooks();
        Check.Equal(false, fake.Guard.SetVerifying(FakeFilter.Id, true), "cannot verify any more");
        Check.Equal(lines, fake.Log.Count, "events are unsubscribed");
        ExpectNoHooks();
    }

    static void Shoot(int asked, int hits)
    {
        FakeQuestions.Asked = 0;
        var shot = new FakeShot();
        foreach (int target in new[] { 7, 13, 0 })
            shot.Damage(target);
        Check.Equal((asked, hits), (FakeQuestions.Asked, shot.Hits), "asked and hit");
    }

    static int HooksOn(MethodSpec method)
    {
        var info = DetourManager.GetDetourInfo(method.Find());
        return info.ILHooks.Count() + info.Detours.Count();
    }

    static void ExpectNoHooks()
    {
        foreach (var method in new[] { FakeFilter.DamageSpec, FakeFilter.CanHitSpec, FakeFilter.TouchesSpec })
            Check.Equal(0, HooksOn(method), "hooks left on " + method);
    }

    static bool ForeignCanHit(Func<FakeShot, int, bool> orig, FakeShot shot, int target)
    {
        CountForeignCall();
        return orig(shot, target);
    }

    internal static ReviewedMethod[] ReviewedHooks =>
    [
        Review.Of(((Delegate)KnownHook).Method),
        new("GuardTests", "GuardTests.WrapTests+Updated", "KnownHook", "fingerprint of the old version"),
    ];

    static bool KnownHook(Func<FakeShot, int, bool> orig, FakeShot shot, int target) => orig(shot, target);

    static class Updated
    {
        public static bool KnownHook(Func<FakeShot, int, bool> orig, FakeShot shot, int target) => orig(shot, target);
    }

    static void ForeignEdit(ILContext il) => new ILCursor(il).EmitCall(((Action)CountForeignCall).Method);

    static void CountForeignCall() => Interlocked.Increment(ref _foreignCalls);

    static class Edits
    {
        public static void KnownHook(ILContext il)
        {
        }
    }

    sealed class WrongHook
    {
        public bool CanHit(Func<FakeShot, int, bool> original, FakeShot shot, int target) => false;
    }
}
