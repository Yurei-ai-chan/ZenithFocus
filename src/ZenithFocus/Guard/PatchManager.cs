using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using MonoMod.RuntimeDetour;

namespace ZenithFocus.Guard;

public sealed record InstallOptions(bool SafeMode, bool AllowUnverifiedVersions, Func<string, bool> IsModLoaded);

/// <summary>
/// Installs patches, decides when they may run, and turns them off when something looks wrong.
/// When in doubt the original code runs.
/// </summary>
/// <remarks>
/// Lock order: _hookWork, then MonoMod's lock on a method, then _gate. MonoMod raises its events while it still
/// holds its lock, so no code may call into MonoMod while holding _gate.
/// </remarks>
/// <param name="mayMoveHooks">
/// Whether hooks can go in and out safely now, see <see cref="UpdateHooks"/>. Without it, that is up to the caller.
/// </param>
public sealed class PatchManager(Action<string> info, Action<string> warn, Func<bool> mayMoveHooks = null) : IDisposable
{
    readonly List<Patch> _patches = [];
    readonly object _hookWork = new();
    readonly object _gate = new();
    volatile bool _setupFinished;
    volatile bool _loadFinished;
    volatile bool _hooksOutdated;
    bool _multiplayer;
    bool _disposed;

    public void Register(Patch patch) => _patches.Add(patch);

    // ---- Loading ----

    /// <summary>
    /// Hooks go in while mods load, before callers can be compiled with the target inlined. MonoMod marks the target as
    /// "never inline" for good, so later the hooks can come out and go in again at any time. They only forward to the
    /// original until <see cref="FinishLoading"/>. Call this where hooks may move, see <see cref="UpdateHooks"/>.
    /// </summary>
    public void Install(InstallOptions options)
    {
        lock (_hookWork)
        {
            foreach (var patch in _patches)
            {
                var (reason, detail) = TryInstall(patch, options);
                if (reason == PatchReason.None)
                {
                    lock (_gate)
                    {
                        patch.HooksIn = !patch.AfterLoading;
                        Move(patch, PatchState.Standby, PatchReason.StillLoading);
                        Refresh(patch);
                    }
                    // Events are ignored before Standby, so look once more for hooks added in between.
                    CheckForeignHooks(patch);
                }
                else
                {
                    RemoveHooks(patch);
                    lock (_gate)
                        (patch.Reason, patch.Detail) = (reason, detail);
                }
            }
        }
    }

    /// <summary>
    /// Call after every mod has finished its setup, from any thread. Where hooks may not move, this only sets a flag: the
    /// next <see cref="UpdateHooks"/> starts the patches, and until then they say that mods are still loading.
    /// </summary>
    public void FinishLoading()
    {
        _setupFinished = true;
        UpdateHooks();
    }

    (PatchReason, string) TryInstall(Patch patch, InstallOptions options)
    {
        if (options.SafeMode)
            return (PatchReason.SafeMode, "");
        lock (_gate)
        {
            if (patch.BlockedBy != null)
                return (PatchReason.DisabledByMod, patch.BlockedBy);
            if (!patch.Enabled)
                return (PatchReason.TurnedOff, "");
        }
        if (patch.ConflictingMods.FirstOrDefault(options.IsModLoaded) is { } mod)
            return (PatchReason.ConflictingMod, mod);

        try
        {
            foreach (var method in patch.Hooked.Concat<GameMethod>(patch.Dependencies))
            {
                if (!method.Resolve())
                    return (PatchReason.TargetMissing, method is CallRedirect edit ? $"{edit.Target} or {edit.Callee}" : $"{method.Target}");
                string fingerprint = IlFingerprint.Compute(method.TargetMethod);
                if (!method.IsKnown(fingerprint) && !options.AllowUnverifiedVersions)
                    return (PatchReason.UnknownFingerprint, $"{method.Target} {fingerprint}");
            }
            if (patch.Edits.FirstOrDefault(edit => !edit.HasPlace()) is { } lost)
                return (PatchReason.EditSiteNotUnique, lost.Target.ToString());

            // Subscribe before looking, so that no hook can slip in between the two.
            Watch(patch);
            var foreign = FindForeignHook(patch);
            if (foreign.Reason != PatchReason.None)
                return foreign;

            return !patch.AfterLoading && InstallAll(patch.Needed) is { } problem ? (PatchReason.CheckFailed, problem) : (PatchReason.None, "");
        }
        catch (Exception e)
        {
            return (PatchReason.CheckFailed, e.GetType().Name);
        }
    }

