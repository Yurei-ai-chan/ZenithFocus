using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

namespace ZenithFocus.Guard;

/// <summary>What a method does besides answering.</summary>
/// <param name="ChangedMod">
/// Set when the method was read and found harmless, but the mod now has other code there than what was read.
/// </param>
public sealed record ModWork(string What, string ChangedMod = null);

/// <summary>
/// Tells from its IL whether a mod's method only works out an answer, or also does something that would be missing if
/// nobody called it. Whatever cannot be read or followed counts as doing something.
/// </summary>
/// <param name="randomType">All mods and the game share one random sequence, so drawing from it is doing something.</param>
/// <param name="modTypes">Every class of every loaded mod: the code to follow calls into.</param>
/// <param name="reviewed">
/// Methods this check would flag, although they were read and only answer. Everything that leads to them is still checked.
/// </param>
public sealed class ReadOnlyCheck(Type randomType, IReadOnlyCollection<Type> modTypes, params ReviewedMethod[] reviewed)
{
    /// <summary>How many calls deep to look. Deeper than this counts as doing something.</summary>
    public const int Levels = 3;

    // calli and jmp are here because their target is unknown.
    static readonly HashSet<short> Writes = IlReader.Codes.Values
        .Where(code => new[] { "stfld", "stsfld", "stelem", "stind", "stobj", "cpobj", "cpblk", "initblk", "calli", "jmp" }
            .Contains(code.Name.Split('.')[0]))
        .Select(code => code.Value).ToHashSet();

    // Methods of the game and of .NET are not followed. These names give away the ones that answer and also change
    // something, such as Projectile.NewProjectile or HashSet.Add.
    static readonly string[] ChangingNames =
    [
        "New", "Add", "TryAdd", "Remove", "TryRemove", "Set", "Spawn", "Play", "Strike", "Kill", "Hurt", "Heal", "Apply",
        "Push", "Pop", "TryPop", "Enqueue", "Dequeue", "TryDequeue", "Increment", "Decrement", "Exchange", "CompareExchange",
        "Consume", "Use", "Pick", "Place", "Clear", "Insert", "Update", "Invoke", "GetOrAdd",
    ];

    // These change with nearly everything they answer, and their names do not tell.
    static readonly Type[] ChangingTypes = [typeof(Random), typeof(Lazy<>)];

    readonly HashSet<Assembly> _modAssemblies = modTypes.Select(type => type.Assembly).ToHashSet();
    readonly Dictionary<(MethodBase, Type, int), ModWork> _results = [];

    /// <summary>
    /// Returns null when the method only reads, otherwise the first thing found that it does.
    /// <paramref name="owner"/> is the class of the object it is called on.
    /// </summary>
    public ModWork FindWork(MethodInfo method, Type owner) => Search(method, owner, Levels);

    ModWork Search(MethodBase method, Type owner, int levelsLeft)
    {
        var key = (method, owner, levelsLeft);
        if (_results.TryGetValue(key, out var work))
            return work;
        var known = Array.Find(reviewed, known => known.IsNamed(method));
        if (known?.Is(method) != true)
        {
            try
            {
                work = levelsLeft < 0 ? new($"{Name(method)} is more than {Levels} calls deep") : Read(method, owner, levelsLeft);
            }
            catch (Exception e)
            {
                // Typically a reference to a mod that is not loaded.
                work = new($"{Name(method)} cannot be read ({e.GetType().Name})");
            }
            if (work != null && known != null)
                work = new($"{work.What}, fingerprint of {Name(method)} now {ReviewedMethod.Fingerprint(method) ?? "none"}", known.Assembly);
        }
        return _results[key] = work;
    }

    ModWork Read(MethodBase method, Type owner, int levelsLeft)
    {
        if (method.GetMethodBody() == null)
            return new($"{Name(method)} has no IL");
        var previous = OpCodes.Nop;
        foreach (var (code, callee) in IlReader.Read(method))
        {
            // Clearing a local variable is how "return null" starts; clearing anything else is a write.
            bool clears = code == OpCodes.Initobj && previous != OpCodes.Ldloca && previous != OpCodes.Ldloca_S;
            if (clears || Writes.Contains(code.Value))
                return new($"{code.Name} in {Name(method)}");
            if (callee != null && Follow(code, callee, owner, levelsLeft) is { } work)
                return work;
            previous = code;
        }
        return null;
    }

    // Loading a method's address (a lambda) is treated like calling it.
    ModWork Follow(OpCode code, MethodBase callee, Type owner, int levelsLeft)
    {
        var returns = (callee as MethodInfo)?.ReturnType;
        if (callee.DeclaringType == randomType || returns == randomType
            || callee.GetParameters().Any(parameter => parameter.ParameterType == randomType))
            return new($"{Name(callee)} uses random numbers");
        if (returns == typeof(void) && callee.DeclaringType != typeof(IDisposable))
            return new($"{Name(callee)} returns nothing");

        foreach (var target in Targets(code, callee, owner))
        {
            if (!IsModCode(target))
            {
                var type = target.DeclaringType is { IsGenericType: true } generic ? generic.GetGenericTypeDefinition() : target.DeclaringType;
                if (ChangingTypes.Contains(type) || !target.IsConstructor && ChangingNames.Any(name => StartsWithWord(target.Name, name)))
                    return new($"{Name(target)} changes something");
                continue;
            }
            var ownerThere = !target.IsStatic && target.DeclaringType.IsAssignableFrom(owner) ? owner : null;
            if (Search(target, ownerThere, levelsLeft - 1) is { } work)
                return work;
        }
        return null;
    }

    IEnumerable<MethodBase> Targets(OpCode code, MethodBase callee, Type owner)
    {
        bool fixedTarget = code == OpCodes.Call || !callee.IsVirtual || callee.IsFinal || callee.DeclaringType.IsSealed;
        if (fixedTarget || callee is not MethodInfo method)
            return [callee];
        // A class calling its own virtual method, almost always on itself.
        if (method.DeclaringType.IsAssignableFrom(owner))
            return [Implementation(method, owner)];
        // Nobody can say which implementation runs, so all of them have to be harmless.
        bool ofModsOrGame = IsModCode(method) || method.DeclaringType.Assembly != typeof(object).Assembly;
        return !ofModsOrGame || method.IsGenericMethod
            ? [callee]
            : modTypes.Where(method.DeclaringType.IsAssignableFrom).Where(type => !type.IsAbstract)
                .Select(type => Implementation(method, type)).Append(callee).Distinct();
    }

    static MethodBase Implementation(MethodInfo method, Type type)
    {
        if (method.DeclaringType.IsInterface)
        {
            var map = type.GetInterfaceMap(method.DeclaringType);
            return map.TargetMethods[Array.IndexOf(map.InterfaceMethods, method)];
        }
        const BindingFlags Instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var root = method.GetBaseDefinition();
        return type.GetMember(method.Name, MemberTypes.Method, Instance).Cast<MethodInfo>()
            .Single(candidate => candidate.GetBaseDefinition() == root);
    }

    bool IsModCode(MethodBase method) =>
        method.Module.Assembly.IsCollectible || _modAssemblies.Contains(method.Module.Assembly);

    // "Set" must not match "Settle" or "Setup".
    static bool StartsWithWord(string name, string word) =>
        name.StartsWith(word, StringComparison.Ordinal) && (name.Length == word.Length || !char.IsLower(name[word.Length]));

    static string Name(MethodBase method) => $"{method.DeclaringType?.FullName}.{method.Name}";
}
