using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using GuardTests;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using ReLogic.Content;
using ZenithFocus.Adapters.Calamity;
using ZenithFocus.Guard;
using ZenithFocusLab;
using Terraria;
using Terraria.GameContent.Bestiary;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.Core;
using Terraria.Utilities;

namespace DrawTests;

/// <summary>What 0.8.0 leaves out because nobody would notice, with the real code of the mods.</summary>
static class QuietTests
{
    const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    static readonly string[] Ids = [ColosseumCheck.Id, EntropyShots.Id, SegmentSprites.Id, ClearRain.Id, MusicScan.Id];

    // ---- For each of them ----

    public static void Everything_ends_the_same_as_without_the_patch()
    {
        foreach (string id in Ids)
        {
            InWorld(id, world =>
            {
                var kinds = new HashSet<string>();
                long used = 0;
                for (int seed = 0; seed < 300; seed++)
                {
                    world.Switch(false);
                    long skipped = world.Skipped;
                    var without = world.Run(seed);
                    Check.Equal(skipped, world.Skipped, id + ": off");
                    world.Switch(true);
                    var with = world.Run(seed);
                    used += world.Skipped - skipped;
                    world.Compare(without, with, $"{id}, seed {seed}");
                    kinds.UnionWith(without.Select(line => line.Split(' ')[0]));
                }
                Check.True(used > 100, $"{id}: used {used} times");
                Check.True(kinds.IsSupersetOf(world.KindsToSee), $"{id}: {string.Join(", ", kinds.Take(20))}");
                world.Expect("Active");
            });
        }
    }

    public static void Hooks_around_the_method_stay_and_edits_of_it_turn_it_off()
    {
        foreach (string id in Ids)
        {
            InWorld(id, world =>
            {
                foreach (var target in world.Called)
                {
                    var before = world.Run(3);
                    int calls = 0;
                    using (Around(target, () => calls++))
                    {
                        world.Compare(before, world.Run(3), target.Name, exactly: true);
                        Check.True(calls > 0, $"{target.DeclaringType.Name}.{target.Name} still goes through the other mod");
                    }
                    world.Expect("Active");
                }
            });
            InWorld(id, world =>
            {
                world.Switch(false);
                var original = world.Run(3);
                world.Switch(true);
                using (new ILHook(world.Targets[^1], _ => { }))
                {
                    Check.True(world.Status.StartsWith("AutoDisabled (ForeignIlEdit"), world.Status);
                    world.Compare(original, world.Run(3), id, exactly: true);
                }
            });
        }
    }

    public static void What_it_counts_on_is_watched()
    {
        foreach (string id in Ids)
        {
            int tried = 0;
            var watched = new List<MethodBase>();
            InWorld(id, world => watched.AddRange(world.Patch.Dependencies.Select(dependency => dependency.TargetMethod)
                .Where(method => !method.IsGenericMethod && !method.DeclaringType.IsGenericType && !method.IsConstructor)));
            foreach (var method in watched.Take(12))
            {
                InWorld(id, world =>
                {
                    using (new ILHook(method, _ => { }))
                        Check.True(world.Status.StartsWith("AutoDisabled (ForeignIlEdit"), $"{id}, {method.DeclaringType.Name}.{method.Name}: {world.Status}");
                });
                tried++;
            }
            Check.True(tried >= 2, $"{id}: {tried} methods");
            string[] needed = id switch
            {
                ColosseumCheck.Id => ["NPC.SetDefaults", "NPCLoader.SetDefaults", "NPC.AnyNPCs", "NPCKillsTracker.GetKillCount", "NPC.GetBestiaryCreditId", "ModLoader.TryGetMod", "Utils.NextFloat"],
                EntropyShots.Id => ["CEUtils.getRectCentered", "Main.get_ActivePlayers"],
                SegmentSprites.Id => ["NPC.GetAlpha", "NPCLoader.GetAlpha", "CalamityGlobalNPC.GetAlpha", "GlobalNPCOverrides.GetAlpha", "ModNPC.GetAlpha", "SpriteBatch.Draw"],
                ClearRain.Id => ["NuclearRaindrop.Draw", "Main.EntitySpriteDraw", "SpriteBatch.Draw"],
                _ => ["Main.get_ActiveNPCs"],
            };
            if (id == ColosseumCheck.Id)
            {
                InWorld(id, world =>
                {
                    foreach (string name in new[] { "NPC..ctor", "BereftVassal..ctor", "ThanatosSmokeParticleSet..ctor", "BaseParticleSet..ctor", "ModType`2.get_CloneNewInstances" })
                        Check.True(world.Patch.Dependencies.Any(dependency => dependency.Target.ToString() == name), name);
                });
            }
            foreach (string name in needed)
                Check.True(watched.Any(method => $"{method.DeclaringType.Name}.{method.Name}" == name), $"{id}: {name}");
        }
    }

    public static void Another_thread_keeps_the_hooks_where_they_are()
    {
        foreach (string id in Ids)
        {
            InWorld(id, world =>
            {
                for (int target = 0; target < world.Targets.Length; target++)
                {
                    world.Restart();
                    var here = world.Run(5);
                    // The others only wait for the one that is asked for.
                    world.Only = world.Targets.Length > 1 ? target : -1;
                    var thread = new Thread(() => world.Run(5));
                    thread.Start();
                    thread.Join();
                    world.Only = -1;
                    Check.Equal(true, world.Guard.GetStatus(id).Value.HooksStay, $"{id}, {target}: noticed");
                    world.Switch(false);
                    Check.Equal(1, DetourManager.GetDetourInfo(world.Targets[target]).ILHooks.Count(), id + ": stays");
                    string counts = string.Join(" ", world.Counts);
                    var off = world.Run(5);
                    if (id != MusicScan.Id)
                        Check.Equal(counts, string.Join(" ", world.Counts), id + ": off by its flag");
                    world.Compare(off, here, id);
                }
            });
        }
    }

    public static void Verify_mode_compares_and_skips_nothing()
    {
        foreach (string id in new[] { ColosseumCheck.Id, EntropyShots.Id, MusicScan.Id })
        {
            InWorld(id, world =>
            {
                world.Switch(false);
                var expected = Enumerable.Range(0, 60).SelectMany(world.Run).ToArray();
                world.Switch(true);
                Check.True(world.Guard.SetVerifying(id, true), id + ": verify");
                long skipped = world.Skipped;
                Check.Equal(string.Join("|", expected), string.Join("|", Enumerable.Range(0, 60).SelectMany(world.Run)), id + ": same results");
                var counts = world.Counts;
                Check.True((long)counts[^2] > 25 && (long)counts[^1] == 0, $"{id}: verified {counts[^2]}, mismatches {counts[^1]}, {world.Status}");
                Check.Equal(skipped, world.Skipped, id + ": skips nothing");
                world.Expect("Active");
                world.Guard.SetVerifying(id, false);
                for (int seed = 0; seed < 20; seed++)
                    world.Run(seed);
                Check.True(world.Skipped > skipped && (long)world.Counts[^2] == (long)counts[^2], id + ": back to normal");
            });
        }
    }

    public static void Without_the_mod_there_is_nothing()
    {
        using var guard = new PatchManager(_ => { }, _ => { });
        foreach (string id in Ids)
            Check.True(World.Create(id, guard, _ => null) == null, id);
        foreach (string id in Ids)
            World.Create(id, guard, name => typeof(QuietTests).Assembly);
        World.ClearAll();
    }

