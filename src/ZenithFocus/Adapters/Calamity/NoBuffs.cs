using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using ZenithFocus.Guard;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ModLoader;

namespace ZenithFocus.Adapters.Calamity;

/// <summary>
/// CalamityEntropy and CalamityOverhaul ask every enemy in every update for their own debuffs. The first one also makes a list
/// of its debuffs each time, the second one first looks for the head of the enemy. This looks at the times of the buffs once.
/// When none is running, all these answers are no, and the three methods do nothing.
/// </summary>
/// <remarks>
/// CalamityOverhaul asks the head and does nothing when that is another enemy. So for the enemy itself its own buffs decide,
/// as long as the game finds it in its own place.
/// <para>Not watched: how CalamityOverhaul looks up the numbers of the Aquatic Scourge. They only decide which enemy is the
/// head, and that changes nothing here.</para>
/// </remarks>
// NoJIT: see NullProbe.
[NoJIT]
internal static class NoBuffs
{
    public const string Id = "no-buffs";

    // CalamityEntropy 4.3
    const string EntropyIl = "A7811484A9781D91968C803CE13E3842";
    const string DamageIl = "E85E983DEABCE052DE457F5A96266700";
    const string ListIl = "C0AF545EB758AA8298406CC2C2BA0105";

    // CalamityOverhaul, version of 2026-12-26
    const string OverhaulIl = "0956247207F53485B22F19D83C395B45";
    const string RootIl = "3E32190AEB280D673BCF79B7B1B28AFA";
    const string AnchorIl = "68965A33A81A9F27C2CAA153AFE8016A";

    // tModLoader 1.4.4.9, build 2026.10.3.1
    const string HasBuffIl = "88C644FF15503FFC0402E2A5696ECCC1";
    const string FindBuffIl = "742FFD8FC55688E17BF1DF8E40C6D7F8";

    const string Inscriptions = "CalamityOverhaul.Content.LegendWeapon.OnikiriLegend.Inscriptions.";

    delegate void Regen<T>(T part, NPC npc, ref int damage);

    sealed class State
    {
        public volatile bool Active;
        public volatile bool Verifying;

        /// <summary>Verify mode wants the original to do everything.</summary>
        public bool Whole;

        /// <summary>The only thing besides the enemy that one of them writes.</summary>
        public Func<object, Vector2> LastChange;

        public long Skipped, Asked, Verified, Mismatched;
    }

    static State _state;
    static PatchManager _guard;
    static Patch _patch;

    public static long Skipped => _state?.Skipped ?? 0;

    /// <summary>In the order of the text Status.NoBuffsCounts.</summary>
    public static object[] Counts => [_state.Skipped, _state.Asked, _state.Verified, _state.Mismatched];

    public static bool Verifying => _state is { Verifying: true };

