using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Mono.Cecil.Cil;
using MonoMod.Cil;

namespace ZenithFocus.Guard;

/// <summary>
/// An extra for a <see cref="CallRedirect"/> whose target goes through an array and asks about each entry. After every
/// answer, <paramref name="next"/> gets the object the target runs on, the answer and the index, and returns the index the
/// loop goes on behind: the same one to change nothing. It is only called when <paramref name="starts"/>, which gets the same
/// object right before the loop, said yes. So neither switching it nor an object without jumps needs a change of hooks.
/// </summary>
/// <remarks>
/// It never stands in the way of the redirect: when the loop is not exactly the expected one, only the jump is left out. The
/// new variable comes after those of the target, because other mods may refer to them by number.
/// </remarks>
/// <param name="array">The static field with the array.</param>
/// <param name="count">Where the loop ends. <paramref name="next"/> has to stay below.</param>
/// <param name="isWanted">Without it, the target only gets the redirect.</param>
/// <param name="refused">Told when the jump had to be left out. Runs under MonoMod's lock, so it may only change flags.</param>
public sealed class LoopJump(MethodInfo starts, MethodInfo next, FieldInfo array, int count, Func<bool> isWanted, Action refused)
{
    /// <summary>
    /// Edits of the target that were read with one more question in mind: whether they put anything between the start of the
    /// loop and the call, or need a turn of the loop for every entry.
    /// </summary>
    public ReviewedMethod[] AllowedEdits { get; set; } = [];

    internal void Insert(ILContext il, Instruction call, IEnumerable<MethodBase> otherEdits)
    {
        if (!isWanted())
            return;
        bool done = false;
        try
        {
            done = otherEdits.All(edit => ReviewedMethod.Judge(AllowedEdits, edit, PatchReason.ForeignIlEdit) == PatchReason.None)
                && Insert(il, call);
        }
        catch (Exception)
        {
        }
        if (!done)
            refused();
    }

    bool Insert(ILContext il, Instruction call)
    {
        // answer = question(this, array[index]);
        if (call.Next is not { } store || !store.MatchStloc(out int answer)
            || call.Previous is not { } element || !element.MatchLdelemRef()
            || element.Previous is not { } load || !load.MatchLdloc(out int index)
            || load.Previous is not { } entries || !entries.MatchLdsfld(array)
            || entries.Previous is not { } self || !self.MatchLdarg(0)
            || !CountsUp(il, index, call, out var start))
        {
            return false;
        }

        var worker = il.IL;
        var locals = il.Body.Variables;
        var on = new VariableDefinition(il.Import(typeof(bool)));
        locals.Add(on);
        // index = 0; on = starts(this);
        InsertAfter(start, worker.Create(OpCodes.Ldarg_0), worker.Create(OpCodes.Call, il.Import(starts)), worker.Create(OpCodes.Stloc, on));
        // if (on) index = next(this, answer, index);
        InsertAfter(store,
            worker.Create(OpCodes.Ldloc, on), worker.Create(OpCodes.Brfalse, store.Next),
            worker.Create(OpCodes.Ldarg_0), worker.Create(OpCodes.Ldloc, locals[answer]), worker.Create(OpCodes.Ldloc, locals[index]),
            worker.Create(OpCodes.Call, il.Import(next)), worker.Create(OpCodes.Stloc, locals[index]));
        return true;

        void InsertAfter(Instruction place, params Instruction[] code)
        {
            foreach (var instruction in code)
            {
                worker.InsertAfter(place, instruction);
                place = instruction;
            }
        }
    }

    /// <summary>
    /// The variable is what "for (int index = 0; index &lt; count; index++)" makes of it around the call, and nothing else
    /// ever writes to it or knows its address.
    /// </summary>
    bool CountsUp(ILContext il, int index, Instruction call, out Instruction start)
    {
        start = null;
        var code = il.Instrs;
        if (code.Any(instruction => instruction.MatchLdloca(index)))
            return false;
        var stores = code.Where(instruction => instruction.MatchStloc(index)).ToArray();
        if (stores.Length != 2)
            return false;
        start = stores[0];
        var step = stores[1];
        return start.Previous.MatchLdcI4(0)
            && step.Previous.MatchAdd() && step.Previous.Previous.MatchLdcI4(1) && step.Previous.Previous.Previous.MatchLdloc(index)
            && step.Next.MatchLdloc(index) && step.Next.Next.MatchLdcI4(count) && step.Next.Next.Next.MatchClt()
            && code.IndexOf(start) < code.IndexOf(call) && code.IndexOf(call) < code.IndexOf(step);
    }
}
