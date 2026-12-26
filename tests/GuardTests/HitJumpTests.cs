using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using ZenithFocus.Adapters.V144;
using ZenithFocus.Guard;
using Terraria;
using Terraria.ModLoader;

namespace GuardTests;

/// <summary>Small changes to the loop of Projectile.Damage. Public, because the fake mod calls them from another assembly.</summary>
public static class LoopStandIns
{
    public static readonly NPC[] Others = new NPC[201];

    public static readonly (string Name, ILContext.Manipulator Change)[] All =
    [
        ("its address is known", TakeItsAddress), ("another store", StoreItAgain), ("another store after the loop", StoreItAtTheEnd), ("two at a time", StepByTwo), ("starts at one", StartAtOne),
        ("ends earlier", EndEarlier), ("another comparison", CompareDifferently), ("another array", AskAboutOthers), ("another index", AskWithAnotherIndex),
        ("the answer is used first", UseTheAnswer), ("something before the question", DoSomethingBefore),
    ];

    public static void TakeItsAddress(ILContext il) => AtTheStart(il).Emit(OpCodes.Ldloca, il.Body.Variables[Index(il)]).EmitPop();

    public static void StoreItAgain(ILContext il)
    {
        var index = il.Body.Variables[Index(il)];
        AtTheStart(il).Emit(OpCodes.Ldloc, index).Emit(OpCodes.Stloc, index);
    }

    public static void StoreItAtTheEnd(ILContext il)
    {
        var index = il.Body.Variables[Index(il)];
        var cursor = new ILCursor(il);
        cursor.GotoNext(MoveType.After, i => i.MatchLdloc(index.Index), i => i.MatchLdcI4(200), i => i.MatchClt());
        cursor.Emit(OpCodes.Ldloc, index).Emit(OpCodes.Stloc, index);
    }

    public static void StepByTwo(ILContext il) => Number(il, 1, "add", 2);

    public static void StartAtOne(ILContext il) => AtTheStart(il).Previous.Previous.OpCode = OpCodes.Ldc_I4_1;

    public static void EndEarlier(ILContext il) => Number(il, 200, "clt", 100);

    public static void CompareDifferently(ILContext il)
    {
        int index = Index(il);
        var cursor = new ILCursor(il);
        cursor.GotoNext(i => i.MatchLdloc(index), i => i.MatchLdcI4(200), i => i.MatchClt());
        cursor.Next.Next.Next.OpCode = OpCodes.Clt_Un;
    }

    public static void AskAboutOthers(ILContext il) =>
        Question(il).Next.Previous.Previous.Previous.Operand = il.Import(typeof(LoopStandIns).GetField(nameof(Others)));

    public static void AskWithAnotherIndex(ILContext il)
    {
        int index = Index(il);
        var other = il.Body.Variables.First(variable => variable.Index != index && variable.VariableType.MetadataType == Mono.Cecil.MetadataType.Int32);
        var load = Question(il).Next.Previous.Previous;
        (load.OpCode, load.Operand) = (OpCodes.Ldloc, other);
    }

    public static void UseTheAnswer(ILContext il)
    {
        var cursor = Question(il);
        cursor.Index++;
        cursor.EmitDup().EmitPop();
    }

    public static void DoSomethingBefore(ILContext il)
    {
        var cursor = Question(il);
        cursor.Index -= 3;
        cursor.EmitNop();
    }

    static ILCursor Question(ILContext il)
    {
        var cursor = new ILCursor(il);
        cursor.GotoNext(MoveType.Before, i => i.MatchCall(typeof(CombinedHooks), "CanHitNPCWithProj"));
        return cursor;
    }

    static int Index(ILContext il)
    {
        Question(il).Next.Previous.Previous.MatchLdloc(out int index);
        return index;
    }

    /// <summary>Right after the index got its first value.</summary>
    static ILCursor AtTheStart(ILContext il)
    {
        int index = Index(il);
        var cursor = new ILCursor(il);
        cursor.GotoNext(MoveType.After, i => i.MatchStloc(index));
        return cursor;
    }

