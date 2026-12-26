using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using ZenithFocus.Adapters.V144;
using Terraria;
using Terraria.ID;

namespace GuardTests;

/// <summary>
/// The jump where mods have a collision test of their own: they must be asked the same as without it, and a test that throws
/// must do what it does in the untouched game.
/// </summary>
static class AskedJumpTests
{
    const int Scenes = 400;

    public static void Real_hits_leave_the_same_behind()
    {
        foreach (var (test, rule) in new[] { (ModTest.Opinions, HitRule.AskMods), (ModTest.Target, HitRule.AskMods), (ModTest.Target, HitRule.OptIn) })
        {
            using var game = new RealHits(test);
            var untouched = Play(game);
            Check.True(untouched.Sum(outcome => outcome.Hits) > 1000 && untouched.Sum(outcome => outcome.Kills) > 100, "real hits and kills");
            Check.True(untouched.Count(outcome => outcome.Callbacks.Contains("jellyfish")) > 10, "jellyfish: " + untouched.Count(outcome => outcome.Callbacks.Contains("jellyfish")));
            ExpectSame(untouched, Play(game), "the same scene twice");

            using var filter = new InstalledFilter(RealHits.Rules(rule), jump: true, optIn: rule == HitRule.OptIn);
            ExpectSame(untouched, Play(game), $"{test}, {rule}, with the jump");
            Check.True((long)HitJump.Counts[0] > 1000 && (long)HitJump.Counts[1] > 10000, "jumps: " + string.Join(" ", HitJump.Counts));
            filter.Guard.SetEnabled(HitJump.Id, false);
            ExpectSame(untouched, Play(game), $"{test}, {rule}, the filter alone");
            filter.Expect("Active");
            filter.ExpectJump("Standby (TurnedOff)");
            NothingThrew();
        }
    }

    /// <summary>
    /// The jump catches what a test throws, so a mistake of its own would only show as a type that is left to the game, with
    /// the same hits as ever.
    /// </summary>
    static void NothingThrew() => Check.Equal("", string.Join(", ", HitFilter.LeftTypes), "left to the game");

    /// <summary>
    /// Every callback and every collision test in its order. The jump may add one thing: the last NPC of a stretch, where the
    /// game goes on, is asked about once more.
    /// </summary>
    public static void Mods_are_asked_the_same_in_the_same_order()
    {
        foreach (var test in new[] { ModTest.Opinions, ModTest.Target })
        {
            using var game = new RealHits(test);
            using var filter = new InstalledFilter(RealHits.Rules(HitRule.AskMods), jump: true);
            int steps = 0, repeats = 0;
            for (int scene = 0; scene < Scenes; scene++)
            {
                filter.Guard.SetEnabled(HitJump.Id, false);
                var alone = Record(game, scene);
                filter.Guard.SetEnabled(HitJump.Id, true);
                var jumping = Record(game, scene);
                steps += alone.Count;
                repeats += Repeats(alone, jumping, $"{test}, scene {scene}");
            }
            Check.True(steps > 50000 && repeats > 500, $"{steps} steps, {repeats} repeats");
            filter.Expect("Active");
            filter.ExpectJump("Active");
            NothingThrew();
        }
    }

    /// <summary>Without a target nobody is asked at all, and with one the same as above.</summary>
    public static void A_test_without_an_opinion_is_not_asked()
    {
        using var game = new RealHits(ModTest.Target);
        using var filter = new InstalledFilter(RealHits.Rules(HitRule.OptIn), jump: true, optIn: true);
        int without = 0, with = 0;
        for (int scene = 0; scene < Scenes; scene++)
        {
            game.Steps = [];
            game.Play(scene);
            // The recorder stands behind the other test, so it is only asked where that one was asked first.
            with += game.Steps.Count(step => step.Test != null);
        }
        filter.Guard.SetEnabled(HitJump.Id, false);
        HitFilter.Rules = RealHits.Rules(HitRule.AskMods);
        for (int scene = 0; scene < Scenes; scene++)
        {
            game.Steps = [];
            game.Play(scene);
            without += game.Steps.Count(step => step.Test != null);
        }
        Check.True(with < without * 0.7, $"asked {with} times instead of {without}");
        NothingThrew();
    }