    /// <summary>The mods loaded once more, with one method that answers yes at its end.</summary>
    public static void Changed_code_is_refused()
    {
        foreach (var (id, mod, type, method) in new[]
        {
            (ColosseumCheck.Id, "UnCalamityModMusic", "UnCalamityModMusic.Common.ModCompatibility.LostColosseum_Aftermath", "IsSceneEffectActive"),
            (SegmentSprites.Id, "InfernumMode", "InfernumMode.Content.BehaviorOverrides.BossAIs.DoG.DoGPhase1TailBehaviorOverride", "PreDraw"),
            (MusicScan.Id, "CalamityTouhouMusic", "CalamityTouhouMusic.Scenes.Boss.BaseBossScene", "SetSceneEffect"),
        })
        {
            if (InstalledMods.Find(mod) is not { } installed)
                continue;
            var changed = installed.With(installed.Code.GetType(type).GetMethod(method, Any));
            using var guard = new PatchManager(_ => { }, _ => { });
            var patch = World.Create(id, guard, name => name == mod ? changed : InstalledMods.Find(name)?.Code);
            guard.Register(patch);
            guard.ApplySettings(_ => true);
            guard.Install(new InstallOptions(false, false, _ => false));
            string status = guard.GetStatus(id).ToString();
            if (id == MusicScan.Id)
                Check.Equal(1, patch.Redirects.Length, "without the music of the other version");
            else
                Check.True(status.StartsWith($"NotInstalled (UnknownFingerprint: {type.Split('.')[^1]}.{method}"), status);
            World.ClearAll();
        }
    }

    // ---- The music of the Lost Colosseum ----

    public static void Random_numbers_that_a_mod_draws_are_noticed()
    {
        foreach (var (draws, runs, answers, reason) in new[]
        {
            (1, true, false, "random numbers: 1 more than expected"), (3, true, false, "random numbers: 3 more than expected"),
            (0, false, false, "random numbers: fewer than expected, or from another source"), (0, true, true, "the original says yes"),
        })
        {
            InWorld(ColosseumCheck.Id, world =>
            {
                // As if it came from somewhere in the original.
                using var hook = new Hook(world.Targets[0], (Func<object, Player, bool> original, object scene, Player player) =>
                {
                    bool answer = runs && original(scene, player);
                    for (int i = 0; i < draws; i++)
                        Main.rand.Next();
                    return answers || answer;
                });
                ((ColosseumWorld)world).Inside = false;
                world.Run(1);
                world.Expect("Active");
                Check.True(world.Guard.SetVerifying(world.Id, true), "verify");
                world.Run(1);
                Check.Equal($"AutoDisabled (CheckFailed: {reason})", world.Status, "status");
            });
        }
    }

    /// <summary>What Luminance and Infernum do in the game whenever an enemy is made, before our patch comes and after it.</summary>
    public static void What_the_new_enemy_does_to_the_health_bar_of_enemy_0_still_happens()
    {
        foreach (bool first in new[] { true, false })
        {
            using var others = first ? new BalancingMods() : null;
            InWorld(ColosseumCheck.Id, world =>
            {
                using var later = first ? null : new BalancingMods();
                var colosseum = (ColosseumWorld)world;
                colosseum.Inside = false;
                var lives = new List<string>();
                foreach (var enemies in new int[][] { [], [3], [0], [5, 0], [0, 7], [1, 2, 3] })
                {
                    colosseum.Bars = enemies;
                    world.Switch(false);
                    var without = world.Run(1);
                    world.Switch(true);
                    long skipped = world.Skipped;
                    Check.Equal(string.Join("|", without), string.Join("|", world.Run(1)), $"first {first}, bars for {string.Join(", ", enemies)}");
                    Check.Equal(enemies.Contains(0) ? skipped : skipped + 1, world.Skipped, "skipped only without a bar for enemy 0");
                    lives.AddRange(without);
                }
                Check.True(lives.Any(line => line.Contains(" 0:") && !line.Contains(" 0:-7")), "the original really writes into the bar: " + string.Join("|", lives));
                Check.True(world.Guard.SetVerifying(world.Id, true), "verify");
                foreach (var enemies in new int[][] { [3], [0] })
                {
                    colosseum.Bars = enemies;
                    world.Run(1);
                }
                Check.Equal("3 0 4 1 0", string.Join(" ", world.Counts), "compared once, for the world without such a bar");
                world.Expect("Active");
            });
        }
    }

    public static void Somebody_new_who_hears_of_new_enemies_turns_it_off()
    {
        InWorld(ColosseumCheck.Id, world =>
        {
            using var others = new BalancingMods();
            ((ColosseumWorld)world).Inside = false;
            world.Run(1);
            world.Expect("Active");
            int heard = 0;
            others.Listen(_ => heard++);
            long skipped = world.Skipped;
            world.Run(1);
            Check.True(world.Status.StartsWith("AutoDisabled (ForeignDetour"), world.Status);
            Check.True(heard > 0 && world.Skipped == skipped, "it hears of this one already");
        });
        InWorld(ColosseumCheck.Id, world =>
        {
            using var hook = new Hook(BalancingMods.Target, (Action<NPC, bool> original, NPC npc, bool create) => original(npc, create));
            Check.True(world.Status.StartsWith("AutoDisabled (ForeignDetour"), world.Status);
        });
    }

    public static void Verify_mode_notices_a_changed_health_bar() => InWorld(ColosseumCheck.Id, world =>
    {
        var colosseum = (ColosseumWorld)world;
        (colosseum.Inside, colosseum.Bars) = (false, [3]);
        // As if it came from somewhere in the original.
        using var hook = new Hook(world.Targets[0], (Func<object, Player, bool> original, object scene, Player player) =>
        {
            colosseum.SetLife(0, 1);
            return original(scene, player);
        });
        Check.True(world.Guard.SetVerifying(world.Id, true), "verify");
        world.Run(1);
        Check.Equal("AutoDisabled (CheckFailed: the original changes a health bar)", world.Status, "status");
    });

    /// <summary>The real methods of the two mods, put in as they do it.</summary>
    sealed class BalancingMods : IDisposable
    {
        public static readonly MethodInfo Target = typeof(NPCLoader).GetMethod("SetDefaults", Any);

        readonly Hook _hook = new(Target, ColosseumWorld.LuminanceHook, RuntimeHelpers.GetUninitializedObject(ColosseumWorld.LuminanceHook.DeclaringType));
        readonly FieldInfo _event = ColosseumWorld.LuminanceHook.DeclaringType.GetField("AfterHPBalancingEvent", Any);

        public BalancingMods() => _event.SetValue(null, ColosseumWorld.InfernumListener.CreateDelegate<Action<NPC>>());

        public void Listen(Action<NPC> listener) => _event.SetValue(null, Delegate.Combine((Delegate)_event.GetValue(null), listener));

        public void Dispose()
        {
            _event.SetValue(null, null);
            _hook.Dispose();
        }
    }

    public static void All_of_the_random_state_counts()
    {
        var state = new RandomState();
        var random = new UnifiedRandom(5);
        random.Next();
        state.Remember(random);
        Check.True(state.IsNow(random), "nothing drawn");
        var twin = new UnifiedRandom(5);
        twin.Next();
        Check.True(!state.IsNow(twin), "another object, with the same numbers");
        state.Copy.NextFloat(-0.36f, 0.36f);
        Check.True(!state.IsNow(random), "only the copy has drawn, and the source did not notice");
        random.NextFloat(-0.36f, 0.36f);
        Check.True(state.IsNow(random), "both have drawn the same");
        foreach (string field in new[] { "inext", "inextp" })
        {
            var one = typeof(UnifiedRandom).GetField(field, Any);
            int value = (int)one.GetValue(random);
            one.SetValue(random, value + 1);
            Check.True(!state.IsNow(random), field);
            one.SetValue(random, value);
        }
        var numbers = (int[])typeof(UnifiedRandom).GetField("SeedArray", Any).GetValue(random);
        for (int i = 0; i < numbers.Length; i++)
        {
            numbers[i]++;
            Check.True(!state.IsNow(random), "number " + i);
            numbers[i]--;
        }
        Check.True(state.IsNow(random), "as before");
        Check.Equal("0 more than expected", state.CountTo(random), "none");
        random.Next();
        random.Next();
        Check.Equal("2 more than expected", state.CountTo(random), "two");
    }

