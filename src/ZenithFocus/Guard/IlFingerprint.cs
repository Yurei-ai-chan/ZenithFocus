using System;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;
using MonoMod.Utils;

namespace ZenithFocus.Guard;

/// <summary>
/// Hash of a method's instructions and the full names they refer to. Metadata tokens change on every
/// tModLoader rebuild even when the code does not, so raw IL bytes cannot be compared.
/// </summary>
public static class IlFingerprint
{
    public static string Compute(MethodBase method)
    {
        // Reads the original IL from the loaded assembly; hooks on the method do not affect it.
        using var copy = new DynamicMethodDefinition(method);
        string text = Describe(copy.Definition.Body);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];
    }

    static string Describe(Mono.Cecil.Cil.MethodBody body)
    {
        var text = new StringBuilder();
        foreach (var local in body.Variables)
            text.Append("local ").Append(local.VariableType.FullName).Append('\n');

        foreach (var instruction in body.Instructions)
            text.Append(instruction.OpCode.Name).Append(' ').Append(Describe(instruction.Operand, body)).Append('\n');

        foreach (var handler in body.ExceptionHandlers)
        {
            text.Append(handler.HandlerType).Append(' ').Append(handler.CatchType?.FullName);
            foreach (var edge in new[] { handler.TryStart, handler.TryEnd, handler.FilterStart, handler.HandlerStart, handler.HandlerEnd })
                text.Append(' ').Append(Describe(edge, body));
            text.Append('\n');
        }
        return text.ToString();
    }

    static string Describe(object operand, Mono.Cecil.Cil.MethodBody body) => operand switch
    {
        null => "",
        Instruction target => "@" + body.Instructions.IndexOf(target),
        Instruction[] targets => string.Join(",", targets.Select(target => Describe(target, body))),
        VariableReference local => "local" + local.Index,
        ParameterReference argument => "argument" + argument.Index,
        MemberReference member => member.FullName,
        Mono.Cecil.CallSite site => site.FullName,
        string literal => "\"" + literal + "\"",
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => throw new NotSupportedException("IL operand " + operand.GetType().Name),
    };
}
