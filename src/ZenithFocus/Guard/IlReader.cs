using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

namespace ZenithFocus.Guard;

/// <summary>Goes through a loaded method's original IL. Hooks on the method do not show.</summary>
static class IlReader
{
    internal static readonly Dictionary<short, OpCode> Codes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(field => (OpCode)field.GetValue(null)).ToDictionary(code => code.Value);

    /// <summary>
    /// Every instruction, with the method it names if there is one. That one is only looked up when its turn comes, and
    /// this throws when its mod is not loaded.
    /// </summary>
    internal static IEnumerable<(OpCode Code, MethodBase Callee)> Read(MethodBase method)
    {
        byte[] il = method.GetMethodBody().GetILAsByteArray();
        var typeArguments = method.DeclaringType.GetGenericArguments();
        var methodArguments = method.IsGenericMethod ? method.GetGenericArguments() : null;
        for (int at = 0; at < il.Length;)
        {
            var code = Codes[il[at] == 0xFE ? (short)(0xFE00 | il[at + 1]) : il[at]];
            at += code.Size;
            yield return (code, code.OperandType == OperandType.InlineMethod
                ? method.Module.ResolveMethod(BitConverter.ToInt32(il, at), typeArguments, methodArguments)
                : null);
            at += OperandSize(code, il, at);
        }
    }

    static int OperandSize(OpCode code, byte[] il, int at) => code.OperandType switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, at),
        _ => 4,
    };
}