    // ---- Shields ----

    public static void Players_that_come_during_an_update_are_found_at_the_next_one() => InWorld(EntropyShots.Id, world =>
    {
        var shots = (ShotsWorld)world;
        shots.Fill();
        shots.NextUpdate();
        var shot = shots.Shot(hostile: true, damage: 5);
        shots.PutPlayer(3, shield: false);
        Main.player[2].ownedProjectileCounts[900] = 1;
        shots.NextUpdate();
        shots.Ask(shot);
        shots.Ask(shots.Shot(hostile: false, damage: 5));
        Check.Equal(2, shots.Collisions.Count, "two players");
        Check.Equal("1 1 0 0 0", string.Join(" ", shots.Counts), "one of each kind, and an empty slot has no shield");
        shots.PutPlayer(7, shield: true);
        shots.PutPlayer(0, shield: false);
        shots.NextUpdate();
        shots.Ask(shot);
        Check.True(shots.Log.Contains("block"), "the shield of the new player");
        // Its own player always counts, wherever that is.
        Main.myPlayer = 9;
        shots.Fill();
        shots.NextUpdate();
        shots.Ask(shots.Shot(hostile: true, damage: 5));
        shots.PutPlayer(9, shield: true);
        shots.Ask(shots.Shot(hostile: true, damage: 5));
        Check.True(shots.Log.Contains("block"), "this computer's own player in the same update");
    });

    public static void Verify_mode_notices_a_forgotten_player() => InWorld(EntropyShots.Id, world =>
    {
        var shots = (ShotsWorld)world;
        shots.Fill();
        shots.NextUpdate();
        Check.True(world.Guard.SetVerifying(world.Id, true), "verify");
        shots.Ask(shots.Shot(hostile: true, damage: 5));
        world.Expect("Active");
        shots.PutPlayer(20, shield: false);
        shots.Ask(shots.Shot(hostile: true, damage: 5));
        Check.True(world.Status.StartsWith("AutoDisabled (CheckFailed: projectile"), world.Status);
    });

    // ---- Sprites ----

    public static void Only_sprites_nobody_can_see_are_left_out() => InWorld(SegmentSprites.Id, world =>
    {
        var parts = (SegmentWorld)world;
        foreach (var (fade, expected) in new[] { (0f, 2), (1f, 4), (0.5f, 6), (1e-9f, 6), (0.9999999f, 6), (float.NaN, 6) })
        {
            parts.Fade = fade;
            foreach (int target in new[] { 0, 1 })
            {
                parts.Prepare(new Random(1));
                parts.DrawPart(target, Main.npc[1]);
                Check.Equal(expected, parts.Batch.Drawn().Length, $"fade {fade}, {target}");
            }
        }
    });

    /// <summary>What /stlab pixels needs from a patch, and with "broken" also from the scene.</summary>
    public static void The_lab_can_compare_the_picture_and_make_the_patch_skip_too_much()
    {
        foreach (string id in Ids)
            InWorld(id, world => Check.True(PatchSwitch.Find(world.Guard, id) is { IsActive: true, Skipped: 0 }, id));
        foreach (string id in new[] { SegmentSprites.Id, ClearRain.Id })
        {
            InWorld(id, world =>
            {
                var drawn = (DrawingWorld)world;
                drawn.Run(1);
                drawn.Run(1);
                using (var broken = Counterexample.For(PatchSwitch.Find(world.Guard, id)))
                {
                    int Draw(bool patched, bool on)
                    {
                        world.Switch(patched);
                        drawn.PrepareInvisible();
                        broken.Prepare(on);
                        drawn.DrawPrepared();
                        broken.Reset();
                        return drawn.Batch.Drawn().Count(sprite => sprite.StartsWith("seen"));
                    }

                    int without = Draw(patched: false, on: false);
                    Check.True(without > 0, $"{id}: something can be seen");
                    Check.Equal(0, Draw(patched: true, on: true), id + ": and is left out");
                    Check.Equal(without, Draw(patched: true, on: false), id + ": only while it is told to");
                }
                world.Switch(true);
                Check.Equal(string.Join("|", drawn.RunInvisible()), string.Join("|", drawn.RunInvisible()), "gone");
                Check.Equal(id == ClearRain.Id ? 0 : 14, drawn.Batch.Drawn().Length, id + ": as before");
            });
        }
    }

    public static void In_a_special_batch_everything_is_drawn()
    {
        foreach (string id in new[] { SegmentSprites.Id, ClearRain.Id })
        {
            InWorld(id, world =>
            {
                var drawn = (DrawingWorld)world;
                drawn.Run(1);
                drawn.Run(1);
                foreach (var (name, value) in new (string, object)[]
                {
                    ("blendState", BlendState.Opaque), ("blendState", new BlendState()), ("customEffect", RuntimeHelpers.GetUninitializedObject(typeof(Effect))),
                    ("sortMode", SpriteSortMode.Texture), ("depthStencilState", DepthStencilState.Default),
                })
                {
                    drawn.Special = (name, value);
                    drawn.Switch(false);
                    var without = drawn.RunInvisible();
                    drawn.Switch(true);
                    long skipped = drawn.Skipped;
                    Check.Equal(string.Join("\n", without), string.Join("\n", drawn.RunInvisible()), $"{id}, {name}");
                    Check.Equal(skipped, drawn.Skipped, $"{id}, {name}: nothing left out");
                }
                foreach (var usual in new[] { BlendState.AlphaBlend, BlendState.NonPremultiplied, BlendState.Additive })
                {
                    drawn.Special = ("blendState", usual);
                    long skipped = drawn.Skipped;
                    drawn.RunInvisible();
                    Check.True(drawn.Skipped > skipped, $"{id}, {usual.Name}: left out");
                }
            });
        }
    }

    /// <summary>What a sprite without any color does to a picture, worked out as the graphics card does it.</summary>
    public static void The_usual_blend_states_add_nothing_for_a_sprite_without_color()
    {
        foreach (var blend in new[] { BlendState.AlphaBlend, BlendState.NonPremultiplied, BlendState.Additive })
        {
            Check.True(blend.ColorBlendFunction == BlendFunction.Add && blend.AlphaBlendFunction == BlendFunction.Add, blend.Name);
            foreach (var destination in new[] { blend.ColorDestinationBlend, blend.AlphaDestinationBlend })
                Check.True(destination is Blend.One or Blend.InverseSourceAlpha, $"{blend.Name}: {destination}");
        }
    }

    public static void An_image_the_game_has_unloaded_is_looked_up_again() => InWorld(SegmentSprites.Id, world =>
    {
        var parts = (SegmentWorld)world;
        parts.Fade = 0.5f;
        parts.Prepare(new Random(1));
        parts.DrawPart(0, Main.npc[1]);
        string before = string.Join("\n", parts.Batch.Drawn());
        parts.ReplaceImages();
        parts.Prepare(new Random(1));
        parts.DrawPart(0, Main.npc[1]);
        string with = string.Join("\n", parts.Batch.Drawn());
        parts.Switch(false);
        parts.Prepare(new Random(1));
        parts.DrawPart(0, Main.npc[1]);
        Check.Equal(string.Join("\n", parts.Batch.Drawn()), with, "the new images");
        Check.True(with != before, "really others");
    });

    public static void A_mod_that_nobody_has_read_and_that_colors_enemies_keeps_it_off()
    {
        if (InstalledMods.Find("InfernumMode") == null)
            return;
        using var guard = new PatchManager(_ => { }, _ => { });
        guard.Register(SegmentSprites.Create(guard, name => InstalledMods.Find(name)?.Code, [typeof(UnknownColors)], () => []));
        guard.ApplySettings(_ => true);
        guard.Install(new InstallOptions(false, false, _ => false));
        Check.True(guard.GetStatus(SegmentSprites.Id).ToString().StartsWith("NotInstalled (UnknownFingerprint: UnknownColors.GetAlpha"), guard.GetStatus(SegmentSprites.Id).ToString());
        World.ClearAll();
    }