    static List<RealHits.Step> Record(RealHits game, int scene)
    {
        game.Steps = [];
        game.Play(scene);
        return game.Steps;
    }

    static int Repeats(List<RealHits.Step> alone, List<RealHits.Step> jumping, string what)
    {
        int repeats = 0, at = 0;
        bool repeated = false;
        foreach (var step in jumping)
        {
            if (at < alone.Count && step == alone[at])
            {
                at++;
                repeated = false;
                continue;
            }
            Check.True(at > 0 && step == alone[at - 1] && step.Test != null && step.Touches && !repeated,
                $"{what}: {step} instead of {(at < alone.Count ? alone[at] : "nothing")}, after {(at > 0 ? alone[at - 1] : "nothing")}");
            repeated = true;
            repeats++;
        }
        Check.Equal(alone.Count, at, what + ": steps");
        return repeats;
    }

    /// <summary>
    /// The conditions of the game's loop one by one: each NPC here is one that it goes past before the question, or one that
    /// is just not. Nobody touches, so the mod's test hears of exactly those the game asks about.
    /// </summary>
    public static void The_jump_passes_over_whom_the_game_passes_over()
    {
        const int Soon = 5;
        var cases = new (string Name, string Asked, Action<Projectile> Shot, Action<NPC> Npc)[]
        {
            ("nothing", "0 1 2 3", _ => { }, _ => { }),
            ("not there", "0 1 3", _ => { }, npc => npc.active &= npc.whoAmI != 2),
            ("takes no damage", "0 1 3", _ => { }, npc => npc.dontTakeDamage = npc.whoAmI == 2),
            ("a jellyfish that takes no damage", "0 1 2 3", _ => { }, npc => (npc.dontTakeDamage, npc.type) = (npc.whoAmI == 2, npc.whoAmI == 2 ? NPCID.BlueJellyfish : 1)),
            ("a fairy that nothing can hit", "0 1 3", _ => { }, npc => (npc.aiStyle, npc.ai[2]) = (NPCAIStyleID.Fairy, npc.whoAmI == 2 ? 2 : 1)),
            ("the same number, another AI", "0 1 2 3", _ => { }, npc => (npc.aiStyle, npc.ai[2]) = (3, 2)),
            ("friendly", "0 1 2 3", _ => { }, npc => npc.friendly = npc.whoAmI == 2),
            ("its immunity", "0 1 3", shot => (shot.usesLocalNPCImmunity, shot.localNPCImmunity[2]) = (true, Soon), _ => { }),
            ("its immunity, for good", "0 1 3", shot => (shot.usesLocalNPCImmunity, shot.localNPCImmunity[2]) = (true, -1), _ => { }),
            ("its immunity, not used", "0 1 2 3", shot => shot.localNPCImmunity[2] = Soon, _ => { }),
            ("the immunity of its type", "0 1 3", shot => (shot.usesIDStaticNPCImmunity, OfType(shot)[2]) = (true, Later()), _ => { }),
            ("the immunity of its type, just over", "0 1 2 3", shot => (shot.usesIDStaticNPCImmunity, OfType(shot)[2]) = (true, Main.GameUpdateCount), _ => { }),
            ("the immunity of its type, not used", "0 1 2 3", shot => OfType(shot)[2] = Later(), _ => { }),
            // With both, one that lets it through is enough.
            ("both", "0 3", shot =>
            {
                (shot.usesLocalNPCImmunity, shot.usesIDStaticNPCImmunity) = (true, true);
                (shot.localNPCImmunity[0], shot.localNPCImmunity[1], shot.localNPCImmunity[2]) = (Soon, Soon, Soon);
                (OfType(shot)[1], OfType(shot)[2], OfType(shot)[3]) = (Later(), Later(), Later());
            }, _ => { }),
            ("the owner's melee cooldown", "0 1 3", shot => (shot.usesOwnerMeleeHitCD, Main.player[0].meleeNPCHitCooldown[2]) = (true, Soon), _ => { }),
            ("the owner's melee cooldown, not used", "0 1 2 3", _ => Main.player[0].meleeNPCHitCooldown[2] = Soon, _ => { }),
            ("the owner's melee cooldown, of an NPC", "0 1 2 3", shot => (shot.usesOwnerMeleeHitCD, shot.npcProj, Main.player[0].meleeNPCHitCooldown[2]) = (true, true, Soon), _ => { }),
            ("the owner's melee cooldown, of a trap", "0 1 2 3", shot => (shot.usesOwnerMeleeHitCD, shot.trap, Main.player[0].meleeNPCHitCooldown[2]) = (true, true, Soon), _ => { }),
            ("a dragon", "0 1 3", shot =>
            {
                (shot.type, shot.usesLocalNPCImmunity, shot.localNPCImmunity[1]) = (627, true, Soon);
                (Main.projectile[5].active, Main.projectile[5].type, Main.projectile[5].localNPCImmunity) = (true, 625, new int[Main.maxNPCs]);
                Main.projectile[5].localNPCImmunity[2] = Soon;
            }, _ => { }),
            ("a dragon without a head", "0 2 3", shot => (shot.type, shot.usesLocalNPCImmunity, shot.localNPCImmunity[1]) = (627, true, Soon), _ => { }),
        };
        using var game = new RealHits(ModTest.Opinions);
        using var filter = new InstalledFilter(RealHits.Rules(HitRule.AskMods), jump: true);
        foreach (var scene in cases)
        {
            foreach (string mode in new[] { "the filter alone", "with the jump", "verify mode" })
            {
                filter.Guard.SetEnabled(HitJump.Id, mode != "the filter alone");
                filter.Guard.SetVerifying(HitFilter.Id, mode == "verify mode");
                game.Steps = [];
                game.Play(npc =>
                {
                    (npc.active, npc.position) = (npc.whoAmI < 4, new Vector2(10000 + npc.whoAmI * 100, 64));
                    scene.Npc(npc);
                }, (_, _) => { }, shot =>
                {
                    shot.usesLocalNPCImmunity = false;
                    Array.Clear(OfType(shot));
                    Array.Clear(Main.player[0].meleeNPCHitCooldown);
                    for (int i = 1; i < 8; i++)
                        Main.projectile[i].active = false;
                    scene.Shot(shot);
                });
                var asked = game.Steps.Where(step => step.Test != null).Select(step => (step.Test.Value.Target.X - 10000) / 100);
                string expected = scene.Asked;
                if (mode == "verify mode")
                    Check.Equal(expected, string.Join(" ", asked.Distinct().Order()), $"{scene.Name}, {mode}");
                else
                    Check.Equal(expected, string.Join(" ", asked), $"{scene.Name}, {mode}");
            }
        }
        filter.ExpectJump("Active");
        Check.Equal(0L, (long)HitJump.Counts[3], "mismatches");
        NothingThrew();

        static uint[] OfType(Projectile shot) => Projectile.perIDStaticNPCImmunity[shot.type];
        static uint Later() => Main.GameUpdateCount + 5;
    }

