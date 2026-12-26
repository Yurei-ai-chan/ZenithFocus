using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using ZenithFocus.Guard;

namespace GuardTests;

// Same shapes as NPC.VanillaAI and ProjectileLoader.ProjectileAI.

sealed class FakeNpc
{
    public int InnerCalls;
    public int Cleanups;
    public Exception Throws;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void VanillaAI()
    {
        try
        {
            VanillaAI_Inner();
        }
        finally
        {
            Cleanups++;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void VanillaAI_Inner()
    {
        InnerCalls++;
        if (Throws != null)
            throw Throws;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void CallsInnerTwice()
    {
        VanillaAI_Inner();
        VanillaAI_Inner();
    }
}

sealed class FakeProjectile
{
    public int Type = 1;
    public int AiType;
    public int TypeSeenByAi;
    public int InnerCalls;
    public int AfterCalls;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void VanillaAI()
    {
        InnerCalls++;
        TypeSeenByAi = Type;
    }
}

static class FakeProjectileLoader
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ProjectileAI(FakeProjectile projectile)
    {
        int type = projectile.Type;
        bool useAiType = projectile != null && projectile.AiType > 0;
        if (useAiType)
            projectile.Type = projectile.AiType;
        projectile.VanillaAI();
        if (useAiType)
            projectile.Type = type;
        projectile.AfterCalls++;
    }
}

/// <summary>The fake counterpart of Adapters/V144/NullProbe.</summary>
sealed class FakePatch : IDisposable
{
    public const string Id = "fake";

    static volatile bool _active;
    static PatchManager _guard;
    static Patch _patch;
    static int _thread;
    static int _dispatched;
    static int _watched;

    public readonly List<string> Log = [];
    public readonly PatchManager Guard;
    public bool LogThrows;

    public static readonly MethodSpec NpcTarget = new(typeof(FakeNpc), "VanillaAI", false, typeof(void));
    public static readonly MethodSpec NpcCallee = new(typeof(FakeNpc), "VanillaAI_Inner", false, typeof(void));
    public static readonly MethodSpec ProjectileTarget =
        new(typeof(FakeProjectileLoader), "ProjectileAI", true, typeof(void), typeof(FakeProjectile));
    public static readonly MethodSpec ProjectileCallee = new(typeof(FakeProjectile), "VanillaAI", false, typeof(void));
    public static readonly MethodInfo NpcDispatcher = ((Action<FakeNpc>)NpcAi).Method;

    /// <summary>The thread that creates it is the main thread of this game.</summary>
    public FakePatch(bool allowedInMultiplayer = false, string[] conflicts = null, CallRedirect[] redirects = null, Func<bool> mayMoveHooks = null)
    {
        _dispatched = _watched = 0;
        _thread = Environment.CurrentManagedThreadId;
        Guard = _guard = new PatchManager(AddLog, AddLog, mayMoveHooks);
        redirects ??=
        [
            new CallRedirect(NpcTarget, NpcCallee, NpcDispatcher, IlFingerprint.Compute(NpcTarget.Find())),
            new CallRedirect(ProjectileTarget, ProjectileCallee, ((Action<FakeProjectile>)ProjectileAi).Method,
                IlFingerprint.Compute(ProjectileTarget.Find())),
        ];
        _patch = new Patch(Id, redirects, active => _active = active)
        {
            AllowedInMultiplayer = allowedInMultiplayer,
            ConflictingMods = conflicts ?? [],
        };
        Guard.Register(_patch);
    }

    public int Dispatched => _dispatched;

    public int Watched => _watched;

    public bool FlagIsSet => _active;

    public PatchStatus Status => Guard.GetStatus(Id).Value;

    public FakePatch Install(bool enabled = true, bool safeMode = false, bool allowUnverified = false, string loadedMod = null)
    {
        Guard.ApplySettings(_ => enabled);
        Guard.Install(new InstallOptions(safeMode, allowUnverified, name => name == loadedMod));
        return this;
    }

    public FakePatch InstallAndFinish()
    {
        Install();
        Guard.FinishLoading();
        Expect(PatchState.Active, PatchReason.None);
        return this;
    }

    public void Expect(PatchState state, PatchReason reason)
    {
        Check.Equal((state, reason), (Status.State, Status.Reason), "status");
        Check.Equal(state == PatchState.Active, _active, "flag");
    }

    public void Dispose() => Guard.Dispose();

    void AddLog(string line)
    {
        if (LogThrows)
            throw new InvalidOperationException("log");
        lock (Log)
            Log.Add(line);
    }

    static void NpcAi(FakeNpc npc)
    {
        System.Threading.Interlocked.Increment(ref _dispatched);
        if (Environment.CurrentManagedThreadId != _thread)
            _guard.KeepHooks(_patch);
        if (_active)
            WatchedNpcAi(npc);
        else
            VanillaAiInner(npc);
    }

    static void ProjectileAi(FakeProjectile projectile)
    {
        System.Threading.Interlocked.Increment(ref _dispatched);
        projectile.VanillaAI();
    }

    static void WatchedNpcAi(FakeNpc npc)
    {
        System.Threading.Interlocked.Increment(ref _watched);
        try
        {
            VanillaAiInner(npc);
        }
        catch (Exception e) when (_guard.ReportException(_patch, e))
        {
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "VanillaAI_Inner")]
    static extern void VanillaAiInner(FakeNpc npc);
}
