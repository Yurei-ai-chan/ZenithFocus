using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using ZenithFocus.Guard;
using Terraria;
using Terraria.ModLoader;

namespace ZenithFocus.Adapters.Calamity;

/// <summary>
/// Every boss music of Calamity and its addons looks for its boss among all active NPCs, in every update. For each NPC it
/// asks itself again which NPCs it is about, and most answers are a new array. This asks once and starts the search at the
/// first NPC that fits, or behind the last one when there is none. From there on Calamity's own code goes on.
/// CalamityTouhouMusic has a class of its own for the same search.
/// </summary>
/// <remarks>
/// An NPC that does not fit changes nothing in that search. Which ones fit has to be the same at every question, so this only
/// works on classes whose two answers are made of constants. All others get every NPC.
/// </remarks>
// NoJIT: see NullProbe.
[NoJIT]
internal static class MusicScan
{
    public const string Id = "music-scan";

    const string ModName = "CalamityMod";

    const BindingFlags Own = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    sealed class State
    {
        public volatile bool Active;
        public volatile bool Verifying;

        /// <summary>The music that is looking for its boss.</summary>
        public ModSceneEffect Scene;

        /// <summary>The classes that give the same answers every time.</summary>
        public Dictionary<Type, Questions> Constant = [];

        public long Skipped, Searched, Verified, Mismatched;
    }

    /// <summary>Which NPC a music is about, and which others.</summary>
    sealed record Questions(Func<ModSceneEffect, int> NpcType, Func<ModSceneEffect, int[]> AdditionalNpcs);

    // CalamityMod 2.2.4, CalamityTouhouMusic 0.3.0
    const string SearchIl = "B034BAC8695B2826CC1BE627F41A772B";
    const string TouhouSearchIl = "55CA053FF7EFB94F9CFAE53128A1E680";

    // tModLoader 1.4.4.9, build 2026.10.3.1
    const string ActiveNpcsIl = "5F7A97D59A30B58365A029B98270A1B9";
    const string NpcTypeIl = "248D7C604EFBB0D89160621B1C5518F0";
    const string MoveNextIl = "DE55C529A3987B71428832BF1E85C810";

    static State _state;
    static PatchManager _guard;
    static Patch _patch;

    /// <summary>NPCs nobody had to ask about.</summary>
    public static long Skipped => _state?.Skipped ?? 0;

    /// <summary>In the order of the text Status.MusicScanCounts.</summary>
    public static object[] Counts => [_state.Skipped, _state.Searched, _state.Verified, _state.Mismatched];

    public static bool Verifying => _state is { Verifying: true };

    /// <summary>The classes of music this works on, for the tests.</summary>
    internal static IReadOnlyCollection<Type> Constant => _state.Constant.Keys;

    /// <summary>Returns null when the mod is not loaded. Not before Mod.Load, see <see cref="IdleOutline"/>.</summary>
    /// <param name="codeOf">The code of a loaded mod, or null.</param>
    /// <param name="modTypes">Every class of every loaded mod.</param>
    public static Patch Create(PatchManager guard, Func<string, Assembly> codeOf, IEnumerable<Type> modTypes)
    {
        if (codeOf(ModName) is not { } code)
            return null;

        var state = _state = new State();
        _guard = guard;
        var answers = new HashSet<MethodInfo>();
        var types = modTypes.ToArray();
        // A class without this method makes the guard say that it is missing.
        var search = SearchOf(Review(code.GetType("CalamityMod.Systems.BaseMusicSceneEffect"), "get_NPCType") ?? typeof(ModSceneEffect));
        // Another version of the addon only means that its music searches as always.
        var touhou = codeOf("CalamityTouhouMusic")?.GetType("CalamityTouhouMusic.Scenes.Boss.BaseBossScene") is { } scene && SearchOf(scene).Find() is { } its
            && IlFingerprint.Compute(its) == TouhouSearchIl && Review(scene, "get_BossID") != null ? SearchOf(scene) : null;
        var activeNpcs = new MethodSpec(typeof(Main), "get_ActiveNPCs", true, typeof(ActiveEntityIterator<NPC>));
        _patch = new Patch(Id,
            [.. Both(Redirect)],
            active => state.Active = active)
        {
            Wraps = [.. Both((method, fingerprint) => new Wrap(method, typeof(MusicScan).GetMethod(nameof(Search), BindingFlags.Static | BindingFlags.NonPublic).MakeGenericMethod(method.Owner), fingerprint))],
            Dependencies =
            [
                new Dependency(activeNpcs, ActiveNpcsIl),
                new Dependency(new MethodSpec(typeof(ActiveEntityIterator<NPC>.Enumerator), "MoveNext", false, typeof(bool)), MoveNextIl),
                new Dependency(new MethodSpec(typeof(ModContent), nameof(ModContent.NPCType), true, typeof(int)) { TypeArguments = [typeof(ModNPC)] }, NpcTypeIl),
                // What they say was looked at above. Here it only counts that no other mod changes it.
                .. answers.Select(answer => new Dependency(new MethodSpec(answer.DeclaringType, answer.Name, false, answer.ReturnType), IlFingerprint.Compute(answer))),
            ],
            SetVerifying = verifying => state.Verifying = verifying,
        };
        return _patch;

        static MethodSpec SearchOf(Type owner) => new(owner, "SetSceneEffect", false, typeof(bool), typeof(Player));

        CallRedirect Redirect(MethodSpec method, string fingerprint) =>
            new(method, activeNpcs, typeof(MusicScan).GetMethod(nameof(ActiveNpcs), BindingFlags.Static | BindingFlags.NonPublic), fingerprint);

        IEnumerable<T> Both<T>(Func<MethodSpec, string, T> make) => touhou == null ? [make(search, SearchIl)] : [make(search, SearchIl), make(touhou, TouhouSearchIl)];

        // Finds the kinds of this music that give the same answers every time. Null when it is not the class that was read.
        Type Review(Type music, string npcTypeName)
        {
            var (npcType, additionalNpcs) = (music?.GetMethod(npcTypeName, Own, []), music?.GetMethod("get_AdditionalNPCs", Own, []));
            if (npcType?.ReturnType != typeof(int) || additionalNpcs?.ReturnType != typeof(int[]) || !music.IsSubclassOf(typeof(ModSceneEffect)))
                return null;
            var questions = new Questions(Ask<int>(npcType), Ask<int[]>(additionalNpcs));
            foreach (var type in types.Where(type => type.IsSubclassOf(music) && !type.IsAbstract && !type.ContainsGenericParameters))
            {
                var own = new[] { npcType, additionalNpcs }.Select(answer => ImplementationIn(type, answer)).ToArray();
                if (own.All(IsConstant) && state.Constant.TryAdd(type, questions))
                    answers.UnionWith(own);
            }
            return music;
        }
    }

