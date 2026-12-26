using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Mono.Cecil.Cil;
using MonoMod.Cil;

namespace ZenithFocus.Guard;

/// <summary>
/// Inside <see cref="GameMethod.Target"/>, the single call to <see cref="Callee"/> becomes a call to a static dispatcher
/// that takes the same values from the stack.
/// </summary>
public sealed class CallRedirect(MethodSpec target, MethodSpec callee, MethodInfo dispatcher, params string[] knownFingerprints)
    : MethodEdit(target, knownFingerprints)
{
    public MethodSpec Callee => callee;

    public LoopJump Jump { get; set; }

    /// <summary>
    /// The dispatcher always calls the callee itself, so nothing is bypassed and hooks on the callee are fine. It has to do
    /// that through a delegate: a direct call may already be inlined when the first hook comes.
    /// </summary>
    public bool AsksCallee { get; init; }

    internal MethodInfo CalleeMethod { get; private set; }

    internal override bool Resolve()
    {
        CalleeMethod = callee.Find();
        return base.Resolve() && CalleeMethod != null && callee.FitsReplacement(dispatcher);
    }

    protected override Action Plan(ILContext il, IReadOnlyList<MethodBase> otherEdits)
    {
        var sites = il.Instrs.Where(instruction => instruction.MatchCallOrCallvirt(CalleeMethod)).ToList();
        if (sites.Count != 1)
            return null;
        return () =>
        {
            var replacement = il.Import(dispatcher);
            sites[0].OpCode = OpCodes.Call;
            sites[0].Operand = replacement;
            Jump?.Insert(il, sites[0], otherEdits);
        };
    }
}
