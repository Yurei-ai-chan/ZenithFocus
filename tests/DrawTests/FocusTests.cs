using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using GuardTests;
using Microsoft.Xna.Framework;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using ZenithFocus.Adapters.Calamity;
using ZenithFocus.Adapters.V144;
using ZenithFocus.Guard;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent.Creative;
using Terraria.ModLoader;
using Terraria.Utilities;
using static ZenithFocus.Adapters.V144.FightFirst;

namespace DrawTests;

/// <summary>Fight first, with the real update of the world and the real code of the mods.</summary>
static class FocusTests
{
    const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    static readonly string[] CheckIds = [FewerChecks.MusicId, FewerChecks.QuestsId];

    // ---- When there is a fight ----

    public static void A_boss_or_a_crowd_is_a_fight() => InGame(() =>
    {
        Decide(boss: false, enemies: 0);
        Check.Equal(Cause.None, Now, "nothing there");
        Decide(boss: true, enemies: 0);
        Check.Equal(Cause.Boss, Now, "boss");
        Decide(boss: false, enemies: 99, updates: 40);
        Check.Equal(Cause.None, Now, "99 enemies");
        Decide(boss: false, enemies: 100, updates: 40);
        Check.Equal(Cause.Crowd, Now, "100 enemies");
        Decide(boss: true, enemies: 100);
        Check.Equal(Cause.Boss, Now, "boss in a crowd");
        Decide(boss: false, enemies: 80, updates: 40);
        Check.Equal(Cause.Crowd, Now, "80 are still a crowd");
        Decide(boss: false, enemies: 79, updates: 40);
        Check.Equal(Cause.None, Now, "79 are none");
        Decide(boss: false, enemies: 99, updates: 40);
        Check.Equal(Cause.None, Now, "and 99 do not start one");

        Decide(boss: false, enemies: 150, updates: 40, crowds: false);
        Check.Equal(Cause.None, Now, "crowds turned off");
        Decide(boss: true, enemies: 150, crowds: false);
        Check.Equal(Cause.Boss, Now, "a boss counts all the same");

        Decide(boss: false, enemies: 150, updates: 40);
        Main.netMode = 1;
        Decide(boss: true, enemies: 150);
        Check.Equal(Cause.None, Now, "not in multiplayer");
    });

    public static void Friends_critters_and_dummies_are_no_crowd() => InGame(() =>
    {
        foreach (Action<NPC> change in new Action<NPC>[] { npc => npc.friendly = true, npc => npc.lifeMax = 5, npc => npc.immortal = true, npc => npc.active = false })
        {
            Decide(boss: false, enemies: 100, updates: 40);
            Check.Equal(Cause.Crowd, Now, "all of them count");
            change(Main.npc[50]);
            for (int i = 0; i < 40; i++)
                Update();
            Check.Equal(Cause.Crowd, Now, "99 go on");
            Forget();
            Update();
            Check.Equal(Cause.None, Now, "but this one does not count");
        }

        static void Update()
        {
            NextUpdate();
            FightFirst.Update(countsCrowds: true);
        }
    });

    public static void Enemies_are_only_counted_now_and_then() => InGame(() =>
    {
        Decide(boss: false, enemies: 100);
        Check.Equal(Cause.Crowd, Now, "counted at once");
        Fill(0);
        for (int i = 1; i <= 30; i++)
        {
            NextUpdate();
            FightFirst.Update(countsCrowds: true);
            Check.Equal(i < 30 ? Cause.Crowd : Cause.None, Now, $"{i} updates later");
        }
    });

    public static void A_check_can_wait_except_at_first_and_every_sixth_time() => InGame(() =>
    {
        for (uint start = 1000; start < 1006; start++)
        {
            Forget();
            SetCount(start);
            FightFirst.Update(countsCrowds: false);
            Check.True(!MayWait(0) && !MayWait(3), "no fight");
            Main.CurrentFrameFlags.AnyActiveBossNPC = true;
            FightFirst.Update(countsCrowds: false);
            for (uint now = start; now < start + 40; now++)
            {
                SetCount(now);
                FightFirst.Update(countsCrowds: false);
                foreach (uint turn in new uint[] { 0, 2, 4 })
                    Check.Equal(now != start && now % 6 != turn, MayWait(turn), $"started at {start}, now {now}, turn {turn}");
            }
            Main.CurrentFrameFlags.AnyActiveBossNPC = false;
        }
    });

    // ---- Growth ----

    public static void Growth_is_put_off_and_made_up_for() => InWorld(world =>
    {
        foreach (double rate in new[] { 1, 8, 0.5, 24 })
        {
            world.Start(rate);
            var usual = world.Run(fight: 0, after: 900);
            world.Start(rate);
            var during = world.Run(fight: 300, after: 0);
            Check.Equal(usual.Homes / 3, during.Homes, "town NPCs still look for a home");
            Check.Equal(during.PicksForHomes, during.Picks, "nothing else grows");
            // 15 of the 300 updates had their usual picks.
            Near(285 * rate, LaterGrowth.Debts.World, 1e-6, "put off");
            var after = world.Run(fight: 0, after: 600);
            Check.Equal(0.0, LaterGrowth.Debts.World, "made up for");
            Check.Equal(usual.Homes, during.Homes + after.Homes, "as many tries for a home");
            Check.Equal(usual.PicksForHomes, during.PicksForHomes + after.PicksForHomes, "each with as many picks");
            // Every update rounds up once in each loop.
            Near(usual.Picks, during.Picks + after.Picks, 900 * 2, $"picks at {rate}");
            Check.True(after.MostPicks <= 2 * usual.MostPicks, $"at most twice: {after.MostPicks}, usual {usual.MostPicks}");
            Check.True(after.MostPicks > 1.9 * usual.MostPicks || rate < 1, "and that is what it takes");
        }
    });