    public static void Clear()
    {
        _state = null;
        _guard = null;
        _patch = null;
    }

    /// <summary>The class is unknown to the compiler.</summary>
    static Func<ModSceneEffect, T> Ask<T>(MethodInfo answer)
    {
        var scene = Expression.Parameter(typeof(ModSceneEffect));
        return Expression.Lambda<Func<ModSceneEffect, T>>(Expression.Call(Expression.Convert(scene, answer.DeclaringType), answer), scene).Compile();
    }

    static MethodInfo ImplementationIn(Type type, MethodInfo answer)
    {
        for (; type != answer.DeclaringType; type = type.BaseType)
        {
            var own = type.GetMethod(answer.Name, Own, []);
            if (own?.GetBaseDefinition() == answer)
                return own;
        }
        return answer;
    }

    /// <summary>
    /// Whether the method does nothing but put numbers and ids of NPCs together. The ids do not change after loading, and
    /// asking for one does nothing else.
    /// </summary>
    internal static bool IsConstant(MethodInfo answer)
    {
        try
        {
            return IlReader.Read(answer).All(instruction => instruction.Callee == null
                ? instruction.Code.Name.StartsWith("ldc.i4") || instruction.Code == OpCodes.Ret || instruction.Code == OpCodes.Dup
                    || instruction.Code == OpCodes.Newarr || instruction.Code == OpCodes.Stelem_I4
                : instruction.Code == OpCodes.Call && instruction.Callee.DeclaringType == typeof(ModContent) && instruction.Callee.Name == nameof(ModContent.NPCType));
        }
        catch (Exception)
        {
            // Typically it names a class of a mod that is not loaded.
            return false;
        }
    }

    // ---- The hooks ----

    static bool Search<T>(Func<T, Player, bool> original, T scene, Player player) where T : ModSceneEffect
    {
        if (!Program.IsMainThread)
        {
            _guard.KeepHooks(_patch);
            return original(scene, player);
        }
        var state = _state;
        // One music may ask another one.
        var outer = state.Scene;
        state.Scene = scene;
        try
        {
            return original(scene, player);
        }
        finally
        {
            state.Scene = outer;
        }
    }

    static ActiveEntityIterator<NPC> ActiveNpcs()
    {
        var state = _state;
        if (state.Active && state.Scene is { } scene && Program.IsMainThread)
        {
            var npcs = Main.npc.AsSpan(0, Main.maxNPCs);
            int first = 0;
            Questions questions = null;
            try
            {
                if (state.Constant.TryGetValue(scene.GetType(), out questions))
                    first = FirstThatFits(questions, scene, npcs);
            }
            catch (Exception e)
            {
                // The search has not begun. If it runs into the same, it does so by itself.
                _guard.ReportException(_patch, e);
            }
            if (first > 0 && state.Verifying)
                Verify(state, questions, scene, npcs[..first]);
            else if (first > 0)
            {
                state.Skipped += first;
                return new(npcs[first..]);
            }
        }
        state.Searched++;
        return Main.ActiveNPCs;
    }

    static int FirstThatFits(Questions questions, ModSceneEffect scene, ReadOnlySpan<NPC> npcs)
    {
        int first = NextActive(npcs, 0);
        // Without any NPC the search asks nothing.
        if (first == npcs.Length)
            return first;
        int type = questions.NpcType(scene);
        var others = questions.AdditionalNpcs(scene);
        for (; first < npcs.Length; first++)
        {
            var npc = npcs[first];
            if (npc.active && (npc.type == type || Array.IndexOf(others, npc.type) >= 0))
                break;
        }
        return first;
    }

    static int NextActive(ReadOnlySpan<NPC> npcs, int slot)
    {
        while (slot < npcs.Length && !npcs[slot].active)
            slot++;
        return slot;
    }

    /// <summary>Asks again for every NPC, as the search does.</summary>
    static void Verify(State state, Questions questions, ModSceneEffect scene, ReadOnlySpan<NPC> skipped)
    {
        foreach (var npc in skipped)
        {
            if (!npc.active)
                continue;
            state.Verified++;
            if (npc.type == questions.NpcType(scene) || questions.AdditionalNpcs(scene).Contains(npc.type))
            {
                state.Mismatched++;
                _guard.TurnOff(_patch, PatchReason.CheckFailed, $"{scene.GetType().Name} is about NPC {npc.type}");
                return;
            }
        }
    }
}