    /// <summary>Returns null when neither mod is loaded. Not before Mod.Load, see <see cref="IdleOutline"/>.</summary>
    /// <param name="codeOf">The code of a loaded mod, or null.</param>
    public static Patch Create(PatchManager guard, Func<string, Assembly> codeOf)
    {
        var (entropy, overhaul) = (codeOf("CalamityEntropy"), codeOf("CalamityOverhaul"));
        if (entropy == null && overhaul == null)
            return null;

        var state = _state = new State();
        _guard = guard;
        var edits = new List<MethodEdit>();
        var checks = new List<Wrap>();
        var dependencies = new List<Dependency>
        {
            new(new MethodSpec(typeof(NPC), nameof(NPC.HasBuff), false, typeof(bool), typeof(int)), HasBuffIl),
            new(new MethodSpec(typeof(NPC), nameof(NPC.FindBuffIndex), false, typeof(int), typeof(int)), FindBuffIl),
        };
        if (entropy != null)
        {
            Add(entropy.GetType("CalamityEntropy.Core.CEDoTGlobalNPC"), "PostAI", HasNone, nameof(VerifyAi), EntropyIl, typeof(NPC));
            Add(entropy.GetType("CalamityEntropy.Common.EDamageOverTimeNPC"), "UpdateLifeRegen", HasNone, nameof(VerifyRegen), DamageIl, typeof(NPC), typeof(int).MakeByRefType());
            var debuff = entropy.GetType("CalamityEntropy.Content.Buffs.DotBuff") ?? typeof(NoBuffs);
            dependencies.Add(new(new MethodSpec(debuff, "InstanceByType", true, typeof(Dictionary<,>).MakeGenericType(typeof(int), debuff)), ListIl));
        }
        if (overhaul != null)
        {
            var effects = overhaul.GetType(Inscriptions + "OniMeiNPCEffects");
            if (effects?.GetField("previousVelocityDelta", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) is { } change && change.FieldType == typeof(Vector2))
            {
                var part = Expression.Parameter(typeof(object));
                state.LastChange = Expression.Lambda<Func<object, Vector2>>(Expression.Field(Expression.Convert(part, effects), change), part).Compile();
            }
            Add(state.LastChange == null ? null : effects, "PostAI", HasNoneInPlace, nameof(VerifyAi), OverhaulIl, typeof(NPC));
            dependencies.Add(new(new MethodSpec(overhaul.GetType(Inscriptions + "OniMeiCombat") ?? typeof(NoBuffs), "ResolveEffectRoot", true, typeof(NPC), typeof(NPC)), RootIl));
            dependencies.Add(new(new MethodSpec(overhaul.GetType("CalamityOverhaul.Common.NpcGroupHelper") ?? typeof(NoBuffs), "GetAnchorIndex", true, typeof(int), typeof(NPC)), AnchorIl));
        }
        return _patch = new Patch(Id, [], active => state.Active = active)
        {
            MoreEdits = [.. edits],
            Dependencies = [.. dependencies],
            VerifyWraps = [.. checks],
            SetVerifying = verifying => state.Verifying = verifying,
        };

        void Add(Type owner, string method, Func<NPC, bool> question, string check, string fingerprint, params Type[] parameters)
        {
            // A class without this method makes the guard say that it is missing.
            owner ??= typeof(NoBuffs);
            var target = new MethodSpec(owner, method, false, typeof(void), parameters);
            edits.Add(new Shortcut(target, Shortcut.Part.Return, 1, question.Method, fingerprint));
            checks.Add(new Wrap(target, typeof(NoBuffs).GetMethod(check, BindingFlags.Static | BindingFlags.NonPublic).MakeGenericMethod(owner), fingerprint));
        }
    }

    public static void Clear()
    {
        _state = null;
        _guard = null;
        _patch = null;
    }

    // ---- The hooks ----

    static bool HasNone(NPC npc) => Leaves(npc, IsFree(npc));

    static bool HasNoneInPlace(NPC npc) => Leaves(npc, IsFree(npc) && IsInPlace(npc));

    static bool Leaves(NPC npc, bool nothingToDo)
    {
        if (!Program.IsMainThread)
            _guard.KeepHooks(_patch);
        var state = _state;
        if (!state.Active || state.Whole)
            return false;
        if (!nothingToDo)
        {
            state.Asked++;
            return false;
        }
        state.Skipped++;
        return true;
    }

    static bool IsFree(NPC npc)
    {
        if (npc?.buffTime is not { } times)
            return false;
        foreach (int time in times)
        {
            if (time > 0)
                return false;
        }
        return true;
    }

    static bool IsInPlace(NPC npc) => (uint)npc.whoAmI < (uint)Main.npc.Length && Main.npc[npc.whoAmI] == npc;

    /// <summary>Only in place during verify mode.</summary>
    static void VerifyAi<T>(Action<T, NPC> original, T part, NPC npc)
    {
        var state = _state;
        bool overhaul = typeof(T).Name == "OniMeiNPCEffects";
        if (!Compares(state) || !IsFree(npc) || overhaul && !IsInPlace(npc))
        {
            original(part, npc);
            return;
        }
        var before = (npc.velocity, npc.lifeRegen, overhaul ? state.LastChange(part) : default);
        state.Whole = true;
        try
        {
            original(part, npc);
        }
        finally
        {
            state.Whole = false;
        }
        Compare(state, npc, before == (npc.velocity, npc.lifeRegen, overhaul ? state.LastChange(part) : default));
    }

    /// <summary>Only in place during verify mode.</summary>
    static void VerifyRegen<T>(Regen<T> original, T part, NPC npc, ref int damage)
    {
        var state = _state;
        if (!Compares(state) || !IsFree(npc))
        {
            original(part, npc, ref damage);
            return;
        }
        var before = (npc.velocity, npc.lifeRegen, damage);
        state.Whole = true;
        try
        {
            original(part, npc, ref damage);
        }
        finally
        {
            state.Whole = false;
        }
        Compare(state, npc, before == (npc.velocity, npc.lifeRegen, damage));
    }

    static bool Compares(State state) => state.Active && state.Verifying && Program.IsMainThread;

    static void Compare(State state, NPC npc, bool same)
    {
        state.Verified++;
        if (same)
            return;
        state.Mismatched++;
        _guard.TurnOff(_patch, PatchReason.CheckFailed, $"enemy {npc.type}");
    }
}