    public static void The_rest_of_the_world_goes_on() => InWorld(world =>
    {
        // It is a small world, and there are not many stars.
        float boost = Star.starfallBoost;
        Star.starfallBoost = 400;
        world.Start(1);
        Main.dayTime = false;
        var usual = world.Run(fight: 0, after: 400);
        world.Start(1);
        Main.dayTime = false;
        var during = world.Run(fight: 400, after: 0);
        Check.True(usual.Stars > 20 && during.Stars > 20, $"stars fall: {usual.Stars}, {during.Stars}");
        Star.starfallBoost = boost;
        Main.invasionType = 1;
        world.Start(1);
        Check.Equal((0, 0), (world.Run(fight: 100, after: 0) is var invaded ? (invaded.Homes, invaded.Picks) : default), "nobody moves in during an invasion, and nothing grows");
        Main.invasionType = 0;
    });

    public static void A_world_that_stands_still_owes_nothing() => InWorld(world =>
    {
        world.Start(0);
        Check.Equal(0, world.Run(fight: 100, after: 100).Picks, "no picks");
        Check.Equal(0.0, LaterGrowth.Debts.World, "nothing put off");
        Check.Equal(0.0, world.Ask(fight: true), "still 0, so that the stars stand still as well");
        world.Start(1);
        world.Run(fight: 100, after: 0);
        double debt = LaterGrowth.Debts.World;
        world.Speed = 0;
        Check.Equal(0, world.Run(fight: 0, after: 100).Picks, "frozen: no picks");
        Check.Equal(debt, LaterGrowth.Debts.World, "and nothing made up for");
    });

    public static void A_debt_ends_after_an_hour_with_the_world_and_with_the_patch() => InWorld(world =>
    {
        world.Start(24);
        for (int i = 0; i < 10_000; i++)
            world.Ask(fight: true);
        Check.Equal(LaterGrowth.MostDebt, LaterGrowth.Debts.World, "one hour at most");
        LaterGrowth.Forget();
        Check.Equal((0.0, 0.0), LaterGrowth.Debts, "another world");
        world.Ask(fight: true);
        Check.Equal(24.0, LaterGrowth.Debts.World, "again");
        world.Guard.SetEnabled(FightFirst.Id, false);
        Check.Equal(0.0, LaterGrowth.Debts.World, "turned off");
        Check.Equal(24.0, world.Ask(fight: true), "the usual speed");
        world.Guard.UpdateHooks();
        Check.Equal(0, DetourManager.GetDetourInfo(World.Update).ILHooks.Count(), "no hook left");
    });

    public static void Another_mod_can_change_the_speed_at_any_time() => InWorld(world =>
    {
        world.Start(1);
        // By now everything that calls it is compiled for good.
        for (int i = 0; i < 100_000; i++)
            world.Ask(fight: false);
        using (new Hook(World.Speeds, (Func<double> original) => original() * 3))
        {
            Check.Equal(3.0, world.Ask(fight: false), "asked through the hook");
            world.Expect("Active");
            world.Ask(fight: true);
            Check.Equal(3.0, LaterGrowth.Debts.World, "put off");
            Check.Equal(6.0, world.Ask(fight: false), "made up for");
        }
        Check.Equal(1.0, world.Ask(fight: false), "without the hook");
    });

    public static void The_edits_of_the_two_mods_are_known() => InWorld(world =>
    {
        if (InstalledMods.Find("InnoVault")?.Code is { } vault)
        {
            var edit = vault.GetType("InnoVault.Scenarios.TileEntityFreezeTakeover").GetMethod("Manipulate", Any);
            using (new ILHook(World.Update, edit.CreateDelegate<ILContext.Manipulator>(edit.IsStatic ? null : Raw(edit.DeclaringType))))
                world.Expect("Active");
        }
        if (InstalledMods.Find("NoxusBoss")?.Code is not { } noxus || InstalledMods.Find("Luminance")?.Code is not { } luminance)
            return;
        var known = noxus.GetType("NoxusBoss.Core.World.GameScenes.RiftEclipse.RiftEclipseManagementSystem").GetMethod("DisableWorldEvilSpreading", Any);
        using (new Hook(known.DeclaringType.GetMethod("get_RiftEclipseOngoing", Any), (Func<bool> _) => false))
        using (new ILHook(World.Update, Through(luminance, known)))
        {
            world.Expect("Active");
            world.Start(1);
            Check.True(world.Run(fight: 40, after: 0) is var both && both.Picks == both.PicksForHomes, "together with ours");
        }
        world.Expect("Active");

        // In the game these two mods usually come first.
        world.Dispose();
        using (new Hook(known.DeclaringType.GetMethod("get_RiftEclipseOngoing", Any), (Func<bool> _) => false))
        using (new ILHook(World.Update, InstalledMods.Find("InnoVault")?.Code.GetType("InnoVault.Scenarios.TileEntityFreezeTakeover") is { } first
            ? first.GetMethod("Manipulate", Any).CreateDelegate<ILContext.Manipulator>(Raw(first)) : _ => { }))
        using (new ILHook(World.Update, Through(luminance, known)))
        {
            using var second = new World(alone: false);
            second.Start(1);
            var during = second.Run(fight: 40, after: 0);
            Check.True(during.Homes == 2 && during.Picks == during.PicksForHomes, $"after theirs: {during.Homes}, {during.Picks}, {during.PicksForHomes}");
            Check.True(second.Run(fight: 0, after: 40).Picks > during.Picks, "and it grows afterwards");
            second.Expect("Active");
        }
        using (new ILHook(World.Update, Through(luminance, typeof(FocusTests).GetMethod(nameof(Unread), Any))))
        {
            using var refused = new World(alone: false, expected: "NotInstalled (ForeignIlEdit: WorldGen.UpdateWorld_Inner <- DrawTests)");
        }
        using var last = new World();

        // The same way in for an edit nobody has read.
        using (new ILHook(World.Update, Through(luminance, typeof(FocusTests).GetMethod(nameof(Unread), Any))))
            Check.Equal("AutoDisabled (ForeignIlEdit: WorldGen.UpdateWorld_Inner <- DrawTests)", last.Status, "says who it is");
    });

