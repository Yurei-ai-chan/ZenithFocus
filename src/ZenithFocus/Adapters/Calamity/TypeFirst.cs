using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ZenithFocus.Guard;
using Terraria;
using Terraria.ModLoader;

namespace ZenithFocus.Adapters.Calamity;

/// <summary>
/// Two mods ask a long question for every enemy in every update, and only then look whether it is the one enemy they mean.
/// This looks first. For any other enemy both of them answer "go on" and change nothing, whatever the long question says.
/// </summary>
/// <remarks>
/// <para>goozma-check: CalamityHunt slows Catalyst's Astrageldon down while Goozma is there. For every enemy it looks for both
/// of them among all enemies.</para>
/// <para>old-duke-check: NoxusBoss changes the Old Duke unless Infernum is on, and asks Infernum by Mod.Call for every enemy.</para>
/// </remarks>
// NoJIT: see NullProbe.
[NoJIT]
internal sealed class TypeFirst
{
    public const string GoozmaId = "goozma-check", OldDukeId = "old-duke-check";

    // CalamityHunt 1.2.3, and what is behind its question: CatalystMod 1.1.8, tModLoader 1.4.4.9, build 2026.10.3.1
    const string GoozmaIl = "190B259A8DAF43ADC9D685155996F8F8";
    const string GoozmaQuestionIl = "43B0F77C5AD716DA7D799155700707F3";

    // NoxusBoss 1.2.31, and what is behind its question: InfernumMode 2.0.1.35, Luminance 1.0.14
    const string OldDukeIl = "30046476607877ADA9EBAB888C2762E3";
    const string OldDukeQuestionIl = "AA551DF1C79BE4A0E7EEC8DF7EEEDB55";

    /// <summary>Null while the mods it is about are not loaded.</summary>
    public static TypeFirst Goozma { get; private set; }

    public static TypeFirst OldDuke { get; private set; }

    readonly PatchManager _guard;
    readonly Patch _patch;

    public string Id => _patch.Id;

    /// <summary>The only enemy the original does something for.</summary>
    readonly Func<int> _type;

    volatile bool _active, _verifying;

    /// <summary>Verify mode wants the whole answer of the original.</summary>
    bool _whole;

    long _skipped, _asked, _verified, _mismatched;

    TypeFirst(PatchManager guard, string id, MethodSpec target, string fingerprint, Func<NPC, bool> question, string verify, Func<int> type, Dependency[] behind)
    {
        _guard = guard;
        _type = type;
        _patch = new Patch(id, [], active => _active = active)
        {
            MoreEdits = [new Shortcut(target, Shortcut.Part.ReturnTrue, 1, question.Method, fingerprint)],
            Dependencies = behind,
            VerifyWraps = [new Wrap(target, typeof(TypeFirst).GetMethod(verify, BindingFlags.Static | BindingFlags.NonPublic).MakeGenericMethod(target.Owner), fingerprint)],
            SetVerifying = verifying => _verifying = verifying,
        };
    }

    /// <summary>Enemies nobody had to ask about.</summary>
    public long Skipped => _skipped;

    /// <summary>In the order of the text Status.TypeFirstCounts.</summary>
    public object[] Counts => [_patch.Id, _skipped, _asked, _verified, _mismatched];

    public bool Verifying => _verifying;

    /// <summary>Returns null when one of the mods is not loaded. Not before Mod.Load, see <see cref="IdleOutline"/>.</summary>
    /// <param name="codeOf">The code of a loaded mod, or null.</param>
    public static Patch CreateGoozma(PatchManager guard, Func<string, Assembly> codeOf)
    {
        if (codeOf("CalamityHunt") is not { } hunt || codeOf("CatalystMod") is not { } catalyst)
            return null;
        // A class without this method makes the guard say that it is missing.
        var target = new MethodSpec(hunt.GetType("CalamityHunt.Common.GlobalNPCs.LobotomizeAstrageldon") ?? typeof(TypeFirst), "PreAI", false, typeof(bool), typeof(NPC));
        // The original looks it up by the same name. The number does not change after loading.
        int? astrageldon = null;
        Goozma = new TypeFirst(guard, GoozmaId, target, GoozmaIl, IsNotAstrageldon, nameof(VerifyGoozma),
            () => astrageldon ??= ModLoader.GetMod("CatalystMod").Find<ModNPC>("Astrageldon").Type,
            SkippedCode.Watch(CalledBy(target), [catalyst.GetType("CatalystMod.CatalystMod")], GoozmaQuestionIl));
        return Goozma._patch;
    }