    /// <summary>Daybreak has a class for this hook. It only gets an object when another mod asks for the hook.</summary>
    public static void A_mod_that_colors_enemies_through_Daybreak_turns_it_off()
    {
        if (InstalledMods.Find("Daybreak") is not { } daybreak)
            return;
        var impl = daybreak.Code.GetType("Daybreak.Common.Features.Hooks.GlobalNPC_GetAlpha_Impl", true);
        foreach (bool used in new[] { false, true })
        {
            int asked = 0;
            World.Registered = () =>
            {
                asked++;
                return used ? [new Harmless(), (GlobalNPC)RuntimeHelpers.GetUninitializedObject(impl)] : [new Harmless()];
            };
            try
            {
                InWorld(SegmentSprites.Id, world =>
                {
                    world.Switch(false);
                    var original = world.Run(3);
                    world.Switch(true);
                    Check.Equal(0, asked, "not before the first drawing");
                    if (used)
                        Check.Equal(string.Join("\n", original), string.Join("\n", world.Run(3)), "the original draws");
                    else
                        world.Compare(original, world.Run(3), "as always");
                    world.Run(3);
                    Check.Equal(1, asked, "looked once");
                    if (used)
                        Check.Equal("AutoDisabled (ForeignSideEffect: , GlobalNPC_GetAlpha_Impl)", world.Status, "status");
                    else
                        world.Expect("Active");
                });
            }
            finally
            {
                World.Registered = () => [];
            }
        }
    }

    sealed class Harmless : GlobalNPC
    {
    }

    sealed class UnknownColors : GlobalNPC
    {
        public override Color? GetAlpha(NPC npc, Color drawColor) => Main.rand.NextBool() ? drawColor : null;
    }

    public static void Rain_is_drawn_until_its_color_is_gone() => InWorld(ClearRain.Id, world =>
    {
        var rain = (RainWorld)world;
        // Two frames as always, for the images.
        foreach (int frame in new[] { 1, 2, 3 })
        {
            rain.Prepare(0f, drops: 5);
            rain.DrawBoth();
            Check.Equal(frame < 3 ? 59 : 0, rain.Batch.Drawn().Length, "frame " + frame);
        }
        // A sheet needs a strength of 1 / 255, a drop needs less: its strength is divided by the strongest and by 4.
        foreach (var (strength, sprites) in new[] { (1.001f / 255f, 59), (0.999f / 255f, 5), (0.19f / 255f, 5), (0.17f / 255f, 0), (0.045f, 59) })
        {
            rain.Prepare(strength, drops: 5);
            rain.DrawBoth();
            Check.Equal(sprites, rain.Batch.Drawn().Length, $"strength {strength * 255f} / 255");
        }
        Main.CurrentDrawnEntityShader = 1;
        try
        {
            long skipped = world.Skipped;
            rain.Prepare(0f, drops: 0);
            try
            {
                rain.DrawBoth();
            }
            catch (Exception)
            {
                // There are no shaders outside the game.
            }
            Check.Equal(skipped, world.Skipped, "nothing goes with a shader for the sprites");
        }
        finally
        {
            Main.CurrentDrawnEntityShader = 0;
        }
    });

    // ---- Music ----

    public static void Music_of_the_other_mod_is_known_or_left_alone()
    {
        InWorld(MusicScan.Id, world =>
        {
            Check.True(MusicScan.Constant.Count(type => type.Namespace.StartsWith("CalamityTouhouMusic")) == 15, $"{MusicScan.Constant.Count} reviewed");
            Check.Equal(2, world.Targets.Length, "both searches");
        });
        if (InstalledMods.Find("CalamityMod") is not { } calamity)
            return;
        using var guard = new PatchManager(_ => { }, _ => { });
        var patch = MusicScan.Create(guard, name => name == "CalamityMod" ? calamity.Code : name == "CalamityTouhouMusic" ? typeof(QuietTests).Assembly : null, []);
        Check.Equal(1, patch.Redirects.Length, "another version of it: only Calamity's own");
        World.ClearAll();
    }

    internal static void PrintFingerprints()
    {
        using var guard = new PatchManager(_ => { }, _ => { });
        foreach (string id in Ids)
        {
            if (World.Create(id, guard, name => InstalledMods.Find(name)?.Code) is not { } patch)
                continue;
            foreach (var method in patch.Edits.Cast<GameMethod>().Concat(patch.Dependencies))
                Console.WriteLine($"{id}: {(method.Resolve() ? IlFingerprint.Compute(method.TargetMethod) : "missing")} {method.Target}");
            if (id == ColosseumCheck.Id && patch.Dependencies.Length > 9)
                Console.WriteLine($"{id}: {SkippedCode.Fingerprint(patch.Dependencies.Skip(8).Select(dependency => dependency.TargetMethod))} all behind it");
        }
        foreach (var method in new[] { ColosseumWorld.LuminanceHook, ColosseumWorld.InfernumListener })
            Console.WriteLine($"review {method.Name}: {ReviewedMethod.Fingerprint(method)}");
        Console.WriteLine($"SetSceneEffect: {IlFingerprint.Compute(World.Class("CalamityTouhouMusic", "CalamityTouhouMusic.Scenes.Boss.BaseBossScene").GetMethod("SetSceneEffect", Any))}");
        World.ClearAll();
    }

    // ---- Helpers ----

    /// <summary>For targets with any arguments.</summary>
    static IDisposable Around(MethodInfo target, Action called) => target.GetParameters().Length switch
    {
        0 => new Hook(target, (Action<object> original, object self) => { called(); original(self); }),
        3 => new Hook(target, (Func<object, NPC, SpriteBatch, Color, bool> original, object self, NPC npc, SpriteBatch batch, Color color) => { called(); return original(self, npc, batch, color); }),
        _ when target.GetParameters()[0].ParameterType == typeof(Projectile) => new Hook(target, (Func<object, Projectile, bool> original, object self, Projectile projectile) => { called(); return original(self, projectile); }),
        _ => new Hook(target, (Func<object, Player, bool> original, object self, Player player) => { called(); return original(self, player); }),
    };

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void InWorld(string id, Action<World> test)
    {
        string[] needed = id switch { ColosseumCheck.Id => ["UnCalamityModMusic"], EntropyShots.Id => ["CalamityEntropy"], MusicScan.Id => ["CalamityTouhouMusic"], _ => [] };
        if (needed.FirstOrDefault(name => InstalledMods.Find(name) == null) is { } missing)
        {
            Console.WriteLine($"      SKIPPED: {missing} is not installed");
            return;
        }
        // The enemies, the parts of Calamity and Infernum they carry, and the numbers of Calamity's enemies come from there.
        EnemyHandlerTests.OnGame(TypeFirst.GoozmaId, enemies =>
        {
            enemies.Fill();
            using World world = id switch
            {
                ColosseumCheck.Id => new ColosseumWorld(enemies), EntropyShots.Id => new ShotsWorld(enemies), SegmentSprites.Id => new SegmentWorld(enemies),
                ClearRain.Id => new RainWorld(enemies), _ => new MusicWorld(enemies),
            };
            world.Expect("Active");
            test(world);
        });
    }

    /// <summary>One patch on the real code.</summary>
    internal abstract class World : IDisposable
    {
        public readonly string Id;
        public readonly PatchManager Guard = new(_ => { }, _ => { });
        public readonly Patch Patch;
        public readonly MethodInfo[] Targets;
        protected readonly EnemyHandlerTests.EnemyGame Enemies;
        readonly List<IDisposable> _hooks = [];

