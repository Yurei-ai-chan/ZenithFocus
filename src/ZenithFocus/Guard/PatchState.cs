namespace ZenithFocus.Guard;

public enum PatchState
{
    /// <summary>Left out at load. Stays that way until mods are reloaded.</summary>
    NotInstalled,

    /// <summary>Waits until it may run. The original code runs, soon also without our hooks.</summary>
    Standby,
    Active,

    /// <summary>
    /// Turned off for the rest of the session. The original code runs, but the hooks are still there, until they can be
    /// moved safely.
    /// </summary>
    AutoDisabled,

    /// <summary>The same without the hooks.</summary>
    Removed,
}

/// <summary>Why a patch is not active. Names are part of the Mod.Call status text, so do not rename them.</summary>
public enum PatchReason
{
    None,
    // Waiting: goes away by itself or by a setting.
    TurnedOff,
    StillLoading,
    Multiplayer,
    // Not installed at load.
    SafeMode,
    TargetMissing,
    UnknownFingerprint,
    EditSiteNotUnique,
    ConflictingMod,
    // At load or later.
    DisabledByMod,
    ForeignIlEdit,
    ForeignDetour,
    ForeignSideEffect,
    CheckFailed,
    PatchException,
    HookLost,
    UncheckedModVersion,
}

public readonly record struct PatchStatus(string Id, PatchState State, PatchReason Reason, string Detail)
{
    /// <summary>The hooks are not moved any more in this session: <see cref="PatchManager.KeepHooks"/>.</summary>
    public bool HooksStay { get; init; }

    public override string ToString()
    {
        if (Reason == PatchReason.None)
            return State.ToString();
        return Detail == "" ? $"{State} ({Reason})" : $"{State} ({Reason}: {Detail})";
    }
}

/// <summary>The rules of the patch lifecycle, without any hooks, so they can be tested alone.</summary>
public static class PatchLifecycle
{
    public static bool CanMove(PatchState from, PatchState to) => (from, to) switch
    {
        (PatchState.NotInstalled, PatchState.Standby) => true,
        (PatchState.Standby, PatchState.Active or PatchState.AutoDisabled) => true,
        (PatchState.Active, PatchState.Standby or PatchState.AutoDisabled) => true,
        (PatchState.AutoDisabled, PatchState.Removed) => true,
        _ => false,
    };

    /// <summary>Returns None when an installed patch may run.</summary>
    public static PatchReason ReasonToWait(bool enabled, bool loadFinished, bool multiplayer, bool allowedInMultiplayer)
    {
        if (!enabled)
            return PatchReason.TurnedOff;
        if (!loadFinished)
            return PatchReason.StillLoading;
        return multiplayer && !allowedInMultiplayer ? PatchReason.Multiplayer : PatchReason.None;
    }
}