    /// <summary>Changes the number that comes after the index is loaded, where this opcode follows.</summary>
    static void Number(ILContext il, int from, string opcode, int to)
    {
        int index = Index(il);
        var cursor = Question(il);
        do
            cursor.GotoNext(MoveType.After, i => i.MatchLdloc(index), i => i.MatchLdcI4(from), i => i.OpCode.Name == opcode);
        while (opcode == "add" && !cursor.Next.MatchStloc(index));
        var number = cursor.Previous.Previous;
        (number.OpCode, number.Operand) = (OpCodes.Ldc_I4, to);
    }
}

/// <summary>The jump in the real Projectile.Damage: when it runs, when it stops, and that the filter goes on without it.</summary>
static class HitJumpTests
{
    const string TurnedOff = "Standby (TurnedOff)", Refused = "Removed (EditSiteNotUnique: Projectile.Damage)";
    static readonly MethodInfo Damage = typeof(Projectile).GetMethod("Damage");

    /// <summary>A mod that writes down who it is asked about. It says no, so nobody is hit.</summary>
    sealed class Row : IDisposable
    {
        readonly RealDamage _game = new();
        readonly Hook _question;
        public readonly List<int> Asked = [];
        public readonly Projectile Shot = HitFilterTests.Shot();
        public Action<NPC> OnAsked = _ => { };

        public Row(params int[] touching)
        {
            for (int i = 0; i < Main.maxNPCs; i++)
                Main.npc[i] = HitFilterTests.Npc(i, touching.Contains(i) ? 0 : 500);
            (Shot.owner, Shot.damage) = (Main.myPlayer, 10);
            _question = new Hook(typeof(ProjectileLoader).GetMethod("CanHitNPC"), (Func<Projectile, NPC, bool?> _, Projectile _, NPC npc) =>
            {
                Asked.Add(npc.whoAmI);
                OnAsked(npc);
                return (bool?)false;
            });
        }

        public string Fire()
        {
            Asked.Clear();
            Shot.Damage();
            return string.Join(" ", Asked);
        }

        public void Dispose()
        {
            _question.Dispose();
            _game.Dispose();
        }
    }

    public static void Npcs_that_are_apart_are_jumped_over()
    {
        using var row = new Row(10, 50, 199);
        using var filter = new InstalledFilter(jump: true);
        Check.Equal("10 50 199", row.Fire(), "asked");
        // Slot 0 and the three. After each of them but the last, a jump to the next one.
        filter.ExpectCounts(asked: 4, skipped: 1);
        filter.ExpectJumps(jumps: 3, over: 9 + 39 + 148);

        Main.npc[199].position.X = 500;
        Check.Equal("10 50", row.Fire(), "nobody left at the end");
        filter.ExpectJumps(jumps: 6, over: 2 * (9 + 39) + 148 + 149);

        for (int i = 0; i < Main.maxNPCs; i++)
            Main.npc[i].active = i is 50 or 120;
        Check.Equal("50", row.Fire(), "mostly empty slots");
        filter.ExpectJumps(jumps: 7, over: 2 * (9 + 39) + 148 + 149 + 1);
        filter.ExpectCounts(asked: 4 + 3 + 1, skipped: 2);
    }

    public static void It_never_jumps_over_an_npc_the_filter_would_ask_about()
    {
        using var row = new Row(10);
        using var filter = new InstalledFilter(RealHits.Rules(), jump: true);
        Main.npc[20].type = RealHits.LeftType;
        Main.npc[30].type = 30000;
        // Gives another number than the slot it is in. The filter then no longer knows whose turn it is.
        foreach (var (number, asked) in new[] { (3, "3 "), (60, "") })
        {
            Main.npc[40].whoAmI = number;
            var expected = $"10 20 30 {asked}{string.Join(" ", Enumerable.Range(41, 159))}";
            filter.Guard.SetEnabled(HitJump.Id, true);
            Check.Equal(expected, row.Fire(), number + " with the jump");
            filter.Guard.SetEnabled(HitJump.Id, false);
            Check.Equal(expected, row.Fire(), number + " the filter alone");
        }
    }

