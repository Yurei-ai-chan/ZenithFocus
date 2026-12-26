using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;
using MonoMod.Cil;

namespace ZenithFocus.Guard;

/// <summary>
/// Lookups that give the same number every time once all mods are loaded: inside the target, each call becomes that number.
/// Nothing else in the target changes, and a copy of the original code stays behind it for the time while the patch is not
/// active. A patch with this has to wait for the end of loading: <see cref="Patch.AfterLoading"/>.
/// </summary>
/// <param name="lookups">
/// Static methods that return a number and take nothing but type arguments, or one text that is written in the target.
/// </param>
/// <param name="mayUse">Asked at the start of the target, takes nothing. When it says no, the original code runs.</param>
public sealed class ConstantAnswers(MethodSpec target, MethodInfo[] lookups, MethodInfo mayUse, params string[] knownFingerprints)
    : MethodEdit(target, knownFingerprints)
{
    (MethodInfo Lookup, object[] Arguments, int Answer)[] _answers = [];

    /// <summary>How many calls became a number.</summary>
    internal int Count => _answers.Length;

    /// <summary>Asks all of them again. Returns how many would answer something else now.</summary>
    internal int CountChanged() => _answers.Count(known => Ask(known.Lookup, known.Arguments) != known.Answer);

    static int Ask(MethodInfo lookup, object[] arguments) => (int)lookup.Invoke(null, BindingFlags.DoNotWrapExceptions, null, arguments, null);

    protected override Action Plan(ILContext il, IReadOnlyList<MethodBase> otherEdits)
    {
        // The IL here names methods by text. The original has the methods themselves, in the same order.
        var originals = IlReader.Read(TargetMethod).Select(code => code.Callee).OfType<MethodInfo>().Where(IsLookup).ToArray();
        var calls = new List<(Instruction Call, MethodInfo Lookup, object[] Arguments)>();
        var texts = new List<Instruction>();
        var stack = new Stack<string>();
        foreach (var instruction in il.Instrs)
        {
            bool inText = stack.Count > 0;
            switch (instruction.OpCode.Code)
            {
                case Code.Ldstr:
                    stack.Push((string)instruction.Operand);
                    texts.Add(instruction);
                    continue;
                case Code.Dup when inText:
                    stack.Push(stack.Peek());
                    texts.Add(instruction);
                    continue;
                case Code.Call when stack.Count > 1 && instruction.MatchCall<string>(nameof(string.Concat))
                    && ((MethodReference)instruction.Operand).Parameters.Count == 2:
                    string end = stack.Pop();
                    stack.Push(stack.Pop() + end);
                    texts.Add(instruction);
                    continue;
                case Code.Call when IsLookup(instruction.Operand as MethodReference):
                    var lookup = originals.ElementAtOrDefault(calls.Count);
                    bool takesText = lookup?.GetParameters().Length == 1;
                    if (lookup?.Name != ((MethodReference)instruction.Operand).Name || takesText && !inText)
                        return null;
                    calls.Add((instruction, lookup, takesText ? [stack.Pop()] : []));
                    continue;
                case Code.Stloc or Code.Stloc_S or Code.Stloc_0 or Code.Stloc_1 or Code.Stloc_2 or Code.Stloc_3 when inText && instruction.Previous == calls.LastOrDefault().Call:
                    continue;
            }
            // Someone else needs a text of ours.
            if (inText)
                return null;
        }
        if (calls.Count == 0 || calls.Count != originals.Length || texts.Skip(1).Any(text => il.GetIncomingLabels(text).Any()) || il.Body.HasExceptionHandlers)
            return null;
        return () =>
        {
            var answers = calls.Select(call => (call.Lookup, call.Arguments, Ask(call.Lookup, call.Arguments))).ToArray();
            var original = Copy(il);
            for (int i = 0; i < answers.Length; i++)
                (calls[i].Call.OpCode, calls[i].Call.Operand) = (OpCodes.Ldc_I4, answers[i].Item3);
            foreach (var text in texts)
                (text.OpCode, text.Operand) = (OpCodes.Nop, null);
            new ILCursor(il).Emit(OpCodes.Call, mayUse).Emit(OpCodes.Brfalse, original[0]);
            foreach (var instruction in original)
                il.Instrs.Add(instruction);
            _answers = answers;
        };
    }

    static Instruction[] Copy(ILContext il)
    {
        var code = il.Instrs.ToArray();
        var copies = Array.ConvertAll(code, instruction =>
        {
            var copy = Instruction.Create(OpCodes.Nop);
            (copy.OpCode, copy.Operand) = (instruction.OpCode, instruction.Operand);
            return copy;
        });
        foreach (var copy in copies)
        {
            if (copy.Operand is ILLabel goal)
                copy.Operand = To(goal);
            else if (copy.Operand is ILLabel[] goals)
                copy.Operand = Array.ConvertAll(goals, To);
        }
        return copies;

        ILLabel To(ILLabel goal) => il.DefineLabel(copies[Array.IndexOf(code, goal.Target)]);
    }

    bool IsLookup(MethodInfo method) => method.IsStatic && Array.Exists(lookups, lookup => method == (method.IsGenericMethod ? null : lookup)
        || method.IsGenericMethod && lookup.IsGenericMethodDefinition && method.GetGenericMethodDefinition() == lookup);

    bool IsLookup(MethodReference method) => method != null && Array.Exists(lookups, lookup => lookup.Name == method.Name
        && lookup.DeclaringType.FullName == method.DeclaringType.FullName.Replace('/', '+') && lookup.GetParameters().Length == method.Parameters.Count
        && lookup.IsGenericMethodDefinition == method is GenericInstanceMethod);
}
