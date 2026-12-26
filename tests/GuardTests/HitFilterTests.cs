using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.Xna.Framework;
using MonoMod.RuntimeDetour;
using ZenithFocus.Adapters.V144;
using ZenithFocus.Guard;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.Core;

namespace GuardTests;

/// <summary>The hit filter, hooked into the installed tModLoader.dll and switched on.</summary>
sealed class InstalledFilter : IDisposable
{
    public readonly PatchManager Guard;
    public readonly Patch Patch;
    public string Log = "";

    /// <param name="rules">Null for the rules of a game without mods.</param>
    /// <param name="build">Build the rules from what is loaded, as in the game.</param>
    /// <param name="read">Stand-ins for other mods' hooks, as if these were the ones that were reviewed.</param>
    /// <param name="jump">With the jump as well.</param>
    /// <param name="optIn">With <see cref="TargetMod"/> as the test that was read.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public InstalledFilter(HitRules rules = null, bool build = false, MethodInfo[] read = null, bool jump = false, bool optIn = false)
    {
        Guard = new PatchManager(line => Log += line + "\n", line => Log += line + "\n");
        Patch = HitFilter.Create(Guard, line => Log += line + "\n");
        if (jump)
            Guard.Register(HitJump.Create(Guard, Patch));
        Pretend(Patch, read ?? []);
        Guard.Register(Patch);
        if (optIn)
            Guard.Register(OptInTest.Create(_ => typeof(TargetMod).Assembly, Review.Of(typeof(TargetMod).GetMethod("Colliding"))));
        Guard.ApplySettings(_ => true);
        Guard.Install(new InstallOptions(SafeMode: false, AllowUnverifiedVersions: false, _ => false));
        if (build)
            HitFilter.BuildRules();
        else
            HitFilter.Rules = rules ?? VanillaRules();
        if (optIn)
            Check.True(OptInTest.Find(HitFilter._state, GlobalList<GlobalProjectile>.Globals) is TargetMod, "the test that was read");
        Guard.FinishLoading();
        if (!build)
            Expect("Active");
        if (jump)
            ExpectJump("Active");
    }

    public static void Pretend(Patch patch, MethodInfo[] read)
    {
        foreach (var redirect in patch.Redirects)
        {
            redirect.AllowedEdits = Array.ConvertAll(redirect.AllowedEdits, AsRead);
            if (redirect.Jump is { } jump)
                jump.AllowedEdits = Array.ConvertAll(jump.AllowedEdits, AsRead);
        }
        foreach (var dependency in patch.Dependencies)
            dependency.AllowedHooks = Array.ConvertAll(dependency.AllowedHooks, AsRead);

        ReviewedMethod AsRead(ReviewedMethod real)
        {
            var standIns = Array.FindAll(read, real.IsNamed);
            return standIns.Length == 0 ? real : new(real.Assembly, real.Type, real.Name, Array.ConvertAll(standIns, standIn => ReviewedMethod.Fingerprint(standIn)));
        }
    }

    public static HitRules VanillaRules() => new(
        Enumerable.Range(0, ProjectileID.Count).Select(type => HitRules.Decide(type, [])).ToArray(),
        new Type[ProjectileID.Count], Enumerable.Range(0, NPCID.Count).Select(type => type == HitRules.EnlargedNpc).ToArray());

    public void Expect(string status) => Check.Equal(status, Guard.GetStatus(HitFilter.Id).Value.ToString(), "status on the installed tModLoader");

    public void ExpectJump(string status) => Check.Equal(status, Guard.GetStatus(HitJump.Id).Value.ToString(), "status of the jump");

    public void ExpectJumps(long jumps, long over, long verified = 0, long mismatches = 0) =>
        Check.Equal($"{jumps} {over} {verified} {mismatches}", string.Join(" ", HitJump.Counts), "jumps, NPCs jumped over, verified, mismatches");

    public void ExpectCounts(long asked, long skipped, long abandoned = 0) =>
        Check.Equal((asked, skipped, abandoned), ((long)HitFilter.Counts[0], (long)HitFilter.Counts[1], (long)HitFilter.Counts[2]), "asked, skipped, abandoned");

    public void ExpectVerified(long skips, long rectangles, long mismatches) =>
        Check.Equal((skips, rectangles, mismatches), ((long)HitFilter.Counts[3], (long)HitFilter.Counts[4], (long)HitFilter.Counts[5]), "verified");

    public void Dispose()
    {
        Guard.Dispose();
        HitFilter.Clear();
        HitJump.Clear();
    }
}

/// <summary>Plays Projectile.Damage: the same calls in the same order, but a hit is only written down.</summary>
sealed class Volley(Projectile projectile, params NPC[] npcs)
{
    // One of the questions behind CombinedHooks.CanHitNPCWithProj. The volley that asks answers it, for all mods.
    static readonly Hook Mods = new(typeof(ProjectileLoader).GetMethod("CanHitNPC"), AnswerForMods);

    [ThreadStatic]
    static Volley _asking;

    public readonly List<int> Asked = [];
    public readonly List<int> Hit = [];
    public Action<NPC> OnAsked = _ => { };
    public Action<NPC> OnHit = _ => { };

    /// <summary>What the mods answer. Null leaves it to the game, which then only looks at the collision.</summary>
    public Func<NPC, bool?> Answer = _ => null;

    public Volley Fire()
    {
        HitFilter.Damage(_ => Damage(), projectile);
        return this;
    }