    static ILContext.Manipulator Through(Assembly luminance, MethodInfo edit)
    {
        var type = luminance.GetType("Luminance.Core.Hooking.ManagedILEdit");
        var managed = Raw(type);
        var function = type.GetProperty("EditingFunction", Any);
        function.SetValue(managed, edit.CreateDelegate(function.PropertyType, edit.IsStatic ? null : Raw(edit.DeclaringType)));
        return type.GetMethod("SubscriptionWrapper", Any).CreateDelegate<ILContext.Manipulator>(managed);
    }

    static void Unread(ILContext il, object edit)
    {
    }

    public static void Growth_of_Calamity_is_put_off_as_well() => InWorld(world =>
    {
        if (world.Calamity == null)
            return;
        world.Start(1);
        long usual = world.RunCalamity(fight: 0, after: 600);
        Check.Equal(0L, world.RunCalamity(fight: 200, after: 0), "nothing during the fight");
        Check.Equal(200.0, LaterGrowth.Debts.Calamity, "put off");
        Check.Equal(0.0, LaterGrowth.Debts.World, "each place has its own");
        long after = world.RunCalamity(fight: 0, after: 400);
        Check.Equal(0.0, LaterGrowth.Debts.Calamity, "made up for");
        // Up to two numbers for each of three loops, which all round up once per update.
        Near(usual, after, 600 * 3 * 2, "random numbers drawn");
        Check.True(usual > 20_000, $"it does something: {usual}");
    });

    // ---- Checks ----

    public static void Checks_run_every_sixth_time_during_a_fight()
    {
        foreach (string id in CheckIds)
        {
            InChecks(id, check =>
            {
                var usual = check.Run(300, fight: false);
                Check.Equal(300, usual.Ran, id + ": every update without a fight");
                var during = check.Run(300, fight: true);
                if (id == FewerChecks.QuestsId)
                {
                    int most = 1 + 50 + 3 * 5;
                    Check.True(during.Ran >= 50 && during.Ran <= most, $"{id}: {during.Ran}, at most {most}");
                    foreach (string what in new[] { "house", "island", "unlock FirstPotion", "tally ConquerorMilestone", "tally EventMilestone", "completionist BuildHouse" })
                        Check.Equal(5, during.Log.Count(line => line.EndsWith(": " + what)), what + " in 5 seconds");
                }
                else
                {
                    Check.True(during.Ran is 50 or 51, $"{id}: {during.Ran}");
                }
                Check.Equal(300L - during.Ran, check.Skipped, id + ": counted");
                Check.Equal(string.Join("\n", usual.Log), string.Join("\n", during.Log), id + ": what happens once per second still does, in the same updates");
                Check.True(during.FirstRan, id + ": the first one of a fight");
                Check.Equal(300, check.Run(300, fight: false).Ran, id + ": back to normal");
            });
        }
    }

    public static void A_quest_of_an_unknown_mod_keeps_all_quests() => InChecks(FewerChecks.QuestsId, check =>
    {
        check.AddQuest(typeof(FocusTests).GetMethod(nameof(IsDone), Any).CreateDelegate<Func<Player, bool>>());
        Check.Equal(100, check.Run(100, fight: true).Ran, "every update");
        Check.Equal("AutoDisabled (UncheckedModVersion: DrawTests)", check.Status, "says who it is");
    });

    static bool IsDone(Player player) => false;

    public static void Quests_of_CalamityEntropy_are_known() => InChecks(FewerChecks.QuestsId, check =>
    {
        if (InstalledMods.Find("CalamityEntropy")?.Code is not { } entropy)
            return;
        var predicates = FewerChecks.CodeIn(entropy.GetType("CalamityEntropy.CWRQuestSupport")).OfType<MethodInfo>()
            .Where(method => !method.IsStatic && method.GetParameters() is [{ } only] && only.ParameterType == typeof(Player) && method.ReturnType == typeof(bool)).ToArray();
        Check.True(predicates.Length > 10, $"{predicates.Length} of them");
        check.AddQuest(predicates[0].CreateDelegate<Func<Player, bool>>(Raw(predicates[0].DeclaringType)));
        Check.True(check.Run(60, fight: true).Ran < 25, "still less often");
        Check.Equal("Active", check.Status, "status");
    });

    public static void Edits_and_hooks_of_what_waits_turn_it_off()
    {
        foreach (string id in CheckIds)
        {
            InChecks(id, check =>
            {
                using (new ILHook(check.Target, _ => { }))
                    Check.True(check.Status.StartsWith("AutoDisabled (ForeignIlEdit"), $"{id}: {check.Status}");
                Check.Equal(60, check.Run(60, fight: true).Ran, id + ": as usual again");
            });
        }
        InChecks(FewerChecks.QuestsId, check =>
        {
            var quest = FewerChecks.QuestMethods(InstalledMods.Find("CalamityOverhaul").Code.GetTypes()).Single(method => method.DeclaringType.Name == "BuildHouse");
            using (new Hook(quest, (Action<object> original, object self) => original(self)))
                Check.True(check.Status.StartsWith("AutoDisabled (ForeignDetour"), "somebody else on a quest: " + check.Status);
        });
    }

    public static void One_switch_for_all_parts()
    {
        using var guard = new PatchManager(_ => { }, _ => { });
        foreach (var patch in CreateAll(guard))
            guard.Register(patch);
        guard.ApplySettings(_ => true);
        guard.Install(new InstallOptions(false, false, _ => false));
        guard.FinishLoading();
        var all = guard.GetStatuses();
        foreach (var status in all)
            Check.Equal("Active", status.ToString(), status.Id);
        guard.SetEnabled(FightFirst.Id, false);
        Check.True(guard.GetStatuses().All(status => status.ToString() == "Standby (TurnedOff)"), "all off");
        guard.SetEnabled(FightFirst.Id, true);
        guard.UpdateHooks();
        // One part that cannot run leaves the others alone.
        using (new ILHook(World.Update, _ => { }))
            Check.Equal(all.Length - 1, guard.GetStatuses().Count(status => status.State == PatchState.Active), "the others go on");
        guard.Block(FightFirst.Id, "another mod");
        Check.True(guard.GetStatuses().Skip(1).All(status => status.Reason == PatchReason.DisabledByMod), "a mod can turn all of it off");
        ClearAll();
    }

    // ---- No buffs ----

