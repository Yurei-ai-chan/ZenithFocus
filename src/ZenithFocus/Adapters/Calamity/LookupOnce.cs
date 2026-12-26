using System;
using System.Linq;
using System.Reflection;
using ZenithFocus.Guard;
using Terraria;
using Terraria.ModLoader;

namespace ZenithFocus.Adapters.Calamity;

/// <summary>
/// Two methods look up the same numbers again for every enemy in every update, although they are fixed once the mods are
/// loaded. This writes the numbers into the code. Everything else those methods do stays.
/// </summary>
/// <remarks>
/// <para>boss-numbers: for every enemy, Calamity checks about 55 remembered bosses, and looks up the number of each boss
/// before it sees that there is none to check.</para>
/// <para>map-icons: for every part of the Devourer of Gods, Infernum puts five paths together to find the numbers of five
/// map icons, and uses one. A new icon can only be added while mods load.</para>
/// </remarks>
// NoJIT: see NullProbe.
[NoJIT]
internal sealed class LookupOnce
{
    public const string BossId = "boss-numbers", IconId = "map-icons";

    // CalamityMod 2.2.4
    const string ResetIl = "27B1B86FE7EB5EE6750FD9F82BF2D5E9";

    // InfernumMode 2.0.1.35
    const string IconIl = "7C8748D09E754AEAA24D13F0C157C5E6";

    // tModLoader 1.4.4.9, build 2026.10.3.1
    const string NpcTypeIl = "DBEB3F94F835CC6DEF6D40583229F852";
    const string BossHeadIl = "65054DB3740BA83A976284876A1A7940";

    /// <summary>Null while the mod it is about is not loaded.</summary>
    public static LookupOnce Boss { get; private set; }

    public static LookupOnce Icon { get; private set; }

    readonly PatchManager _guard;
    readonly Patch _patch;

    public string Id => _patch.Id;
    readonly ConstantAnswers _edit;

    volatile bool _active, _verifying;

    long _calls, _verified, _mismatched;

    LookupOnce(PatchManager guard, string id, MethodSpec target, string fingerprint, MethodInfo lookup, Func<bool> mayUse, MethodInfo verify, Dependency[] behind)
    {
        _guard = guard;
        _edit = new ConstantAnswers(target, [lookup], mayUse.Method, fingerprint);
        _patch = new Patch(id, [], active => _active = active)
        {
            MoreEdits = [_edit],
            AfterLoading = true,
            Dependencies = behind,
            VerifyWraps = [new Wrap(target, verify, fingerprint)],
            SetVerifying = verifying => _verifying = verifying,
        };
    }

    /// <summary>Lookups that were not done.</summary>
    public long Skipped => _calls * _edit.Count;

    /// <summary>In the order of the text Status.LookupOnceCounts.</summary>
    public object[] Counts => [_patch.Id, _calls, _edit.Count, _verified, _mismatched];

    public bool Verifying => _verifying;

    /// <summary>Returns null when the mod is not loaded. Not before Mod.Load, see <see cref="IdleOutline"/>.</summary>
    /// <param name="codeOf">The code of a loaded mod, or null.</param>
    public static Patch CreateBoss(PatchManager guard, Func<string, Assembly> codeOf)
    {
        if (codeOf("CalamityMod") is not { } code)
            return null;
        // A class without this method makes the guard say that it is missing.
        var owner = code.GetType("CalamityMod.NPCs.CalamityGlobalNPC") ?? typeof(LookupOnce);
        var lookup = typeof(ModContent).GetMethod(nameof(ModContent.NPCType));
        // The way to the number is the same for every enemy.
        Boss = new LookupOnce(guard, BossId, new MethodSpec(owner, "ResetEffects", false, typeof(void), typeof(NPC)), ResetIl, lookup,
            MayUseBoss, Own(nameof(VerifyReset)).MakeGenericMethod(owner), SkippedCode.Watch([lookup.MakeGenericMethod(typeof(ModNPC))], [], NpcTypeIl));
        return Boss._patch;
    }

    /// <summary>As above.</summary>
    public static Patch CreateIcon(PatchManager guard, Func<string, Assembly> codeOf)
    {
        if (codeOf("InfernumMode") is not { } code)
            return null;
        var owner = code.GetType("InfernumMode.Content.BehaviorOverrides.BossAIs.DoG.DoGPhase1HeadBehaviorOverride") ?? typeof(LookupOnce);
        var lookup = typeof(ModContent).GetMethod(nameof(ModContent.GetModBossHeadSlot));
        Icon = new LookupOnce(guard, IconId, new MethodSpec(owner, "RedefineMapSlotConditions", false, typeof(void), typeof(NPC), typeof(int).MakeByRefType()), IconIl, lookup,
            MayUseIcon, Own(nameof(VerifyIcon)).MakeGenericMethod(owner), SkippedCode.Watch([lookup], [], BossHeadIl));
        return Icon._patch;
    }

    public static void Clear() => Boss = Icon = null;

    static MethodInfo Own(string name) => typeof(LookupOnce).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic);

    // ---- The hooks ----

    static bool MayUseBoss() => Boss.MayUse();

    static bool MayUseIcon() => Icon.MayUse();

    bool MayUse()
    {
        if (!Program.IsMainThread)
            _guard.KeepHooks(_patch);
        if (!_active || _verifying)
            return false;
        _calls++;
        return true;
    }

    // Only in place during verify mode.

    static void VerifyReset<T>(Action<T, NPC> original, T part, NPC npc)
    {
        Boss.Verify();
        original(part, npc);
    }

    delegate void IconQuestion<T>(T handler, NPC npc, ref int index);

    static void VerifyIcon<T>(IconQuestion<T> original, T handler, NPC npc, ref int index)
    {
        Icon.Verify();
        original(handler, npc, ref index);
    }

    void Verify()
    {
        if (!_verifying || !Program.IsMainThread)
            return;
        _verified++;
        if (_edit.CountChanged() is > 0 and var changed)
        {
            _mismatched++;
            _guard.TurnOff(_patch, PatchReason.CheckFailed, $"{changed} numbers have changed");
        }
    }
}
