using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using ZenithFocus.Guard;
using Terraria;
using Terraria.ModLoader;

namespace ZenithFocus.Adapters.V144;

/// <summary>
/// A patch that changes nothing: every path calls the original. It exercises the guard on the hook points the first
/// real patch will use, and shows what the hooks themselves cost.
/// </summary>
// Without NoJIT, a tModLoader update that drops one of these methods would fail the whole mod in the load-time JIT.
// This way the guard reports "TargetMissing" and the game loads.
[NoJIT]
internal static class NullProbe
{
    public const string Id = "null-probe";

    // The only thing the hot path reads. No initializer: that would add a static constructor check to every call.
    static volatile bool _active;

    static PatchManager _guard;
    static Patch _patch;

    public static Patch Create(PatchManager guard)
    {
        _guard = guard;
        _patch = new Patch(Id,
        [
            new CallRedirect(
                target: new MethodSpec(typeof(NPC), "VanillaAI", false, typeof(void)),
                callee: new MethodSpec(typeof(NPC), "VanillaAI_Inner", false, typeof(void)),
                dispatcher: ((Action<NPC>)NpcAi).Method,
                "DD539E1BBA82CC93B4B32C2ABB3A0F0D"), // tModLoader 1.4.4.9, build 2026.10.3.1
            new CallRedirect(
                target: new MethodSpec(typeof(ProjectileLoader), "ProjectileAI", true, typeof(void), typeof(Projectile)),
                callee: new MethodSpec(typeof(Projectile), "VanillaAI", false, typeof(void)),
                dispatcher: ((Action<Projectile>)ProjectileAi).Method,
                "AA446F99EF86A8124B8D7CD069B37FDB"), // tModLoader 1.4.4.9, build 2026.10.3.1
        ],
        setActive: active => _active = active);
        return _patch;
    }

    public static void Clear()
    {
        _active = false;
        _guard = null;
        _patch = null;
    }

    static void NpcAi(NPC npc)
    {
        if (!Program.IsMainThread)
            _guard.KeepHooks(_patch);
        if (_active)
            WatchedNpcAi(npc);
        else
            VanillaAiInner(npc);
    }

    static void ProjectileAi(Projectile projectile)
    {
        if (!Program.IsMainThread)
            _guard.KeepHooks(_patch);
        if (_active)
            WatchedProjectileAi(projectile);
        else
            projectile.VanillaAI();
    }

    // The try blocks live here because ProjectileAI calls with a value left on the stack, where IL allows no try.
    static void WatchedNpcAi(NPC npc)
    {
        try
        {
            VanillaAiInner(npc);
        }
        catch (Exception e) when (_guard.ReportException(_patch, e))
        {
            // Never entered: the filter returns false.
        }
    }

    static void WatchedProjectileAi(Projectile projectile)
    {
        try
        {
            projectile.VanillaAI();
        }
        catch (Exception e) when (_guard.ReportException(_patch, e))
        {
        }
    }

    // Direct call to a private method, resolved by the runtime. This is not P/Invoke.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "VanillaAI_Inner")]
    static extern void VanillaAiInner(NPC npc);
}
