using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using ZenithFocus.Adapters.V144;
using ZenithFocus.Guard;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace GuardTests;

/// <summary>
/// Runs Projectile.Damage itself, as for a boss's projectile: NPCs are asked although only the player is a target. It
/// works without a game as long as nothing is hit.
/// </summary>
sealed class RealDamage : IDisposable
{
    readonly NPC[] _npcs = Main.npc.ToArray();
    readonly Player _player = Main.player[0];
    readonly List<int> _asked = [];
    readonly Projectile _shot;
    readonly Hook _question;

    public RealDamage()
    {
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            Main.npc[i] = HitFilterTests.Npc(i, i * 10 - 700.5f);
            // Friendly NPCs can be hit by it, so for these the game goes on to its collision test.
            Main.npc[i].friendly = i % 2 == 0;
            // The filter leaves these to the game.
            Main.npc[i].netOffset = new Vector2(i % 50 == 1 ? 7.3f : 0, 0);
        }
        Main.player[0] = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
        _shot = HitFilterTests.Shot(width: 100);
        (_shot.hostile, _shot.trap, _shot.owner, _shot.damage) = (true, false, Main.myPlayer, 10);
        AskedAbout = string.Join(" ", Main.npc.Where(npc => npc?.active == true && (Touches(npc) || npc.netOffset.X != 0)).Select(npc => npc.whoAmI));
        Check.True(AskedAbout.Split(' ').Length is > 5 and < 50, "some touch: " + AskedAbout);
        // One of the questions behind CanHitNPCWithProj, but a mod answers "no" for NPCs that would be hit.
        _question = new Hook(typeof(ProjectileLoader).GetMethod("CanHitNPC"), (Func<Projectile, NPC, bool?> orig, Projectile projectile, NPC npc) =>
        {
            _asked.Add(npc.whoAmI);
            var answer = orig(projectile, npc);
            return Touches(npc) ? false : answer;
        });
    }

    /// <summary>The NPCs a mod is asked about when the filter works: those that touch, and those with an offset. All 200 when it does not.</summary>
    public string AskedAbout { get; }

    public int CollisionTests => Main.npc.Count(npc => npc?.active == true && npc.friendly && !Touches(npc));

    /// <summary>Returns who was asked.</summary>
    public string Fire()
    {
        _asked.Clear();
        _shot.Damage();
        return string.Join(" ", _asked);
    }

    public void ExpectFiltered(string what) => Check.Equal(AskedAbout, Fire(), what + ": asked");

    public void ExpectOriginal(string what) => Check.Equal(string.Join(" ", Enumerable.Range(0, 200)), Fire(), what + ": asked");

    public void Dispose()
    {
        _question.Dispose();
        _npcs.CopyTo(Main.npc, 0);
        Main.player[0] = _player;
    }

    bool Touches(NPC npc) => _shot.Hitbox.Intersects(
        new Rectangle((int)(npc.position.X + npc.netOffset.X), (int)npc.position.Y, npc.width, npc.height));
}

/// <summary>
/// The same kinds of edits as the two Calamity makes: one adds a call in front of a store, the other replaces numbers.
/// Both are a long way after the question. Public, because the fake mod calls them from another assembly.
/// </summary>
public static class CalamityStandIns
{
    /// <summary>Opcodes, calls and numbers of Projectile.Damage with every edit so far.</summary>
    public static string Seen;

    public static void WhipTagCrits(ILContext il)
    {
        var cursor = AfterTheHit(il);
        int local = 0;
        cursor.GotoNext(MoveType.Before, i => i.MatchStloc(out local) && il.Body.Variables[local].VariableType.FullName == "System.Int32");
        cursor.Emit(OpCodes.Ldloc, local);
        cursor.EmitDelegate((int value, int before) => value);
    }

    public static void BossResists(ILContext il)
    {
        var cursor = AfterTheHit(il);
        cursor.GotoNext(MoveType.Before, i => i.MatchLdcR4(out _));
        cursor.Next.Operand = 1.25f;
        cursor.GotoNext(MoveType.After, i => i.MatchLdcR4(out _));
        cursor.EmitPop();
        cursor.EmitLdcR4(3.75f);
    }