        /// <summary>What the mods have registered for all enemies.</summary>
        public static Func<IEnumerable<GlobalNPC>> Registered = () => [];

        /// <summary>What <see cref="Run"/> goes through.</summary>
        public virtual MethodInfo[] Called => Targets;

        /// <summary>Run only calls this target. -1 for all.</summary>
        public int Only = -1;

        protected World(string id, EnemyHandlerTests.EnemyGame enemies)
        {
            (Id, Enemies) = (id, enemies);
            Patch = Create(id, Guard, name => InstalledMods.Find(name)?.Code);
            Guard.Register(Patch);
            Guard.ApplySettings(_ => true);
            Guard.Install(new InstallOptions(false, false, _ => false));
            Guard.FinishLoading();
            Targets = [.. Patch.Edits.Select(edit => (MethodInfo)edit.TargetMethod)];
        }

        public static Patch Create(string id, PatchManager guard, Func<string, Assembly> codeOf) => id switch
        {
            ColosseumCheck.Id => ColosseumCheck.Create(guard, codeOf),
            EntropyShots.Id => EntropyShots.Create(guard, codeOf),
            SegmentSprites.Id => SegmentSprites.Create(guard, codeOf, new[] { "CalValEX", "CalamityMod", "InfernumMode", "Daybreak" }.SelectMany(MusicScanTests.TypesOf), Registered),
            ClearRain.Id => ClearRain.Create(guard, codeOf),
            _ => MusicScan.Create(guard, codeOf, new[] { "CalamityTouhouMusic", "CalamityMod" }.SelectMany(MusicScanTests.TypesOf)),
        };

        public static void ClearAll()
        {
            ColosseumCheck.Clear();
            EntropyShots.Clear();
            SegmentSprites.Clear();
            ClearRain.Clear();
            MusicScan.Clear();
        }

        public string Status => Guard.GetStatus(Id).ToString();

        public void Expect(string status) => Check.Equal(status, Status, Id);

        public void Switch(bool on)
        {
            Guard.SetEnabled(Id, on);
            Guard.UpdateHooks();
        }

        /// <summary>Forgets that another thread was there.</summary>
        public void Restart()
        {
            Patch.HooksStay = false;
            Switch(false);
            Switch(true);
            Expect("Active");
        }

        public long Skipped => Id switch { ColosseumCheck.Id => ColosseumCheck.Skipped, EntropyShots.Id => EntropyShots.Skipped, SegmentSprites.Id => SegmentSprites.Skipped, ClearRain.Id => ClearRain.Skipped, _ => MusicScan.Skipped };

        public object[] Counts => Id switch { ColosseumCheck.Id => ColosseumCheck.Counts, EntropyShots.Id => EntropyShots.Counts, SegmentSprites.Id => SegmentSprites.Counts, ClearRain.Id => ClearRain.Counts, _ => MusicScan.Counts };

        /// <summary>How the lines of <see cref="Run"/> begin that a comparison has to have seen.</summary>
        public abstract string[] KindsToSee { get; }

        public abstract string[] Run(int seed);

        public virtual void Compare(string[] without, string[] with, string what, bool exactly = false) => Check.Equal(string.Join("\n", without), string.Join("\n", with), what);

        protected void Replace(Type owner, string method, Delegate by) => _hooks.Add(new Hook(owner.GetMethod(method, Any), by));

        public virtual void Dispose()
        {
            Guard.Dispose();
            _hooks.ForEach(hook => hook.Dispose());
            foreach (var target in Targets)
                Check.Equal(false, DetourManager.GetDetourInfo(target).IsDetoured, "left on " + target.Name);
            ClearAll();
            foreach (var adapter in new[] { typeof(ColosseumCheck), typeof(EntropyShots), typeof(SegmentSprites), typeof(ClearRain), typeof(MusicScan) })
                Check.True(adapter.GetFields(Any).All(field => field.IsLiteral || !field.IsStatic || field.FieldType == typeof(string[]) || field.GetValue(null) == null), adapter.Name + " still holds on to the mod");
        }

        protected static object Raw(Type type) => RuntimeHelpers.GetUninitializedObject(type);

        public static Type Class(string mod, string name) => InstalledMods.Find(mod).Code.GetType(name, true);

        protected static void Set(object owner, string field, object value) => (owner as Type ?? owner.GetType()).GetField(field, Any).SetValue(owner is Type ? null : owner, value);

        protected static T Get<T>(Type owner, string field) => (T)owner.GetField(field, Any).GetValue(null);
    }

    internal sealed class ColosseumWorld : World
    {
        /// <summary>Kills are counted by name.</summary>
        const int Vassal = 4;

        readonly IDictionary<string, Mod> _mods = Get<IDictionary<string, Mod>>(typeof(ModLoader), "modsByName");
        readonly IDictionary _found = Get<IDictionary>(typeof(ModTypeLookup<ModNPC>), "tieredDict");
        readonly Func<Player, bool> _ask;
        readonly (BestiaryUnlocksTracker, UnifiedRandom, bool) _before = (Main.BestiaryTracker, Main.rand, Main.dedServ);
        readonly Type _flags = Class("UnCalamityModMusic", "UnCalamityModMusic.Common.MusicFlags");

        /// <summary>Null for any.</summary>
        public bool? Inside;

        public static MethodInfo LuminanceHook => Class("Luminance", "Luminance.Core.Balancing.InternalBalancingManager").GetMethod("SetDefaults_LuminanceHPBalancing", Any);

        public static MethodInfo InfernumListener => Class("InfernumMode", "InfernumMode.Core.ILEditingStuff.OverrideSystemHooks").GetMethod("InternalBalancingManager_AfterHPBalancingEvent", Any);

        /// <summary>Calamity shows a health bar for each of these enemies. Null for random ones.</summary>
        public int[] Bars;

        static readonly FieldInfo AllBars = Class("CalamityMod", "CalamityMod.UI.BossHealthBarManager").GetField("Bars", Any);

        readonly Hook _maker;
        readonly object _barsBefore = AllBars.GetValue(null);
        readonly IList _bars = (IList)Activator.CreateInstance(AllBars.FieldType);

        public void SetLife(int bar, long life) => Set(_bars[bar], "InitialMaxLife", life);

        public ColosseumWorld(EnemyHandlerTests.EnemyGame enemies) : base(ColosseumCheck.Id, enemies)
        {
            AllBars.SetValue(null, _bars);
            // The stand-in is an enemy of the game itself. This gives it the real object of Infernum, as every new Bereft Vassal gets one.
            var real = Class("InfernumMode", "InfernumMode.Content.BehaviorOverrides.BossAIs.GreatSandShark.BereftVassal");
            _maker = new Hook(typeof(NPCLoader).GetNestedTypes(Any).SelectMany(type => type.GetMethods(Any)).Single(method => method.Name.StartsWith("<SetDefaults>b__")),
                (Action<object, NPC> original, object self, NPC npc) =>
                {
                    original(self, npc);
                    if (npc.type == Vassal)
                        Activator.CreateInstance(real, true);
                });
            _ask = Targets[0].CreateDelegate<Func<Player, bool>>(Raw(Targets[0].DeclaringType));
            var content = new VassalStandIn();
            typeof(ModType<NPC, ModNPC>).GetProperty("Entity").SetValue(content, new NPC { type = Vassal });
            _found["InfernumMode"] = new Dictionary<string, ModNPC> { ["BereftVassal"] = content };
            Main.BestiaryTracker = new BestiaryUnlocksTracker();
            ContentSamples.NpcBestiaryCreditIdsByNpcNetIds[Vassal] = "Vassal";
            Main.dedServ = true;
        }

        sealed class VassalStandIn : ModNPC
        {
        }

        public override string[] KindsToSee => ["True", "False"];

