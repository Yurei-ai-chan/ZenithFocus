using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Text;
using MonoMod.Cil;

namespace ZenithFocus.Guard;

/// <summary>
/// A method of another mod that somebody read and found harmless. That only holds for the code that was read, so it ends
/// when a mod update changes that code.
/// </summary>
/// <remarks>
/// The fingerprint covers the method and all code of the same mod it leads to: calls, lambdas, and what .NET calls on
/// objects made there (loops with yield, comparers, keys of a dictionary). There is none if it calls a virtual method of
/// its mod: any mod can bring another version of that one. Review the methods behind it instead; <see cref="ReadOnlyCheck"/>
/// finds the way to them in every loaded mod.
/// <para>A review has to look at these itself, because they can change without the fingerprint noticing: the game, .NET,
/// libraries and other mods, and what those call back; values, such as static fields, settings and what a mod has
/// registered; methods found by name at run time or called through a delegate that was stored somewhere else.</para>
/// <para>Hooks and IL edits that other mods put on this code are not noticed at all. Only the original is read.</para>
/// <para>The setting AllowUnverifiedVersions does not apply here. In changed game code a patch still has to find its place,
/// and that is checked. Nothing after this would notice that code nobody has read does something we then leave out.</para>
/// </remarks>
/// <param name="assembly">Also the internal name of the mod.</param>
/// <param name="type">Full name of the class.</param>
/// <param name="fingerprints">One for each version that was read. tests/GuardTests/Review.cs prints them.</param>
public sealed class ReviewedMethod(string assembly, string type, string name, params string[] fingerprints)
{
    /// <summary>More than anybody reads.</summary>
    const int MostMethods = 100;

    bool _ownTool, _editOnly;

    // Every change of hooks asks again about the same method.
    Tuple<MethodBase, bool> _last;

    /// <summary>One of our own measuring tools. They change all the time and need no review, so any class will do.</summary>
    public static ReviewedMethod OwnTool(string assembly, string name) => new(assembly, null, name) { _ownTool = true };

    /// <summary>
    /// An IL edit whose new code calls things that cannot all be followed. The fingerprint then covers what can change the
    /// method: the edit, its class, and all code of its mod that is handed the method to edit. It does not cover what the new
    /// code does when it runs. Somebody has to read that, and nobody notices when it changes.
    /// </summary>
    public static ReviewedMethod EditOnly(string assembly, string type, string name, params string[] fingerprints) => new(assembly, type, name, fingerprints) { _editOnly = true };

    internal string Assembly => assembly;
    internal string Type => type;
    internal string Name => name;

    internal bool IsNamed(MethodBase method) =>
        method?.Name == name && (_ownTool || method.DeclaringType?.FullName == type) && method.Module.Assembly.GetName().Name == assembly;

    /// <summary>
    /// Whether this is the method, with the code that was read. Runs inside other mods' hook calls, under MonoMod's lock:
    /// it reads the loaded assembly and asks MonoMod nothing about hooks.
    /// </summary>
    internal bool Is(MethodBase method)
    {
        if (!IsNamed(method))
            return false;
        var last = _last;
        if (last?.Item1 != method)
            _last = last = Tuple.Create(method, _ownTool || Fingerprint(method, _editOnly) is { } now && fingerprints.Contains(now));
        return last.Item2;
    }

    /// <summary>Why another mod's hook or edit is a problem. None if it was read.</summary>
    /// <param name="foreign">The answer for one that nobody knows.</param>
    internal static PatchReason Judge(ReviewedMethod[] reviewed, MethodBase hook, PatchReason foreign)
    {
        var known = Array.Find(reviewed, known => known.IsNamed(hook));
        if (known == null)
            return foreign;
        return known.Is(hook) ? PatchReason.None : PatchReason.UncheckedModVersion;
    }

    /// <summary>Null when something cannot be read or followed.</summary>
    internal static string Fingerprint(MethodBase method, bool editOnly = false)
    {
        try
        {
            // Sorted, because .NET does not promise in which order it lists the methods of a class.
            var lines = Reach(method, editOnly).Select(part =>
                $"{part.DeclaringType} {part} {(part.GetMethodBody() == null ? "no IL" : IlFingerprint.Compute(part))}\n").Order(StringComparer.Ordinal);
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(lines))))[..32];
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The method and all code of its mod that it leads to.</summary>
    /// <param name="editOnly">Only its class, with the classes inside, such as those of lambdas, and what gets the method to edit.</param>
    internal static IReadOnlyList<MethodBase> Reach(MethodBase start, bool editOnly = false)
    {
        const BindingFlags OwnInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var found = new List<MethodBase>();
        var known = new HashSet<MethodBase>();
        Add(start);
        for (int i = 0; i < found.Count; i++)
        {
            if (found.Count > MostMethods)
                throw new NotSupportedException($"more than {MostMethods} methods");
            if (found[i].GetMethodBody() == null)
                continue;
            foreach (var (code, callee) in IlReader.Read(found[i]))
            {
                if (callee?.Module.Assembly != start.Module.Assembly || editOnly && !IsInside(callee.DeclaringType, start.DeclaringType) && !CanEdit(callee))
                    continue;
                if (code != OpCodes.Call && callee.IsVirtual && !callee.IsFinal && !callee.DeclaringType.IsSealed)
                    throw new NotSupportedException($"virtual call to {callee.DeclaringType}.{callee.Name}");
                Add(callee);
                if (callee.IsConstructor)
                    Array.ForEach(Array.FindAll(callee.DeclaringType.GetMethods(OwnInstance), method => method.IsVirtual), Add);
            }
        }
        return found;

        void Add(MethodBase method)
        {
            if (known.Add(method))
                found.Add(method);
        }

        static bool CanEdit(MethodBase method) =>
            Array.Exists(method.GetParameters(), parameter => parameter.ParameterType == typeof(ILContext) || parameter.ParameterType == typeof(ILCursor));

        static bool IsInside(Type type, Type outer)
        {
            while (type != null && type != outer)
                type = type.DeclaringType;
            return type != null;
        }
    }
}