    public void Damage()
    {
        var hitbox = GetHitbox();
        foreach (var npc in npcs)
        {
            if (Ask(npc) == false)
                continue;
            npc.position += npc.netOffset;
            bool touches = projectile.Colliding(hitbox, npc.getRect());
            npc.position -= npc.netOffset;
            if (!touches)
                continue;
            Hit.Add(npc.whoAmI);
            OnHit(npc);
        }
    }

    public Rectangle GetHitbox() =>
        HitFilter.GetHitbox(self => new((int)self.position.X, (int)self.position.Y, self.width, self.height), projectile);

    public bool? Ask(NPC npc)
    {
        var outer = _asking;
        _asking = this;
        try
        {
            return HitFilter.CanHitNpc(projectile, npc);
        }
        finally
        {
            _asking = outer;
        }
    }

    static bool? AnswerForMods(Func<Projectile, NPC, bool?> original, Projectile projectile, NPC npc)
    {
        if (_asking is not { } volley)
            return original(projectile, npc);
        volley.Asked.Add(npc.whoAmI);
        volley.OnAsked(npc);
        return volley.Answer(npc);
    }

    public void Expect(string asked, string hit, string what)
    {
        Check.Equal(asked, string.Join(" ", Asked), what + ": asked");
        Check.Equal(hit, string.Join(" ", Hit), what + ": hit");
    }
}

class FakeModProjectile : ModProjectile
{
}

sealed class OwnTestProjectile : FakeModProjectile
{
    public bool? Answer;
    public bool Throws;
    public override bool? Colliding(Rectangle projHitbox, Rectangle targetHitbox) =>
        Throws ? throw new InvalidOperationException() : Answer;
}

sealed class BusyTestProjectile : FakeModProjectile
{
    public override bool? Colliding(Rectangle projHitbox, Rectangle targetHitbox)
    {
        Projectile.localAI[0]++;
        return null;
    }
}

sealed class CarefulProjectile : FakeModProjectile
{
    public override bool? CanHitNPC(NPC target) => target.life > 5 ? null : false;
}

sealed class BusyProjectile : FakeModProjectile
{
    public override bool? CanHitNPC(NPC target)
    {
        Projectile.Kill();
        return null;
    }
}

class FakeModNpc : ModNPC
{
}

sealed class CarefulNpc : FakeModNpc
{
    public override bool? CanBeHitByProjectile(Projectile projectile) => projectile.friendly ? null : false;
}

sealed class BusyNpc : FakeModNpc
{
    public override bool? CanBeHitByProjectile(Projectile projectile)
    {
        NPC.localAI[0]++;
        return null;
    }
}

sealed class QuietGlobalProjectile : GlobalProjectile
{
    public override bool? CanHitNPC(Projectile projectile, NPC target) => target.life > 5 ? null : false;
}

sealed class BusyGlobalProjectile : GlobalProjectile
{
    public override bool? CanHitNPC(Projectile projectile, NPC target)
    {
        projectile.penetrate = 1;
        return null;
    }
}

sealed class TestingGlobalProjectile : GlobalProjectile
{
    public override bool? Colliding(Projectile projectile, Rectangle projHitbox, Rectangle targetHitbox) => null;
}

sealed class BusyTestingGlobalProjectile : GlobalProjectile
{
    public override bool? Colliding(Projectile projectile, Rectangle projHitbox, Rectangle targetHitbox)
    {
        projectile.localAI[0]++;
        return null;
    }
}

sealed class BusyGlobalNpc : GlobalNPC
{
    public override bool? CanBeHitByProjectile(NPC npc, Projectile projectile) => npc.life-- > 0;
}

sealed class QuietPlayer : ModPlayer
{
    public override bool? CanHitNPCWithProj(Projectile proj, NPC target) => target.life > 5 ? null : false;
}

sealed class BusyPlayer : ModPlayer
{
    public override bool CanHitNPC(NPC target) => target.life-- > 0;
}

sealed class BusyWithProjectilePlayer : ModPlayer
{
    public override bool? CanHitNPCWithProj(Projectile proj, NPC target) => target.life-- > 0;
}

/// <summary>
/// The filter's decisions on real Projectile and NPC objects, and against the real Projectile.Colliding.
/// </summary>
static class HitFilterTests
{
    static readonly BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Static;

    public static void Npcs_that_do_not_touch_are_not_asked()
    {
        using var filter = new InstalledFilter();
        var npcs = new[] { Npc(0, 5), Npc(1, 500), Npc(4, -9), Npc(9, -300) };
        new Volley(Shot(), npcs).Fire().Expect("0 4", "0 4", "on");
        filter.ExpectCounts(asked: 4, skipped: 2);

        new Volley(Shot(), npcs) { Answer = _ => true }.Fire().Expect("0 4", "0 4", "a forced hit still has to touch");
        new Volley(Shot(), npcs) { Answer = npc => npc.whoAmI == 4 }.Fire().Expect("0 4", "4", "answers are passed on");

        filter.Guard.SetEnabled(HitFilter.Id, false);
        new Volley(Shot(), npcs).Fire().Expect("0 1 4 9", "0 4", "off");
        filter.ExpectCounts(asked: 12, skipped: 6);
    }