    public static void Without_buffs_nothing_happens_and_with_them_everything() => InBuffs(buffs =>
    {
        int changed = 0;
        for (int seed = 0; seed < 600; seed++)
        {
            buffs.Switch(false);
            string without = buffs.Run(seed);
            buffs.Switch(true);
            Check.Equal(without, buffs.Run(seed), $"seed {seed}");
            changed += without.Contains("changed") ? 1 : 0;
        }
        Check.True(changed > 60 && NoBuffs.Skipped > 600, $"changed {changed}, left out {NoBuffs.Skipped}");
        Check.Equal("Active", buffs.Status, "status");
        long skipped = NoBuffs.Skipped;
        buffs.Guard.SetEnabled(NoBuffs.Id, false);
        for (int seed = 0; seed < 20; seed++)
            buffs.Run(seed);
        Check.Equal(skipped, NoBuffs.Skipped, "off at once, while the hooks are still in");
    });

    public static void An_enemy_in_a_strange_place_is_asked_as_before() => InBuffs(buffs =>
    {
        var (real, other) = (Main.npc[7], new NPC { whoAmI = 7, active = true, realLife = -1, type = 5, velocity = new Vector2(3, 4), buffImmune = new bool[1300] });
        other.buffType[0] = Buffs.Numbers["OniBindDebuff"];
        other.buffTime[0] = 50;
        Main.npc[7] = other;
        buffs.Switch(false);
        buffs.Overhaul(real);
        var slower = other.velocity;
        Check.True(slower != new Vector2(3, 4), "the one in its place is slowed down");
        buffs.Switch(true);
        other.velocity = new Vector2(3, 4);
        buffs.Overhaul(real);
        Check.Equal(slower, other.velocity, "with the patch as well");
    });

    public static void A_hook_on_what_is_left_out_turns_it_off()
    {
        Assembly entropy = CodeOf("CalamityEntropy"), overhaul = CodeOf("CalamityOverhaul");
        if (entropy == null || overhaul == null)
            return;
        MethodInfo[] all =
        [
            typeof(NPC).GetMethod("HasBuff", [typeof(int)]), typeof(NPC).GetMethod("FindBuffIndex"), entropy.GetType("CalamityEntropy.Content.Buffs.DotBuff").GetMethod("InstanceByType", Any),
            overhaul.GetType("CalamityOverhaul.Content.LegendWeapon.OnikiriLegend.Inscriptions.OniMeiCombat").GetMethod("ResolveEffectRoot", Any),
            overhaul.GetType("CalamityOverhaul.Common.NpcGroupHelper").GetMethod("GetAnchorIndex", Any),
        ];
        foreach (var method in all)
        {
            InBuffs(buffs =>
            {
                using (new ILHook(method, _ => { }))
                    Check.True(buffs.Status.StartsWith("AutoDisabled (ForeignIlEdit"), $"{method.Name}: {buffs.Status}");
            });
        }
    }

    public static void Verify_mode_finds_nothing_and_would_notice() => InBuffs(buffs =>
    {
        Check.True(buffs.Guard.SetVerifying(NoBuffs.Id, true), "verify");
        long skipped = NoBuffs.Skipped;
        for (int seed = 0; seed < 200; seed++)
            buffs.Run(seed);
        Check.True((long)NoBuffs.Counts[2] > 200 && (long)NoBuffs.Counts[3] == 0, $"verified {NoBuffs.Counts[2]}, mismatches {NoBuffs.Counts[3]}");
        Check.Equal(skipped, NoBuffs.Skipped, "leaves nothing out");
        Check.Equal("Active", buffs.Status, "status");

        // Somebody changes the enemy in the middle, which the shortcut would have left out.
        var npc = Main.npc[3];
        Array.Clear(npc.buffTime);
        npc.realLife = -1;
        buffs.DuringRoot = () => npc.velocity.X++;
        buffs.Overhaul(npc);
        Check.Equal(1L, (long)NoBuffs.Counts[3], "noticed");
        Check.True(buffs.Status.StartsWith("AutoDisabled (CheckFailed"), buffs.Status);
    }, watchRoot: true);

    public static void Hooks_on_the_questions_turn_it_off()
    {
        foreach (string name in new[] { "HasBuff", "FindBuffIndex" })
        {
            InBuffs(buffs =>
            {
                using (new ILHook(typeof(NPC).GetMethod(name, [typeof(int)]), _ => { }))
                    Check.True(buffs.Status.StartsWith("AutoDisabled (ForeignIlEdit"), name + ": " + buffs.Status);
            });
        }
    }

    public static void Another_thread_keeps_the_hooks() => InBuffs(buffs =>
    {
        var thread = new Thread(() => buffs.Run(1));
        thread.Start();
        thread.Join();
        Check.Equal(true, buffs.Guard.GetStatus(NoBuffs.Id).Value.HooksStay, "noticed");
    });

    public static void Without_the_mods_there_is_only_the_game_itself()
    {
        using var guard = new PatchManager(_ => { }, _ => { });
        Check.Equal(null, NoBuffs.Create(guard, _ => null), "no buffs");
        Check.Equal(null, LaterGrowth.CreateCalamity(guard, _ => null), "growth of Calamity");
        Check.Equal(0, FewerChecks.Create(guard, _ => null, code => code.GetTypes()).Count(), "checks");
        ClearAll();
    }

