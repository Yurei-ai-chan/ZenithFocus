using MonoMod.RuntimeDetour;

namespace ZenithFocus.Guard;

/// <summary>
/// A method the patch does not edit, but whose behavior it counts on. The code must be the code we tested with, and no
/// other mod may change it except as listed here.
/// </summary>
public sealed class Dependency(MethodSpec target, params string[] knownFingerprints) : GameMethod(target, knownFingerprints)
{
    /// <summary>Can shrink until loading has finished: some hooks are only harmless if we know what they apply to.</summary>
    public ReviewedMethod[] AllowedHooks { get; set; } = [];

    /// <summary>Why another mod's hook is a problem, or None.</summary>
    internal PatchReason Judge(DetourInfo hook) => ReviewedMethod.Judge(AllowedHooks, hook.Entry, PatchReason.ForeignDetour);
}
