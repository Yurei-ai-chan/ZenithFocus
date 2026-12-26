using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using ZenithFocus.Adapters.V144;
using ZenithFocus.Guard;
using Terraria;
using Terraria.ModLoader;

namespace GuardTests;

/// <summary>The reviews against the mods installed on this machine. A failure here usually means that a mod was updated.</summary>
static class InstalledModTests
{
    public static void Every_installed_mod_is_the_one_that_was_reviewed()
    {
        var changed = new List<string>();
        foreach (var mod in Review.All().GroupBy(reviewed => reviewed.Assembly))
        {
            if (InstalledMods.Find(mod.Key) is not { } installed)
            {
                Console.WriteLine($"      SKIPPED {mod.Key}: not installed");
                continue;
            }
            changed.AddRange(mod.Where(reviewed => !reviewed.Is(Review.Find(reviewed)))
                .Select(reviewed => $"{mod.Key} {installed.Version} {reviewed.Type}.{reviewed.Name}"));
        }
        Check.Equal("", string.Join(", ", changed), "changed since the review, see Review.cs");
    }

    /// <summary>The same methods the game would hook with. The edits run here, the hooks are never called.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void The_real_hooks_and_edits_are_recognised()
    {
        foreach (var (target, name) in new[] { ("Damage", "PreventVanillaWhipTagCrits"), ("Damage", "VanillaBossResistChanges"), ("Colliding", "OnProjectileColliding"), ("getRect", "FixHurtbox") })
        {
            var reviewed = Review.All().First(reviewed => reviewed.Name == name);
            if (Review.Find(reviewed) is not { } method)
            {
                Console.WriteLine($"      SKIPPED {name}: {reviewed.Assembly} is not installed");
                continue;
            }
            using var filter = new InstalledFilter(jump: true);
            using IDisposable change = target == "Damage"
                ? new ILHook(typeof(Projectile).GetMethod(target), method.CreateDelegate<ILContext.Manipulator>(Owner()))
                : new Hook((target == "getRect" ? typeof(NPC) : typeof(Projectile)).GetMethod(target), method, Owner());
            filter.Expect("Active");
            filter.ExpectJump("Active");
            Check.True(filter.Guard.RecheckHooks(), name + " still fine");

            object Owner() => method.IsStatic ? null : RuntimeHelpers.GetUninitializedObject(method.DeclaringType);
        }
    }

    /// <summary>
    /// The jump leaves out turns of the loop. So Calamity's edits may add nothing before the question, and with them it still
    /// has to do the same as the game, no matter who came first.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void The_jump_goes_together_with_the_real_edits_of_Calamity()
    {
        const int Scenes = 60;
        var edits = new[] { "PreventVanillaWhipTagCrits", "VanillaBossResistChanges" }
            .Select(name => Review.Find(Review.All().First(reviewed => reviewed.Name == name))).ToArray();
        if (edits.Contains(null))
        {
            Console.WriteLine("      SKIPPED: CalamityMod is not installed");
            return;
        }
        var damage = typeof(Projectile).GetMethod("Damage");
        var look = RealTargetTests.FakeEdit("CalamityMod", "CalamityMod.ILEditing.ILChanges", edits[1].Name, CalamityStandIns.Look);
        string original = LoopHead();
        Check.True(original.Split('\n').Length > 50, "from the start of the loop to the question: " + original);

        using var game = new RealHits();
        foreach (var order in new[] { edits, [edits[1], edits[0]] })
        {
            // Without us, before us, one on each side, after us.
            Outcome[] untouched = null;
            string code = null;
            for (int before = 2; before >= 0; before--)
            {
                var early = order.Take(before).Select(Apply).ToList();
                if (untouched == null)
                {
                    Check.Equal(original, LoopHead(), "nothing new before the question");
                    untouched = Play();
                }
                using (var filter = new InstalledFilter(RealHits.Rules(), read: [.. edits, look.Method], jump: true))
                {
                    early.AddRange(order.Skip(before).Select(Apply));
                    filter.Expect("Active");
                    filter.ExpectJump("Active");
                    var jumping = Play();
                    for (int scene = 0; scene < Scenes; scene++)
                        untouched[scene].ExpectSame(jumping[scene], $"{order[0].Name} first, {before} before us, scene {scene}");
                    Check.True((long)HitJump.Counts[0] > Scenes, "jumps");
                    code ??= Code();
                    Check.True(code == Code(), "the order changes the code");
                }
                early.ForEach(edit => edit.Dispose());
            }
        }

        Outcome[] Play() => Enumerable.Range(0, Scenes).Select(scene => game.Play(scene)).ToArray();

        ILHook Apply(MethodInfo edit) => new(damage, edit.CreateDelegate<ILContext.Manipulator>());

        string LoopHead()
        {
            string head = null;
            using (new ILHook(damage, il =>
            {
                var question = il.Instrs.Single(i => i.MatchCall(typeof(CombinedHooks), "CanHitNPCWithProj"));
                Check.True(question.Previous.Previous.MatchLdloc(out int index), "the loop's index");
                var start = il.Instrs.First(i => i.MatchStloc(index));
                head = string.Join("\n", il.Instrs.SkipWhile(i => i != start).TakeWhile(i => i != question)
                    .Select(i => $"{i.OpCode} {(i.Operand is ILLabel ? "label" : i.Operand)}"));
            }))
                return head;
        }

        string Code()
        {
            using (new ILHook(damage, look))
                return CalamityStandIns.Seen;
        }
    }

