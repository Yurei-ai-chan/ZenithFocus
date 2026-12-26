using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Mono.Cecil.Cil;
using MonoMod.Cil;

namespace ZenithFocus.Guard;

/// <summary>
/// Asks one more question in the target, and skips a part of it when the answer is yes. The question is a static method that
/// gets arguments of the target. The skipped part must be known to do nothing then, or the question has done all of it.
/// </summary>
/// <param name="argument">The first one the question gets, counted from the object the target runs on. Others follow it.</param>
/// <param name="question">Runs every time the place is reached, also while the patch is not active.</param>
public sealed class Shortcut(MethodSpec target, Shortcut.Part part, int argument, MethodInfo question, params string[] knownFingerprints)
    : MethodEdit(target, knownFingerprints)
{
    public enum Part
    {
        /// <summary>The whole target. It returns true instead.</summary>
        ReturnTrue,

        /// <summary>The whole target. It returns false instead.</summary>
        ReturnFalse,

        /// <summary>The whole target. It returns nothing.</summary>
        Return,

        /// <summary>The only loop that counts up from 0. Nothing else may use its variable.</summary>
        Loop,
    }

    internal override bool Resolve() => base.Resolve()
        && question.IsStatic && question.ReturnType == typeof(bool) && question.GetParameters() is { Length: > 0 } asked
        && (Target.IsStatic ? Target.Parameters : [Target.Owner, .. Target.Parameters]).Skip(argument).Take(asked.Length).SequenceEqual(asked.Select(one => one.ParameterType))
        && (part == Part.Loop || Target.ReturnType == (part == Part.Return ? typeof(void) : typeof(bool)));

    ILCursor Ask(ILCursor cursor)
    {
        for (int i = 0; i < question.GetParameters().Length; i++)
            cursor.Emit(OpCodes.Ldarg, argument + i);
        return cursor.Emit(OpCodes.Call, question);
    }

    protected override Action Plan(ILContext il, IReadOnlyList<MethodBase> otherEdits)
    {
        if (part == Part.Loop)
        {
            var loops = il.Instrs.Where(instruction => IsLoop(il, instruction)).ToList();
            if (loops.Count != 1)
                return null;
            var (body, end) = (Goal(loops[0]), loops[0].Next);
            return () => Ask(new ILCursor(il).Goto(body.Previous)).Emit(OpCodes.Brtrue, end);
        }
        var start = il.Instrs[0];
        return () =>
        {
            var cursor = Ask(new ILCursor(il).Goto(start)).Emit(OpCodes.Brfalse, start);
            if (part != Part.Return)
                cursor.Emit(part == Part.ReturnTrue ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
            cursor.Emit(OpCodes.Ret);
        };
    }

    static Instruction Goal(Instruction jump) => jump.Operand is ILLabel label ? label.Target : null;

    /// <summary>What the compiler makes of "for (int i = 0; i &lt; limit; i++)", and this is the last jump.</summary>
    static bool IsLoop(ILContext il, Instruction jump)
    {
        if (jump.OpCode != OpCodes.Blt && jump.OpCode != OpCodes.Blt_S || jump.Next == null || Goal(jump) is not { Previous: { } entry } body)
            return false;
        if (entry.OpCode != OpCodes.Br && entry.OpCode != OpCodes.Br_S || Goal(entry) is not { } check
            || entry.Previous is not { } start || !start.MatchStloc(out int index) || start.Previous?.MatchLdcI4(0) != true || !check.MatchLdloc(index))
        {
            return false;
        }
        int from = il.IndexOf(body), to = il.IndexOf(jump);
        return from < il.IndexOf(check) && il.IndexOf(check) < to
            && il.Instrs.Where((_, at) => at < from || at > to)
                .All(other => other == start || !other.MatchStloc(index) && !other.MatchLdloc(index) && !other.MatchLdloca(index));
    }
}