    // ---- Tests that throw ----

    enum Reach
    {
        TheGameComesToIt,
        AModSaysNoBefore,
        TheyAreOnOneSide,
        TheLoopPassesOver,
    }

    /// <summary>
    /// NPCs 10 and 30 are hit. The test throws about one NPC, at every place a stretch can have it. When the game comes to
    /// that test, the exception ends Damage as it always did. When it does not, nobody may notice, and only this projectile
    /// type loses the filter.
    /// </summary>
    public static void A_test_that_throws_does_what_it_does_in_the_untouched_game()
    {
        using var game = new RealHits(ModTest.Opinions);
        foreach (int at in new[] { 0, 1, 9, 10, 11, 20, 29, 30, 31, 98, 99 })
        {
            foreach (var reach in Enum.GetValues<Reach>())
            {
                string what = $"{at}, {reach}";
                bool gets = reach == Reach.TheGameComesToIt, asked = reach != Reach.TheLoopPassesOver;
                var untouched = Play(at, reach);
                Check.Equal(gets ? "test" : "", untouched.Thrown, what + ": in the untouched game");

                using var filter = new InstalledFilter(RealHits.Rules(HitRule.AskMods), jump: true);
                untouched.ExpectSame(Play(at, reach), what);
                filter.Expect(gets ? "AutoDisabled (PatchException: ScriptException)" : "Active");
                filter.ExpectJump("Active");
                Check.Equal(asked ? "vanilla type 1 (ScriptException)" : "", string.Join(", ", HitFilter.LeftTypes), what + ": left to the game");
                if (gets)
                    continue;

                // From then on the game does everything for this type, and the others go on as before.
                long jumps = (long)HitJump.Counts[0];
                untouched.ExpectSame(Play(at, reach), what + ", once more");
                Check.Equal(!asked, (long)HitJump.Counts[0] > jumps, what + ": jumps of the same type");
                Check.Equal(asked ? 1 : 0, HitFilter.LeftTypes.Count, what + ": left once");
                jumps = (long)HitJump.Counts[0];
                Play(-1, reach, type: 2);
                Check.True((long)HitJump.Counts[0] > jumps, what + ": jumps of another type");
                filter.Expect("Active");
            }
        }

        Outcome Play(int at, Reach reach, int type = 1)
        {
            game.TestThrows = target => at >= 0 && target == HitFilter.RectangleOf(Main.npc[at]);
            game.SaysNoTo = reach == Reach.AModSaysNoBefore ? at : -1;
            return game.Play(npc =>
            {
                int slot = npc.whoAmI;
                npc.active = slot < 100;
                npc.position = slot is 10 or 30 ? new Vector2(0, slot / 10) : new Vector2(3000, slot * 20);
                npc.friendly = reach == Reach.TheyAreOnOneSide && slot == at;
                npc.dontTakeDamage = reach == Reach.TheLoopPassesOver && slot == at;
            }, (_, _) => { }, shot => shot.type = type);
        }
    }

