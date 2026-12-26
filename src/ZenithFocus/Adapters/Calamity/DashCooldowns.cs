using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using ZenithFocus.Guard;
using Terraria;
using Terraria.ModLoader;

namespace ZenithFocus.Adapters.Calamity;

/// <summary>
/// Two loops of Infernum. For every enemy it changes, it counts down 256 cooldowns, one for each player, and looks up
/// Calamity's part of the enemy for each. They are only set when a player's dash hits. This looks at all of them at once and
/// leaves the loop out when there is nothing to count down. The second loop makes a part of the Devourer of Gods immune to
/// one buff after the other, about a thousand, and this does it in one step.
/// </summary>
// NoJIT: see NullProbe.
[NoJIT]
internal static class DashCooldowns
{
    public const string Id = "dash-cooldowns";

    const string ModName = "InfernumMode";

    /// <summary>As written in the loop.</summary>
    const int Players = 256;

    sealed class State
    {
        public volatile bool Active;
        public volatile bool Verifying;

        /// <summary>Calamity's cooldowns of an enemy.</summary>
        public Func<NPC, int[]> Times;

        /// <summary>Verify mode wants our step after all, to compare it with the loop.</summary>
        public bool Again;

        public long Skipped, Counted, Filled, Verified, Mismatched;
    }

    // InfernumMode 2.0.1.35
    const string PreAiIl = "5F4E3AAE30FECAD31EFF289FDE9DBDC1";
    const string ImmuneIl = "D312488006E09CB734940BF5922ECFE0";

    // The way to the cooldowns: CalamityMod 2.2.4, tModLoader 1.4.4.9, build 2026.10.3.1
    const string TimesIl = "6DC821B337D43E1FAF441FF7FDFBA844";

    static State _state;
    static PatchManager _guard;
    static Patch _patch;

    /// <summary>Enemies without a cooldown.</summary>
    public static long Skipped => _state?.Skipped ?? 0;

    /// <summary>In the order of the text Status.DashCooldownsCounts.</summary>
    public static object[] Counts => [_state.Skipped, _state.Counted, _state.Filled, _state.Verified, _state.Mismatched];

    public static bool Verifying => _state is { Verifying: true };

    /// <summary>Returns null when the mod is not loaded. Not before Mod.Load, see <see cref="IdleOutline"/>.</summary>
    /// <param name="codeOf">The code of a loaded mod, or null.</param>
    public static Patch Create(PatchManager guard, Func<string, Assembly> codeOf)
    {
        if (codeOf(ModName) is not { } code || codeOf("CalamityMod") is not { } calamity)
            return null;

        var state = _state = new State();
        _guard = guard;
        var part = calamity.GetType("CalamityMod.NPCs.CalamityGlobalNPC");
        var partOf = calamity.GetType("CalamityMod.CalamityUtils")?.GetMethod("Calamity", BindingFlags.Static | BindingFlags.Public, [typeof(NPC)]);
        var times = part?.GetField("dashImmunityTime", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        bool found = partOf?.ReturnType == part && times?.FieldType == typeof(int[]);
        if (found)
        {
            var npc = Expression.Parameter(typeof(NPC));
            state.Times = Expression.Lambda<Func<NPC, int[]>>(Expression.Field(Expression.Call(partOf, npc), times), npc).Compile();
        }
        // A class without the method makes the guard say that it is missing.
        var owner = found ? code.GetType("InfernumMode.Core.GlobalInstances.GlobalNPCOverrides") : null;
        var segment = code.GetType("InfernumMode.Content.BehaviorOverrides.BossAIs.DoG.DoGPhase1BodyBehaviorOverride");
        var immune = new MethodSpec(segment ?? typeof(DashCooldowns), "KillUnbalancedDebuffs", true, typeof(void), typeof(NPC));
        _patch = new Patch(Id, [], active => state.Active = active)
        {
            MoreEdits =
            [
                new Shortcut(new MethodSpec(owner ?? typeof(DashCooldowns), "PreAI", false, typeof(bool), typeof(NPC)), Shortcut.Part.Loop, 1, ((Func<NPC, bool>)HasNoCooldown).Method, PreAiIl),
                new Shortcut(immune, Shortcut.Part.Loop, 0, ((Func<NPC, bool>)MakeImmune).Method, ImmuneIl),
            ],
            // Without a cooldown, the loop would only have looked for Calamity's part 256 times.
            Dependencies = SkippedCode.Watch([partOf], [part, calamity.GetType("CalamityMod.CalamityMod")], TimesIl),
            VerifyWraps = [new Wrap(immune, ((Action<Action<NPC>, NPC>)MakeImmuneBothWays).Method, ImmuneIl)],
            SetVerifying = verifying => state.Verifying = verifying,
        };
        return _patch;
    }

    public static void Clear()
    {
        _state = null;
        _guard = null;
        _patch = null;
    }

    // ---- The hooks. Each runs right before the first turn of its loop, and the loop is left out when it says yes. ----

    static bool HasNoCooldown(NPC npc)
    {
        if (!Program.IsMainThread)
            _guard.KeepHooks(_patch);
        var state = _state;
        if (!state.Active)
            return false;
        try
        {
            var times = state.Times(npc);
            // The loop would run into the end of a shorter one.
            if (times.Length < Players)
                return false;
            // The loop leaves anything below 1 alone.
            bool none = !times.AsSpan(0, Players).ContainsAnyExceptInRange(int.MinValue, 0);
            if (state.Verifying)
            {
                Verify(state, npc, none == times.Take(Players).All(time => time < 1));
                return false;
            }
            if (none)
                state.Skipped++;
            else
                state.Counted++;
            return none;
        }
        catch (Exception e)
        {
            // Nothing has happened yet. If the loop runs into the same, it does so by itself.
            _guard.ReportException(_patch, e);
            return false;
        }
    }

    /// <summary>Does what the loop does.</summary>
    static bool MakeImmune(NPC npc)
    {
        if (!Program.IsMainThread)
            _guard.KeepHooks(_patch);
        var state = _state;
        if (!state.Active || state.Verifying && !state.Again || npc.buffImmune is not { } immune)
            return false;
        immune.AsSpan().Fill(true);
        state.Filled++;
        return true;
    }

    /// <summary>Only in place during verify mode. The result of Infernum's own loop stays.</summary>
    static void MakeImmuneBothWays(Action<NPC> original, NPC npc)
    {
        original(npc);
        var state = _state;
        if (!state.Active || !state.Verifying || !Program.IsMainThread)
            return;
        var expected = npc.buffImmune;
        npc.buffImmune = [.. expected];
        state.Again = true;
        try
        {
            original(npc);
            Verify(state, npc, npc.buffImmune.AsSpan().SequenceEqual(expected));
        }
        finally
        {
            state.Again = false;
            npc.buffImmune = expected;
        }
    }

    static void Verify(State state, NPC npc, bool same)
    {
        state.Verified++;
        if (same)
            return;
        state.Mismatched++;
        _guard.TurnOff(_patch, PatchReason.CheckFailed, $"NPC {npc.type}");
    }
}