    /// <summary>The game adds the offset to the position and takes it away again. That can change it, also when nothing touches.</summary>
    public static void An_npc_that_the_game_moves_is_left_to_it()
    {
        using var row = new Row(10, 50);
        using var filter = new InstalledFilter(jump: true);
        var npc = Main.npc[20];
        foreach (var offset in new Vector2[] { new(1.3f, 0), new(0, 0.7f), new(-0f, 0), new(0, -0f), new(float.NaN, 0), new(0, float.NaN), new(float.Epsilon, 0) })
        {
            npc.netOffset = offset;
            Expect("10 20 50", "offset " + offset);
        }
        npc.netOffset = Vector2.Zero;
        Expect("10 50", "no offset");
        foreach (var position in new Vector2[] { new(-0f, 300), new(500, -0f) })
        {
            npc.position = position;
            Expect("10 20 50", "position " + position);
        }

        void Expect(string asked, string what)
        {
            foreach (bool jumping in new[] { true, false })
            {
                filter.Guard.SetEnabled(HitJump.Id, jumping);
                filter.Guard.UpdateHooks();
                Check.Equal(asked, row.Fire(), $"{what}, jump {jumping}");
            }
        }
    }

    public static void Another_kind_of_projectile_is_not_jumped()
    {
        using var row = new Row(10);
        using var filter = new InstalledFilter(jump: true);
        row.OnAsked = _ => row.Shot.aiStyle = 15;
        Check.Equal("10 " + string.Join(" ", Enumerable.Range(11, 189)), row.Fire(), "changed while a mod was asked");
        filter.ExpectJumps(jumps: 1, over: 9);
        row.Shot.aiStyle = 1;
        row.OnAsked = _ => row.Shot.type = 2;
        Check.Equal("10 " + string.Join(" ", Enumerable.Range(11, 189)), row.Fire(), "another type");
        filter.ExpectJumps(jumps: 2, over: 18);
    }

