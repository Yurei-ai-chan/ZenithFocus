using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using MonoMod.Cil;
using ZenithFocus.Guard;

namespace GuardTests;

/// <summary>What the fingerprint of a reviewed method has to include. The compiler hides some of these calls.</summary>
static class ReadToTheEnd
{
    static readonly HashSet<Key> Keys = [];

    public static bool Ask(int slot) =>
        ByCall(slot) && Marks().Contains(slot) && Array.Exists([slot], mark => InLambda(mark)) && Keys.Contains(new Key(slot))
        && ForAnyType(slot) && new Box<int>(slot).Full && Array.BinarySearch([slot], slot, new Order()) == 0;

    static bool ByCall(int slot) => OneDeeper(slot);
    static bool OneDeeper(int slot) => slot > 0;
    static bool InLambda(int mark) => mark > 1;
    static bool InLoop(int mark) => mark > 2;
    static bool InKey(int slot) => slot > 3;
    static bool ForAnyType<T>(T slot) => InGenericMethod(slot.GetHashCode());
    static bool InGenericMethod(int slot) => slot > 4;
    static bool InGenericType(int slot) => slot > 5;
    static int InComparer(int slot) => slot;
    public static bool NotCalled() => true;

    static IEnumerable<int> Marks()
    {
        for (int i = 0; InLoop(i); i++)
            yield return i;
    }

    readonly struct Key(int slot) : IEquatable<Key>
    {
        public bool Equals(Key other) => InKey(slot);
        public override bool Equals(object other) => false;
        public override int GetHashCode() => slot;
    }

    sealed class Box<T>(T item)
    {
        public bool Full => InGenericType(item.GetHashCode());
    }

    sealed class Order : IComparer<int>
    {
        public int Compare(int one, int other) => InComparer(one) - other;
    }
}

abstract class CannotBeFollowed
{
    public bool OwnVirtual() => Answer();
    public static bool OwnInterface(IFakeShield shield) => shield.Blocks();
    public abstract bool Answer();
}

/// <summary>An edit whose new code cannot be followed.</summary>
static class EditWithHelpers
{
    public static void Edit(ILContext il)
    {
        InClass();
        new ILCursor(il).EmitDelegate(() => NewCode.Runs(null));
        EditHelpers.GetsMethod(il);
        EditHelpers.GetsNothing();
    }

    static void InClass()
    {
    }
}

static class EditHelpers
{
    public static void GetsMethod(ILContext il) => GetsCursor(new ILCursor(il));
    static void GetsCursor(ILCursor cursor) => cursor.Index++;
    public static void GetsNothing() => NewCode.Runs(null);
}

static class NewCode
{
    public static bool Runs(IFakeShield shield) => shield.Blocks();
}

/// <summary>Code of other mods that was read, and what happens when it is no longer the code that was read.</summary>
static class ReviewTests
{
    public static void The_fingerprint_covers_everything_the_method_leads_to()
    {
        string found = string.Join(" ", ReviewedMethod.Reach(typeof(ReadToTheEnd).GetMethod("Ask")).Select(method => method.Name));
        foreach (string name in new[] { "Ask", "ByCall", "OneDeeper", "InLambda", "InLoop", "InKey", "InGenericMethod", "InGenericType", "InComparer" })
            Check.True(found.Split(' ').Contains(name), $"{name} is missing: {found}");
        Check.True(!found.Contains("NotCalled"), found);
        Check.True(ReviewedMethod.Fingerprint(typeof(ReadToTheEnd).GetMethod("Ask")) != null, "has a fingerprint");
    }

    public static void An_edit_can_be_reviewed_without_what_its_new_code_does()
    {
        var edit = typeof(EditWithHelpers).GetMethod("Edit");
        Check.Equal(null, ReviewedMethod.Fingerprint(edit), "it cannot be followed to the end");
        var found = ReviewedMethod.Reach(edit, editOnly: true).Select(method => method.Name).ToArray();
        foreach (string name in new[] { "Edit", "InClass", "GetsMethod", "GetsCursor" })
            Check.True(found.Contains(name), $"{name} is missing: {string.Join(" ", found)}");
        Check.True(found.Any(name => name.StartsWith("<Edit>")), "the lambda is missing");
        Check.True(!found.Contains("Runs") && !found.Contains("GetsNothing"), string.Join(" ", found));

        string read = ReviewedMethod.Fingerprint(edit, editOnly: true);
        var reviewed = ReviewedMethod.EditOnly(edit.Module.Assembly.GetName().Name, edit.DeclaringType.FullName, "Edit", read);
        Check.True(read != null && reviewed.Is(edit), "recognised");
        Check.Equal(false, ReviewedMethod.EditOnly(edit.Module.Assembly.GetName().Name, edit.DeclaringType.FullName, "Edit", "0000").Is(edit), "another version");
    }