    /// <summary>It threw ahead of time, and does not when the game asks about the same NPC again. Once is enough.</summary>
    public static void A_test_that_throws_once_loses_the_filter_as_well()
    {
        using var game = new RealHits(ModTest.Opinions);
        using var filter = new InstalledFilter(RealHits.Rules(HitRule.AskMods), jump: true);
        int asked = 0;
        game.TestThrows = target => target.Y == 18 * 20 && ++asked == 1;
        game.Play(Row, (_, _) => { });
        Check.Equal("vanilla type 1 (ScriptException)", string.Join(", ", HitFilter.LeftTypes), "left to the game");
        filter.Expect("Active");
    }

    public static void Tests_that_throw_now_and_then_leave_the_same_behind()
    {
        const int Few = 60;
        using var game = new RealHits(ModTest.Opinions) { TestThrows = target => (target.X * 7 + target.Y) % 211 == 0 };
        var untouched = Enumerable.Range(0, Few).Select(scene => game.Play(scene)).ToArray();
        int left = 0;
        for (int scene = 0; scene < Few; scene++)
        {
            using var filter = new InstalledFilter(RealHits.Rules(HitRule.AskMods), jump: true);
            untouched[scene].ExpectSame(game.Play(scene), "scene " + scene);
            left += HitFilter.LeftTypes.Count;
            if (untouched[scene].Thrown == "" && !untouched[scene].Callbacks.Contains("caught"))
                filter.Expect("Active");
        }
        int thrown = untouched.Count(outcome => outcome.Thrown != "");
        Check.True(thrown > 5 && left > 5, $"{thrown} exceptions, {left} types left to the game");
    }

    // ---- Verify mode ----

    public static void Verify_mode_agrees_with_real_hits()
    {
        foreach (var (test, rule) in new[] { (ModTest.Opinions, HitRule.AskMods), (ModTest.Target, HitRule.AskMods), (ModTest.Target, HitRule.OptIn) })
        {
            using var game = new RealHits(test) { CarefulQuestions = true };
            var untouched = Play(game);
            using var filter = new InstalledFilter(RealHits.Rules(rule), jump: true, optIn: rule == HitRule.OptIn);
            filter.Guard.SetVerifying(HitFilter.Id, true);
            ExpectSame(untouched, Play(game), $"{test}, {rule}");
            filter.Expect("Active");
            filter.ExpectJump("Active");
            Check.Equal((0L, 0L, 0L), ((long)HitJump.Counts[0], (long)HitFilter.Counts[5], (long)HitJump.Counts[3]), "jumps and mismatches");
            Check.True((long)HitJump.Counts[2] > 10000, "verified: " + string.Join(" ", HitJump.Counts));
            NothingThrew();
        }
    }