    public static void Hits_are_the_same_with_and_without_the_filter()
    {
        using var filter = new InstalledFilter();
        var random = new Random(144);
        for (int round = 0; round < 300; round++)
        {
            var shot = Shot(x: random.Next(200) + random.NextSingle(), width: random.Next(60));
            var npcs = Enumerable.Range(0, 30).Select(i => Npc(i, random.Next(200) - random.NextSingle(), random.Next(60))).ToArray();
            foreach (var npc in npcs)
                npc.netOffset = new Vector2(random.Next(3) * 7.3f, 0);
            Func<NPC, bool?> answer = npc => npc.whoAmI % 3 == 0 ? null : npc.whoAmI % 3 == 1;
            filter.Guard.SetEnabled(HitFilter.Id, true);
            var on = new Volley(shot, npcs) { Answer = answer }.Fire();
            filter.Guard.SetEnabled(HitFilter.Id, false);
            var off = new Volley(shot, npcs) { Answer = answer }.Fire();
            Check.Equal(string.Join(" ", off.Hit), string.Join(" ", on.Hit), "hits");
            Check.True(on.Asked.Count <= off.Asked.Count && !on.Asked.Except(off.Asked).Any(), "asks fewer");
        }
        Check.True((long)HitFilter.Counts[1] > 1000, "something was skipped");
    }

    public static void The_real_collision_test_only_compares_rectangles_for_types_we_handle()
    {
        using var filter = new InstalledFilter();
        var rules = InstalledFilter.VanillaRules();
        var random = new Random(414);
        int handled = 0;
        for (int type = 1; type < ProjectileID.Count; type++)
        {
            var shot = Shot(type);
            if (rules.For(shot) != HitRule.Rectangles)
                continue;
            handled++;
            for (int i = 0; i < 50; i++)
            {
                Rectangle a = Box(random), b = Box(random);
                Check.Equal(a.Intersects(b), shot.Colliding(a, b), $"type {type}: {a} and {b}");
            }
        }
        // All but the special types and the whips.
        Check.Equal(ProjectileID.Count - 1 - HitRules.SpecialTypes.Union(Whips()).Count(), handled, "types handled");

        static Rectangle Box(Random random) => new(random.Next(80), random.Next(80), random.Next(40), random.Next(40));
        static IEnumerable<int> Whips() => Enumerable.Range(0, ProjectileID.Count).Where(type => ProjectileID.Sets.IsAWhip[type]);
    }

    public static void Everything_the_filter_does_not_understand_is_left_to_the_game()
    {
        var rules = InstalledFilter.VanillaRules();
        using var filter = new InstalledFilter(rules);
        var far = new[] { Npc(0, 500), Npc(1, 600) };
        LeftAlone(Shot(aiStyle: 15), "AI style");
        LeftAlone(Shot(aiStyle: 190), "AI style");
        LeftAlone(Shot(type: 933), "special type");
        LeftAlone(Shot(type: ProjectileID.ThornWhip), "whip");
        LeftAlone(Shot(type: 30000), "unknown type");
        LeftAlone(Shot(type: -1), "unknown type");
        // tModLoader gives a mod's projectile a vanilla type while it runs a vanilla AI.
        LeftAlone(WithMod(Shot(), new FakeModProjectile()), "borrowed type");

        Expect("0 1", Shot(), [Npc(0, 500, type: HitRules.EnlargedNpc), Npc(1, 600, type: 30000), Npc(2, 700)], "NPC types");

        var changing = Shot();
        var volley = new Volley(changing, Npc(0, 5), Npc(1, 500), Npc(2, 5), Npc(3, 500));
        volley.OnHit = npc => changing.type = npc.whoAmI == 0 ? 2 : 1;
        volley.Fire().Expect("0 1 2", "0 2", "type changed by a hit, and back");

        void LeftAlone(Projectile projectile, string what) => Expect("0 1", projectile, far, what);

        static void Expect(string asked, Projectile projectile, NPC[] npcs, string what)
        {
            // Not through Fire: these types may need a running game for their own collision test.
            var volley = new Volley(projectile, npcs);
            HitFilter.Damage(_ =>
            {
                volley.GetHitbox();
                foreach (var npc in npcs)
                    volley.Ask(npc);
            }, projectile);
            volley.Expect(asked, "", what);
        }
    }

    public static void Questions_from_elsewhere_are_passed_on()
    {
        using var filter = new InstalledFilter();
        var (shot, other) = (Shot(), Shot());
        var (near, far, last) = (Npc(3, 5), Npc(5, 500), Npc(8, 600));
        var otherVolley = new Volley(other);

        Check.Equal(null, otherVolley.Ask(far), "outside of Damage");
        var volley = new Volley(shot, near, far, last);
        volley.OnHit = _ =>
        {
            Check.Equal(null, otherVolley.Ask(last), "another projectile during Damage");
            // A mod looking for its next target starts from the first NPC again.
            Check.Equal(null, volley.Ask(Npc(0, 700)), "the same projectile, but not the game's own question");
        };
        volley.Fire().Expect("3 0 5 8", "3", "the rest of this call is left to the game");
        filter.ExpectCounts(asked: 6, skipped: 0, abandoned: 1);
        new Volley(shot, near, far).Fire().Expect("3", "3", "the next call is filtered again");

        HitFilter.Damage(_ => volley.Ask(far), shot);
        Check.Equal(5, volley.Asked.Last(), "a question before the hitbox is known");
    }

