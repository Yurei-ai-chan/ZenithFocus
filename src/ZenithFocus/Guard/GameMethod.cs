using System;
using System.Linq;
using System.Reflection;

namespace ZenithFocus.Guard;

/// <summary>A method we expect to exist with exactly this signature.</summary>
public sealed record MethodSpec(Type Owner, string Name, bool IsStatic, Type ReturnType, params Type[] Parameters)
{
    const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic
        | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    /// <summary>For a generic method.</summary>
    public Type[] TypeArguments { get; init; } = [];

    internal static MethodSpec Of(MethodBase method)
    {
        // The parameters of a generic method are looked up as they are written there.
        bool generic = method.IsGenericMethod;
        var written = generic ? ((MethodInfo)method).GetGenericMethodDefinition() : method;
        return new(method.DeclaringType, method.Name, method.IsStatic, (written as MethodInfo)?.ReturnType ?? typeof(void),
            [.. written.GetParameters().Select(parameter => parameter.ParameterType)]) { TypeArguments = generic ? method.GetGenericArguments() : [] };
    }

    /// <summary>Also finds a constructor or a generic method, which can only be read and not hooked.</summary>
    internal MethodBase FindCode() =>
        Name == ConstructorInfo.ConstructorName ? Owner.GetConstructor(Declared & ~BindingFlags.Static, null, Parameters, null)
        : TypeArguments.Length > 0 ? Find()?.MakeGenericMethod(TypeArguments)
        : Find();

    public MethodInfo Find()
    {
        var method = Owner.GetMethod(Name, Declared, null, Parameters, null);
        return method != null && method.IsStatic == IsStatic && method.ReturnType == ReturnType ? method : null;
    }

    public override string ToString() => $"{Owner.Name}.{Name}";

    /// <summary>Whether a static method takes over from this one: same result, and the object first if there is one.</summary>
    internal bool FitsReplacement(MethodInfo method, params Type[] before)
    {
        var expected = before.Concat(IsStatic ? [] : [Owner]).Concat(Parameters);
        return method.IsStatic && method.ReturnType == ReturnType
            && method.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(expected);
    }
}

/// <summary>A game method whose code must be the code we tested with.</summary>
public abstract class GameMethod(MethodSpec target, string[] knownFingerprints)
{
    public MethodSpec Target => target;

    internal MethodBase TargetMethod { get; private set; }

    /// <summary>Returns false when something is missing or does not fit.</summary>
    internal virtual bool Resolve()
    {
        TargetMethod = target.FindCode();
        return TargetMethod != null;
    }

    internal bool IsKnown(string fingerprint) => knownFingerprints.Contains(fingerprint);
}

/// <summary>A game method that gets one of our hooks.</summary>
public abstract class HookedMethod(MethodSpec target, string[] knownFingerprints) : GameMethod(target, knownFingerprints)
{
    /// <summary>Returns false when the hook is not in effect.</summary>
    internal abstract bool Install();

    /// <summary>Safe to repeat, and safe after tModLoader has already undone the hook.</summary>
    internal abstract void Uninstall();
}