    public static void AskTwice(ILContext il)
    {
        var question = typeof(CombinedHooks).GetMethod("CanHitNPCWithProj");
        var cursor = new ILCursor(il);
        cursor.GotoNext(MoveType.After, i => i.MatchCall(question));
        cursor.EmitPop();
        cursor.EmitLdarg0();
        cursor.EmitLdnull();
        cursor.EmitCall(question);
    }

    public static void Look(ILContext il) => Seen = string.Join("\n", il.Instrs.Select(i => i.Operand switch
    {
        Mono.Cecil.MethodReference method => $"{i.OpCode} {method.Name}",
        float number => $"{i.OpCode} {number}",
        _ => i.OpCode.ToString(),
    }));

    static ILCursor AfterTheHit(ILContext il)
    {
        var cursor = new ILCursor(il);
        cursor.GotoNext(MoveType.After, i => i.MatchLdsfld(typeof(ProjectileID.Sets), "CultistIsResistantTo"));
        return cursor;
    }
}

/// <summary>The filter inside the real Projectile.Damage, together with other mods' edits of it.</summary>
static class RealDamageTests
{
    const string WhipTagCrits = "PreventVanillaWhipTagCrits", BossResists = "VanillaBossResistChanges";
    static readonly MethodInfo Damage = typeof(Projectile).GetMethod("Damage");
    static int _lateHookCalls;

    /// <summary>For HitJumpTests, which runs some of these tests again.</summary>
    internal static bool WithJump;

    static InstalledFilter Filter() => new(read: Reviewed(), jump: WithJump);

    /// <summary>The stand-ins below, as if they were what was read. Two of them would never pass a review.</summary>
    internal static MethodInfo[] Reviewed() =>
    [
        FakeEdit("CalamityMod", WhipTagCrits, CalamityStandIns.WhipTagCrits).Method, FakeEdit("CalamityMod", BossResists, CalamityStandIns.BossResists).Method,
        FakeEdit("CalamityMod", BossResists, CalamityStandIns.AskTwice).Method, FakeEdit("CalamityMod", BossResists, CalamityStandIns.Look).Method,
    ];

    static ILContext.Manipulator FakeEdit(string mod, string name, ILContext.Manipulator edit) =>
        RealTargetTests.FakeEdit(mod, "CalamityMod.ILEditing.ILChanges", name, edit);

    public static void Only_npcs_that_touch_are_asked()
    {
        using var game = new RealDamage();
        game.ExpectOriginal("not installed");
        using var filter = Filter();
        game.ExpectFiltered("on");
        int touching = game.AskedAbout.Split(' ').Length;
        filter.ExpectCounts(asked: 200, skipped: 200 - touching);

        Check.True(filter.Guard.SetVerifying(HitFilter.Id, true), "verify mode");
        game.ExpectOriginal("verify mode asks everyone");
        filter.ExpectVerified(skips: 200 - touching, game.CollisionTests, mismatches: 0);
        filter.Expect("Active");
        filter.Guard.SetVerifying(HitFilter.Id, false);
        game.ExpectFiltered("after verify mode");
    }

    public static void Switching_in_a_world_brings_the_original_back_and_the_filter_again()
    {
        using var game = new RealDamage();
        using var filter = Filter();
        for (int i = 0; i < 5; i++)
        {
            filter.Guard.SetEnabled(HitFilter.Id, false);
            game.ExpectOriginal("off, hooks still in");
            filter.Guard.UpdateHooks();
            Check.Equal(0, RealTargetTests.HooksOn(Damage), "hooks on Damage");
            game.ExpectOriginal("off, hooks out");
            filter.Guard.SetEnabled(HitFilter.Id, true);
            filter.Guard.UpdateHooks();
            filter.Expect("Active");
            game.ExpectFiltered("on again");
        }
    }

