using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Text;

namespace ZenithFocus.Guard;

/// <summary>
/// The code behind a part that a patch skips: everything it runs, in the game and in all mods. Skipping it is only right
/// while it does what somebody read, and while no mod has hooked any of it. So each of these methods becomes a dependency.
/// </summary>
/// <remarks>.NET itself is left out. What it calls back has to be among the first methods, or be found as described here:
/// lambdas, and the methods of objects made on the way, such as loops with yield.</remarks>
internal static class SkippedCode
{
    /// <summary>More than anybody reads.</summary>
    const int MostMethods = 300;

    const BindingFlags Own = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    /// <param name="start">What the skipped part calls.</param>
    /// <param name="objects">The classes of the objects it calls virtual methods of.</param>
    /// <param name="fingerprint">Of everything that was read.</param>
    /// <returns>Never throws. When something cannot be followed, the guard says that a method is missing.</returns>
    public static Dependency[] Watch(IEnumerable<MethodBase> start, Type[] objects, string fingerprint)
    {
        try
        {
            var methods = Reach(start, objects);
            bool known = Fingerprint(methods) == fingerprint;
            return [.. methods.Select(method => new Dependency(MethodSpec.Of(method), known ? IlFingerprint.Compute(method) : fingerprint))];
        }
        catch (Exception)
        {
            return [new Dependency(new MethodSpec(typeof(SkippedCode), "all of the skipped code", true, typeof(void)), fingerprint)];
        }
    }

    internal static string Fingerprint(IEnumerable<MethodBase> methods)
    {
        // Sorted, because .NET does not promise in which order it lists the methods of a class.
        var lines = methods.Select(method => $"{method.DeclaringType} {method} {IlFingerprint.Compute(method)}\n").Order(StringComparer.Ordinal);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(lines))))[..32];
    }

    internal static IReadOnlyList<MethodBase> Reach(IEnumerable<MethodBase> start, Type[] objects)
    {
        var found = new List<MethodBase>();
        var known = new HashSet<MethodBase>();
        foreach (var method in start)
            Add(method);
        for (int i = 0; i < found.Count; i++)
        {
            if (found.Count > MostMethods)
                throw new NotSupportedException($"more than {MostMethods} methods");
            foreach (var (code, callee) in IlReader.Read(found[i]))
            {
                if (callee == null || IsDotNet(callee))
                    continue;
                if (code != OpCodes.Callvirt || !callee.IsVirtual || callee.IsFinal || callee.DeclaringType.IsSealed)
                {
                    Add(callee);
                    continue;
                }
                var behind = objects.Where(callee.DeclaringType.IsAssignableFrom).Select(type => BehindIn(type, (MethodInfo)callee)).ToArray();
                if (behind.Length == 0)
                    throw new NotSupportedException($"virtual call to {callee.DeclaringType}.{callee.Name}");
                Array.ForEach(behind, Add);
            }
        }
        return found;

        void Add(MethodBase method)
        {
            // The same method looks different when it was asked for through a class that inherits it.
            method = MethodBase.GetMethodFromHandle(method.MethodHandle, method.DeclaringType.TypeHandle);
            if (IsDotNet(method) || method.GetMethodBody() == null || !known.Add(method))
                return;
            found.Add(method);
            if (method.IsConstructor && !method.IsStatic)
                Array.ForEach(Array.FindAll(method.DeclaringType.GetMethods(Own), own => own.IsVirtual), Add);
        }
    }

    static MethodInfo BehindIn(Type type, MethodInfo called)
    {
        if (called.DeclaringType.IsInterface)
        {
            var map = type.GetInterfaceMap(called.DeclaringType);
            return map.TargetMethods[Array.IndexOf(map.InterfaceMethods, called)];
        }
        const BindingFlags All = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        return type.GetMethods(All).First(method => method.GetBaseDefinition() == called.GetBaseDefinition());
    }

    static bool IsDotNet(MethodBase method) =>
        method.Module.Assembly == typeof(object).Assembly || method.Module.Assembly.GetName().Name.StartsWith("System.");
}