    public static void Nested_damage_calls_keep_their_own_state()
    {
        using var filter = new InstalledFilter();
        var shot = Shot();
        NPC[] npcs = [Npc(0, 5), Npc(1, 500), Npc(2, 5), Npc(3, 1000)];
        var other = new Volley(Shot(x: 1000), npcs);
        var again = new Volley(shot, npcs);
        var outer = new Volley(shot, npcs);
        outer.OnHit = npc =>
        {
            if (npc.whoAmI != 0)
                return;
            other.Fire();
            // An explosion: the same projectile hits again, bigger and elsewhere.
            var (position, width) = (shot.position, shot.width);
            (shot.position.X, shot.width) = (490, 30);
            again.Fire();
            (shot.position, shot.width) = (position, width);
        };
        outer.Fire().Expect("0 2", "0 2", "outer");
        other.Expect("3", "3", "another projectile");
        again.Expect("1", "1", "the same projectile");
        filter.ExpectCounts(asked: 12, skipped: 8);
    }

    public static void A_second_hitbox_ends_filtering_for_that_call_only()
    {
        using var filter = new InstalledFilter();
        var shot = Shot();
        NPC[] npcs = [Npc(0, 5), Npc(1, 500), Npc(2, 5), Npc(3, 500)];

        // A mod works out the hitbox itself while it answers the question.
        var asking = new Volley(shot, npcs);
        asking.OnAsked = npc =>
        {
            if (npc.whoAmI == 2)
                asking.GetHitbox();
        };
        asking.Fire().Expect("0 2 3", "0 2", "left to the game from there on");
        filter.ExpectCounts(asked: 4, skipped: 1, abandoned: 1);

        // The same in a nested call of the same projectile: the outer call goes on filtering.
        var inner = new Volley(shot, npcs);
        inner.OnAsked = asking.OnAsked;
        var outer = new Volley(shot, npcs);
        outer.OnHit = npc =>
        {
            if (npc.whoAmI == 0)
                inner.Fire();
        };
        outer.Fire().Expect("0 2", "0 2", "outer");
        inner.Expect("0 2 3", "0 2", "inner");
        filter.ExpectCounts(asked: 12, skipped: 4, abandoned: 2);

        // A mod's hook runs the original twice, the second time with the projectile somewhere else.
        var twice = new Volley(shot, npcs);
        HitFilter.Damage(_ =>
        {
            twice.Damage();
            shot.position.X = 500;
            twice.Damage();
        }, shot);
        twice.Expect("0 2 0 1 2 3", "0 2 1 3", "second pass is not filtered with the old hitbox");
    }

    public static void Switching_in_the_middle_is_safe()
    {
        using var filter = new InstalledFilter();
        var shot = Shot();
        NPC[] npcs = [Npc(0, 5), Npc(1, 500), Npc(2, 5), Npc(3, 500), Npc(4, 5), Npc(5, 500)];

        var offAndOn = new Volley(shot, npcs);
        offAndOn.OnHit = npc => filter.Guard.SetEnabled(HitFilter.Id, npc.whoAmI != 0);
        offAndOn.Fire().Expect("0 1 2 3 4 5", "0 2 4", "off after 0, on again after 2");
        new Volley(shot, npcs).Fire().Expect("0 2 4", "0 2 4", "filtered again");

        // Off while a nested call runs, and on again before the outer one goes on.
        var nested = new Volley(shot, npcs);
        var outer = new Volley(shot, npcs);
        outer.OnHit = npc =>
        {
            if (npc.whoAmI != 0)
                return;
            filter.Guard.SetEnabled(HitFilter.Id, false);
            nested.Fire();
            filter.Guard.SetEnabled(HitFilter.Id, true);
        };
        outer.Fire().Expect("0 1 2 3 4 5", "0 2 4", "outer call: may have missed something");
        nested.Expect("0 1 2 3 4 5", "0 2 4", "nested call while off");

        filter.Guard.SetEnabled(HitFilter.Id, false);
        var turnedOn = new Volley(shot, npcs);
        turnedOn.OnHit = _ => filter.Guard.SetEnabled(HitFilter.Id, true);
        turnedOn.Fire().Expect("0 1 2 3 4 5", "0 2 4", "on in the middle: starts with the next call");
        new Volley(shot, npcs).Fire().Expect("0 2 4", "0 2 4", "next call");
    }

    public static void An_exception_passes_through_and_turns_the_filter_off()
    {
        using var filter = new InstalledFilter();
        var thrown = new InvalidOperationException();
        var inner = new Volley(Shot(), Npc(0, 5)) { OnHit = _ => throw thrown };
        var outer = new Volley(Shot(), Npc(0, 5), Npc(1, 500), Npc(2, 5));
        outer.OnHit = npc =>
        {
            if (npc.whoAmI != 0)
                return;
            Exception caught = null;
            try
            {
                inner.Fire();
            }
            catch (InvalidOperationException e)
            {
                caught = e;
            }
            Check.True(ReferenceEquals(thrown, caught), "the same exception object must arrive");
        };
        outer.Fire().Expect("0 1 2", "0 2", "the outer call goes on without the filter");
        filter.Expect("AutoDisabled (PatchException: InvalidOperationException)");
    }