    public static void A_change_further_down_changes_the_fingerprint()
    {
        var (read, same, changed) = (Chain(3, answer: 1), Chain(3, answer: 1), Chain(3, answer: 2));
        Check.Equal(IlFingerprint.Compute(read), IlFingerprint.Compute(changed), "the method itself is the same");
        Check.Equal(ReviewedMethod.Fingerprint(read), ReviewedMethod.Fingerprint(same), "the same mod, loaded again");
        Check.True(ReviewedMethod.Fingerprint(read) != ReviewedMethod.Fingerprint(changed), "the change three calls down is missed");

        var reviewed = Review.Of(read);
        Check.Equal((true, true, false), (reviewed.Is(read), reviewed.Is(same), reviewed.Is(changed)), "recognised");
        Check.Equal((true, false), (reviewed.Is(same), reviewed.Is(changed)), "asked again");
    }

    public static void Several_versions_of_a_mod_can_be_reviewed()
    {
        var (old, current, unknown) = (Chain(2, 1), Chain(2, 2), Chain(2, 3));
        var reviewed = new ReviewedMethod("ChainMod", "Chain", "Ask0", ReviewedMethod.Fingerprint(old), ReviewedMethod.Fingerprint(current));
        Check.Equal((true, true, false), (reviewed.Is(old), reviewed.Is(current), reviewed.Is(unknown)), "recognised");
    }

    public static void What_cannot_be_followed_is_never_recognised()
    {
        Never(typeof(CannotBeFollowed).GetMethod("OwnVirtual"));
        Never(typeof(CannotBeFollowed).GetMethod("OwnInterface"));
        Never(Chain(150, 1));
        Never(Chain(3, 1, broken: true));
        Check.True(ReviewedMethod.Fingerprint(Chain(90, 1)) != null, "long, but not too long");

        static void Never(MethodInfo method)
        {
            Check.Equal(null, ReviewedMethod.Fingerprint(method), method.Name);
            // As if somebody had put the result of a failed review on the list.
            Check.Equal(false, Review.Of(method).Is(method), method.Name + " with an empty review");
            Check.Equal(false, new ReviewedMethod(method.Module.Assembly.GetName().Name, method.DeclaringType.FullName, method.Name).Is(method), "without a review");
        }
    }

    public static void Only_the_method_that_was_read_is_allowed()
    {
        var read = Chain(2, 1);
        ReviewedMethod[] list = [Review.Of(read), ReviewedMethod.OwnTool("ToolMod", "Ask0")];
        Expect(PatchReason.None, read);
        Expect(PatchReason.UncheckedModVersion, Chain(2, 2));
        Expect(PatchReason.ForeignDetour, read.DeclaringType.GetMethod("Ask1"));
        Expect(PatchReason.ForeignDetour, Chain(2, 1, mod: "OtherMod"));
        Expect(PatchReason.ForeignDetour, Chain(2, 1, type: "OtherChain"));
        Expect(PatchReason.ForeignDetour, null);
        Expect(PatchReason.None, Chain(2, 7, mod: "ToolMod"));
        Expect(PatchReason.None, Chain(2, 8, mod: "ToolMod", type: "OtherChain"));
        Expect(PatchReason.ForeignDetour, Chain(2, 7, mod: "ToolMod").DeclaringType.GetMethod("Ask1"));

        void Expect(PatchReason reason, MethodInfo hook) =>
            Check.Equal(reason, ReviewedMethod.Judge(list, hook, PatchReason.ForeignDetour), $"{hook?.Module.Assembly.GetName().Name} {hook?.DeclaringType}.{hook?.Name}");
    }

    /// <summary>Ask0 calls Ask1 and so on. The last one returns the answer, or calls something that is not there.</summary>
    static MethodInfo Chain(int length, int answer, bool broken = false, string mod = "ChainMod", string type = "Chain")
    {
        var chain = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(mod), AssemblyBuilderAccess.RunAndCollect)
            .DefineDynamicModule(mod).DefineType(type, TypeAttributes.Public);
        var methods = Enumerable.Range(0, length).Select(i =>
            chain.DefineMethod("Ask" + i, MethodAttributes.Public | MethodAttributes.Static, typeof(int), [])).ToArray();
        for (int i = 0; i < length; i++)
        {
            var il = methods[i].GetILGenerator();
            if (i + 1 < length)
                il.Emit(OpCodes.Call, methods[i + 1]);
            else if (broken)
                il.Emit(OpCodes.Call, 0x0A00FFFF);
            else
                il.Emit(OpCodes.Ldc_I4, answer);
            il.Emit(OpCodes.Ret);
        }
        return chain.CreateType().GetMethod("Ask0");
    }
}