    /// <summary>As above.</summary>
    /// <param name="typesOf">All classes of a mod that can be used.</param>
    public static Patch CreateOldDuke(PatchManager guard, Func<string, Assembly> codeOf, Func<Assembly, IEnumerable<Type>> typesOf)
    {
        if (codeOf("NoxusBoss") is not { } noxus || codeOf("InfernumMode") is not { } infernum)
            return null;
        var owner = noxus.GetType("NoxusBoss.Core.World.GameScenes.OldDukeDeath.FUCKYOUOLDDUKESystem");
        var type = owner?.GetMethod("get_OldDukeID", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, []);
        var target = new MethodSpec(type?.ReturnType == typeof(int) ? owner : typeof(TypeFirst), "KillOldDukeWrapper", false, typeof(bool), typeof(NPC));
        var question = noxus.GetType("NoxusBoss.Core.CrossCompatibility.Inbound.Infernum.InfernumCompatibilitySystem")
            ?.GetMethod("get_InfernumModeIsActive", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, []);
        var answer = infernum.GetType("InfernumMode.Core.ModCalls.InfernumCalls.GetInfernumActiveModCall");
        OldDuke = new TypeFirst(guard, OldDukeId, target, OldDukeIl, IsNotOldDuke, nameof(VerifyOldDuke), type?.CreateDelegate<Func<int>>(),
            SkippedCode.Watch(CallToInfernum(question, answer, () => typesOf(infernum)), [infernum.GetType("InfernumMode.InfernumMode"), answer], OldDukeQuestionIl));
        return OldDuke._patch;
    }

    public static void Clear() => Goozma = OldDuke = null;

    static IEnumerable<MethodBase> CalledBy(MethodSpec target) => IlReader.Read(target.Find()).Select(code => code.Callee).Where(callee => callee != null);

    static IEnumerable<MethodBase> CallToInfernum(MethodInfo question, Type answer, Func<IEnumerable<Type>> types)
    {
        yield return question;
        // To find the right call, Luminance asks each call of the mod for its names. They come from loops with yield.
        foreach (var call in types().Where(type => type.IsSubclassOf(answer.BaseType) && !type.IsAbstract))
            yield return call.GetMethod("GetCallCommands", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
    }

    // ---- The hooks ----

    static bool IsNotAstrageldon(NPC npc) => Goozma.MaySkip(npc);

    static bool IsNotOldDuke(NPC npc) => OldDuke.MaySkip(npc);

    bool MaySkip(NPC npc)
    {
        if (!Program.IsMainThread)
            _guard.KeepHooks(_patch);
        if (!_active || _whole)
            return false;
        if (!IsOther(npc))
        {
            _asked++;
            return false;
        }
        _skipped++;
        return true;
    }

    bool IsOther(NPC npc)
    {
        try
        {
            return npc.type != _type();
        }
        catch (Exception e)
        {
            // Nothing has happened yet. If the original runs into the same, it does so by itself.
            _guard.ReportException(_patch, e);
            return false;
        }
    }

    // Only in place during verify mode.

    static bool VerifyGoozma<T>(Func<T, NPC, bool> original, T handler, NPC npc) => Goozma.Verify(original, handler, npc);

    static bool VerifyOldDuke<T>(Func<T, NPC, bool> original, T handler, NPC npc) => OldDuke.Verify(original, handler, npc);

    bool Verify<T>(Func<T, NPC, bool> original, T handler, NPC npc)
    {
        if (!_active || !Program.IsMainThread)
            return original(handler, npc);
        bool other = IsOther(npc), answer;
        _whole = true;
        try
        {
            answer = original(handler, npc);
        }
        finally
        {
            _whole = false;
        }
        if (other)
        {
            _verified++;
            if (!answer)
            {
                _mismatched++;
                _guard.TurnOff(_patch, PatchReason.CheckFailed, $"the original does something for NPC {npc.type}");
            }
        }
        return answer;
    }
}