    /// <summary>What a mod can do while it is asked about slot 10, so that the filter leaves the rest to the game.</summary>
    public static void It_stops_where_the_filter_stops()
    {
        using var row = new Row(10);
        using var filter = new InstalledFilter(jump: true);
        string rest = "10 " + string.Join(" ", Enumerable.Range(11, 189));
        var getHitbox = typeof(Projectile).GetMethod("Damage_GetHitbox", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Expect(rest, () => getHitbox.Invoke(row.Shot, null), "the hitbox of this projectile once more");
        Expect(rest, () =>
        {
            filter.Guard.SetEnabled(HitFilter.Id, false);
            filter.Guard.SetEnabled(HitFilter.Id, true);
        }, "off and on again");
        Expect(rest, () => filter.Guard.SetEnabled(HitFilter.Id, false), "off");
        filter.Guard.SetEnabled(HitFilter.Id, true);
        Expect("10 " + string.Join(" ", Enumerable.Range(0, 200)), () =>
        {
            var other = HitFilterTests.Shot(x: 900);
            (other.owner, other.damage) = (Main.myPlayer, 10);
            var thread = new System.Threading.Thread(other.Damage);
            thread.Start();
            thread.Join();
        }, "a call on another thread is not jumped, this one is");
        Expect("10", () => { }, "nothing");

        void Expect(string asked, Action change, string what)
        {
            bool done = false;
            row.OnAsked = npc =>
            {
                if (done || npc.whoAmI != 10)
                    return;
                done = true;
                change();
            };
            Check.Equal(asked, row.Fire(), what);
        }
    }

    // ---- Its own switch ----

    public static void Switching_it_moves_no_hooks()
    {
        using var row = new Row(10, 50);
        using var filter = new InstalledFilter(jump: true);
        var hook = DetourManager.GetDetourInfo(Damage).ILHooks.Single();
        for (int i = 0; i < 3; i++)
        {
            filter.Guard.SetEnabled(HitJump.Id, false);
            ExpectFilterAlone(row, filter, TurnedOff, "at once");
            filter.Guard.UpdateHooks();
            ExpectFilterAlone(row, filter, TurnedOff, "one update later");
            filter.Guard.SetEnabled(HitJump.Id, true);
            filter.Guard.UpdateHooks();
            ExpectBoth(row, filter, "on again");
            Check.True(ReferenceEquals(hook, DetourManager.GetDetourInfo(Damage).ILHooks.Single()), "the same edit");
        }

        // By a mod that is asked about 10. The rest of the call goes on without it.
        row.OnAsked = npc => filter.Guard.SetEnabled(HitJump.Id, npc.whoAmI == 50);
        long jumps = (long)HitJump.Counts[0];
        Check.Equal("10 50", row.Fire(), "off in the middle, on again at 50");
        Check.Equal(2L, (long)HitJump.Counts[0] - jumps, "from 0 and from 50");
        filter.Guard.SetEnabled(HitJump.Id, false);
        Check.Equal("10 50", row.Fire(), "off at the start, on at 50: from the next call on");
        Check.Equal(2L, (long)HitJump.Counts[0] - jumps, "no more jumps");
    }

    /// <summary>
    /// After a call from another thread the filter's hooks stay where they are. The jump has none, so its switch still works
    /// and ThreadCount in the lab needs no counter for it: Projectile.Damage has one.
    /// </summary>
    public static void It_can_be_switched_when_hooks_must_stay()
    {
        using var row = new Row(10, 50);
        using var filter = new InstalledFilter(jump: true);
        Check.True(filter.Guard.GetHookedMethods().All(hooked => hooked.Patch == HitFilter.Id), "only the filter has hooks");
        var thread = new System.Threading.Thread(HitFilterTests.Shot(x: 900).Damage);
        thread.Start();
        thread.Join();
        Check.True(filter.Guard.GetStatus(HitFilter.Id).Value.HooksStay && !filter.Guard.GetStatus(HitJump.Id).Value.HooksStay, "the filter's hooks stay");
        var hook = DetourManager.GetDetourInfo(Damage).ILHooks.Single();
        filter.Guard.SetEnabled(HitJump.Id, false);
        ExpectFilterAlone(row, filter, TurnedOff, "at once");
        filter.Guard.SetEnabled(HitJump.Id, true);
        filter.Guard.UpdateHooks();
        ExpectBoth(row, filter, "on again");
        Check.True(ReferenceEquals(hook, DetourManager.GetDetourInfo(Damage).ILHooks.Single()), "the same edit");
    }

    public static void Off_at_load_it_is_not_even_in_the_code()
    {
        using var row = new Row(10, 50);
        string alone, off, on;
        using (new InstalledFilter(read: RealDamageTests.Reviewed()))
            alone = Look();
        using (new InstalledFilter(read: RealDamageTests.Reviewed(), jump: true))
            on = Look();
        var guard = new PatchManager(_ => { }, _ => { });
        var filter = Create(guard, RealDamageTests.Reviewed());
        Load(guard, jump: false);
        off = Look();
        Check.Equal("NotInstalled (TurnedOff)", guard.GetStatus(HitJump.Id).Value.ToString(), "the jump");
        // It must not claim to run when the code for it is missing.
        guard.SetEnabled(HitJump.Id, true);
        guard.UpdateHooks();
        Check.Equal("NotInstalled (TurnedOff)", guard.GetStatus(HitJump.Id).Value.ToString(), "switched on without a reload");
        Check.Equal("10 50", row.Fire(), "asked");
        Unload(guard);
        Check.True(alone == off, "the same code as without the jump");
        Check.True(on != off && on.Contains(" NextSlot"), "with it there is more");
    }

    public static void Without_the_filter_nothing_of_it_is_left()
    {
        using var row = new Row(10, 50);
        string everyone = string.Join(" ", Enumerable.Range(0, 200));
        using var filter = new InstalledFilter(jump: true);
        for (int i = 0; i < 2; i++)
        {
            filter.Guard.SetEnabled(HitFilter.Id, false);
            Check.Equal(everyone, row.Fire(), "at once");
            filter.Guard.UpdateHooks();
            // The baseline of a comparison must not pay for anything of ours.
            Check.Equal(0, RealTargetTests.HooksOn(Damage), "hooks left on Damage");
            Check.Equal(everyone, row.Fire(), "the original");
            filter.Guard.SetEnabled(HitFilter.Id, true);
            filter.Guard.UpdateHooks();
            ExpectBoth(row, filter, "both");
        }

        filter.Guard.SetMultiplayer(true);
        filter.ExpectJump("Standby (Multiplayer)");
        filter.Guard.SetMultiplayer(false);
        filter.Guard.UpdateHooks();
        ExpectBoth(row, filter, "single player again");
        filter.Guard.Block(HitJump.Id, "a mod");
        ExpectFilterAlone(row, filter, "AutoDisabled (DisabledByMod", "a mod wants only the jump off");
    }

    public static void A_hook_on_what_the_loop_calls_stops_only_the_jump()
    {
        var immune = typeof(Projectile).GetMethod("IsNPCIndexImmuneToProjectileType");
        var melee = typeof(Player).GetMethod("CanHitNPCWithMeleeHit");
        Func<IDisposable>[] hooks =
        [
            () => new Hook(immune, (Func<int, int, bool> orig, int type, int npc) => orig(type, npc)),
            () => new Hook(melee, (Func<Player, int, bool> orig, Player player, int npc) => orig(player, npc)),
            () => new ILHook(immune, _ => { }),
            () => new ILHook(melee, _ => { }),
        ];
        using var row = new Row(10, 50);
        foreach (var hook in hooks)
        {
            using (var filter = new InstalledFilter(jump: true))
            {
                ExpectBoth(row, filter, "before");
                using (hook())
                {
                    ExpectFilterAlone(row, filter, "AutoDisabled (Foreign", "at once");
                    filter.Guard.UpdateHooks();
                    ExpectFilterAlone(row, filter, "Removed (Foreign", "one update later");
                    Check.Equal(2, RealTargetTests.HooksOn(Damage), "the filter's hooks");
                }
            }
            // Already there when we load.
            using (hook())
            {
                var guard = new PatchManager(_ => { }, _ => { });
                Create(guard);
                Load(guard);
                Check.True(guard.GetStatus(HitJump.Id).Value.ToString().StartsWith("NotInstalled (Foreign"), "the jump");
                Check.Equal("Active", guard.GetStatus(HitFilter.Id).Value.ToString(), "the filter");
                Check.Equal("10 50", row.Fire(), "asked");
                Unload(guard);
            }
        }
    }

    // ---- Other mods' edits ----

    /// <summary>What the filter's own tests expect with Calamity's edits also has to hold with the jump.</summary>
    public static void The_tests_of_the_filter_with_other_edits_hold_as_well()
    {
        RealDamageTests.WithJump = true;
        try
        {
            RealDamageTests.Switching_in_a_world_brings_the_original_back_and_the_filter_again();
            RealDamageTests.Works_when_Calamity_edits_Damage_first();
            RealDamageTests.Works_when_Calamity_edits_Damage_later();
            RealDamageTests.The_code_is_the_same_whoever_came_first();
            RealDamageTests.A_later_edit_by_anyone_else_brings_the_original_back();
            RealDamageTests.A_later_edit_whose_event_got_lost_is_found_on_entering_a_world();
        }
        finally
        {
            RealDamageTests.WithJump = false;
        }
    }

    public static void A_late_hook_on_the_question_misses_none()
    {
        using var row = new Row(10, 50);
        using var filter = new InstalledFilter(jump: true);
        ExpectBoth(row, filter, "before");
        int calls = 0;
        using (new Hook(typeof(CombinedHooks).GetMethod("CanHitNPCWithProj"), (Func<Projectile, NPC, bool?> orig, Projectile projectile, NPC npc) =>
        {
            calls++;
            return orig(projectile, npc);
        }))
        {
            Check.Equal(string.Join(" ", Enumerable.Range(0, 200)), row.Fire(), "asked");
            Check.Equal(200, calls, "their hook");
        }
    }

    /// <summary>Under a name that was read, so only the pattern is left to notice them.</summary>
    public static void A_loop_that_is_not_exactly_the_known_one_is_not_jumped()
    {
        using var row = new Row(10, 50);
        foreach (var (name, change) in LoopStandIns.All)
        {
            var edit = CalamityEdit(change);
            using (new ILHook(Damage, edit))
            {
                var guard = new PatchManager(_ => { }, _ => { });
                Create(guard, edit.Method);
                Load(guard);
                Check.Equal(Refused, guard.GetStatus(HitJump.Id).Value.ToString(), name);
                Check.Equal("Active", guard.GetStatus(HitFilter.Id).Value.ToString(), name + ": the filter");
                Unload(guard);
            }
        }

        // MonoMod runs edits with a priority first, no matter when they were added.
        var late = CalamityEdit(LoopStandIns.TakeItsAddress);
        using var filter = new InstalledFilter(read: [late.Method], jump: true);
        ExpectBoth(row, filter, "before");
        using (new ILHook(Damage, late, new DetourConfig("early", priority: 1)))
            ExpectFilterAlone(row, filter, "AutoDisabled (EditSiteNotUnique: Projectile.Damage)", "at once");
    }

    public static void An_edit_that_was_only_read_for_the_filter_stops_only_the_jump()
    {
        using var row = new Row(10, 50);
        var edit = CalamityEdit(CalamityStandIns.BossResists);
        using (var filter = new InstalledFilter(read: [edit.Method], jump: true))
        {
            filter.Patch.Redirects[0].Jump.AllowedEdits = [];
            ExpectBoth(row, filter, "before");
            using (new ILHook(Damage, edit))
                ExpectFilterAlone(row, filter, "AutoDisabled (EditSiteNotUnique: Projectile.Damage)", "at once");
        }
        using (new ILHook(Damage, edit))
        {
            var guard = new PatchManager(_ => { }, _ => { });
            Create(guard, edit.Method).Redirects[0].Jump.AllowedEdits = [];
            Load(guard);
            Check.Equal(Refused, guard.GetStatus(HitJump.Id).Value.ToString(), "the jump");
            Check.Equal("Active", guard.GetStatus(HitFilter.Id).Value.ToString(), "the filter");
            Unload(guard);
        }
    }

    static ILContext.Manipulator CalamityEdit(ILContext.Manipulator edit) =>
        RealTargetTests.FakeEdit("CalamityMod", "CalamityMod.ILEditing.ILChanges", "VanillaBossResistChanges", edit);

    // ---- Verify mode ----

    public static void Verify_mode_jumps_nothing_and_compares_every_question_of_a_stretch()
    {
        using var row = new Row(10, 50, 199);
        string everyone = string.Join(" ", Enumerable.Range(0, 200));
        using var filter = new InstalledFilter(jump: true);
        Check.True(filter.Guard.SetVerifying(HitFilter.Id, true), "verify mode");
        Check.Equal(everyone, row.Fire(), "asked");
        filter.ExpectJumps(jumps: 0, over: 0, verified: 9 + 39 + 148);
        Check.Equal(0L, (long)HitFilter.Counts[5], "mismatches of the filter");
        filter.Guard.SetVerifying(HitFilter.Id, false);
        ExpectBoth(row, filter, "after verify mode", "10 50 199");
    }

    public static void Verify_mode_finds_a_stretch_that_is_too_long()
    {
        // The filter's check of all mods should have found these: the answer about 15 changes 18.
        foreach (var change in new Action<NPC>[] { npc => npc.position.X = 0, npc => npc.netOffset.X = 1.3f })
        {
            using var row = new Row(10);
            using var filter = new InstalledFilter(jump: true);
            filter.Guard.SetVerifying(HitFilter.Id, true);
            row.OnAsked = npc =>
            {
                if (npc.whoAmI == 15)
                    change(Main.npc[18]);
            };
            Check.Equal(string.Join(" ", Enumerable.Range(0, 200)), row.Fire(), "asked");
            filter.ExpectJump("AutoDisabled (CheckFailed: projectile 1 (vanilla), NPC 1 (vanilla): a jump would have left it out)");
            filter.ExpectJumps(jumps: 0, over: 0, verified: 9 + 8, mismatches: 1);
            filter.Expect("Active");
            filter.Guard.UpdateHooks();
            Check.True(HitFilter.Verifying, "the filter's own verify mode goes on");
            filter.Guard.SetVerifying(HitFilter.Id, false);
            row.OnAsked = _ => { };
            Check.Equal("10 18", row.Fire(), "the filter alone");
        }
    }

    public static void Nothing_is_allocated()
    {
        using var row = new Row();
        using var filter = new InstalledFilter();
        long alone = Least();
        filter.Dispose();
        using var both = new InstalledFilter(jump: true);
        Check.Equal(alone, Least(), "allocated bytes with the jump");
        Check.True((long)HitJump.Counts[0] > 1000, "it ran");

        long Least()
        {
            long least = long.MaxValue;
            for (int round = 0; round < 6; round++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 300; i++)
                    row.Shot.Damage();
                least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
            }
            return least;
        }
    }