    /// <summary>The mods are asked ahead of time about the whole stretch, and the game asks them again about each NPC.</summary>
    public static void Verify_mode_finds_a_test_that_changes_its_mind()
    {
        using var game = new RealHits(ModTest.Opinions);
        using var filter = new InstalledFilter(RealHits.Rules(HitRule.AskMods), jump: true);
        filter.Guard.SetVerifying(HitFilter.Id, true);
        int asked = 0;
        // The first time about slot 18 is ahead of time. After that it is in the way.
        game.TestThrows = target =>
        {
            if (target.Y == 18 * 20 && ++asked == 2)
                Main.npc[18].position = default;
            return false;
        };
        game.Play(Row, (_, _) => { });
        filter.ExpectJump("AutoDisabled (CheckFailed: projectile 1 (vanilla), NPC 1 (vanilla): a jump would have left it out)");
    }

    public static void Verify_mode_finds_an_npc_that_only_one_of_them_passes_over()
    {
        foreach (var (before, now, what) in new[] { (0, 5, "the game does not pass over it"), (5, 0, "the game passes over it") })
        {
            using var game = new RealHits(ModTest.Opinions);
            using var filter = new InstalledFilter(RealHits.Rules(HitRule.AskMods), jump: true);
            filter.Guard.SetVerifying(HitFilter.Id, true);
            // As if we had looked at another immunity than the game does.
            game.TestThrows = target =>
            {
                if (target.Y == 15 * 20)
                    HitFilter._state.Call.Immunity = Enumerable.Repeat(0, Main.maxNPCs).Select((zero, slot) => slot == 18 ? now : zero).ToArray();
                return false;
            };
            game.Play(Row, (_, _) => { }, shot => shot.localNPCImmunity[18] = before);
            filter.ExpectJump($"AutoDisabled (CheckFailed: projectile 1 (vanilla), NPC 1 (vanilla): {what})");
            filter.Expect("Active");
        }
    }

    static void Row(NPC npc) => (npc.active, npc.position) = (npc.whoAmI < 100, new Vector2(3000, npc.whoAmI * 20));

    // ---- What it costs ----

    /// <summary>For a projectile the game handles alone, Damage never comes to the jump.</summary>
    public static void A_projectile_that_is_left_to_the_game_does_not_get_a_jump()
    {
        using var game = new RealHits(ModTest.Opinions);
        using var filter = new InstalledFilter(RealHits.Rules(HitRule.Leave), jump: true);
        bool? started = null;
        game.Play(Row, (_, _) => { }, shot => started = HitJump.LoopStarts(shot));
        Check.Equal(false, started, "outside of Damage");
        Check.Equal(0L, (long)HitJump.Counts[0], "jumps");
        game.TestThrows = _ =>
        {
            started = HitFilter._state.Call.Immunity != null;
            return false;
        };
        game.Play(Row, (_, _) => { });
        Check.Equal(false, started, "left to the game");
        HitFilter.Rules = RealHits.Rules(HitRule.AskMods);
        game.Play(Row, (_, _) => { });
        Check.Equal(true, started, "with a mod's test");
    }

    public static void Nothing_is_allocated()
    {
        foreach (var rule in new[] { HitRule.AskMods, HitRule.OptIn })
        {
            using var game = new RealHits(ModTest.Target);
            game.Play(Row, (_, _) => { }, shot => shot.usesLocalNPCImmunity = false);
            var shot = Main.projectile[0];
            long untouched = Least();
            using (var alone = new InstalledFilter(RealHits.Rules(rule), optIn: rule == HitRule.OptIn))
                Check.Equal(untouched, Least(), rule + ", the filter alone");
            using var both = new InstalledFilter(RealHits.Rules(rule), jump: true, optIn: rule == HitRule.OptIn);
            Check.Equal(untouched, Least(), rule + ", with the jump");
            Check.True((long)HitJump.Counts[0] > 1000, "it ran");

            long Least()
            {
                long least = long.MaxValue;
                for (int round = 0; round < 6; round++)
                {
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    for (int i = 0; i < 300; i++)
                        shot.Damage();
                    least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
                }
                return least;
            }
        }
    }

    static Outcome[] Play(RealHits game) => Enumerable.Range(0, Scenes).Select(scene => game.Play(scene)).ToArray();

    static void ExpectSame(Outcome[] expected, Outcome[] actual, string what)
    {
        for (int scene = 0; scene < expected.Length; scene++)
            expected[scene].ExpectSame(actual[scene], $"{what}, scene {scene}");
    }
}
