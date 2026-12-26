using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ZenithFocus.Guard;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.Core;

namespace ZenithFocus.Adapters.Calamity;

/// <summary>
/// Twice per frame Infernum looks for projectiles that one of three rare weapons wants drawn as shadows. For every projectile
/// it first searches what all mods attached to it until it finds its own part, which is always there. This hands that search
/// a list with Infernum's entry only. The rest of Infernum's code runs as it is.
/// </summary>
/// <remarks>
/// The answer stays the same: the search asks one entry after the other and says yes at the first one that leads to
/// Infernum's part. An entry leads to what lies in its own slot of the projectile, so only Infernum's entry does, and the
/// others can only say no. That holds when the entry is in the list for this type of projectile and the projectile has all
/// slots. Whether Infernum's slot is filled is still up to the search. Everything else gets the full list.
/// </remarks>
// NoJIT: see NullProbe.
[NoJIT]
internal static class ShadowScan
{
    public const string Id = "shadow-scan";

    const string ModName = "InfernumMode";

    sealed class State
    {
        public volatile bool Active;
        public volatile bool Verifying;

        /// <summary>Infernum's entry, alone in a list.</summary>
        public GlobalProjectile[] Own = [];

        /// <summary>For each type of projectile, whether the entry is in its list.</summary>
        public bool[] Listed = [];

        public int Slots;

        /// <summary>Verify mode wants the answer of the full search.</summary>
        public bool Full;

        public long Skipped, Searched, Verified, Mismatched;
    }

    // InfernumMode 2.0.1.35
    const string HelperIl = "1EB7E9248A72602CE32B0D30E696886B";

    // tModLoader 1.4.4.9, build 2026.10.3.1
    const string GlobalsIl = "95B69518DF7AAAFDCF563BCBDAD139E2";
    const string ConstructorIl = "723B856C8ACB97330D34E07E2FE1BC2A";
    const string MoveNextIl = "A326F10369DADA1F27E925F77CAFB288";
    const string GetGlobalsForTypeIl = "744E1F1F8D7B11CAE3B42AEF1501F82B";
    const string InstanceIl = "615906C041DA9FBDBA5043422B96E0FF";
    const string TryGetGlobalIl = "E1F58CCE111A998C73A64571CDFA389B";

    static State _state;
    static PatchManager _guard;
    static Patch _patch;
    static Type _part;

    /// <summary>Searches with Infernum's entry only.</summary>
    public static long Skipped => _state?.Skipped ?? 0;

    /// <summary>In the order of the text Status.ShadowScanCounts.</summary>
    public static object[] Counts => [_state.Skipped, _state.Searched, _state.Verified, _state.Mismatched];

    public static bool Verifying => _state is { Verifying: true };

    /// <summary>Returns null when the mod is not loaded. Not before Mod.Load, see <see cref="IdleOutline"/>.</summary>
    /// <param name="codeOf">The code of a loaded mod, or null.</param>
    public static Patch Create(PatchManager guard, Func<string, Assembly> codeOf)
    {
        if (codeOf(ModName) is not { } code)
            return null;

        var state = _state = new State();
        _guard = guard;
        _part = code.GetType("InfernumMode.Core.GlobalInstances.GlobalProjectileOverrides");
        var system = code.GetType("InfernumMode.Common.Graphics.ScreenEffects.ShadowIllusionDrawSystem");
        // A class without this method makes the guard say that it is missing.
        var owner = _part == null || system == null ? typeof(ShadowScan) : system;
        var search = new MethodSpec(owner, "<DrawShadowProjectiles>g__hasInfernumGlobalProj|19_0", true, typeof(bool), typeof(Projectile));
        var globals = new MethodSpec(typeof(Projectile), "get_Globals", false, typeof(EntityGlobalsEnumerator<GlobalProjectile>));
        var generic = Type.MakeGenericMethodParameter(0);

        _patch = new Patch(Id,
            [new CallRedirect(search, globals, typeof(ShadowScan).GetMethod(nameof(Globals), BindingFlags.Static | BindingFlags.NonPublic), HelperIl)],
            active => state.Active = active)
        {
            // How the search gets from an entry to its part.
            Dependencies =
            [
                new Dependency(globals, GlobalsIl),
                new Dependency(new MethodSpec(typeof(EntityGlobalsEnumerator<GlobalProjectile>), ".ctor", false, typeof(void), typeof(IEntityWithGlobals<GlobalProjectile>)), ConstructorIl),
                new Dependency(new MethodSpec(typeof(EntityGlobalsEnumerator<GlobalProjectile>), "MoveNext", false, typeof(bool)), MoveNextIl),
                new Dependency(new MethodSpec(typeof(GlobalTypeLookups<GlobalProjectile>), "GetGlobalsForType", true, typeof(GlobalProjectile[]), typeof(int)), GetGlobalsForTypeIl),
                new Dependency(new MethodSpec(typeof(GlobalType<Projectile, GlobalProjectile>), "Instance", false, typeof(GlobalProjectile), typeof(Projectile)), InstanceIl),
                new Dependency(new MethodSpec(typeof(GlobalType<GlobalProjectile>), "TryGetGlobal", true, typeof(bool),
                    typeof(int), typeof(ReadOnlySpan<GlobalProjectile>), generic, generic.MakeByRefType()) { TypeArguments = [typeof(GlobalProjectile)] }, TryGetGlobalIl),
            ],
            VerifyWraps = [new Wrap(search, ((Func<Func<Projectile, bool>, Projectile, bool>)SearchBothWays).Method, HelperIl)],
            SetVerifying = verifying => state.Verifying = verifying,
        };
        return _patch;
    }