    /// <summary>Returns what went wrong, or null.</summary>
    static string InstallAll(IEnumerable<HookedMethod> methods)
    {
        try
        {
            return methods.FirstOrDefault(method => !method.Install()) is { } failed ? $"{failed.Target} was not hooked" : null;
        }
        catch (Exception e)
        {
            return e.GetType().Name;
        }
    }

    // ---- Conditions that change while playing ----

    // A patch stops at once. It starts again with the next UpdateHooks, which first puts its hooks back.

    public void ApplySettings(Func<string, bool> isEnabled)
    {
        lock (_gate)
        {
            foreach (var patch in _patches)
            {
                patch.Enabled = isEnabled(patch.Switch);
                Refresh(patch);
            }
        }
    }

    /// <summary>
    /// Switches one patch, or all that share this switch, until the settings change or mods reload, so that both arms of a
    /// comparison can run in one session. Returns false for an unknown id.
    /// </summary>
    public bool SetEnabled(string id, bool enabled)
    {
        var patches = Behind(id);
        lock (_gate)
        {
            foreach (var patch in patches)
            {
                patch.Enabled = enabled;
                Refresh(patch);
            }
        }
        return patches.Count > 0;
    }

    List<Patch> Behind(string id) => _patches.FindAll(patch => patch.Id == id || patch.Switch == id);

    public void SetMultiplayer(bool multiplayer)
    {
        if (_multiplayer == multiplayer)
            return;
        lock (_gate)
        {
            _multiplayer = multiplayer;
            _patches.ForEach(Refresh);
        }
    }

    /// <summary>Another mod asked for this patch to be off. This wins over every setting until mods are reloaded.</summary>
    public bool Block(string id, string by)
    {
        var patches = Behind(id);
        if (patches.Count == 0)
            return false;
        lock (_gate)
        {
            foreach (var patch in patches)
            {
                patch.BlockedBy ??= by;
                Refresh(patch);
            }
        }
        info($"{id}: a mod asked to keep it off. {by}");
        return true;
    }

    /// <summary>
    /// Turns verify mode of one patch on or off. Returns false when the patch is unknown, has no such mode, is not running
    /// or when its hooks cannot be moved now: see <see cref="UpdateHooks"/>.
    /// </summary>
    public bool SetVerifying(string id, bool verifying)
    {
        var patch = _patches.Find(patch => patch.Id == id);
        if (patch?.SetVerifying == null)
            return false;
        lock (_hookWork)
        {
            bool mayMove = MayMoveHooks && !patch.HooksStay;
            if (!verifying)
            {
                patch.SetVerifying(false);
                // Otherwise they stay and only forward. They go when verify mode ends the next time, or with the patch.
                if (mayMove)
                    Uninstall(patch, patch.VerifyWraps);
                return true;
            }
            lock (_gate)
            {
                if (_disposed || !mayMove || patch.State != PatchState.Active)
                    return false;
            }
            if (InstallAll(patch.VerifyWraps) is { } problem)
            {
                TurnOff(patch, PatchReason.CheckFailed, problem);
                return false;
            }
            lock (_gate)
            {
                // Installing takes a moment, and any thread can turn a patch off.
                bool running = patch.State == PatchState.Active;
                patch.SetVerifying(running);
                return running;
            }
        }
    }

    /// <summary>For a patch that found out by itself that it must not run, for the rest of the session.</summary>
    public void TurnOff(Patch patch, PatchReason reason, string detail) => AutoDisable(patch, reason, detail);