        public override string[] Run(int seed)
        {
            var random = new Random(seed);
            Main.rand = new UnifiedRandom(seed);
            Set(_flags, "LostColosseum", Inside ?? random.Next(3) == 0);
            _mods.Remove("InfernumMode");
            if (random.Next(5) != 0)
                _mods["InfernumMode"] = Enemies.InfernumMod;
            Enemies.Fill();
            // The enemies here have no data of Infernum. Off, it only writes into the health bar.
            Enemies.SetInfernum(false);
            Main.npc[0].active = false;
            if (random.Next(4) == 0)
                Enemies.Put(random.Next(20), Vassal);
            var vassal = new NPC();
            vassal.SetDefaults(Vassal);
            Main.BestiaryTracker.Kills.SetKillCountDirectly(vassal.GetBestiaryCreditId(), random.Next(3));
            _bars.Clear();
            foreach (int enemy in Bars ?? [.. Enumerable.Range(0, random.Next(4)).Select(_ => random.Next(6))])
            {
                var bar = Raw(Class("CalamityMod", "CalamityMod.UI.BossHealthBarManager+BossHPUI"));
                Set(bar, "NPCIndex", enemy);
                Set(bar, "InitialMaxLife", -7L);
                _bars.Add(bar);
            }
            string answer = _ask(Main.LocalPlayer).ToString();
            string lives = string.Concat(_bars.Cast<object>().Select(bar => $" {bar.GetType().GetField("NPCIndex").GetValue(bar)}:{bar.GetType().GetField("InitialMaxLife").GetValue(bar)}"));
            return [$"{answer} {Main.rand.Next()}{lives}"];
        }

        public override void Dispose()
        {
            _mods.Remove("InfernumMode");
            _found.Remove("InfernumMode");
            ContentSamples.NpcBestiaryCreditIdsByNpcNetIds.Remove(Vassal);
            Set(_flags, "LostColosseum", false);
            _maker.Dispose();
            AllBars.SetValue(null, _barsBefore);
            (Main.BestiaryTracker, Main.rand, Main.dedServ) = _before;
            base.Dispose();
        }
    }

    internal sealed class ShotsWorld : World
    {
        const int Shield = 900;

        static Player[] _all;

        readonly Player[] _players = [.. Main.player];
        readonly Projectile[] _projectiles = [.. Main.projectile];
        readonly (int, uint) _before = (Main.myPlayer, Main.GameUpdateCount);
        readonly Type _part = Class("CalamityEntropy", "CalamityEntropy.Content.Projectiles.WelkingShieldGProj");
        readonly Type _shield = Class("CalamityEntropy", "CalamityEntropy.Content.Projectiles.WelkingShield");

        /// <summary>Everything that was asked and done, in order.</summary>
        public readonly List<string> Log = [];
        public readonly List<string> Collisions = [];
        Random _random = new(0);
        bool _alwaysHits = true;

        public ShotsWorld(EnemyHandlerTests.EnemyGame enemies) : base(EntropyShots.Id, enemies)
        {
            _all ??= [.. Enumerable.Range(0, 256).Select(i => new Player { whoAmI = i })];
            var part = Part(friendly: false);
            typeof(ContentInstance<>).MakeGenericType(_part).GetProperty("Instance").SetValue(null, part);
            var shield = (ModProjectile)Raw(_shield);
            typeof(ModType<Projectile, ModProjectile>).GetProperty("Entity").SetValue(shield, new Projectile { type = Shield });
            typeof(ContentInstance<>).MakeGenericType(_shield).GetProperty("Instance").SetValue(null, shield);
            Replace(_shield, "Block", (Action<object> _, object shield) => Log.Add("block"));
            Replace(typeof(Projectile), "Colliding", (Func<Projectile, Rectangle, Rectangle, bool> _, Projectile projectile, Rectangle mine, Rectangle player) =>
            {
                Collisions.Add($"{projectile.whoAmI} {mine} {player}");
                return _alwaysHits || _random.Next(2) == 0;
            });
        }

        GlobalProjectile Part(bool friendly)
        {
            var part = (GlobalProjectile)Raw(_part);
            typeof(GlobalType<GlobalProjectile>).GetProperty("PerEntityIndex", Any).SetValue(part, (short)0);
            Set(part, "friendly", friendly);
            return part;
        }

        public void NextUpdate() => typeof(Main).GetField("_gameUpdateCount", Any).SetValue(null, Main.GameUpdateCount + 1);

        public void PutPlayer(int slot, bool shield)
        {
            var player = Main.player[slot];
            (player.active, player.position, player.width, player.height) = (true, new Vector2(100 + slot * 3, 200), 20, 42);
            player.ownedProjectileCounts[Shield] = shield ? 1 : 0;
            if (!shield)
                return;
            var held = (ModProjectile)Raw(_shield);
            Set(held, "btime", 10);
            var projectile = Main.projectile[slot] = new Projectile { whoAmI = slot, active = true, type = Shield, velocity = new Vector2(1, 0), position = new Vector2(100, 200) };
            typeof(Projectile).GetProperty("ModProjectile").SetValue(projectile, held);
        }

        public void Fill()
        {
            Log.Clear();
            Collisions.Clear();
            for (int i = 0; i < Main.player.Length; i++)
            {
                Main.player[i] = _all[i];
                (_all[i].active, _all[i].ownedProjectileCounts[Shield]) = (false, 0);
            }
            for (int i = 0; i < Main.projectile.Length; i++)
                Main.projectile[i] = new Projectile { whoAmI = i };
            PutPlayer(0, shield: false);
        }

        public Projectile Shot(bool hostile, int damage)
        {
            var shot = new Projectile { whoAmI = 500, active = true, type = 1, hostile = hostile, damage = damage, position = new Vector2(150, 200), velocity = new Vector2(-3, 1), width = 10, height = 10 };
            typeof(Projectile).GetField("_globals", Any).SetValue(shot, new[] { Part(friendly: false) });
            return shot;
        }

        public string Ask(Projectile shot)
        {
            bool answer = Targets[0].CreateDelegate<Func<Projectile, bool>>(((GlobalProjectile[])typeof(Projectile).GetField("_globals", Any).GetValue(shot))[0])(shot);
            return $"{answer} {shot.velocity} {shot.hostile} {shot.friendly} {shot.owner} {shot.damage}";
        }

        public override string[] KindsToSee => ["True", "block", "500"];

        public override string[] Run(int seed)
        {
            var random = new Random(seed);
            (_random, _alwaysHits) = (new Random(seed), false);
            Fill();
            for (int i = random.Next(4) == 0 ? random.Next(4) : 0; i > 0; i--)
                PutPlayer(random.Next(4) == 0 ? 254 : random.Next(255), random.Next(3) == 0);
            if (random.Next(3) == 0)
                PutPlayer(0, shield: true);
            NextUpdate();
            var shots = Enumerable.Range(0, 12).Select(_ => Shot(random.Next(3) != 0, random.Next(4) switch { 0 => 0, 1 => -1, _ => 40 })).ToArray();
            var ends = shots.Select(Ask).ToArray();
            _alwaysHits = true;
            return [.. ends, .. Log, .. Collisions];
        }

        public override void Dispose()
        {
            _players.CopyTo(Main.player, 0);
            _projectiles.CopyTo(Main.projectile, 0);
            Main.myPlayer = _before.Item1;
            typeof(Main).GetField("_gameUpdateCount", Any).SetValue(null, _before.Item2);
            base.Dispose();
        }
    }

    /// <summary>The game's own sprite batch, that never gets to the graphics card.</summary>
    internal sealed class PaperBatch
    {
        const int Room = 512;

        static readonly FieldInfo Sprites = typeof(SpriteBatch).GetField("spriteInfos", Any);

