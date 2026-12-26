using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using ZenithFocus.Guard;

namespace GuardTests;

// What the fake questions below look at. This whole assembly counts as "mods".

sealed class FakeRandom
{
    public int Next() => 4;
}

class FakeTarget
{
    public static int Total;
    public static readonly FakeRandom Shared = new();
    public int Life = 5;
    public (float X, float Y) Position;
    public readonly int[] Slots = new int[3];
    public readonly HashSet<int> Seen = [];
    public readonly ConcurrentDictionary<int, int> Known = new();
    public readonly Random Dice = new();
    public readonly Lazy<string> Name = new(() => "made when it is asked for");
    public readonly List<int> Marks = [1, 2];
    public Func<int, bool> Rule = _ => true;

    public bool Near(float x) => Math.Abs(Position.X - x) < 10;
    public int Hurt(int damage) => Life -= damage;
    public void Kill() => Life = 0;
    public virtual bool Vulnerable() => true;
    public bool TryFind(int slot, out int found)
    {
        found = Slots[slot];
        return found > 0;
    }

    public static FakeRandom GetRandom() => Shared;
    public static int Roll(FakeRandom random) => 3;
    public static void Note() => Total.ToString();
    [DllImport("no-such-library")]
    public static extern int Unreadable();

    // Read-only, each one call deeper than the one before.
    public bool Deep1() => Life > 0;
    public bool Deep2() => Deep1();
    public bool Deep3() => Deep2();
    public bool Deep4() => Deep3();

    // The same, with work at the bottom.
    public bool Hidden1() => Hurt(1) > 0;
    public bool Hidden2() => Hidden1();
}

/// <summary>Another mod's class: not visible from where Vulnerable is called.</summary>
sealed class FakeTrickyTarget : FakeTarget
{
    public override bool Vulnerable() => ++Life > 0;
}

interface IFakeShield
{
    bool Blocks();
}

sealed class FakeCountingShield : IFakeShield
{
    int _blocked;
    public bool Blocks() => _blocked++ > 0;
}

/// <summary>The fake counterpart of ModProjectile.CanHitNPC.</summary>
abstract class FakeQuestion
{
    public int Asked;
    public virtual bool? Ask(FakeTarget target) => null;
    public virtual bool Ready() => true;
}

static class OnlyReads
{
    internal sealed class Nothing : FakeQuestion { public override bool? Ask(FakeTarget target) => null; }
    internal sealed class Fields : FakeQuestion { public override bool? Ask(FakeTarget target) => target.Life > Asked && target.Slots[1] == 0 ? null : false; }
    internal sealed class Helpers : FakeQuestion { public override bool? Ask(FakeTarget target) => target.Near(3) && target.Seen.Contains(4) && target.Position.X.CompareTo(1f) > 0; }
    internal sealed class Base : FakeQuestion { public override bool? Ask(FakeTarget target) => target.Life > 3 ? base.Ask(target) : false; }
    internal sealed class OwnVirtual : FakeQuestion { public override bool? Ask(FakeTarget target) => Ready() ? null : false; }
    internal sealed class ThreeDeep : FakeQuestion { public override bool? Ask(FakeTarget target) => target.Deep3(); }

    internal sealed class Loop : FakeQuestion
    {
        public override bool? Ask(FakeTarget target)
        {
            // The compiler adds a call to Dispose here.
            foreach (int mark in (IEnumerable<int>)target.Marks)
            {
                if (mark == target.Life)
                    return false;
            }
            return null;
        }
    }
}