    /// <summary>
    /// For exception filters in dispatchers: turns the patch off and returns false, so the exception travels on
    /// untouched. The original must not run again; the first half may already have had effects.
    /// The runtime treats a filter that throws as false, so a failure in here cannot replace the exception.
    /// </summary>
    public bool ReportException(Patch patch, Exception e)
    {
        // No message and no file names: both can contain local paths. tModLoader logs the message itself.
        if (AutoDisable(patch, PatchReason.PatchException, e.GetType().Name))
            warn(new StackTrace(e, fNeedFileInfo: false).ToString());
        return false;
    }

    /// <summary>Looks at all hooks again. Returns false when a patch had to be turned off.</summary>
    public bool RecheckHooks()
    {
        bool clean = true;
        foreach (var patch in _patches)
            clean &= CheckForeignHooks(patch);
        return clean;
    }

    // ---- Hooks in and out ----

    /// <summary>
    /// Puts hooks in and takes them out, so that they are only there while their patch runs. A method with hooks is
    /// slower even when they do nothing. Call this once per update, not from inside a hooked method. When other mods edit
    /// the same method too, it is compiled again, and Projectile.Damage takes about 0.1 s.
    /// </summary>
    /// <remarks>
    /// MonoMod does not wait for other threads. When one of them calls a method at the moment a hook on it goes in or out,
    /// the process can crash. That happened in 11 of 24 test runs with MonoMod alone, and in none when all calls came from
    /// the thread that moves the hooks. So hooks only move on the thread that runs the hooked methods, while no other
    /// thread runs the game's code: that is what mayMoveHooks has to answer. Until then everything waits, and patches are
    /// turned off by their flags alone. See <see cref="KeepHooks"/> for methods that other threads call anyway.
    /// </remarks>
    public void UpdateHooks()
    {
        // While mods load, everything stays in place until all of them are done.
        if (!_setupFinished || _loadFinished && !_hooksOutdated || !MayMoveHooks)
            return;
        bool first = !_loadFinished;
        if (first)
        {
            RecheckHooks();
            lock (_gate)
            {
                _loadFinished = true;
                _patches.ForEach(Refresh);
            }
        }
        MoveHooks();
        if (first)
            info(Summary());
    }

    bool MayMoveHooks => mayMoveHooks == null || mayMoveHooks();

    /// <summary>
    /// For a hook that was called from another thread than the game's own. From now on the hooks of this patch stay as
    /// they are until mods are reloaded, and it goes on and off by its flag alone.
    /// </summary>
    /// <remarks>
    /// Only a hook that is in place can notice this. Calls while the hooks are out are not seen, and the first call that is
    /// seen may already have come at the wrong moment. So this makes a crash less likely, it does not rule it out.
    /// </remarks>
    public void KeepHooks(Patch patch)
    {
        if (patch.HooksStay)
            return;
        lock (_gate)
        {
            if (patch.HooksStay)
                return;
            patch.HooksStay = true;
        }
        warn($"{patch.Id}: another thread called a hooked method. The hooks are not moved any more until mods are reloaded.");
    }

    void MoveHooks()
    {
        lock (_hookWork)
        {
            if (_disposed)
                return;
            _hooksOutdated = false;
            foreach (var patch in _patches)
            {
                bool mayRun, final;
                lock (_gate)
                {
                    mayRun = patch.State is PatchState.Standby or PatchState.Active && patch.Reason == PatchReason.None;
                    final = patch.State == PatchState.AutoDisabled;
                    if (patch.HooksStay || mayRun == patch.HooksIn && !final)
                        continue;
                    // From here on nothing can start the patch until its hooks are back.
                    patch.HooksIn = false;
                    if (final)
                        Move(patch, PatchState.Removed, patch.Reason, patch.Detail);
                }
                if (mayRun)
                {
                    Start(patch);
                    continue;
                }
                if (final)
                    RemoveHooks(patch);
                else
                    TakeOut(patch);
                info($"{patch.Id}: stopped. The original code runs without our hooks.");
            }
        }
    }