    static Patch Create(PatchManager guard, params MethodInfo[] read)
    {
        var filter = HitFilter.Create(guard, _ => { });
        guard.Register(HitJump.Create(guard, filter));
        InstalledFilter.Pretend(filter, read);
        guard.Register(filter);
        return filter;
    }

    static void Load(PatchManager guard, bool jump = true)
    {
        guard.ApplySettings(id => jump || id != HitJump.Id);
        guard.Install(new InstallOptions(false, false, _ => false));
        HitFilter.Rules = InstalledFilter.VanillaRules();
        guard.FinishLoading();
    }

    static void Unload(PatchManager guard)
    {
        guard.Dispose();
        HitFilter.Clear();
        HitJump.Clear();
    }

    /// <summary>In 0.4.0 the filter answered all 200 questions itself.</summary>
    static void ExpectFilterAlone(Row row, InstalledFilter filter, string jump, string what)
    {
        long asked = (long)HitFilter.Counts[0], jumps = (long)HitJump.Counts[0];
        Check.Equal("10 50", row.Fire(), what + ": asked");
        Check.Equal((200L, 0L), ((long)HitFilter.Counts[0] - asked, (long)HitJump.Counts[0] - jumps), what + ": questions and jumps");
        filter.Expect("Active");
        Check.True(filter.Guard.GetStatus(HitJump.Id).Value.ToString().StartsWith(jump), $"{what}: {filter.Guard.GetStatus(HitJump.Id)}");
    }

    static void ExpectBoth(Row row, InstalledFilter filter, string what, string touching = "10 50")
    {
        filter.Expect("Active");
        filter.ExpectJump("Active");
        long jumps = (long)HitJump.Counts[0];
        Check.Equal(touching, row.Fire(), what + ": asked");
        Check.Equal(3L, (long)HitJump.Counts[0] - jumps, what + ": jumps");
    }

    static string Look()
    {
        using (new ILHook(Damage, CalamityEdit(CalamityStandIns.Look)))
            return CalamityStandIns.Seen;
    }
}