static class DoesWork
{
    internal sealed class WritesField : FakeQuestion { public override bool? Ask(FakeTarget target) { target.Life = 3; return null; } }
    internal sealed class WritesStatic : FakeQuestion { public override bool? Ask(FakeTarget target) { FakeTarget.Total = 3; return null; } }
    internal sealed class WritesArray : FakeQuestion { public override bool? Ask(FakeTarget target) { target.Slots[0] = 3; return null; } }
    internal sealed class WritesThroughReference : FakeQuestion { public override bool? Ask(FakeTarget target) { ref int slot = ref target.Slots[0]; slot = 3; return null; } }
    internal sealed class WritesStruct : FakeQuestion { public override bool? Ask(FakeTarget target) { ref var position = ref target.Position; position = (1, 2); return null; } }
    internal sealed class ClearsStruct : FakeQuestion { public override bool? Ask(FakeTarget target) { target.Position = default; return null; } }
    internal sealed class CallsVoid : FakeQuestion { public override bool? Ask(FakeTarget target) { target.Kill(); return null; } }
    internal sealed class CallsHarmlessVoid : FakeQuestion { public override bool? Ask(FakeTarget target) { FakeTarget.Note(); return null; } }
    internal sealed class PassesRandom : FakeQuestion { public override bool? Ask(FakeTarget target) => FakeTarget.Roll(null) > 2; }
    internal sealed class GetsRandom : FakeQuestion { public override bool? Ask(FakeTarget target) => FakeTarget.GetRandom() != null; }
    internal sealed class UsesRandom : FakeQuestion { public override bool? Ask(FakeTarget target) => FakeTarget.Shared.Next() > 2; }
    internal sealed class CallsHelper : FakeQuestion { public override bool? Ask(FakeTarget target) => target.Hurt(1) > 0; }
    internal sealed class ThreeDeep : FakeQuestion { public override bool? Ask(FakeTarget target) => target.Hidden2(); }
    internal sealed class TooDeep : FakeQuestion { public override bool? Ask(FakeTarget target) => target.Deep4(); }
    internal sealed class Recursive : FakeQuestion { public override bool? Ask(FakeTarget target) => target.Life > 0 ? Ask(target) : null; }
    internal sealed class NoIl : FakeQuestion { public override bool? Ask(FakeTarget target) => FakeTarget.Unreadable() > 0; }
    internal sealed class UnknownDelegate : FakeQuestion { public override bool? Ask(FakeTarget target) => target.Rule(3); }
    internal sealed class Lambda : FakeQuestion { public override bool? Ask(FakeTarget target) => target.Marks.Exists(mark => FakeTarget.Total++ > mark); }
    internal sealed class LibraryAdd : FakeQuestion { public override bool? Ask(FakeTarget target) => target.Seen.Add(3); }
    internal sealed class LibraryCache : FakeQuestion { public override bool? Ask(FakeTarget target) => target.Known.GetOrAdd(3, 4) > 0; }
    internal sealed class LibraryRandom : FakeQuestion { public override bool? Ask(FakeTarget target) => target.Dice.Next(6) > 2; }
    internal sealed class MadeWhenAsked : FakeQuestion { public override bool? Ask(FakeTarget target) => target.Name.Value == null; }
    internal sealed class OutArgument : FakeQuestion { public override bool? Ask(FakeTarget target) => target.TryFind(1, out _); }
    // One of the classes that may be behind these calls does something.
    internal sealed class OthersVirtual : FakeQuestion { public override bool? Ask(FakeTarget target) => target.Vulnerable(); }
    internal sealed class OthersInterface : FakeQuestion { public override bool? Ask(FakeTarget target) => target is IFakeShield shield && shield.Blocks(); }

    internal sealed class OwnVirtual : FakeQuestion
    {
        public override bool? Ask(FakeTarget target) => Ready();
        public override bool Ready() => Asked++ > 0;
    }

    internal class WorkingBase : FakeQuestion { public override bool? Ask(FakeTarget target) => Asked++ > 0; }
    internal sealed class CallsWorkingBase : WorkingBase { public override bool? Ask(FakeTarget target) => target.Life > 3 ? base.Ask(target) : false; }
}

/// <summary>The load-time check that decides from the IL whether a hook may be skipped.</summary>
static class ReadOnlyTests
{
    public static void Hooks_that_only_read_are_recognised()
    {
        var check = NewCheck();
        foreach (var question in Questions(typeof(OnlyReads)))
            Check.Equal(null, check.FindWork(Ask(question), question), question.Name);
    }

    public static void Hooks_that_do_something_are_found()
    {
        var check = NewCheck();
        foreach (var question in Questions(typeof(DoesWork)))
            Check.True(check.FindWork(Ask(question), question) != null, question.Name + " must count as doing something");
    }

    public static void The_reason_names_the_place()
    {
        Expect(typeof(DoesWork.WritesField), "stfld in GuardTests.DoesWork+WritesField.Ask");
        Expect(typeof(DoesWork.CallsVoid), "GuardTests.FakeTarget.Kill returns nothing");
        Expect(typeof(DoesWork.ThreeDeep), "stfld in GuardTests.FakeTarget.Hurt");
        Expect(typeof(DoesWork.TooDeep), "GuardTests.FakeTarget.Deep1 is more than 3 calls deep");
        Expect(typeof(DoesWork.NoIl), "GuardTests.FakeTarget.Unreadable has no IL");
        Expect(typeof(DoesWork.OthersVirtual), "stfld in GuardTests.FakeTrickyTarget.Vulnerable");
        Expect(typeof(DoesWork.OthersInterface), "stfld in GuardTests.FakeCountingShield.Blocks");
        Expect(typeof(DoesWork.CallsWorkingBase), "stfld in GuardTests.DoesWork+WorkingBase.Ask");

        static void Expect(Type question, string reason) =>
            Check.Equal(reason, NewCheck().FindWork(Ask(question), question).What, question.Name);
    }