    void Start(Patch patch)
    {
        // Our events go on while the hooks are out, so this only finds a hook whose event got lost.
        if (!CheckForeignHooks(patch))
            return;
        if (InstallAll(patch.Needed) is { } problem)
        {
            TurnOff(patch, PatchReason.CheckFailed, problem);
            return;
        }
        lock (_gate)
        {
            patch.HooksIn = true;
            Refresh(patch);
        }
        info($"{patch.Id}: started.");
    }

    /// <summary>
    /// Takes all hooks out for good, also those that <see cref="KeepHooks"/> left alone: the code behind them goes away.
    /// Call this where hooks may move, see <see cref="UpdateHooks"/>.
    /// </summary>
    public void Dispose()
    {
        lock (_hookWork)
        {
            lock (_gate)
            {
                _disposed = true;
                _patches.ForEach(patch => patch.SetActive(false));
            }
            // tModLoader has normally undone our hooks already; removing them twice is harmless.
            _patches.ForEach(RemoveHooks);
        }
    }

    void RemoveHooks(Patch patch)
    {
        patch.Unsubscribe.ForEach(unsubscribe => unsubscribe());
        patch.Unsubscribe.Clear();
        TakeOut(patch);
    }

    void TakeOut(Patch patch)
    {
        patch.SetVerifying?.Invoke(false);
        Uninstall(patch, patch.Hooked);
    }

    void Uninstall(Patch patch, IEnumerable<HookedMethod> methods)
    {
        foreach (var method in methods)
        {
            try
            {
                method.Uninstall();
            }
            catch (Exception e)
            {
                // Undoing re-runs other mods' IL edits of the same method, and those may throw.
                warn($"{patch.Id}: could not remove the hook on {method.Target}: {e.GetType().Name}");
            }
        }
    }

    // ---- Status ----

    public PatchStatus? GetStatus(string id)
    {
        var patch = _patches.Find(patch => patch.Id == id);
        return patch == null ? null : StatusOf(patch);
    }

    public PatchStatus[] GetStatuses() => _patches.Select(StatusOf).ToArray();

    /// <summary>The patch was left out at load because it was off, so turning it on needs a reload.</summary>
    public bool NeedsReloadToEnable(string id) =>
        Behind(id).Select(StatusOf).Any(status => status is { State: PatchState.NotInstalled, Reason: PatchReason.TurnedOff });

    PatchStatus StatusOf(Patch patch)
    {
        lock (_gate)
            return new PatchStatus(patch.Id, patch.State, patch.Reason, patch.Detail) { HooksStay = patch.HooksStay };
    }

    /// <summary>For /stlab threads: the methods whose hooks can come and go during the game.</summary>
    internal (string Patch, MethodInfo Method)[] GetHookedMethods()
    {
        lock (_gate)
        {
            return _patches.Where(patch => patch.State != PatchState.NotInstalled)
                .SelectMany(patch => patch.Hooked.Select(hooked => (patch.Id, (MethodInfo)hooked.TargetMethod))).Distinct().ToArray();
        }
    }

    string Summary()
    {
        var statuses = GetStatuses();
        int active = statuses.Count(status => status.State == PatchState.Active);
        return $"Patches active: {active}/{statuses.Length}. "
            + string.Join("; ", statuses.Select(status => $"{status.Id}: {status}"));
    }

    // ---- State changes. All of these expect _gate to be held. ----

    void Refresh(Patch patch)
    {
        if (_disposed || patch.State is not (PatchState.Standby or PatchState.Active))
            return;
        if (patch.BlockedBy != null)
        {
            Move(patch, PatchState.AutoDisabled, PatchReason.DisabledByMod, patch.BlockedBy);
            return;
        }
        var wait = PatchLifecycle.ReasonToWait(patch.Enabled, _loadFinished, _multiplayer, patch.AllowedInMultiplayer);
        Move(patch, wait == PatchReason.None && patch.HooksIn ? PatchState.Active : PatchState.Standby, wait);
    }