    /// <summary>The filter does not ask the real test while its target is below 0. By then it must have nothing to say.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void The_test_of_CalamityEntropy_has_no_opinion_without_a_target()
    {
        if (InstalledMods.Find(OptInTest.Test.Assembly) is not { } mod)
        {
            Console.WriteLine("      SKIPPED: CalamityEntropy is not installed");
            return;
        }
        using var filter = new InstalledFilter();
        Check.True(OptInTest.Create(_ => mod.Code) != null && HitFilter._state.HasOptedOut != null, "recognised");
        var test = (GlobalProjectile)RuntimeHelpers.GetUninitializedObject(mod.Code.GetType(OptInTest.Test.Type));
        var target = test.GetType().GetField("hittingTarget");
        var random = new Random(1);
        foreach (int number in new[] { int.MinValue, -2, -1, 0, 199 })
        {
            target.SetValue(test, number);
            Check.Equal(number < 0, HitFilter._state.HasOptedOut(test), "no opinion with " + number);
            for (int i = 0; number < 0 && i < 1000; i++)
                Check.Equal(null, test.Colliding(Main.projectile[0], Box(), Box()), "the real answer with " + number);
        }

        Rectangle Box() => new(random.Next(-50, 50), random.Next(-50, 50), random.Next(100), random.Next(100));
    }

    /// <summary>InnoVault asks handlers that any mod can register. The check goes through those of every loaded mod.</summary>
    public static void The_questions_that_lead_to_reviewed_methods_only_read()
    {
        string[] mods = ["InnoVault", "CalamityOverhaul"];
        if (mods.Any(mod => InstalledMods.Find(mod) == null))
        {
            Console.WriteLine("      SKIPPED: InnoVault or CalamityOverhaul is not installed");
            return;
        }
        var types = mods.SelectMany(mod => Types(InstalledMods.Find(mod).Code)).ToArray();
        foreach (var (type, name) in new[] { ("NPCRebuildLoader", "CanBeHitByProjectile"), ("NPCHurtbox", "CanBeHitByProjectile"), ("OniMeiActionContext", "CanHitNPC") })
        {
            var owner = types.Single(found => found.Name == type);
            var question = owner.GetMethod(name);
            Check.True(Work(HitRules.Reviewed) == null, $"{type} with the reviews");
            Check.True(Work([]) is { ChangedMod: null }, $"{type} would not need a review");

            ModWork Work(ReviewedMethod[] reviewed) => new ReadOnlyCheck(typeof(Terraria.Utilities.UnifiedRandom), types, reviewed).FindWork(question, owner);
        }
    }

    static IEnumerable<Type> Types(Assembly mod)
    {
        try
        {
            return mod.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            return e.Types.Where(type => type != null);
        }
    }
}
