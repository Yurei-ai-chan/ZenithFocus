using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using Mono.Cecil;
using Mono.Cecil.Cil;
using MonoMod.Utils;

namespace SectionTests;

static class RealGame
{
    const BindingFlags All = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    static Assembly _game, _fna;

    public static void Load(string folder)
    {
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            string path = Directory.EnumerateFiles(Path.Combine(folder, "Libraries"), name.Name + ".dll", SearchOption.AllDirectories).FirstOrDefault();
            return path == null ? null : context.LoadFromAssemblyPath(path);
        };
        _game = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(Path.Combine(folder, "tModLoader.dll")));
        _fna = Assembly.Load("FNA");
    }

    public static Type Type(string name) => _game.GetType(name) ?? _fna.GetType(name, throwOnError: true);

    public static MethodInfo Method(string type, string name) =>
        Type(type).GetMethod(name, All) ?? throw new MissingMethodException(type, name);

    /// <summary>
    /// Makes one method of the game callable here. Its IL is copied, and everything it refers to is replaced by the
    /// stand-in of the same name in FakeGame.cs. Without a stand-in this fails, so the game itself never runs.
    /// </summary>
    public static T Copy<T>(string type, string name) where T : Delegate
    {
        using var original = new DynamicMethodDefinition(Method(type, name));
        var from = original.Definition.Body;
        var signature = typeof(T).GetMethod("Invoke");
        using var copy = new DynamicMethodDefinition(name + "Copy", signature.ReturnType, signature.GetParameters().Select(p => p.ParameterType).ToArray());
        var to = copy.Definition.Body;
        Check.Equal(original.Definition.Parameters.Count, copy.Definition.Parameters.Count, name + " parameters");
        Check.Equal(0, from.ExceptionHandlers.Count, name + " exception handlers");

        to.InitLocals = true;
        foreach (var local in from.Variables)
            to.Variables.Add(new VariableDefinition(copy.Module.ImportReference(StandIn(local.VariableType))));
        foreach (var instruction in from.Instructions.ToArray())
        {
            instruction.Operand = instruction.Operand switch
            {
                VariableReference local => to.Variables[local.Index],
                ParameterReference parameter => copy.Definition.Parameters[parameter.Index],
                TypeReference reference => copy.Module.ImportReference(StandIn(reference)),
                FieldReference field => copy.Module.ImportReference(StandIn(field.DeclaringType).GetField(field.Name, All) ?? throw NoStandIn(field)),
                MethodReference method => copy.Module.ImportReference(
                    StandIn(method.DeclaringType).GetMethods(All).SingleOrDefault(candidate => candidate.Name == method.Name
                        && candidate.GetParameters().Select(p => p.ParameterType.FullName).SequenceEqual(method.Parameters.Select(p => p.ParameterType.FullName)))
                    ?? throw NoStandIn(method)),
                var other => other,
            };
            to.Instructions.Add(instruction);
        }
        return copy.Generate().CreateDelegate<T>();
    }

    static Type StandIn(TypeReference type) =>
        type.FullName.StartsWith("System.") ? type.ResolveReflection() : typeof(RealGame).Assembly.GetType(type.FullName) ?? throw NoStandIn(type);

    static NotSupportedException NoStandIn(MemberReference member) => new("no stand-in for " + member.FullName);

    /// <summary>What differs between a stand-in and the type of the same name in the game; empty when nothing does.</summary>
    public static string Differences(Type standIn)
    {
        const BindingFlags Public = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly;
        var real = Type(standIn.FullName).GetMembers(Public).Select(Describe).ToHashSet();
        return string.Join("; ", standIn.GetMembers(Public).Select(Describe).Where(member => !real.Contains(member)));
    }

    static string Describe(MemberInfo member) => member switch
    {
        FieldInfo field => $"{field.IsStatic} {field.FieldType.FullName} {field.Name} {string.Join(",", field.GetRequiredCustomModifiers().Select(type => type.Name))} {(field.IsLiteral ? field.GetRawConstantValue() : "")}",
        MethodBase method => $"{method.IsStatic} {(method as MethodInfo)?.ReturnType.FullName} {method.Name}({string.Join(",", method.GetParameters().Select(p => p.ParameterType.FullName))})",
        _ => member.Name,
    };
}