    public static void Clear()
    {
        _state = null;
        _guard = null;
        _patch = null;
        _part = null;
    }

    /// <summary>Finds Infernum's entry. Call after every mod has finished its setup, before the patch can run.</summary>
    public static void FindEntry()
    {
        if (_guard?.GetStatus(Id) is not { State: PatchState.Standby })
            return;
        try
        {
            if (FindEntry(_state, GlobalList<GlobalProjectile>.Globals, ContentSamples.ProjectilesByType.Values) is { } problem)
                _guard.TurnOff(_patch, PatchReason.CheckFailed, problem);
        }
        catch (Exception e)
        {
            _guard.TurnOff(_patch, PatchReason.CheckFailed, e.GetType().Name);
        }
    }

    /// <summary>Returns what is wrong, or null.</summary>
    static string FindEntry(State state, GlobalProjectile[] entries, IEnumerable<Projectile> samples)
    {
        // The search also says yes to a class that inherits from Infernum's.
        var own = entries.Where(_part.IsInstanceOfType).ToArray();
        if (own.Length != 1)
            return $"{own.Length} globals are a {_part.Name}";
        int slot = own[0].PerEntityIndex;
        // A mod can put any object it likes into the slot of its own entry.
        foreach (var sample in samples)
        {
            ReadOnlySpan<GlobalProjectile> parts = sample.EntityGlobals;
            for (int i = 0; i < parts.Length; i++)
            {
                if (i != slot && _part.IsInstanceOfType(parts[i]))
                    return $"projectile {sample.type} has a {_part.Name} in slot {i}, not {slot}";
            }
        }
        state.Own = own;
        state.Slots = GlobalList<GlobalProjectile>.SlotsPerEntity;
        state.Listed = Enumerable.Range(0, GlobalList<GlobalProjectile>.EntityTypeCount)
            .Select(type => GlobalTypeLookups<GlobalProjectile>.GetGlobalsForType(type).Contains(own[0])).ToArray();
        return null;
    }

    // ---- The hooks ----

    static EntityGlobalsEnumerator<GlobalProjectile> Globals(Projectile projectile)
    {
        if (!Program.IsMainThread)
            _guard.KeepHooks(_patch);
        var state = _state;
        if (state.Active && !state.Full && IsComplete(state, projectile))
        {
            state.Skipped++;
            return new(state.Own, projectile);
        }
        state.Searched++;
        return projectile.Globals;
    }

    static bool IsComplete(State state, Projectile projectile)
    {
        ReadOnlySpan<GlobalProjectile> parts = projectile.EntityGlobals;
        var listed = state.Listed;
        return parts.Length == state.Slots && (uint)projectile.type < (uint)listed.Length && listed[projectile.type];
    }

    /// <summary>Only in place during verify mode. Infernum gets the answer of the full search.</summary>
    static bool SearchBothWays(Func<Projectile, bool> search, Projectile projectile)
    {
        var state = _state;
        bool found;
        state.Full = true;
        try
        {
            found = search(projectile);
        }
        finally
        {
            state.Full = false;
        }
        if (!state.Active || !Program.IsMainThread)
            return found;

        state.Verified++;
        bool same;
        try
        {
            same = search(projectile) == found;
        }
        catch (Exception)
        {
            same = false;
        }
        if (!same)
        {
            state.Mismatched++;
            _guard.TurnOff(_patch, PatchReason.CheckFailed, $"projectile {projectile.type} ({projectile.ModProjectile?.GetType().Name ?? "vanilla"}): the full search says {(found ? "yes" : "no")}");
        }
        return found;
    }
}