    public static void Works_when_Calamity_edits_Damage_first()
    {
        foreach (string[] names in new[] { new[] { WhipTagCrits }, [BossResists], [WhipTagCrits, BossResists], [BossResists, WhipTagCrits] })
        {
            using var game = new RealDamage();
            var edits = Apply(names);
            using var filter = Filter();
            ExpectBoth(game, filter, names);
            edits.ForEach(edit => edit.Dispose());
        }
    }

    public static void Works_when_Calamity_edits_Damage_later()
    {
        foreach (string[] names in new[] { new[] { WhipTagCrits }, [BossResists], [WhipTagCrits, BossResists], [BossResists, WhipTagCrits] })
        {
            using var game = new RealDamage();
            using var filter = Filter();
            var edits = Apply(names);
            ExpectBoth(game, filter, names);
            edits.ForEach(edit => edit.Dispose());
            filter.Expect("Active");
            game.ExpectFiltered("their edits are gone again");
        }
    }

    public static void The_code_is_the_same_whoever_came_first()
    {
        string first, later, between;
        var edits = Apply([WhipTagCrits, BossResists]);
        using (Filter())
            first = Look();
        edits.ForEach(edit => edit.Dispose());

        using (Filter())
        {
            edits = Apply([WhipTagCrits, BossResists]);
            later = Look();
            edits.ForEach(edit => edit.Dispose());
        }

        using (Apply([WhipTagCrits]).Single())
        using (Filter())
        using (Apply([BossResists]).Single())
            between = Look();

        Check.True(first == later && first == between, "different code");
        Check.Equal((1, 0), (Count(first, " CanHitNpc"), Count(first, " CanHitNPCWithProj")), "calls to us and to the question");
        Check.Equal((1, 1), (Count(first, " 1.25"), Count(first, " 3.75")), "their numbers");
        Check.Equal(0, RealTargetTests.HooksOn(Damage), "hooks left on Damage");

        static int Count(string code, string end) => code.Split('\n').Count(line => line.EndsWith(end));
    }

    public static void A_later_edit_by_anyone_else_brings_the_original_back()
    {
        Expect("OtherMod", BossResists);
        Expect("CalamityMod", "SomethingNew");

        static void Expect(string mod, string name)
        {
            using var game = new RealDamage();
            using var filter = Filter();
            game.ExpectFiltered("before");
            using (new ILHook(Damage, FakeEdit(mod, name, CalamityStandIns.BossResists)))
            {
                filter.Expect($"AutoDisabled (ForeignIlEdit: Projectile.Damage <- {mod})");
                game.ExpectOriginal("at once");
                Check.True(Look().Contains(" 3.75") && !CalamityStandIns.Seen.Contains(" CanHitNpc\n"), "their edit without ours");
                filter.Guard.UpdateHooks();
                filter.Expect($"Removed (ForeignIlEdit: Projectile.Damage <- {mod})");
                Check.Equal(1, RealTargetTests.HooksOn(Damage), "only theirs is left");
                game.ExpectOriginal("without our hooks");
            }
        }
    }

    public static void A_later_edit_whose_event_got_lost_is_found_on_entering_a_world()
    {
        using var game = new RealDamage();
        using var filter = Filter();
        using var edit = new ILHook(Damage, FakeEdit("OtherMod", "Anything", CalamityStandIns.BossResists), applyByDefault: false);
        Action<ILHookInfo> failing = _ => throw new ArgumentException("like MonoModHooks.GetDetourList");
        DetourManager.ILHookApplied += failing;
        try
        {
            edit.Apply();
        }
        catch (ArgumentException)
        {
        }
        finally
        {
            DetourManager.ILHookApplied -= failing;
        }
        // Our edit has stepped aside already, although nobody told us.
        filter.Expect("Active");
        game.ExpectOriginal("before entering");
        Check.Equal(false, filter.Guard.RecheckHooks(), "what GuardSystem does on entering a world");
        filter.Expect("AutoDisabled (ForeignIlEdit: Projectile.Damage <- OtherMod)");
    }