    internal static void PrintFingerprints()
    {
        using var guard = new PatchManager(_ => { }, _ => { });
        foreach (var patch in CreateAll(guard).Append(NoBuffs.Create(guard, CodeOf)))
        {
            foreach (var method in patch.Edits.Cast<GameMethod>().Concat(patch.Dependencies.Where(dependency => dependency.Target.Name != "UpdateByPlayer")))
                Console.WriteLine($"{patch.Id}: {(method.Resolve() ? IlFingerprint.Compute(method.TargetMethod) : "missing")} {method.Target}");
        }
        if (CodeOf("CalamityOverhaul") is { } overhaul)
            Console.WriteLine($"quests: {SkippedCode.Fingerprint(FewerChecks.QuestMethods(overhaul.GetTypes()))}");
        if (CodeOf("CalamityEntropy") is { } entropy)
            Console.WriteLine($"quests of CalamityEntropy: {SkippedCode.Fingerprint(FewerChecks.CodeIn(entropy.GetType("CalamityEntropy.CWRQuestSupport")))}");
        foreach (var (mod, type, method) in new[]
        {
            ("InnoVault", "InnoVault.Scenarios.TileEntityFreezeTakeover", "Manipulate"), ("NoxusBoss", "NoxusBoss.Core.World.GameScenes.RiftEclipse.RiftEclipseManagementSystem", "DisableWorldEvilSpreading"),
            ("Luminance", "Luminance.Core.Hooking.ManagedILEdit", "SubscriptionWrapper"),
        })
        {
            if (InstalledMods.Find(mod) is { } found)
                Console.WriteLine($"review {mod} {found.Version} {method}: {ReviewedMethod.Fingerprint(found.Code.GetType(type).GetMethod(method, Any), mod == "InnoVault")}");
        }
        ClearAll();
    }

    // ---- Helpers ----

    static Assembly CodeOf(string mod) => InstalledMods.Find(mod)?.Code;

    internal static Patch[] CreateAll(PatchManager guard) =>
        [LaterGrowth.Create(guard), .. new[] { LaterGrowth.CreateCalamity(guard, CodeOf) }.Where(patch => patch != null), .. FewerChecks.Create(guard, CodeOf, code => code.GetTypes())];

    internal static void ClearAll()
    {
        LaterGrowth.Clear();
        FewerChecks.Clear();
        NoBuffs.Clear();
        Forget();
        foreach (var adapter in new[] { typeof(LaterGrowth), typeof(FewerChecks), typeof(NoBuffs) })
            Check.True(adapter.GetFields(Any).All(field => field.IsLiteral || !field.IsStatic || field.IsInitOnly || field.GetValue(null) == null), adapter.Name + " still holds on to a mod");
    }

    static object Raw(Type type) => RuntimeHelpers.GetUninitializedObject(type);

    static void Near(double expected, double actual, double most, string what) => Check.True(Math.Abs(expected - actual) <= most, $"{what}: expected {expected} +- {most}, got {actual}");

    static void SetCount(uint count) => typeof(Main).GetField("_gameUpdateCount", Any).SetValue(null, count);

    static void NextUpdate() => SetCount(Main.GameUpdateCount + 1);

    static void Fill(int enemies)
    {
        for (int i = 0; i < Main.npc.Length; i++)
            Main.npc[i] = new NPC { whoAmI = i, active = i < enemies, lifeMax = 100, realLife = -1, type = 5 };
    }