    public static void Other_threads_are_left_alone()
    {
        using var filter = new InstalledFilter();
        NPC[] npcs = [Npc(0, 5), Npc(1, 500), Npc(2, 5), Npc(3, 500)];
        var elsewhere = new Volley(Shot(), npcs);
        var main = new Volley(Shot(), npcs);
        main.OnHit = _ =>
        {
            var thread = new Thread(() => elsewhere.Fire());
            thread.Start();
            thread.Join();
        };
        main.Fire().Expect("0 2", "0 2", "main thread");
        elsewhere.Expect("0 1 2 3 0 1 2 3", "0 2 0 2", "other thread");
    }

    public static void A_mods_own_test_is_asked_ahead_of_time()
    {
        var own = new OwnTestProjectile { Answer = false };
        using var filter = new InstalledFilter(AskAlways());

        new Volley(WithMod(Shot(), own), Npc(0, 5), Npc(1, 500)).Fire().Expect("", "", "the mod says nothing is touched");
        own.Answer = true;
        new Volley(WithMod(Shot(), own), Npc(0, 5), Npc(1, 500)).Fire().Expect("0 1", "0 1", "the mod says everything is touched");
        own.Answer = null;
        new Volley(WithMod(Shot(), own), Npc(0, 5), Npc(1, 500)).Fire().Expect("0", "0", "the mod leaves it to the game");
    }

    public static void A_mods_test_that_throws_leaves_only_its_type_to_the_game()
    {
        var own = new OwnTestProjectile { Throws = true };
        using var filter = new InstalledFilter(AskAlways());
        var volley = new Volley(WithMod(Shot(), own), Npc(0, 500), Npc(1, 5)) { Answer = _ => false };
        // The game never gets to the test here, so it must not see the exception either.
        volley.Fire().Expect("0 1", "", "everything is asked");
        filter.Expect("Active");
        filter.ExpectCounts(asked: 2, skipped: 0, abandoned: 1);
        Check.Equal("Terraria/OwnTestProjectile (InvalidOperationException)", string.Join(", ", HitFilter.LeftTypes), "for the status");
        Check.True(filter.Log.Contains("left to the game: Terraria/OwnTestProjectile (InvalidOperationException)"), filter.Log);

        own.Throws = false;
        volley.Fire().Expect("0 1 0 1", "", "the same type");
        new Volley(Shot(2), Npc(0, 500), Npc(1, 5)).Fire().Expect("1", "1", "another type");
        filter.Expect("Active");
    }

    public static void Verify_mode_compares_mods_tests_with_the_real_method()
    {
        using var filter = new InstalledFilter(AskAlways());
        filter.Guard.SetVerifying(HitFilter.Id, true);
        var own = new OwnTestProjectile();
        NPC[] npcs = [Npc(0, 5), Npc(1, 500, type: 7)];
        foreach (bool? answer in new bool?[] { null, true, false })
        {
            own.Answer = answer;
            new Volley(WithMod(Shot(), own), npcs).Fire();
        }
        // Apart: one without an answer, two with "no".
        filter.ExpectVerified(skips: 3, rectangles: 6, mismatches: 0);
        filter.Expect("Active");

        // A test that does not give the same answer twice.
        own.Answer = true;
        var volley = new Volley(WithMod(Shot(), own), npcs[1]) { OnAsked = _ => own.Answer = false };
        volley.Fire().Expect("1", "", "the game goes on as always");
        filter.Expect("AutoDisabled (CheckFailed: projectile 1 (OwnTestProjectile), NPC 7 (vanilla): the game says they do not touch)");
        Check.Equal(false, HitFilter.Verifying, "verify mode is over");
    }

    static HitRules AskAlways()
    {
        var classes = new Type[ProjectileID.Count];
        classes[1] = typeof(OwnTestProjectile);
        return new HitRules(Enumerable.Repeat(HitRule.AskMods, ProjectileID.Count).ToArray(), classes, new bool[NPCID.Count]);
    }

    public static void Verify_mode_skips_nothing_and_counts()
    {
        using var filter = new InstalledFilter();
        filter.Guard.SetVerifying(HitFilter.Id, true);
        NPC[] npcs = [Npc(0, 5), Npc(1, 500), Npc(2, 5), Npc(3, 500)];
        new Volley(Shot(), npcs) { Answer = npc => npc.whoAmI == 3 ? false : null }.Fire().Expect("0 1 2 3", "0 2", "everything is asked");
        filter.ExpectCounts(asked: 4, skipped: 0);
        filter.ExpectVerified(skips: 2, rectangles: 3, mismatches: 0);
        filter.Expect("Active");

        // Mods may test other rectangles while they are asked or after a hit. Those are not the game's.
        var shot = Shot();
        var busy = new Volley(shot, npcs) { OnAsked = _ => shot.Colliding(default, default), OnHit = _ => shot.Colliding(default, default) };
        busy.Fire().Expect("0 1 2 3", "0 2", "with other tests in between");
        filter.Expect("Active");

        filter.Guard.SetVerifying(HitFilter.Id, false);
        new Volley(Shot(), npcs).Fire().Expect("0 2", "0 2", "filters again");
    }

    public static void Verify_mode_finds_a_test_we_did_not_know_about()
    {
        // As if the rules had missed that this class has its own test.
        var classes = new Type[ProjectileID.Count];
        classes[1] = typeof(OwnTestProjectile);
        using var filter = new InstalledFilter(new HitRules(
            Enumerable.Repeat(HitRule.Rectangles, ProjectileID.Count).ToArray(), classes, new bool[NPCID.Count]));
        filter.Guard.SetVerifying(HitFilter.Id, true);
        var shot = WithMod(Shot(), new OwnTestProjectile { Answer = true });
        new Volley(shot, Npc(0, 500, type: 7), Npc(1, 500)).Fire().Expect("0 1", "0 1", "the game goes on as always");
        filter.Expect("AutoDisabled (CheckFailed: projectile 1 (OwnTestProjectile), NPC 7 (vanilla): they touch)");
        filter.ExpectVerified(skips: 1, rectangles: 0, mismatches: 1);
    }

