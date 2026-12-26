using System;
using System.Linq;
using System.Reflection;
using MonoMod.RuntimeDetour;

namespace ZenithFocus.Guard;

/// <summary>
/// One plain hook: the static method <paramref name="hook"/> runs instead of the target and gets the original as its
/// first argument. The target's IL stays as it is, so other mods' hooks and edits on it keep working and are no reason
/// to turn the patch off. If the patch also relies on what the target does, it needs a <see cref="Dependency"/> on it.
/// </summary>
public sealed class Wrap(MethodSpec target, MethodInfo hook, params string[] knownFingerprints)
    : HookedMethod(target, knownFingerprints)
{
    Hook _hook;

    internal override bool Resolve() => base.Resolve() && HookFits();

    internal override bool Install()
    {
        _hook ??= new Hook(TargetMethod, hook, applyByDefault: false);
        if (!_hook.IsApplied)
            _hook.Apply();
        return _hook.IsApplied;
    }

    internal override void Uninstall()
    {
        _hook?.Dispose();
        _hook = null;
    }

    // Compared by method, because MonoMod already reports the hook while it is being created.
    internal bool Owns(DetourInfo info) => info.Entry == hook;

    bool HookFits() =>
        hook.GetParameters().FirstOrDefault()?.ParameterType is { } original
        && original.IsSubclassOf(typeof(Delegate))
        && Target.FitsReplacement(hook, original)
        && TakesTheSame(original.GetMethod("Invoke"));

    bool TakesTheSame(MethodInfo original) =>
        original.ReturnType == Target.ReturnType
        && original.GetParameters().Select(parameter => parameter.ParameterType)
            .SequenceEqual(hook.GetParameters().Skip(1).Select(parameter => parameter.ParameterType));
}