    static void Decide(bool boss, int enemies, int updates = 1, bool crowds = true)
    {
        Fill(enemies);
        Main.CurrentFrameFlags.AnyActiveBossNPC = boss;
        for (int i = 0; i < updates; i++)
        {
            NextUpdate();
            FightFirst.Update(crowds);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void InGame(Action test)
    {
        var before = (Main.gameMenu, Main.netMode, Main.GameUpdateCount, Main.CurrentFrameFlags.AnyActiveBossNPC);
        NPC[] npcs = [.. Main.npc];
        try
        {
            (Main.gameMenu, Main.netMode) = (false, 0);
            Main.CurrentFrameFlags.AnyActiveBossNPC = false;
            Forget();
            test();
        }
        finally
        {
            Forget();
            npcs.CopyTo(Main.npc, 0);
            (Main.gameMenu, Main.netMode, Main.CurrentFrameFlags.AnyActiveBossNPC) = (before.gameMenu, before.netMode, before.AnyActiveBossNPC);
            SetCount(before.GameUpdateCount);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void InWorld(Action<World> test) => InGame(() =>
    {
        using (var world = new World())
            test(world);
        ClearAll();
    });

    /// <summary>The game's own update of a small world. Only what it calls for each tile is left out.</summary>
    sealed class World : IDisposable
    {
        public static readonly MethodInfo Update = typeof(WorldGen).GetMethod("UpdateWorld_Inner", Any), Speeds = typeof(WorldGen).GetMethod("GetWorldUpdateRate", Any);

        public sealed class Result
        {
            public int Picks, MostPicks, Homes, PicksForHomes, Stars;
        }

        public readonly PatchManager Guard = new(_ => { }, _ => { });
        public readonly MethodInfo Calamity;
        public double Speed;

        readonly List<IDisposable> _hooks = [];
        readonly (int, int, double, double, bool, bool, int, UnifiedRandom, Tilemap) _before =
            (Main.maxTilesX, Main.maxTilesY, Main.worldSurface, Main.desiredWorldTilesUpdateRate, Main.dayTime, Main.dedServ, Main.worldEventUpdates, Main.rand, Main.tile);
        readonly Func<double> _dispatcher;
        readonly Action _update = Update.CreateDelegate<Action>(), _calamity;

        Result _now = new();
        int _picks;
        bool _home, _disposed;
        long _numbers;
        readonly bool _alone;

        /// <param name="alone">Nobody else has edited the update.</param>
        public World(bool alone = true, string expected = "Active")
        {
            _alone = alone;
            CreativePowerManager.Initialize();
            Fill(0);
            (Main.maxTilesX, Main.maxTilesY, Main.worldSurface, Main.rand, Main.dedServ) = (2000, 600, 200, new UnifiedRandom(1), true);
            foreach (string name in new[] { "CountTiles", "UpdateLunarApocalypse", "PlantAlch" })
                LeaveOut(typeof(WorldGen).GetMethod(name, Any));
            foreach (string name in new[] { "UpdateStart", "UpdateEnd" })
                LeaveOut(typeof(TileEntity).GetMethod(name, Any));
            LeaveOut(typeof(Liquid).GetMethod("UpdateLiquid", Any));
            LeaveOut(typeof(Wiring).GetMethod("UpdateMech", Any));
            foreach (string name in new[] { "UpdateWorld_OvergroundTile", "UpdateWorld_UndergroundTile" })
                _hooks.Add(new Hook(typeof(WorldGen).GetMethod(name, Any), (Action<int, int, bool, int> _, int x, int y, bool home, int range) => { _picks++; _home |= home; }));
            _hooks.Add(new Hook(typeof(Projectile).GetMethods().Single(method => method.Name == "NewProjectile" && method.GetParameters() is { Length: 12 } all && all[1].ParameterType == typeof(float)),
                (FallingStar)((IEntitySource _, float _, float _, float _, float _, int _, int _, float _, int _, float _, float _, float _) => { _now.Stars++; return 0; })));
            foreach (var next in typeof(UnifiedRandom).GetMethods().Where(method => method.Name == "Next" && method.GetParameters().Length == 2))
                _hooks.Add(new Hook(next, (Func<UnifiedRandom, int, int, int> original, UnifiedRandom random, int from, int to) => { _numbers++; return original(random, from, to); }));

            var world = LaterGrowth.Create(Guard);
            Guard.Register(world);
            if (LaterGrowth.CreateCalamity(Guard, CodeOf) is { } calamity)
                Guard.Register(calamity);
            Guard.ApplySettings(_ => true);
            Guard.Install(new InstallOptions(false, false, _ => false));
            Guard.FinishLoading();
            Expect(expected);
            _dispatcher = (Func<double>)typeof(LaterGrowth).GetMethod("RateOfWorld", Any).CreateDelegate(typeof(Func<double>));
            if (Guard.GetStatus(LaterGrowth.CalamityId) is not { } status)
                return;
            Check.Equal("Active", status.ToString(), "Calamity");
            Calamity = CodeOf("CalamityMod").GetType("CalamityMod.Systems.WorldMiscUpdateSystem").GetMethod("HandleTileGrowth", Any);
            _calamity = Calamity.CreateDelegate<Action>();
            Main.tile = (Tilemap)Activator.CreateInstance(typeof(Tilemap), Any, null, [(ushort)2000, (ushort)600], null);
        }

        delegate int FallingStar(IEntitySource source, float x, float y, float speedX, float speedY, int type, int damage, float knockBack, int owner, float ai0, float ai1, float ai2);

        void LeaveOut(MethodInfo method) => _hooks.Add(method.GetParameters().Length == 0 ? new Hook(method, (Action _) => { }) : new Hook(method, (Action<int> _, int _) => { }));

        public string Status => Guard.GetStatus(FightFirst.Id).ToString();

        public void Expect(string status) => Check.Equal(status, Status, "world");

        public void Start(double speed)
        {
            Speed = speed;
            (WorldGen.spawnDelay, Main.worldEventUpdates) = (0, 1);
            LaterGrowth.Forget();
        }

        void Next(bool fight)
        {
            NextUpdate();
            Main.desiredWorldTilesUpdateRate = Speed;
            Main.CurrentFrameFlags.AnyActiveBossNPC = fight;
            FightFirst.Update(countsCrowds: false);
        }

        public Result Run(int fight, int after)
        {
            _now = new Result();
            for (int i = 0; i < fight + after; i++)
            {
                Next(i < fight);
                (_picks, _home) = (0, false);
                _update();
                _now.Picks += _picks;
                _now.MostPicks = Math.Max(_now.MostPicks, _picks);
                _now.Homes += _home ? 1 : 0;
                _now.PicksForHomes += _home ? _picks : 0;
            }
            return _now;
        }

        /// <summary>How many random numbers were drawn.</summary>
        public long RunCalamity(int fight, int after)
        {
            _numbers = 0;
            for (int i = 0; i < fight + after; i++)
            {
                Next(i < fight);
                _calamity();
            }
            return _numbers;
        }

        /// <summary>What the game is told, without the rest of the update.</summary>
        public double Ask(bool fight)
        {
            Next(fight);
            WorldGen.spawnDelay = 0;
            return _dispatcher();
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            Guard.Dispose();
            _hooks.ForEach(hook => hook.Dispose());
            (Main.maxTilesX, Main.maxTilesY, Main.worldSurface, Main.desiredWorldTilesUpdateRate, Main.dayTime, Main.dedServ, Main.worldEventUpdates, Main.rand, Main.tile) = _before;
            Check.True(!_alone || !DetourManager.GetDetourInfo(Update).IsDetoured, "left on the update");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void InChecks(string id, Action<Checks> test)
    {
        string needed = id == FewerChecks.MusicId ? "UnCalamityModMusic" : "CalamityOverhaul";
        if (InstalledMods.Find(needed) == null)
        {
            Console.WriteLine($"      SKIPPED: {needed} is not installed");
            return;
        }
        InGame(() =>
        {
            using (var checks = new Checks(id))
                test(checks);
            ClearAll();
        });
    }

    /// <summary>One of the three checks, with the real method that is asked in every update.</summary>
    sealed class Checks : IDisposable
    {
        const string Quests = "CalamityOverhaul.Content.QuestLogs.";

        public readonly PatchManager Guard = new(_ => { }, _ => { });
        public readonly MethodInfo Target;

        readonly string _id;
        readonly List<IDisposable> _hooks = [];
        readonly object _part;
        readonly Action _call;
        readonly FieldInfo[] _flags;
        readonly List<string> _log = [];
        readonly IDictionary _quests;
        readonly Player _player = Main.player[Main.myPlayer];
        bool _ran;

        public string Status => Guard.GetStatus(_id).ToString();
        public long Skipped => _id == FewerChecks.MusicId ? FewerChecks.Counts.Music : FewerChecks.Counts.Quests;

        public Checks(string id)
        {
            _id = id;
            foreach (var patch in FewerChecks.Create(Guard, CodeOf, code => code.GetTypes()).Where(patch => patch.Id == id))
                Guard.Register(patch);
            Main.player[Main.myPlayer] = new Player { active = true, whoAmI = Main.myPlayer };
            if (id == FewerChecks.QuestsId)
                _quests = SetUpQuests();
            Guard.ApplySettings(_ => true);
            Guard.Install(new InstallOptions(false, false, _ => false));
            Guard.FinishLoading();
            Check.Equal("Active", Status, id);
            Target = Guard.GetHookedMethods().Single().Method;
            _part = Raw(Target.DeclaringType);
            _call = Target.CreateDelegate<Action>(_part);
            _flags = [.. Target.DeclaringType.GetFields(Any).Where(field => field.IsStatic && field.FieldType == typeof(bool) && !field.IsInitOnly)];
        }

        /// <summary>The two that look once per second, the three that look at a number of their own, and one that is still locked.</summary>
        Dictionary<string, object> SetUpQuests()
        {
            var code = CodeOf("CalamityOverhaul");
            var node = code.GetType(Quests + "Core.QuestNode");
            var objective = code.GetType(Quests + "Core.QuestObjective");
            var field = node.GetField("_quests", Any);
            var quests = (IDictionary)field.GetValue(null);
            Check.Equal(0, quests.Count, "nobody has added a quest");
            var milestone = code.GetType(Quests + "QLNodes.MilestoneQuest");
            foreach (var type in code.GetTypes().Where(type => type.IsSubclassOf(milestone) && !type.IsAbstract || type.Name is "ExploreFloatingIsland" or "BuildHouse" or "FirstPotion"))
            {
                var quest = Raw(type);
                if (type.IsSubclassOf(milestone))
                    milestone.GetField("tallyPhase", Any).SetValue(quest, -1);
                var objectives = (IList)Activator.CreateInstance(node.GetField("Objectives", Any).FieldType);
                objectives.Add(Raw(objective));
                node.GetField("Objectives", Any).SetValue(quest, objectives);
                quests.Add(type.Name, quest);
            }
            Check.Equal(6, quests.Count, "quests");

            Replace(code.GetType(Quests + "QLPlayer"), "ShouldCheckQuestInCurrentWorld", _ => _ran = true, _ => true);
            Replace(code.GetType("CalamityOverhaul.OtherMods.SubWorld.SubWorldRef"), "AnyActiveSubWorld", null, _ => false);
            Replace(node, "get_IsUnlocked", null, quest => quest.GetType().Name != "FirstPotion");
            Replace(node, "get_IsCompleted", null, _ => false);
            Replace(node, "CheckUnlock", quest => Log("unlock " + quest.GetType().Name));
            Replace(objective, "set_CurrentProgress", null);
            Replace(objective, "get_IsCompleted", null, _ => false);
            Replace(milestone, "TallyByIDs", quest => Log("tally " + quest.GetType().Name));
            Replace(node, "get_CountsTowardCompletionist", quest => Log("completionist " + quest.GetType().Name), _ => false);
            Replace(quests["BuildHouse"].GetType(), "CheckPlayerHouse", _ => Log("house"), _ => false);
            Replace(quests["ExploreFloatingIsland"].GetType(), "CheckIsOnFloatingIsland", _ => Log("island"), _ => false);
            Main.LocalPlayer.ZoneSkyHeight = true;
            var all = new Dictionary<string, object> { ["quests"] = quests, ["external"] = code.GetType(Quests + "Core.ExternalQuestNode") };
            return all;
        }

        void Log(string what) => _log.Add($"{Main.GameUpdateCount % 60}: {what}");

        /// <summary>Puts other code in the method. What it gets is the object it was called on.</summary>
        void Replace(Type owner, string name, Action<object> called, Func<object, bool> answer = null)
        {
            var method = owner.GetMethod(name, Any);
            _hooks.Add(new ILHook(method, il =>
            {
                var cursor = new ILCursor(il).Goto(0);
                if (called != null)
                {
                    cursor.Emit(method.IsStatic ? OpCodes.Ldnull : OpCodes.Ldarg_0);
                    cursor.EmitDelegate(called);
                }
                if (answer != null)
                {
                    cursor.Emit(method.IsStatic ? OpCodes.Ldnull : OpCodes.Ldarg_0);
                    cursor.EmitDelegate(answer);
                }
                cursor.Emit(OpCodes.Ret);
            }));
        }

        public void AddQuest(Func<Player, bool> isDone)
        {
            var quest = Raw((Type)_quests["external"]);
            quest.GetType().GetField("_completeBool", Any).SetValue(quest, isDone);
            foreach (string name in new[] { "Objectives" })
                quest.GetType().GetField(name, Any).SetValue(quest, Activator.CreateInstance(quest.GetType().GetField(name, Any).FieldType));
            ((IDictionary)_quests["quests"]).Add("another", quest);
        }

        public (int Ran, bool FirstRan, string[] Log) Run(int updates, bool fight)
        {
            _log.Clear();
            // Always from the same place in the second.
            SetCount(Main.GameUpdateCount / 60 * 60 + 60 + 7);
            Main.CurrentFrameFlags.AnyActiveBossNPC = false;
            FightFirst.Update(countsCrowds: false);
            Main.CurrentFrameFlags.AnyActiveBossNPC = fight;
            int ran = 0;
            bool first = false;
            for (int i = 0; i < updates; i++)
            {
                FightFirst.Update(countsCrowds: false);
                bool now = Runs();
                ran += now ? 1 : 0;
                first |= i == 0 && now;
                NextUpdate();
            }
            Main.CurrentFrameFlags.AnyActiveBossNPC = false;
            FightFirst.Update(countsCrowds: false);
            return (ran, first, [.. _log]);
        }

        // Without the rest of the mod, the method either fails right away or resets its flags.
        bool Runs()
        {
            _ran = false;
            Array.ForEach(_flags, flag => flag.SetValue(null, true));
            try
            {
                _call();
            }
            catch (Exception e) when (_id != FewerChecks.QuestsId && e is NullReferenceException or KeyNotFoundException)
            {
                return true;
            }
            return _ran || _flags.Any(flag => !(bool)flag.GetValue(null));
        }

        public void Dispose()
        {
            Guard.Dispose();
            _hooks.ForEach(hook => hook.Dispose());
            Array.ForEach(_flags, flag => flag.SetValue(null, false));
            Main.player[Main.myPlayer] = _player;
            if (_quests != null)
                ((IDictionary)_quests["quests"]).Clear();
            Check.Equal(false, DetourManager.GetDetourInfo(Target).IsDetoured, "left on " + Target.Name);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void InBuffs(Action<Buffs> test, bool watchRoot = false)
    {
        if (new[] { "CalamityEntropy", "CalamityOverhaul" }.FirstOrDefault(name => InstalledMods.Find(name) == null) is { } missing)
        {
            Console.WriteLine($"      SKIPPED: {missing} is not installed");
            return;
        }
        InGame(() =>
        {
            using (var buffs = new Buffs(watchRoot))
                test(buffs);
            ClearAll();
        });
    }

    /// <summary>The three methods that ask an enemy for debuffs.</summary>
    sealed class Buffs : IDisposable
    {
        const string Inscriptions = "CalamityOverhaul.Content.LegendWeapon.OnikiriLegend.Inscriptions.";

        public static readonly Dictionary<string, int> Numbers = [];

        delegate void Regen(NPC npc, ref int damage);

        public readonly PatchManager Guard = new(_ => { }, _ => { });
        public Action DuringRoot;

        readonly Hook _root;
        readonly MethodInfo[] _targets;
        readonly Action<NPC> _entropy, _overhaul;
        readonly Regen _regen;
        readonly object _part;
        readonly FieldInfo _change;

        public string Status => Guard.GetStatus(NoBuffs.Id).ToString();

        public Buffs(bool watchRoot)
        {
            var (entropy, overhaul) = (CodeOf("CalamityEntropy"), CodeOf("CalamityOverhaul"));
            var debuff = entropy.GetType("CalamityEntropy.Content.Buffs.DotBuff");
            if (Numbers.Count == 0)
            {
                var list = (IList)Activator.CreateInstance(debuff.GetField("Instances", Any).FieldType);
                foreach (var type in new[] { "TemporalSadness", "GalvanicCorrosion", "VulnerabilityHex", "TrueVulnerabilityHex" }.Select(name => entropy.GetType("CalamityEntropy.Content.Buffs.PortsDoT." + name))
                    .Append(entropy.GetType("CalamityEntropy.Content.Buffs.LifeOppress")).Append(overhaul.GetType(Inscriptions + "OniBindDebuff")).Append(overhaul.GetType(Inscriptions + "OniNumbDebuff"))
                    .Concat(entropy.GetTypes().Where(type => type.IsSubclassOf(debuff) && !type.IsAbstract)).Distinct())
                {
                    var buff = (ModBuff)Raw(type);
                    typeof(ModBuff).GetProperty("Type").SetValue(buff, Numbers[type.Name] = 400 + Numbers.Count);
                    typeof(ContentInstance<>).MakeGenericType(type).GetProperty("Instance").SetValue(null, buff);
                    if (type.IsSubclassOf(debuff))
                        list.Add(buff);
                }
                debuff.GetField("Instances", Any).SetValue(null, list);
            }
            Fill(200);
            foreach (var npc in Main.npc)
                npc.buffImmune = new bool[1300];
            // Below the guard, which would take this for a hook of another mod: it only looks at what is there when it starts.
            if (watchRoot)
                _root = new Hook(overhaul.GetType("CalamityOverhaul.CWRID").GetMethod("Get", Any, [typeof(string)]), (Func<string, int> original, string name) => { DuringRoot?.Invoke(); return original(name); });
            Guard.Register(NoBuffs.Create(Guard, CodeOf));
            Guard.ApplySettings(_ => true);
            Guard.Install(new InstallOptions(false, false, _ => false));
            Guard.FinishLoading();
            Check.Equal("Active", Status, "no-buffs");
            _targets = [.. Guard.GetHookedMethods().Select(hooked => hooked.Method).Distinct()];
            _entropy = Part("CEDoTGlobalNPC", out _).CreateDelegate<Action<NPC>>(Raw(Part("CEDoTGlobalNPC", out _).DeclaringType));
            _overhaul = Part("OniMeiNPCEffects", out _part).CreateDelegate<Action<NPC>>(_part);
            _regen = Part("EDamageOverTimeNPC", out object regen).CreateDelegate<Regen>(regen);
            _change = _part.GetType().GetField("previousVelocityDelta", Any);

            MethodInfo Part(string type, out object part)
            {
                var method = _targets.Single(target => target.DeclaringType.Name == type);
                part = Raw(method.DeclaringType);
                return method;
            }
        }

        public void Switch(bool on)
        {
            Guard.SetEnabled(NoBuffs.Id, on);
            Guard.UpdateHooks();
        }

        public void Overhaul(NPC npc) => _overhaul(npc);

        public string Run(int seed)
        {
            var random = new Random(seed);
            var npc = Main.npc[random.Next(200)];
            Array.Clear(npc.buffTime);
            Array.Clear(npc.buffImmune);
            // Without its mod, the Aquatic Scourge has the number 0. Its segments look for the nearest head.
            npc.type = random.Next(5) == 0 ? 0 : 5;
            npc.realLife = random.Next(4) switch { 0 => npc.whoAmI, 1 => random.Next(200), _ => -1 };
            var before = npc.velocity = new Vector2(random.Next(-20, 20), random.Next(-20, 20));
            npc.lifeRegen = random.Next(-5, 30);
            _change.SetValue(_part, new Vector2(9, 9));
            for (int i = random.Next(2) == 0 ? 0 : random.Next(4); i > 0; i--)
            {
                // Also ones that have run out but are still written there, and ones it is immune to.
                int slot = random.Next(npc.buffTime.Length), type = random.Next(5) == 0 ? 20 : 400 + random.Next(Numbers.Count);
                (npc.buffType[slot], npc.buffTime[slot]) = (type, random.Next(4) == 0 ? 0 : 1 + random.Next(50));
                npc.buffImmune[type] = random.Next(5) == 0;
            }
            int regen = npc.lifeRegen, damage = 3;
            _entropy(npc);
            _overhaul(npc);
            _regen(npc, ref damage);
            bool changed = npc.velocity != before || npc.lifeRegen != regen || damage != 3;
            return $"{(changed ? "changed" : "same")} {npc.velocity} {npc.lifeRegen} {damage} {_change.GetValue(_part)}";
        }

        public void Dispose()
        {
            Guard.Dispose();
            _root?.Dispose();
            foreach (var target in _targets)
                Check.Equal(false, DetourManager.GetDetourInfo(target).IsDetoured, "left on " + target.Name);
        }
    }
}