    /// <summary>In case a review was wrong, or two edits together do what neither of them does alone.</summary>
    public static void There_must_be_exactly_one_question_left_to_replace()
    {
        using (new ILHook(Damage, FakeEdit("CalamityMod", BossResists, CalamityStandIns.AskTwice)))
        {
            var guard = new PatchManager(_ => { }, _ => { });
            var patch = HitFilter.Create(guard, _ => { });
            InstalledFilter.Pretend(patch, Reviewed());
            guard.Register(patch);
            guard.ApplySettings(_ => true);
            guard.Install(new InstallOptions(false, false, _ => false));
            Check.Equal("NotInstalled (CheckFailed: Projectile.Damage was not hooked)", guard.GetStatus(HitFilter.Id).Value.ToString(), "status");
            Check.Equal(1, RealTargetTests.HooksOn(Damage), "only theirs");
            guard.Dispose();
            HitFilter.Clear();
        }
        using var filter = Filter();
        // MonoMod runs edits with a priority first, no matter when they were added.
        using (new ILHook(Damage, FakeEdit("CalamityMod", BossResists, CalamityStandIns.AskTwice), new DetourConfig("early", priority: 1)))
            filter.Expect("AutoDisabled (EditSiteNotUnique: Projectile.Damage)");
    }

    public static void A_late_hook_on_the_question_runs_from_the_first_call()
    {
        using var game = new RealDamage();
        using var filter = Filter();
        for (int i = 0; i < 50; i++)
            game.ExpectFiltered("before");
        _lateHookCalls = 0;
        using (new Hook(typeof(CombinedHooks).GetMethod("CanHitNPCWithProj"), LateHook))
        {
            game.ExpectOriginal("off at once");
            Check.Equal(200, _lateHookCalls, "their hook runs, although ours are still in");
            filter.Guard.UpdateHooks();
            game.ExpectOriginal("without our hooks");
            Check.Equal(400, _lateHookCalls, "their hook goes on");
        }
    }

    static bool? LateHook(Func<Projectile, NPC, bool?> orig, Projectile projectile, NPC npc)
    {
        _lateHookCalls++;
        return orig(projectile, npc);
    }

    internal static List<ILHook> Apply(params string[] names) => names.Select(name => new ILHook(Damage, FakeEdit("CalamityMod", name,
        name == WhipTagCrits ? CalamityStandIns.WhipTagCrits : CalamityStandIns.BossResists))).ToList();

    static void ExpectBoth(RealDamage game, InstalledFilter filter, string[] names)
    {
        filter.Expect("Active");
        Check.True(filter.Guard.RecheckHooks(), "still clean");
        game.ExpectFiltered("on, with " + string.Join(" and ", names));
        Check.Equal(names.Contains(BossResists), Look().Contains(" 3.75"), "their edit is there");
        Check.Equal(names.Contains(WhipTagCrits), CalamityStandIns.Seen.Contains("GetValueTUnsafe"), "their edit is there");

        Check.True(filter.Guard.SetVerifying(HitFilter.Id, true), "verify mode");
        game.ExpectOriginal("verify mode asks everyone");
        Check.Equal(0L, (long)HitFilter.Counts[5], "mismatches");
        filter.Expect("Active");
        filter.Guard.SetVerifying(HitFilter.Id, false);

        filter.Guard.SetEnabled(HitFilter.Id, false);
        filter.Guard.UpdateHooks();
        Check.Equal(names.Length, RealTargetTests.HooksOn(Damage), "only theirs");
        game.ExpectOriginal("off");
        Check.Equal(names.Contains(BossResists), Look().Contains(" 3.75"), "their edit stays");
        filter.Guard.SetEnabled(HitFilter.Id, true);
        filter.Guard.UpdateHooks();
        filter.Expect("Active");
        game.ExpectFiltered("on again");
    }

    /// <summary>Looks at the code through one more edit, under a name the guard accepts.</summary>
    static string Look()
    {
        using (new ILHook(Damage, FakeEdit("CalamityMod", BossResists, CalamityStandIns.Look)))
            return CalamityStandIns.Seen;
    }
}
