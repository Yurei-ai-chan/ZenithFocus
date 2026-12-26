using System;
using System.Reflection;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;

namespace ZenithFocus.Guard;

/// <summary>Whose edit it is, also when a library made the hook for the mod.</summary>
/// <remarks>
/// Luminance puts every edit of every mod in through the same method, which only calls the one the mod gave it. So that method
/// says nothing about what the edit does, and must never count as read itself.
/// </remarks>
internal static class EditOrigin
{
    const BindingFlags Own = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    // Luminance 1.0.14
    static readonly ReviewedMethod Luminance = new("Luminance", "Luminance.Core.Hooking.ManagedILEdit", "SubscriptionWrapper", "4F9C84E9C52CC6E383831A4C31CA10DC");

    // MonoMod only shows the method, not the object it runs on.
    static readonly FieldInfo Hook = typeof(ILHookInfo).GetField("hook", Own);
    static readonly FieldInfo Manipulator = Hook?.FieldType.GetField("Manip", Own);

    /// <summary>
    /// The method of the mod. When it cannot be found, the one MonoMod knows, which nobody has read. Runs inside other mods'
    /// hook calls and asks MonoMod nothing about hooks.
    /// </summary>
    public static MethodBase Of(ILHookInfo hook)
    {
        var known = hook.ManipulatorMethod;
        if (!Luminance.Is(known))
            return known;
        try
        {
            var edit = ((ILContext.Manipulator)Manipulator.GetValue(Hook.GetValue(hook))).Target;
            var inner = (Delegate)edit.GetType().GetProperty("EditingFunction", Own).GetValue(edit);
            return inner.GetInvocationList().Length == 1 ? inner.Method : known;
        }
        catch (Exception)
        {
            return known;
        }
    }
}