        public readonly SpriteBatch Batch = (SpriteBatch)RuntimeHelpers.GetUninitializedObject(typeof(SpriteBatch));

        public PaperBatch()
        {
            GC.SuppressFinalize(Batch);
            Set("beginCalled", true);
            Sprites.SetValue(Batch, Array.CreateInstance(Sprites.FieldType.GetElementType(), Room));
            foreach (string name in new[] { "textureInfo", "vertexInfo", "sortedSpriteInfos" })
            {
                var field = typeof(SpriteBatch).GetField(name, Any);
                field.SetValue(Batch, Array.CreateInstance(field.FieldType.GetElementType(), Room));
            }
        }

        public void Set(string name, object value) => typeof(SpriteBatch).GetField(name, Any).SetValue(Batch, value);

        public void Begin((string Name, object Value) special)
        {
            Set("numSprites", 0);
            Set("sortMode", SpriteSortMode.Deferred);
            Set("blendState", BlendState.AlphaBlend);
            Set("depthStencilState", DepthStencilState.None);
            Set("customEffect", null);
            if (special.Name != null)
                Set(special.Name, special.Value);
        }

        /// <summary>Each sprite with its image and everything else to the last bit. Transparent ones begin with "clear".</summary>
        public string[] Drawn()
        {
            // A batch that does not sort already keeps the corners.
            bool sorted = (SpriteSortMode)Get("sortMode") != SpriteSortMode.Deferred;
            var sprites = (Array)Get(sorted ? "spriteInfos" : "vertexInfo");
            var images = (Texture2D[])Get("textureInfo");
            var fields = sprites.GetType().GetElementType().GetFields(Any).Where(field => !field.IsStatic).ToArray();
            return [.. Enumerable.Range(0, (int)Get("numSprites")).Select(i =>
            {
                object sprite = sprites.GetValue(i);
                var values = fields.Select(field => field.GetValue(sprite)).ToArray();
                bool clear = values.OfType<Color>().All(color => color.PackedValue == 0);
                return (clear ? "clear " : "seen ") + (sorted ? "" : images[i].Name + " ") + string.Join(" ", values.Select(Exact));
            })];
        }

        object Get(string name) => typeof(SpriteBatch).GetField(name, Any).GetValue(Batch);

        static string Exact(object value) => value switch
        {
            float number => BitConverter.SingleToInt32Bits(number).ToString("X"),
            Vector2 place => Exact(place.X) + "," + Exact(place.Y),
            Vector3 place => Exact(place.X) + "," + Exact(place.Y) + "," + Exact(place.Z),
            Color color => color.PackedValue.ToString("X"),
            _ => value.ToString(),
        };
    }

    internal abstract class DrawingWorld : World
    {
        public readonly PaperBatch Batch = new();
        public (string Name, object Value) Special;

        readonly SpriteBatch _before = Main.spriteBatch;
        readonly Dictionary<string, Mod> _added = [];
        readonly Dictionary<string, IAsset> _images = [];
        int _made;

        protected DrawingWorld(string id, EnemyHandlerTests.EnemyGame enemies) : base(id, enemies) => Main.spriteBatch = Batch.Batch;

        protected void AddImages(string mod, params string[] names)
        {
            var repository = Raw(typeof(AssetRepository));
            Set(repository, "_assets", _images);
            Set(repository, "_requestLock", new object());
            var real = (Mod)Raw(InstalledMods.Find(mod).Code.GetTypes().First(type => type.IsSubclassOf(typeof(Mod)) && !type.IsAbstract));
            Set(typeof(Mod), "<Assets>k__BackingField", real, repository);
            _added[mod] = Get<IDictionary<string, Mod>>(typeof(ModLoader), "modsByName")[mod] = real;
            foreach (string name in names)
                _images[AssetPathHelper.CleanPath(name)] = Image();
        }

        static void Set(Type owner, string field, object target, object value) => owner.GetField(field, Any).SetValue(target, value);

        IAsset Image()
        {
            var texture = (Texture2D)Raw(typeof(Texture2D));
            GC.SuppressFinalize(texture);
            texture.Name = "image" + _made++;
            Set(typeof(Texture2D), "<Width>k__BackingField", texture, 40 + _made);
            Set(typeof(Texture2D), "<Height>k__BackingField", texture, 60 + _made);
            var asset = Raw(typeof(Asset<Texture2D>));
            Set(typeof(Asset<Texture2D>), "ownValue", asset, texture);
            Set(typeof(Asset<Texture2D>), "<State>k__BackingField", asset, AssetState.Loaded);
            return (IAsset)asset;
        }

        /// <summary>As if the game had unloaded them all.</summary>
        public void ReplaceImages()
        {
            foreach (string name in _images.Keys.ToArray())
            {
                Set(typeof(Asset<Texture2D>), "<State>k__BackingField", _images[name], AssetState.NotLoaded);
                _images[name] = Image();
            }
        }

        /// <summary>A world in which something is left out in a usual batch.</summary>
        public string[] RunInvisible()
        {
            PrepareInvisible();
            return DrawPrepared();
        }

        public abstract void PrepareInvisible();

        public abstract string[] DrawPrepared();

        /// <summary>The same sprites in the same order. Only transparent ones may be missing, and those that are there must have been there before.</summary>
        public override void Compare(string[] without, string[] with, string what, bool exactly = false)
        {
            if (!exactly)
            {
                int at = 0;
                foreach (string sprite in with)
                {
                    while (at < without.Length && without[at] != sprite)
                        Check.True(without[at++].StartsWith("clear "), $"{what}: missing {without[at - 1]}");
                    Check.True(at++ < without.Length, $"{what}: not in the original: {sprite}");
                }
                Check.True(without.Skip(at).All(sprite => sprite.StartsWith("clear ")), what + ": missing at the end");
                return;
            }
            base.Compare(without, with, what);
        }

        public override void Dispose()
        {
            Main.spriteBatch = _before;
            foreach (string mod in _added.Keys)
                Get<IDictionary<string, Mod>>(typeof(ModLoader), "modsByName").Remove(mod);
            base.Dispose();
        }
    }

    internal sealed class SegmentWorld : DrawingWorld
    {
        readonly Func<NPC, SpriteBatch, Color, bool>[] _draw;
        readonly (Vector2, float) _screen = (Main.screenPosition, Main.GlobalTimeWrappedHourly);

        public float Fade;
        bool _phase2 = true;

        public SegmentWorld(EnemyHandlerTests.EnemyGame enemies) : base(SegmentSprites.Id, enemies)
        {
            _draw = [.. Targets.Select(target => target.CreateDelegate<Func<NPC, SpriteBatch, Color, bool>>(Raw(target.DeclaringType)))];
            const string Folder = "Content/BehaviorOverrides/BossAIs/DoG/DoG";
            AddImages("InfernumMode", [.. new[] { "Body", "Tail" }.SelectMany(part => new[] { "P2" + part, $"P2{part}Glow", $"P2{part}Antimatter", $"P2{part}GlowAntimatter", "P1" + part, $"P1{part}Glowmask" }).Select(name => Folder + name)]);
        }

        public override string[] KindsToSee => ["seen", "clear"];

        public void Prepare(Random random)
        {
            Enemies.Fill();
            for (int i = 0; i < 8; i++)
            {
                Enemies.Put(i, EnemyHandlerTests.EnemyGame.Number("CalamityMod.NPCs.DevourerofGods.DevourerofGods" + (i == 0 ? "Head" : "Body")));
                var npc = Main.npc[i];
                (npc.alpha, npc.rotation, npc.scale, npc.position) = (random.Next(3) switch { 0 => 0, 1 => 255, _ => random.Next(256) }, random.NextSingle() * 7 - 3, random.NextSingle() * 2, new Vector2(random.NextSingle() * 3000, random.NextSingle() * 3000));
            }
            Set(Class("CalamityMod", "CalamityMod.NPCs.CalamityGlobalNPC"), "DoGHead", 0);
            var infernum = EnemyHandlerTests.EnemyGame.PartsOf(Main.npc[0])[1];
            var values = (float[])infernum.GetType().GetField("ExtraAI", Any).GetValue(infernum);
            (values[6], values[26]) = (_phase2 ? 1f : 0f, Fade);
            (Main.screenPosition, Main.GlobalTimeWrappedHourly) = (new Vector2(random.NextSingle() * 1000, 50), random.NextSingle() * 3600);
            Batch.Begin(Special);
        }

