using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using ZenithFocus.Adapters.V144;
using Terraria;

namespace GuardTests;

/// <summary>
/// The filter and the jump against the untouched Projectile.Damage: all callbacks in their order, every field of every NPC and
/// projectile, the player, the random numbers and the exceptions.
/// </summary>
static class RealHitTests
{
    public static void Real_hits_leave_the_same_behind()
    {
        const int Scenes = 400;
        int rounded = RealHits.Rounded;
        using var game = new RealHits();
        var untouched = Play(game, Scenes);
        Check.True(untouched.Sum(outcome => outcome.Hits) > 1000 && untouched.Sum(outcome => outcome.Kills) > 100, "real hits and kills");
        Check.True(RealHits.Rounded - rounded > 1000, "offsets that cost the last bit: " + (RealHits.Rounded - rounded));
        ExpectSame(untouched, Play(game, Scenes), "the same scene twice");

        using var filter = new InstalledFilter(RealHits.Rules(), jump: true);
        ExpectSame(untouched, Play(game, Scenes), "with the jump");
        Check.True((long)HitJump.Counts[0] > 1000 && (long)HitJump.Counts[1] > 10000, "jumps: " + string.Join(" ", HitJump.Counts));

        filter.Guard.SetEnabled(HitJump.Id, false);
        ExpectSame(untouched, Play(game, Scenes), "the filter alone");
        filter.Expect("Active");
        filter.ExpectJump("Standby (TurnedOff)");
    }

    public static void Verify_mode_agrees_with_real_hits()
    {
        const int Scenes = 200;
        using var game = new RealHits { CarefulQuestions = true };
        var untouched = Play(game, Scenes);
        using var filter = new InstalledFilter(RealHits.Rules(), jump: true);
        filter.Guard.SetVerifying(HitFilter.Id, true);
        ExpectSame(untouched, Play(game, Scenes), "verify mode");
        filter.Expect("Active");
        filter.ExpectJump("Active");
        Check.True((long)HitJump.Counts[2] > 5000, "verified: " + string.Join(" ", HitJump.Counts));
        Check.Equal((0L, 0L), ((long)HitFilter.Counts[5], (long)HitJump.Counts[3]), "mismatches");
    }

    public static void An_exception_from_a_mod_leaves_the_same_behind()
    {
        const int Scenes = 12;
        using var game = new RealHits();
        var untouched = Enumerable.Range(0, Scenes).Select(scene => game.Play(scene, throwAt: 1 + scene * 3)).ToArray();
        Check.True(untouched.Count(outcome => outcome.Thrown != "") > Scenes / 2, "exceptions");
        for (int scene = 0; scene < Scenes; scene++)
        {
            using var filter = new InstalledFilter(RealHits.Rules(), jump: true);
            untouched[scene].ExpectSame(game.Play(scene, throwAt: 1 + scene * 3), "scene " + scene);
            if (untouched[scene].Thrown == "")
                continue;
            filter.Expect("AutoDisabled (PatchException: ScriptException)");
        }
    }