    void Move(Patch patch, PatchState to, PatchReason reason, string detail = "")
    {
        if (patch.State != to && !PatchLifecycle.CanMove(patch.State, to))
            throw new InvalidOperationException($"{patch.Id}: {patch.State} -> {to}");
        patch.SetActive(to == PatchState.Active);
        (patch.State, patch.Reason, patch.Detail) = (to, reason, detail);
        _hooksOutdated = true;
    }

    // ---- Other mods' hooks ----

    bool AutoDisable(Patch patch, PatchReason reason, string detail)
    {
        lock (_gate)
        {
            if (_disposed || patch.State is not (PatchState.Standby or PatchState.Active))
                return false;
            Move(patch, PatchState.AutoDisabled, reason, detail);
            patch.SetVerifying?.Invoke(false);
        }
        // tModLoader undoes our hooks at every mod unload, so losing them is not worth a warning.
        var log = reason == PatchReason.HookLost ? info : warn;
        log($"{patch.Id}: turned off for this session, the original code runs. {reason}: {detail}");
        return true;
    }

    bool CheckForeignHooks(Patch patch)
    {
        lock (_gate)
        {
            if (patch.State is not (PatchState.Standby or PatchState.Active))
                return true;
        }
        PatchReason reason;
        string detail;
        try
        {
            (reason, detail) = FindForeignHook(patch);
        }
        catch (Exception e)
        {
            (reason, detail) = (PatchReason.CheckFailed, e.GetType().Name);
        }
        return reason == PatchReason.None || !AutoDisable(patch, reason, detail);
    }

    /// <summary>
    /// Plain hooks on the edited caller are fine: they wrap around us. Edits of the caller that nobody has read, and any
    /// hook on the original we may bypass, are not. What is fine on a dependency is up to the dependency.
    /// </summary>
    (PatchReason Reason, string Detail) FindForeignHook(Patch patch)
    {
        foreach (var edit in patch.Edits)
        {
            var target = DetourManager.GetDetourInfo(edit.TargetMethod);
            using (target.WithLock())
            {
                foreach (var hook in target.ILHooks)
                {
                    if (edit.Judge(hook) is not PatchReason.None and var reason)
                        return (reason, Describe(reason, edit.Target, EditOrigin.Of(hook)));
                }
                if (patch.HooksIn && !edit.InPlace)
                    return (PatchReason.EditSiteNotUnique, edit.Target.ToString());
            }

            if (edit is not CallRedirect { AsksCallee: false } redirect)
                continue;
            var callee = DetourManager.GetDetourInfo(redirect.CalleeMethod);
            using (callee.WithLock())
            {
                foreach (var hook in callee.ILHooks)
                {
                    if (!MethodEdit.IsOurs(hook))
                        return (PatchReason.ForeignIlEdit, Describe(redirect.Callee, hook.ManipulatorMethod));
                }
                foreach (var hook in callee.Detours)
                {
                    if (!IsOurs(hook))
                        return (PatchReason.ForeignDetour, Describe(redirect.Callee, hook.Entry));
                }
            }
        }
        foreach (var dependency in patch.Dependencies)
        {
            var method = DetourManager.GetDetourInfo(dependency.TargetMethod);
            using (method.WithLock())
            {
                foreach (var hook in method.ILHooks)
                {
                    if (!MethodEdit.IsOurs(hook))
                        return (PatchReason.ForeignIlEdit, Describe(dependency.Target, hook.ManipulatorMethod));
                }
                foreach (var hook in method.Detours)
                {
                    if (Judge(dependency, hook) is not PatchReason.None and var reason)
                        return (reason, Describe(reason, dependency.Target, hook.Entry));
                }
            }
        }
        return (PatchReason.None, "");
    }

    PatchReason Judge(Dependency dependency, DetourInfo hook) => IsOurs(hook) ? PatchReason.None : dependency.Judge(hook);

    bool IsOurs(DetourInfo hook) => _patches.Exists(patch => patch.Owns(hook));

