using System;
using System.Linq;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using ZenithFocus.Guard;

namespace GuardTests;

/// <summary>Patches that share one switch, and redirects that always ask the method they replace.</summary>
static class GroupTests
{
    static readonly MethodSpec Outer = Spec(nameof(StayingTarget.Outer)), Inner = Spec(nameof(StayingTarget.Inner)), Wrapped = Spec(nameof(StayingTarget.Wrapped));
    static readonly Action<int[]> AskInner = StayingTarget.Inner;

    static bool _first, _second;

    public static void Patches_behind_one_switch_go_together()
    {
        using var guard = StartGroup(true);
        Expect(guard, "Active", "Active", "NotInstalled (TargetMissing");
        Check.Equal((true, true), (_first, _second), "both run, although the third cannot");

        Check.True(guard.SetEnabled("one", false), "known");
        Check.Equal((false, false), (_first, _second), "off");
        Check.True(guard.SetEnabled("one", true), "known");
        Check.Equal((true, true), (_first, _second), "on");
        guard.SetEnabled("one-more", false);
        Check.Equal((true, false), (_first, _second), "one alone by its own name");
        guard.SetEnabled("one-more", true);

        Check.True(guard.Block("one", "Other"), "known");
        Check.Equal((false, false), (_first, _second), "another mod wants it off");
        Check.True(!guard.SetEnabled("two", true) && !guard.Block("two", "Other"), "unknown");
    }

    public static void One_part_that_was_off_at_the_start_needs_a_reload()
    {
        using (var on = StartGroup(true))
            Check.Equal(false, on.NeedsReloadToEnable("one"), "all are in");
        using var off = StartGroup(false);
        Expect(off, "NotInstalled (TurnedOff", "NotInstalled (TurnedOff", "NotInstalled (TurnedOff");
        Check.Equal(true, off.NeedsReloadToEnable("one"), "all are out");
    }

    public static void Hooks_on_the_asked_method_are_fine_only_when_it_is_really_asked()
    {
        foreach (bool edit in new[] { false, true })
        {
            foreach (bool asks in new[] { false, true })
            {
                foreach (bool early in new[] { false, true })
                {
                    string what = $"edit: {edit}, asks: {asks}, early: {early}";
                    IDisposable other = early ? Other(edit) : null;
                    using var guard = StartRedirect(asks);
                    // Often enough for the runtime to compile it for good. It must not have put the old method inside.
                    for (int i = 0; i < 20_000; i++)
                        StayingTarget.Outer(new int[4]);
                    using (other ??= Other(edit))
                    {
                        Check.Equal(asks, guard.GetStatus("asks").ToString() == "Active", $"{what}: {guard.GetStatus("asks")}");
                        int[] log = new int[4];
                        StayingTarget.Outer(log);
                        Check.Equal((1, 1), (log[0], log[3]), what + ": both ran");
                    }
                }
            }
        }

        static IDisposable Other(bool edit)
        {
            var method = Inner.Find();
            return edit
                ? new ILHook(method, il => new ILCursor(il).Emit(Mono.Cecil.Cil.OpCodes.Ldarg_0).EmitDelegate<Action<int[]>>(log => log[3]++))
                : new Hook(method, (Action<int[]> original, int[] log) =>
                {
                    log[3]++;
                    original(log);
                });
        }
    }

    static PatchManager StartGroup(bool enabled)
    {
        _first = _second = false;
        return Start(id => enabled && id == "one",
            new Patch("one", [], active => _first = active) { Wraps = [new Wrap(Wrapped, ((Action<Action<int[]>, int[]>)Around).Method)] },
            new Patch("one-more", [], active => _second = active) { Switch = "one", Wraps = [new Wrap(Inner, ((Action<Action<int[]>, int[]>)Around).Method)] },
            new Patch("one-gone", [], _ => { }) { Switch = "one", Wraps = [new Wrap(Spec("Gone"), ((Action<Action<int[]>, int[]>)Around).Method)] });
    }

    static PatchManager StartRedirect(bool asks) =>
        Start(_ => true, new Patch("asks", [new CallRedirect(Outer, Inner, ((Action<int[]>)Dispatch).Method) { AsksCallee = asks }], _ => { }));

    static PatchManager Start(Func<string, bool> isEnabled, params Patch[] patches)
    {
        var guard = new PatchManager(_ => { }, _ => { });
        foreach (var patch in patches)
            guard.Register(patch);
        guard.ApplySettings(isEnabled);
        guard.Install(new InstallOptions(false, true, _ => false));
        guard.FinishLoading();
        return guard;
    }

    static void Expect(PatchManager guard, params string[] states)
    {
        var now = guard.GetStatuses().Select(status => status.ToString()).ToArray();
        for (int i = 0; i < states.Length; i++)
            Check.True(now[i].StartsWith(states[i]), $"{i}: {now[i]}");
    }

    static MethodSpec Spec(string name) => new(typeof(StayingTarget), name, true, typeof(void), typeof(int[]));

    static void Dispatch(int[] log) => AskInner(log);

    static void Around(Action<int[]> original, int[] log) => original(log);
}