        public void DrawPart(int target, NPC npc, Color? light = null) => Check.Equal(false, _draw[target](npc, null, light ?? Color.Gray), "the game does not draw it again");

        public override string[] Run(int seed)
        {
            var random = new Random(seed);
            (Fade, _phase2) = (random.Next(4) switch { 0 => random.NextSingle(), 1 => 1f, _ => 0f }, random.Next(6) != 0);
            var drawn = DrawAll(random);
            (Fade, _phase2) = (0f, true);
            return drawn;
        }

        string[] DrawAll(Random random)
        {
            Prepare(random);
            return Draw(random);
        }

        string[] Draw(Random random)
        {
            for (int i = 1; i < 8; i++)
            {
                int target = Only >= 0 ? Only : i % 2;
                DrawPart(target, Main.npc[i], new Color(random.Next(256), random.Next(256), random.Next(256)));
            }
            return [.. Batch.Drawn(), .. Main.npc.Take(8).Select(npc => "size " + npc.scale)];
        }

        public override void PrepareInvisible()
        {
            Fade = 0f;
            Prepare(new Random(4));
        }

        public override string[] DrawPrepared() => Draw(new Random(4));

        public override void Dispose()
        {
            (Main.screenPosition, Main.GlobalTimeWrappedHourly) = _screen;
            Set(Class("CalamityMod", "CalamityMod.NPCs.CalamityGlobalNPC"), "DoGHead", -1);
            base.Dispose();
        }
    }

    internal sealed class RainWorld : DrawingWorld
    {
        readonly object _rain;
        readonly Action _sheets, _drops;
        readonly IList _list;
        readonly Type _drop;
        readonly float _wind = Main.windSpeedCurrent;

        public RainWorld(EnemyHandlerTests.EnemyGame enemies) : base(ClearRain.Id, enemies)
        {
            var torrent = Targets[1].DeclaringType;
            _rain = Raw(torrent);
            (_sheets, _drops) = (Targets[0].CreateDelegate<Action>(_rain), Targets[1].CreateDelegate<Action>(_rain));
            _list = Get<IList>(torrent, "Raindrops");
            _drop = torrent.GetNestedType("NuclearRaindrop", Any);
            string sheet = (string)torrent.GetMethod("get_Texture", Any).Invoke(_rain, null);
            AddImages("CalamityMod", sheet[(sheet.IndexOf('/') + 1)..], "ForegroundDrawing/LoopingTextures/NuclearTorrentRaindrop");
            // The lab looks for the rain among what Calamity has registered.
            var calamity = ModLoader.GetMod("CalamityMod");
            var content = Activator.CreateInstance(typeof(Mod).Assembly.GetType("Terraria.ModLoader.ContentCache"), Any, null, [calamity], null);
            content.GetType().GetMethod("Add", Any).Invoke(content, [_rain]);
            typeof(Mod).GetProperty("Content", Any).SetValue(calamity, content);
        }

        public override string[] KindsToSee => ["seen", "clear"];

        public void Prepare(float strength, int drops, Random random = null)
        {
            random ??= new Random(3);
            Set(_rain.GetType().BaseType, "Intensity", strength);
            Set(_rain.GetType().BaseType, "Parallax", new Vector2(random.NextSingle() * 9000 - 4000, random.NextSingle() * 9000));
            Main.windSpeedCurrent = random.NextSingle() - 0.5f;
            _list.Clear();
            for (int i = 0; i < drops; i++)
                _list.Add(Activator.CreateInstance(_drop, new Vector2(random.NextSingle() * 1900, random.NextSingle() * 1000), new Vector2(random.NextSingle(), 20)));
            Batch.Begin(Special);
        }

        void Set(Type owner, string field, object value) => owner.GetField(field, Any).SetValue(_rain, value);

        public void DrawBoth()
        {
            if (Only != 1)
                _sheets();
            if (Only != 0)
                _drops();
        }

        public override string[] Run(int seed)
        {
            var random = new Random(seed);
            Prepare(random.Next(5) switch { 0 => random.NextSingle() * 0.045f, 1 => random.NextSingle() * 0.006f, 2 => random.NextSingle() * 1e-30f, _ => 0f }, random.Next(1, 40), random);
            DrawBoth();
            return Batch.Drawn();
        }

        public override void PrepareInvisible() => Prepare(0f, 9);

        public override string[] DrawPrepared()
        {
            DrawBoth();
            return Batch.Drawn();
        }

        public override void Dispose()
        {
            _list.Clear();
            Main.windSpeedCurrent = _wind;
            base.Dispose();
        }
    }

    /// <summary>All kinds of music of CalamityTouhouMusic.</summary>
    internal sealed class MusicWorld : World
    {
        readonly Func<Player, bool>[] _ask;
        readonly object _settings;
        readonly Vector2 _screen = Main.screenPosition;
        readonly int[] _bosses;

        // MusicScanTests has the music of Calamity.
        public override MethodInfo[] Called => [Targets[^1]];

        public MusicWorld(EnemyHandlerTests.EnemyGame enemies) : base(MusicScan.Id, enemies)
        {
            var scenes = MusicScanTests.TypesOf("CalamityTouhouMusic").Where(type => type.IsSubclassOf(Targets[^1].DeclaringType) && !type.IsAbstract).ToArray();
            var settings = Class("CalamityTouhouMusic", "CalamityTouhouMusic.CTMConfig");
            typeof(ContentInstance<>).MakeGenericType(settings).GetProperty("Instance").SetValue(null, _settings = Raw(settings));
            foreach (var field in settings.GetFields(Any).Where(field => field.FieldType == typeof(bool)))
                field.SetValue(_settings, true);
            _ask = [.. scenes.Select(type => type.GetMethod("IsSceneEffectActive").CreateDelegate<Func<Player, bool>>(Raw(type)))];
            _bosses = [.. scenes.SelectMany(type => new[] { (int)type.GetMethod("get_BossID", Any).Invoke(Raw(type), null) }.Concat((int[])type.GetMethod("get_AdditionalNPCs", Any).Invoke(Raw(type), null)))];
        }

        public override string[] KindsToSee => ["True", "False"];

        public override string[] Run(int seed)
        {
            var random = new Random(seed);
            Enemies.Fill();
            Main.npc[0].active = false;
            for (int i = random.Next(12); i > 0; i--)
            {
                int slot = random.Next(Main.maxNPCs);
                Enemies.Put(slot, random.Next(2) == 0 ? _bosses[random.Next(_bosses.Length)] : random.Next(1, 600));
                Main.npc[slot].position = new Vector2(random.NextSingle() * 30000, 1000);
                Main.npc[slot].active = random.Next(5) != 0;
            }
            Main.screenPosition = new Vector2(random.NextSingle() * 30000, 800);
            foreach (var field in _settings.GetType().GetFields(Any).Where(field => field.FieldType == typeof(bool)))
                field.SetValue(_settings, random.Next(6) != 0);
            return [.. _ask.Select((ask, i) =>
            {
                try
                {
                    return ask(Main.LocalPlayer) + " " + i;
                }
                catch (Exception e)
                {
                    return e.GetType().Name + " " + i;
                }
            })];
        }

        public override void Dispose()
        {
            Main.screenPosition = _screen;
            base.Dispose();
        }
    }
}