    /// <summary>
    /// A stretch must never be older than the last code that could have changed an NPC in it. Slots 10 and 30 are hit, 20 is
    /// of a type whose questions are always asked. By then the jump has already looked at NPCs further on.
    /// </summary>
    public static void A_change_counts_from_the_next_npc_on()
    {
        var changes = new (string Name, int Slot, Action<NPC> Change, string Hit)[]
        {
            ("nothing", 40, _ => { }, "10 30"),
            ("moves here", 40, npc => npc.position.X = 0, "10 30 40"),
            ("appears", 60, npc => npc.active = true, "10 30 60"),
            ("another object in the slot", 40, _ => Main.npc[40] = RealHits.WithGlobals(new NPC { whoAmI = 40, type = 1, active = true, width = 10, height = 10, life = 5000, lifeMax = 5000 }), "10 30 40"),
            ("netOffset", 40, npc => npc.netOffset.X = -500, "10 30 40"),
            ("starts to shake", 40, npc => npc.netOffset = new Vector2(1.3f, -0.7f), "10 30"),
            ("wider", 50, npc => npc.width = 200, "10 30 50"),
            ("higher", 51, npc => npc.height = 200, "10 30 51"),
            ("the next one", 31, npc => npc.position.X = 0, "10 30 31"),
            ("the last one", 199, npc => npc.position.X = 0, "10 30 199"),
            ("goes away", 30, npc => npc.position.X = 900, "10"),
            ("disappears", 30, npc => npc.active = false, "10"),
            ("cannot be hit any more", 30, npc => npc.dontTakeDamage = true, "10"),
            ("behind the current one", 5, npc => npc.position.X = 0, "10 30"),
        };
        // The question before a hit, the hit, the death, and a question without a hit.
        var places = new (string Callback, int Slot)[] { ("CanHitNPC", 10), ("OnHitNPC", 10), ("loot", 10), ("CanHitNPC", 20) };

        using var game = new RealHits();
        var untouched = Play();
        using var filter = new InstalledFilter(RealHits.Rules(), jump: true);
        var jumping = Play();
        for (int i = 0; i < untouched.Count; i++)
            untouched[i].Outcome.ExpectSame(jumping[i].Outcome, untouched[i].What);
        Check.True((long)HitJump.Counts[0] >= 3 * untouched.Count, "jumps: " + string.Join(" ", HitJump.Counts));

        // Verify mode keeps the end of a stretch while mods answer, so it has to notice the same changes.
        filter.Guard.SetVerifying(HitFilter.Id, true);
        var verifying = Play();
        for (int i = 0; i < untouched.Count; i++)
            untouched[i].Outcome.ExpectSame(verifying[i].Outcome, untouched[i].What + ", verify mode");
        filter.Expect("Active");
        filter.ExpectJump("Active");
        Check.True((long)HitJump.Counts[2] >= 50 * untouched.Count, "verified: " + string.Join(" ", HitJump.Counts));
        Check.Equal(0L, (long)HitJump.Counts[3], "mismatches");

        List<(string What, Outcome Outcome)> Play()
        {
            var outcomes = new List<(string, Outcome)>();
            foreach (var place in places)
            {
                foreach (var change in changes)
                {
                    string what = $"{change.Name} during {place.Callback} of {place.Slot}";
                    var hit = new List<int>();
                    bool changed = false;
                    outcomes.Add((what, game.Play(npc =>
                    {
                        npc.active = npc.whoAmI != 60 && npc.whoAmI < 100 || npc.whoAmI == 199;
                        npc.type = npc.whoAmI == 20 ? RealHits.LeftType : 1;
                        npc.life = npc.whoAmI == 10 ? 1 : 5000;
                        if (npc.whoAmI is 35 or 45)
                            npc.netOffset = new Vector2(0.7f, 1.9f);
                        (npc.position, npc.height) = npc.whoAmI switch
                        {
                            10 or 30 or 60 => (Vector2.Zero, 10),
                            // Next to it and above it, so that growing is enough.
                            50 => (new Vector2(-100, 0), 10),
                            51 => (new Vector2(0, -100), 10),
                            _ => (npc.position, 10),
                        };
                    },
                    (name, npc) =>
                    {
                        if (name.StartsWith("OnHitNPC"))
                            hit.Add(npc.whoAmI);
                        if (!changed && npc.whoAmI == place.Slot && name.StartsWith(place.Callback))
                        {
                            changed = true;
                            change.Change(Main.npc[change.Slot]);
                        }
                    })));
                    Check.True(changed, what + ": never got there");
                    Check.Equal(change.Hit, string.Join(" ", hit), what + ": hit");
                }
            }
            return outcomes;
        }
    }

    static Outcome[] Play(RealHits game, int scenes) => Enumerable.Range(0, scenes).Select(scene => game.Play(scene)).ToArray();

    static void ExpectSame(Outcome[] expected, Outcome[] actual, string what)
    {
        for (int scene = 0; scene < expected.Length; scene++)
            expected[scene].ExpectSame(actual[scene], $"{what}, scene {scene}");
    }
}