    /// <summary>Mods may hook at any time, for example on entering a world, so one look is not enough.</summary>
    void Watch(Patch patch)
    {
        // These handlers run inside the other mod's hook call, under MonoMod's lock: only flags may change here.
        foreach (var edit in patch.Edits)
        {
            Action<ILHookInfo> edited = hook =>
            {
                if (edit.Judge(hook) is not PatchReason.None and var reason)
                    AutoDisable(patch, reason, Describe(reason, edit.Target, EditOrigin.Of(hook)));
                else if (patch.HooksIn && !edit.InPlace)
                    AutoDisable(patch, PatchReason.EditSiteNotUnique, edit.Target.ToString());
            };
            Action<ILHookInfo> undone = hook =>
            {
                if (patch.HooksIn && edit.Owns(hook))
                    AutoDisable(patch, PatchReason.HookLost, edit.Target.ToString());
            };
            var target = DetourManager.GetDetourInfo(edit.TargetMethod);
            target.ILHookApplied += edited;
            target.ILHookUndone += undone;
            patch.Unsubscribe.Add(() =>
            {
                target.ILHookApplied -= edited;
                target.ILHookUndone -= undone;
            });
        }

        foreach (var redirect in patch.Redirects.Where(redirect => !redirect.AsksCallee))
        {
            Action<ILHookInfo> calleeEdited = hook =>
            {
                if (!MethodEdit.IsOurs(hook))
                    AutoDisable(patch, PatchReason.ForeignIlEdit, Describe(redirect.Callee, hook.ManipulatorMethod));
            };
            Action<DetourInfo> calleeDetoured = hook =>
            {
                if (!IsOurs(hook))
                    AutoDisable(patch, PatchReason.ForeignDetour, Describe(redirect.Callee, hook.Entry));
            };

            var callee = DetourManager.GetDetourInfo(redirect.CalleeMethod);
            callee.ILHookApplied += calleeEdited;
            callee.DetourApplied += calleeDetoured;
            patch.Unsubscribe.Add(() =>
            {
                callee.ILHookApplied -= calleeEdited;
                callee.DetourApplied -= calleeDetoured;
            });
        }

        // The hooks of verify mode are left out: they come and go while the patch runs.
        foreach (var wrap in patch.Wraps)
        {
            Action<DetourInfo> undone = hook =>
            {
                if (patch.HooksIn && wrap.Owns(hook))
                    AutoDisable(patch, PatchReason.HookLost, wrap.Target.ToString());
            };
            var target = DetourManager.GetDetourInfo(wrap.TargetMethod);
            target.DetourUndone += undone;
            patch.Unsubscribe.Add(() => target.DetourUndone -= undone);
        }

        foreach (var dependency in patch.Dependencies)
        {
            Action<ILHookInfo> edited = hook =>
            {
                if (!MethodEdit.IsOurs(hook))
                    AutoDisable(patch, PatchReason.ForeignIlEdit, Describe(dependency.Target, hook.ManipulatorMethod));
            };
            Action<DetourInfo> detoured = hook =>
            {
                if (Judge(dependency, hook) is not PatchReason.None and var reason)
                    AutoDisable(patch, reason, Describe(reason, dependency.Target, hook.Entry));
            };
            var method = DetourManager.GetDetourInfo(dependency.TargetMethod);
            method.ILHookApplied += edited;
            method.DetourApplied += detoured;
            patch.Unsubscribe.Add(() =>
            {
                method.ILHookApplied -= edited;
                method.DetourApplied -= detoured;
            });
        }
    }

    static string Describe(MethodSpec method, MethodBase hook) =>
        $"{method} <- {hook?.DeclaringType?.Assembly.GetName().Name ?? "unknown"}";

    string Describe(PatchReason reason, MethodSpec method, MethodBase hook)
    {
        if (reason != PatchReason.UncheckedModVersion)
            return Describe(method, hook);
        // The player needs to know which mod it is, whoever reviews the new version needs the rest.
        info($"{Describe(method, hook)}: fingerprint of {hook.DeclaringType}.{hook.Name} now {ReviewedMethod.Fingerprint(hook) ?? "none"}");
        return hook.DeclaringType.Assembly.GetName().Name;
    }
}
