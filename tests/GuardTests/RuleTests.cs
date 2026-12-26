using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ZenithFocus.Guard;

namespace GuardTests;

/// <summary>Rules that need no hooks.</summary>
static class RuleTests
{
    public static void Only_the_documented_state_changes_are_allowed()
    {
        var allowed = new HashSet<(PatchState, PatchState)>
        {
            (PatchState.NotInstalled, PatchState.Standby),
            (PatchState.Standby, PatchState.Active),
            (PatchState.Standby, PatchState.AutoDisabled),
            (PatchState.Active, PatchState.Standby),
            (PatchState.Active, PatchState.AutoDisabled),
            (PatchState.AutoDisabled, PatchState.Removed),
        };
        foreach (var from in Enum.GetValues<PatchState>())
        {
            foreach (var to in Enum.GetValues<PatchState>())
                Check.Equal(allowed.Contains((from, to)), PatchLifecycle.CanMove(from, to), $"{from} -> {to}");
        }
    }

    public static void Any_missing_condition_keeps_a_patch_waiting()
    {
        Check.Equal(PatchReason.None, PatchLifecycle.ReasonToWait(true, true, false, false), "all good");
        Check.Equal(PatchReason.None, PatchLifecycle.ReasonToWait(true, true, true, true), "allowed in multiplayer");
        Check.Equal(PatchReason.TurnedOff, PatchLifecycle.ReasonToWait(false, true, false, false), "off");
        Check.Equal(PatchReason.StillLoading, PatchLifecycle.ReasonToWait(true, false, false, false), "loading");
        Check.Equal(PatchReason.Multiplayer, PatchLifecycle.ReasonToWait(true, true, true, false), "multiplayer");
    }

    public static void Fingerprint_depends_on_code_not_on_names_or_tokens()
    {
        string first = Fingerprint(nameof(Samples.A));
        Check.Equal(32, first.Length, "length");
        Check.Equal(first, Fingerprint(nameof(Samples.A)), "same method twice");
        Check.Equal(first, Fingerprint(nameof(Samples.SameAsA)), "same code in another method");
        Check.True(first != Fingerprint(nameof(Samples.OtherConstant)), "a changed constant must change it");
        Check.True(first != Fingerprint(nameof(Samples.OtherCallee)), "a changed callee must change it");
        Check.True(Fingerprint(nameof(Samples.Loop)) != Fingerprint(nameof(Samples.LoopWithOtherBranch)), "a changed branch must change it");
        Check.True(Fingerprint(nameof(Samples.Try)) != Fingerprint(nameof(Samples.TryOtherCatch)), "a changed catch type must change it");
    }

    public static void Mod_call_answers_all_messages_and_never_throws()
    {
        using var fake = new FakePatch();
        var log = new List<string>();
        var api = new ModCallApi(fake.Guard, log.Add, log.Add);

        Check.Equal<object>(1, api.Handle(["GetApiVersion"]), "version");
        Check.Equal<object>(false, api.Handle(["IsFeatureActive", FakePatch.Id]), "not active yet");
        fake.Install();
        fake.Guard.FinishLoading();
        Check.Equal<object>(true, api.Handle(["IsFeatureActive", FakePatch.Id]), "active");
        Check.Equal<object>("Active", api.Handle(["GetFeatureStatus", FakePatch.Id]), "status text");
        Check.Equal<object>("Unknown", api.Handle(["GetFeatureStatus", "no-such-id"]), "status text of an unknown id");
        Check.Equal<object>(true, api.Handle(["RecheckHooks"]), "recheck");
        Check.Equal<object>(true, api.Handle(["ExcludeAiStyle", "npc", 3, "SomeMod"]), "exclude");
        Check.Equal<object>(true, api.Handle(["ExcludeAiStyle", "npc", 3, "OtherMod"]), "exclude again");
        Check.Equal(1, api.ExcludedAiStyleCount, "excluded styles");
        Check.Equal<object>(true, api.Handle(["DisableFeature", FakePatch.Id, "breaks my boss", "SomeMod"]), "disable");
        Check.Equal<object>("AutoDisabled (DisabledByMod: SomeMod: breaks my boss)", api.Handle(["GetFeatureStatus", FakePatch.Id]), "status text");

        object[][] bad =
        [
            null, [], [null], ["Nonsense"], [42], ["DisableFeature"], ["DisableFeature", null], ["DisableFeature", "no-such-id", "why", "who"],
            ["IsFeatureActive", "no-such-id"], ["GetFeatureStatus"], ["ExcludeAiStyle", "tile", 1, "x"],
            ["ExcludeAiStyle", "npc", "3", "x"], ["ExcludeAiStyle", null, 3],
        ];
        foreach (var args in bad)
        {
            int before = log.Count;
            Check.Equal<object>(false, api.Handle(args), "bad call " + string.Join(",", args ?? []));
            Check.Equal(before + 1, log.Count, "bad calls are logged");
        }
    }

    public static void Disable_request_only_needs_an_id()
    {
        using var fake = new FakePatch().InstallAndFinish();
        var api = new ModCallApi(fake.Guard, _ => { }, _ => { });
        Check.Equal<object>(true, api.Handle(["DisableFeature", FakePatch.Id]), "disable");
        fake.Expect(PatchState.AutoDisabled, PatchReason.DisabledByMod);
    }

    static string Fingerprint(string name) =>
        IlFingerprint.Compute(typeof(Samples).GetMethod(name, BindingFlags.Public | BindingFlags.Static));

    static class Samples
    {
        public static string A(int x) => string.Concat("a", (x + 1).ToString());
        public static string SameAsA(int x) => string.Concat("a", (x + 1).ToString());
        public static string OtherConstant(int x) => string.Concat("a", (x + 2).ToString());
        public static string OtherCallee(int x) => string.Join("a", (x + 1).ToString());

        public static int Loop(int[] values)
        {
            int sum = 0;
            foreach (int value in values)
            {
                if (value > 0)
                    sum += value;
            }
            return sum;
        }

        public static int LoopWithOtherBranch(int[] values)
        {
            int sum = 0;
            foreach (int value in values)
            {
                if (value > 0)
                    return sum;
                sum += value;
            }
            return sum;
        }

        public static int Try(string text)
        {
            try { return int.Parse(text); }
            catch (FormatException) { return 0; }
        }

        public static int TryOtherCatch(string text)
        {
            try { return int.Parse(text); }
            catch (OverflowException) { return 0; }
        }
    }
}