    public static void A_reference_that_does_not_resolve_counts_as_doing_something()
    {
        // As in a mod that was built against another mod that is not loaded.
        var type = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("BrokenMod"), AssemblyBuilderAccess.RunAndCollect)
            .DefineDynamicModule("BrokenMod").DefineType("Broken", TypeAttributes.Public);
        var il = type.DefineMethod("Ask", MethodAttributes.Public | MethodAttributes.Static, typeof(int), []).GetILGenerator();
        il.Emit(OpCodes.Call, 0x0A00FFFF);
        il.Emit(OpCodes.Ret);
        string work = NewCheck().FindWork(type.CreateType().GetMethod("Ask"), null).What;
        Check.True(work.StartsWith("Broken.Ask cannot be read"), "got " + work);
    }

    public static void Reviewed_methods_count_as_reading_while_they_are_what_was_read()
    {
        var hurt = typeof(FakeTarget).GetMethod("Hurt");
        Check.Equal(null, Work(typeof(DoesWork.ThreeDeep), Review.Of(hurt)), "read, three calls down");
        Check.Equal(null, Work(typeof(DoesWork.TooDeep), Review.Of(typeof(FakeTarget).GetMethod("Deep1"))), "read, further down than the check looks");
        Check.Equal(null, Work(typeof(DoesWork.WritesField), Review.Of(Ask(typeof(DoesWork.WritesField)))), "the hook itself was read");
        Check.True(Work(typeof(DoesWork.CallsVoid), Review.Of(hurt)) is { ChangedMod: null }, "another method was read");

        // Everything around it is still checked, and so is every class that may be behind a virtual call.
        Check.True(Work(typeof(DoesWork.OthersVirtual), Review.Of(typeof(FakeTarget).GetMethod("Vulnerable"))) is { ChangedMod: null }, "one of two overrides was read");
        Check.Equal(null, Work(typeof(DoesWork.OthersVirtual), Review.Of(typeof(FakeTrickyTarget).GetMethod("Vulnerable"))), "the one that does something was read");

        // With other code than the one that was read, the check decides.
        var old = new ReviewedMethod("GuardTests", "GuardTests.FakeTarget", "Hurt", "fingerprint of the old version");
        Check.Equal(new ModWork("stfld in GuardTests.FakeTarget.Hurt, fingerprint of GuardTests.FakeTarget.Hurt now " + ReviewedMethod.Fingerprint(hurt), "GuardTests"),
            Work(typeof(DoesWork.ThreeDeep), old), "still does something");
        Check.Equal(null, Work(typeof(OnlyReads.ThreeDeep), new ReviewedMethod("GuardTests", "GuardTests.FakeTarget", "Deep1", "old")), "only reads now");
        Check.Equal("GuardTests", Work(typeof(DoesWork.TooDeep), new ReviewedMethod("GuardTests", "GuardTests.FakeTarget", "Deep1", "old"))?.ChangedMod, "too deep to check");

        static ModWork Work(Type question, ReviewedMethod reviewed) => NewCheck(reviewed).FindWork(Ask(question), question);
    }

    public static void The_check_is_fast()
    {
        var questions = Questions(typeof(DoesWork)).Concat(Questions(typeof(OnlyReads))).Select(question => (Ask(question), question)).ToArray();
        NewCheck().FindWork(questions[0].Item1, questions[0].question);
        const int Rounds = 100;
        var checks = Enumerable.Range(0, Rounds).Select(_ => NewCheck()).ToArray();
        var clock = Stopwatch.StartNew();
        foreach (var check in checks)
        {
            foreach (var (method, owner) in questions)
                check.FindWork(method, owner);
        }
        double microseconds = clock.Elapsed.TotalMicroseconds / (Rounds * questions.Length);
        Console.WriteLine($"      {microseconds:0} microseconds per hook");
        Check.True(microseconds < 2000, "far too slow");
    }

    static ReadOnlyCheck NewCheck(params ReviewedMethod[] reviewed) =>
        new(typeof(FakeRandom), typeof(ReadOnlyTests).Assembly.GetTypes(), reviewed);

    static Type[] Questions(Type group) => group.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public)
        .Where(type => type.IsSubclassOf(typeof(FakeQuestion))).ToArray();

    static MethodInfo Ask(Type question) => question.GetMethod("Ask");
}