    public static void Verify_mode_finds_other_rectangles()
    {
        var player = Main.player[0];
        Main.player[0] = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
        Main.player[0].width = 20;
        try
        {
            using var filter = new InstalledFilter();
            filter.Guard.SetVerifying(HitFilter.Id, true);
            var shot = Shot();
            var volley = new Volley(shot);
            var npc = Npc(0, 500, type: 7);

            // On the same side: no test follows for the NPC, the next one is for the player.
            HitFilter.Damage(_ =>
            {
                var hitbox = volley.GetHitbox();
                volley.Ask(npc);
                shot.Colliding(hitbox, Main.LocalPlayer.getRect());
            }, shot);
            filter.Expect("Active");

            // The answer is no: whatever is tested later is not about the NPC either.
            volley.Answer = _ => false;
            HitFilter.Damage(_ =>
            {
                volley.GetHitbox();
                volley.Ask(npc);
                shot.Colliding(default, default);
            }, shot);
            filter.Expect("Active");

            volley.Answer = _ => null;
            HitFilter.Damage(_ =>
            {
                var hitbox = volley.GetHitbox();
                volley.Ask(npc);
                shot.Colliding(hitbox, new Rectangle(499, 0, 10, 10));
            }, shot);
            var status = filter.Guard.GetStatus(HitFilter.Id).Value;
            Check.Equal((PatchState.AutoDisabled, PatchReason.CheckFailed), (status.State, status.Reason), "status");
            Check.True(status.Detail.StartsWith("projectile 1 (vanilla), NPC 7 (vanilla): the game compares"), status.Detail);
            filter.ExpectVerified(skips: 3, rectangles: 0, mismatches: 1);
        }
        finally
        {
            Main.player[0] = player;
        }
    }

    public static void The_question_does_not_allocate()
    {
        using var filter = new InstalledFilter();
        var shot = Shot();
        NPC[] npcs = [Npc(0, 500), Npc(1, 5), Npc(2, 600)];
        Func<Projectile, Rectangle> hitbox = _ => new(0, 0, 10, 10);
        Action<Projectile> damage = self =>
        {
            HitFilter.GetHitbox(hitbox, self);
            foreach (var npc in npcs)
                HitFilter.CanHitNpc(self, npc);
        };
        Loop(1000);
        long least = long.MaxValue;
        for (int round = 0; round < 5; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            Loop(10000);
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        Check.Equal(0L, least, "allocated bytes");
        filter.ExpectCounts(asked: 153000, skipped: 102000);

        void Loop(int count)
        {
            for (int i = 0; i < count; i++)
                HitFilter.Damage(damage, shot);
        }
    }

    // ---- The rules ----

    public static void Decisions_about_projectile_types()
    {
        Check.Equal(HitRule.Rectangles, HitRules.Decide(1, []), "plain");
        Check.Equal(HitRule.Leave, HitRules.Decide(85, []), "special type");
        Check.Equal(HitRule.AskMods, HitRules.Decide(1, [true]), "a test that only reads");
        Check.Equal(HitRule.AskMods, HitRules.Decide(1, [true, true]), "two of them");
        Check.Equal(HitRule.Leave, HitRules.Decide(1, [true, false]), "one of two does something");
        Check.Equal(HitRule.Leave, HitRules.Decide(85, [true]), "special type with a mod's test");
    }

    public static void Global_hooks_that_do_something_are_found()
    {
        Check.Equal("", Found([new QuietGlobalProjectile(), new TestingGlobalProjectile()], [], [new QuietPlayer()]), "harmless");
        Check.Equal("BusyGlobalProjectile", Found([new QuietGlobalProjectile(), new BusyGlobalProjectile()], [], []), "GlobalProjectile.CanHitNPC");
        Check.Equal("BusyGlobalNpc", Found([], [new BusyGlobalNpc()], []), "GlobalNPC.CanBeHitByProjectile");
        Check.Equal("BusyPlayer", Found([], [], [new BusyPlayer()]), "ModPlayer.CanHitNPC");
        Check.Equal("BusyWithProjectilePlayer", Found([], [], [new BusyWithProjectilePlayer()]), "ModPlayer.CanHitNPCWithProj");

        static string Found(GlobalProjectile[] projectiles, GlobalNPC[] npcs, ModPlayer[] players) =>
            string.Join(" ", HitRules.FindSharedWork(NewCheck(), projectiles, npcs, players).Select(found => found.Class.Name));
    }

    public static void Reviewed_questions_and_tests_count_while_they_are_what_was_read()
    {
        GlobalNPC[] npcs = [new BusyGlobalNpc()];
        GlobalProjectile[] projectiles = [new BusyTestingGlobalProjectile()];
        var (question, test) = (typeof(BusyGlobalNpc).GetMethod("CanBeHitByProjectile"), typeof(BusyTestingGlobalProjectile).GetMethod("Colliding"));
        Check.Equal(0, HitRules.FindSharedWork(NewCheck(Review.Of(question)), [], npcs, []).Length, "a question that was read");

        var old = new ReviewedMethod("GuardTests", question.DeclaringType.FullName, question.Name, "fingerprint of the old version");
        var updated = HitRules.FindSharedWork(NewCheck(old), [], npcs, []);
        Check.Equal((PatchReason.UncheckedModVersion, "GuardTests"), HitRules.Blame(updated), "a question that was changed");
        // A new review would not be enough here.
        var mixed = HitRules.FindSharedWork(NewCheck(old), [new BusyGlobalProjectile()], npcs, []);
        Check.Equal((PatchReason.ForeignSideEffect, "GuardTests.BusyGlobalProjectile"), HitRules.Blame(mixed), "and one that nobody knows");

        using var loaded = new LoadedContent([], [], Enumerable.Repeat(projectiles, ProjectileID.Count).ToArray());
        Check.Equal(HitRule.AskMods, Rule(Review.Of(test)), "a test that was read");
        Check.Equal(HitRule.Leave, Rule(new ReviewedMethod("GuardTests", test.DeclaringType.FullName, test.Name, "fingerprint of the old version")), "a test that was changed");

        HitRule Rule(ReviewedMethod reviewed) => HitRules.Build(NewCheck(reviewed), projectiles, 0, [], []).For(Shot());
    }

    public static void The_status_names_the_mod_whose_question_was_changed()
    {
        // InnoVault with some other code under the name that was reviewed.
        var hurtbox = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("InnoVault"), AssemblyBuilderAccess.RunAndCollect)
            .DefineDynamicModule("InnoVault").DefineType("InnoVault.Combat.NPCHurtbox", TypeAttributes.Public, typeof(GlobalNPC));
        var asked = hurtbox.DefineField("Asked", typeof(int), FieldAttributes.Public | FieldAttributes.Static);
        var answer = typeof(GlobalNPC).GetMethod("CanBeHitByProjectile");
        var il = hurtbox.DefineMethod(answer.Name, MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig,
            answer.ReturnType, [typeof(NPC), typeof(Projectile)]).GetILGenerator();
        il.DeclareLocal(answer.ReturnType);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Stsfld, asked);
        il.Emit(OpCodes.Ldloc_0);
        il.Emit(OpCodes.Ret);
        var global = (GlobalNPC)Activator.CreateInstance(hurtbox.CreateType());

