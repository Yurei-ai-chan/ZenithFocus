using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using MonoMod.RuntimeDetour;
using MonoMod.Utils;
using ZenithFocus.Guard;

namespace GuardTests;

/// <summary>Lives in the main context, like the game: hooks come and go, it stays.</summary>
static class StayingTarget
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Outer(int[] log) => Inner(log);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Inner(int[] log) => log[0]++;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Wrapped(int[] log) => log[2]++;
}

/// <summary>Runs in a copy of this assembly that can be unloaded, like a mod.</summary>
static class ModCopy
{
    static volatile bool _active;
    static PatchManager _guard;
    static Patch _patch;
    static Action<int[]> _original;

    public static void Load(Type target)
    {
        var callee = new MethodSpec(target, nameof(StayingTarget.Inner), true, typeof(void), typeof(int[]));
        var wrapped = new MethodSpec(target, nameof(StayingTarget.Wrapped), true, typeof(void), typeof(int[]));
        _original = callee.Find().CreateDelegate<Action<int[]>>();
        _guard = new PatchManager(_ => { }, _ => { });
        _patch = new Patch("copy",
        [
            new CallRedirect(new MethodSpec(target, nameof(StayingTarget.Outer), true, typeof(void), typeof(int[])), callee, ((Action<int[]>)Dispatch).Method),
        ],
        active => _active = active)
        {
            Wraps = [new Wrap(wrapped, ((Action<Action<int[]>, int[]>)Around).Method)],
            Dependencies = [new Dependency(wrapped)],
            VerifyWraps = [new Wrap(callee, ((Action<Action<int[]>, int[]>)Around).Method)],
            SetVerifying = _ => { },
        };
        _guard.Register(_patch);
        _guard.ApplySettings(_ => true);
        _guard.Install(new InstallOptions(false, true, _ => false));
        _guard.FinishLoading();
        Check.Equal(PatchState.Active, _guard.GetStatus("copy").Value.State, "copy state");
        Check.True(_guard.SetVerifying("copy", true) && _guard.SetVerifying("copy", false), "verify mode came and went");
    }

    public static void Unload() => _guard.Dispose();

    static void Around(Action<int[]> original, int[] log)
    {
        log[3]++;
        original(log);
    }

    static void Dispatch(int[] log)
    {
        if (_active)
            log[1]++;
        try
        {
            _original(log);
        }
        catch (Exception e) when (_guard.ReportException(_patch, e))
        {
        }
    }
}

static class UnloadTests
{
    public static void Reloading_uses_the_new_copy_and_frees_the_old_one()
    {
        var copies = Enumerable.Range(0, 3).Select(_ => LoadRunUnload()).ToArray();
        for (int i = 0; i < 20 && copies.Any(copy => copy.IsAlive); i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Check.Equal(0, copies.Count(copy => copy.IsAlive), "copies still in memory");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference LoadRunUnload()
    {
        var context = new AssemblyLoadContext("mod copy", isCollectible: true);
        var assembly = context.LoadFromAssemblyPath(typeof(ModCopy).Assembly.Location);
        var copy = assembly.GetType(typeof(ModCopy).FullName);
        Check.True(copy != typeof(ModCopy), "must be a separate copy");

        copy.GetMethod(nameof(ModCopy.Load)).Invoke(null, [typeof(StayingTarget)]);
        var log = new int[4];
        StayingTarget.Outer(log);
        StayingTarget.Wrapped(log);
        Check.Equal("1 1 1 1", string.Join(" ", log), "originals and this copy's dispatcher and wrap, once each");

        // The order tModLoader uses: undo the mod's hooks, Mod.Unload, then clear MonoMod's reflection caches.
        var info = DetourManager.GetDetourInfo(typeof(StayingTarget).GetMethod(nameof(StayingTarget.Outer)));
        foreach (var hook in info.ILHooks.Where(hook => hook.ManipulatorMethod.DeclaringType.Assembly == assembly).ToArray())
            hook.Undo();
        var wrapInfo = DetourManager.GetDetourInfo(typeof(StayingTarget).GetMethod(nameof(StayingTarget.Wrapped)));
        foreach (var hook in wrapInfo.Detours.Where(hook => hook.Entry.DeclaringType.Assembly == assembly).ToArray())
            hook.Undo();
        copy.GetMethod(nameof(ModCopy.Unload)).Invoke(null, null);
        foreach (string cache in new[] { "AssemblyCache", "AssembliesCache", "ResolveReflectionCache" })
            ((IDictionary)typeof(ReflectionHelper).GetField(cache, BindingFlags.NonPublic | BindingFlags.Static).GetValue(null)).Clear();

        StayingTarget.Outer(log);
        StayingTarget.Wrapped(log);
        Check.Equal("2 1 2 1", string.Join(" ", log), "only the originals after unloading");
        context.Unload();
        return new WeakReference(context);
    }
}
