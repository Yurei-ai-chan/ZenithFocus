using System;
using System.Collections.Generic;
using System.Linq;
using MonoMod.RuntimeDetour;

namespace ZenithFocus.Guard;

/// <summary>What a patch changes and under which conditions. The state fields belong to <see cref="PatchManager"/>.</summary>
public sealed class Patch(string id, CallRedirect[] redirects, Action<bool> setActive)
{
    public string Id => id;

    /// <summary>What the player turns on and off. Several patches can share one, and each still runs without the others.</summary>
    public string Switch { get => _switch ?? id; init => _switch = value; }

    readonly string _switch;

    internal CallRedirect[] Redirects => redirects;

    /// <summary>Changes of a method that are more than one redirected call.</summary>
    public MethodEdit[] MoreEdits { get; init; } = [];

    internal IEnumerable<MethodEdit> Edits => [.. redirects, .. MoreEdits];

    /// <summary>
    /// In the order they go in, before the redirects. An edited method is compiled again right away, so a method it calls
    /// has to be hooked by then, or it may be inlined.
    /// </summary>
    public Wrap[] Wraps { get; init; } = [];

    /// <summary>Methods the patch counts on without editing them. A wrapped method can be listed here as well.</summary>
    public Dependency[] Dependencies { get; init; } = [];

    /// <summary>
    /// Turns verify mode on or off: the patch then compares its decisions with the game instead of acting on them.
    /// Null when the patch has no such mode. May only change flags: it can run inside another mod's hook call.
    /// </summary>
    public Action<bool> SetVerifying { get; init; }

    /// <summary>Extra hooks that are only in place during verify mode.</summary>
    public Wrap[] VerifyWraps { get; init; } = [];

    /// <summary>Writes the one field the dispatchers read on every call.</summary>
    internal Action<bool> SetActive => setActive;

    /// <summary>Internal names of mods this patch must not run with.</summary>
    public string[] ConflictingMods { get; init; } = [];

    public bool AllowedInMultiplayer { get; init; }

    /// <summary>
    /// The hooks only go in once every mod has finished loading, because the edits need what is known by then. Not for a
    /// target that can be inlined: see <see cref="PatchManager.Install"/>.
    /// </summary>
    public bool AfterLoading { get; init; }

    internal PatchState State;
    internal PatchReason Reason;
    internal string Detail = "";
    internal bool Enabled;
    internal string BlockedBy;

    /// <summary>
    /// The hooks are in place and stay there. A patch can only be active while this is set. It is cleared before the
    /// hooks come out, so whoever sees one of them go while it is set knows that it was not us.
    /// </summary>
    internal volatile bool HooksIn;

    /// <summary>Another thread calls a hooked method, so moving the hooks is not safe: <see cref="PatchManager.KeepHooks"/>.</summary>
    internal volatile bool HooksStay;

    internal readonly List<Action> Unsubscribe = [];

    /// <summary>What has to be hooked for the patch to run.</summary>
    internal IEnumerable<HookedMethod> Needed => [.. Wraps, .. Edits];

    internal IEnumerable<HookedMethod> Hooked => [.. Needed, .. VerifyWraps];

    internal bool Owns(DetourInfo hook) => Wraps.Any(wrap => wrap.Owns(hook)) || VerifyWraps.Any(wrap => wrap.Owns(hook));
}