        using var loaded = new LoadedContent([], [], Enumerable.Repeat(Array.Empty<GlobalProjectile>(), ProjectileID.Count).ToArray(), new LoadedMod(global));
        using var filter = new InstalledFilter(build: true);
        filter.Expect("Removed (UncheckedModVersion: InnoVault)");
        Check.True(filter.Log.Contains("InnoVault.Combat.NPCHurtbox.CanBeHitByProjectile now "), filter.Log);
    }

    sealed class LoadedMod : Mod
    {
        public LoadedMod(ILoadable content)
        {
            typeof(Mod).GetProperty(nameof(Code)).SetValue(this, content.GetType().Assembly);
            var cache = typeof(Mod).GetFields(Hidden | BindingFlags.Instance).Single(field => field.FieldType.Name == "ContentCache").GetValue(this);
            cache.GetType().GetMethod("Add", Hidden | BindingFlags.Instance | BindingFlags.Public).Invoke(cache, [content]);
        }
    }

    public static void Rules_follow_what_the_loaded_classes_override()
    {
        ModProjectile[] projectiles = [new FakeModProjectile(), new OwnTestProjectile(), new BusyTestProjectile(), new CarefulProjectile(), new BusyProjectile()];
        ModNPC[] npcs = [new FakeModNpc(), new CarefulNpc(), new BusyNpc()];
        var (quiet, testing, busy) = (new QuietGlobalProjectile(), new TestingGlobalProjectile(), new BusyTestingGlobalProjectile());
        int firstProjectile = ProjectileID.Count, firstNpc = NPCID.Count;
        var globalsForType = Enumerable.Range(0, firstProjectile + projectiles.Length).Select(_ => new GlobalProjectile[] { quiet }).ToArray();
        globalsForType[5] = globalsForType[85] = [quiet, testing];
        globalsForType[6] = [busy, testing];

        using var loaded = new LoadedContent(projectiles, npcs, globalsForType);
        var questions = new List<(Type Class, ModWork Work)>();
        var tests = new List<(Type Class, ModWork Work)>();
        var rules = HitRules.Build(NewCheck(), [quiet, testing, busy], firstNpc, questions, tests);

        Check.Equal(HitRule.Rectangles, rules.For(Shot(1)), "vanilla");
        Check.Equal(HitRule.AskMods, rules.For(Shot(5)), "vanilla with a global test");
        Check.Equal(HitRule.Leave, rules.For(Shot(6)), "vanilla with a global test that does something");
        Check.Equal(HitRule.Leave, rules.For(Shot(85)), "vanilla special type");
        HitRule[] expected = [HitRule.Rectangles, HitRule.AskMods, HitRule.Leave, HitRule.Rectangles, HitRule.Leave];
        for (int i = 0; i < projectiles.Length; i++)
        {
            string name = projectiles[i].GetType().Name;
            Check.Equal(expected[i], rules.For(WithMod(Shot(firstProjectile + i), projectiles[i])), name);
            Check.Equal(HitRule.Leave, rules.For(Shot(firstProjectile + i)), name + "'s type without its class");
            Check.Equal(HitRule.Leave, rules.For(WithMod(Shot(1), projectiles[i])), name + " with a vanilla type");
        }
        Check.Equal(2, rules.Count(HitRule.AskMods), "types that ask mods");
        Check.Equal(HitRules.SpecialTypes.Length + 3, rules.Count(HitRule.Leave), "types left to the game");

        var left = Enumerable.Range(0, NPCLoader.NPCCount).Where(type => rules.Leaves(Npc(0, 0, type: type))).ToArray();
        Check.Equal($"{HitRules.EnlargedNpc} {firstNpc} {firstNpc + 2}", string.Join(" ", left), "NPC types left alone");
        Check.Equal("BusyProjectile BusyNpc", string.Join(" ", questions.Select(found => found.Class.Name)), "questions for the log");
        Check.Equal("BusyTestingGlobalProjectile BusyTestProjectile", string.Join(" ", tests.Select(found => found.Class.Name)), "tests for the log");
    }

    public static void Rules_are_built_before_the_filter_starts()
    {
        using (var broken = new InstalledFilter(build: true))
        {
            broken.Expect("Removed (CheckFailed: Exception)"); // tModLoader has not finished loading here
            // The hooks can still be on the stack of a running call, and there are no rules to ask.
            new Volley(Shot(), Npc(0, 5), Npc(1, 500)).Fire().Expect("0 1", "0", "without rules");
        }

        var globalsForType = Enumerable.Repeat(Array.Empty<GlobalProjectile>(), ProjectileID.Count + 3).ToArray();
        ModProjectile[] projectiles = [new FakeModProjectile(), new BusyProjectile(), new BusyTestProjectile()];
        using var loaded = new LoadedContent(projectiles, [new BusyNpc()], globalsForType);
        using var filter = new InstalledFilter(build: true);
        filter.Expect("Active");
        Check.True(filter.Log.Contains("questions that do more than answer: 2. GuardTests.BusyProjectile: ") && filter.Log.Contains("GuardTests.BusyNpc: ")
            && filter.Log.Contains("tests that do more than answer: 1. GuardTests 1"), filter.Log);

        NPC[] npcs = [Npc(0, 5), Npc(1, 500), Npc(2, 500, type: NPCID.Count)];
        new Volley(Shot(), npcs).Fire().Expect("0 2", "0", "vanilla projectile");
        new Volley(WithMod(Shot(ProjectileID.Count), projectiles[0]), npcs).Fire().Expect("0 2", "0", "a mod's projectile");
        new Volley(WithMod(Shot(ProjectileID.Count + 1), projectiles[1]), npcs).Fire().Expect("0 1 2", "0", "a mod's projectile that does something");
    }

    /// <summary>Puts a few classes where tModLoader keeps the loaded ones.</summary>
    internal sealed class LoadedContent : IDisposable
    {
        readonly Action _restore;

        public LoadedContent(ModProjectile[] projectiles, ModNPC[] npcs, GlobalProjectile[][] globalsForType, params Mod[] mods)
        {
            _restore = Add("projectiles", typeof(ProjectileLoader), projectiles)
                + Replace(typeof(ProjectileLoader), "<ProjectileCount>k__BackingField", ProjectileID.Count + projectiles.Length)
                + Add("npcs", typeof(NPCLoader), npcs)
                + Replace(typeof(NPCLoader), "<NPCCount>k__BackingField", NPCID.Count + npcs.Length)
                + Replace(typeof(ModLoader), "<Mods>k__BackingField", mods)
                + Replace(typeof(GlobalTypeLookups<GlobalProjectile>), "_globalsForType", globalsForType)
                + Replace(typeof(ProjectileID.Sets), nameof(ProjectileID.Sets.IsAWhip), new bool[ProjectileID.Count + projectiles.Length]);
        }

        public void Dispose() => _restore();

        static Action Add<T>(string list, Type owner, T[] items)
        {
            var loaded = (IList<T>)owner.GetField(list, Hidden).GetValue(null);
            Check.Equal(0, loaded.Count, "nothing else is loaded");
            Array.ForEach(items, loaded.Add);
            return loaded.Clear;
        }

        static Action Replace(Type owner, string name, object value)
        {
            var field = owner.GetField(name, Hidden | BindingFlags.Public);
            object before = field.GetValue(null);
            field.SetValue(null, value);
            return () => field.SetValue(null, before);
        }
    }

    static ReadOnlyCheck NewCheck(params ReviewedMethod[] reviewed) =>
        new(typeof(Terraria.Utilities.UnifiedRandom), typeof(HitFilterTests).Assembly.GetTypes(), reviewed);

    internal static Projectile Shot(int type = 1, float x = 0, int width = 10, int aiStyle = 1) =>
        // A trap has no owner. Otherwise its player is asked as well.
        new() { type = type, aiStyle = aiStyle, position = new Vector2(x, 0), width = width, height = 10, trap = true };

    internal static NPC Npc(int index, float x, int width = 10, int type = 1) =>
        new() { whoAmI = index, active = true, type = type, position = new Vector2(x, 0), width = width, height = 10 };

    internal static Projectile WithMod(Projectile projectile, ModProjectile mod)
    {
        typeof(Projectile).GetProperty(nameof(Projectile.ModProjectile)).SetValue(projectile, mod);
        return projectile;
    }
}
