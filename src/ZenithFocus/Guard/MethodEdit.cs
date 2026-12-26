using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using MonoMod.Utils;

namespace ZenithFocus.Guard;

/// <summary>One change of the IL inside <see cref="GameMethod.Target"/>. Nothing else in the target changes.</summary>
public abstract class MethodEdit(MethodSpec target, string[] knownFingerprints) : HookedMethod(target, knownFingerprints)
{
    static readonly MethodInfo EditMethod =
        typeof(MethodEdit).GetMethod(nameof(Edit), BindingFlags.NonPublic | BindingFlags.Instance);

    ILHook _hook;
    volatile bool _inPlace;

    /// <summary>
    /// Edits of the target that were read and have nothing to do with ours. MonoMod starts from the original IL whenever
    /// an edit comes or goes and applies all of them in the order they came, so either one can be first.
    /// </summary>
    public ReviewedMethod[] AllowedEdits { get; set; } = [];

    /// <summary>Whether our edit is in the target's IL as it is now, with everyone else's edits.</summary>
    internal bool InPlace => _inPlace;

    /// <summary>
    /// Finds everything the edit needs and returns what is left to do, or null when something is missing. Only the returned
    /// action may change the IL, so there is no half an edit.
    /// </summary>
    protected abstract Action Plan(ILContext il, IReadOnlyList<MethodBase> otherEdits);

    /// <summary>Whether the original IL has the place for the edit. Changes nothing.</summary>
    internal bool HasPlace()
    {
        using var copy = new DynamicMethodDefinition(TargetMethod);
        using var context = new ILContext(copy.Definition);
        bool found = false;
        context.Invoke(il => found = Plan(il, []) != null);
        return found;
    }

    internal override bool Install()
    {
        _hook = new ILHook(TargetMethod, Edit, applyByDefault: false);
        _hook.Apply();
        return _inPlace;
    }

    internal override void Uninstall()
    {
        _hook?.Dispose();
        _hook = null;
    }

    internal bool Owns(ILHookInfo hook) => _hook != null && _hook.HookInfo == hook;

    /// <summary>Why an edit of the target is a problem, or None.</summary>
    internal PatchReason Judge(ILHookInfo hook) =>
        IsOurs(hook) ? PatchReason.None : ReviewedMethod.Judge(AllowedEdits, EditOrigin.Of(hook), PatchReason.ForeignIlEdit);

    /// <summary>Any edit of this kind, no matter which patch it belongs to.</summary>
    internal static bool IsOurs(ILHookInfo hook) => hook.ManipulatorMethod == EditMethod;

    // MonoMod runs this again whenever anyone adds or removes an IL hook on the target, inside that mod's own
    // call. An exception here would break the other mod's hook, so any problem means "leave the IL alone".
    void Edit(ILContext il)
    {
        _inPlace = false;
        try
        {
            // With someone else's edit present, step aside: they get to work on the original IL, and the
            // method stops calling us even before the applied event tells the manager.
            // MonoMod already holds the method's lock here, so the list can be read directly.
            var edits = DetourManager.GetDetourInfo(TargetMethod).ILHooks.ToArray();
            if (edits.Any(hook => Judge(hook) != PatchReason.None))
                return;
            if (Plan(il, [.. edits.Where(hook => !IsOurs(hook)).Select(hook => hook.ManipulatorMethod)]) is not { } change)
                return;
            change();
            _inPlace = true;
        }
        catch (Exception)
        {
        }
    }
}
