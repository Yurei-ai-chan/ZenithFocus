using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using ZenithFocus.Guard;
using Terraria;
using Terraria.ModLoader;
using Terraria.Utilities;

namespace ZenithFocus.Adapters.Calamity;

/// <summary>
/// One music of UnCalamityModMusic is for Infernum's Lost Colosseum. In every update it makes a new Bereft Vassal, with all
/// its default values, only to look up how often the player has beaten it, and last of all looks whether the player is in the
/// Colosseum. This looks there first. Outside, the answer is always no.
/// </summary>
/// <remarks>
/// The new enemy is thrown away, but it has the number 0 like the first enemy of the world. When Calamity shows a health bar
/// for that one, Infernum writes the new enemy's life into it. So while there is such a bar, everything runs as always.
/// The Bereft Vassal's constructor also draws a random number, for its smoke. This draws the same one at the same moment, so
/// that all later random numbers stay the same.
/// The default values and constructors of all mods were searched for other effects. Another version of a mod can bring new
/// ones, so verify mode also compares the game's random numbers and the health bars.
/// </remarks>
// NoJIT: see NullProbe.
[NoJIT]
internal static class ColosseumCheck
{
    public const string Id = "colosseum-check";

    sealed class State
    {
        public volatile bool Active;
        public volatile bool Verifying;

        /// <summary>Verify mode wants the whole answer of the original.</summary>
        public bool Whole;

        /// <summary>Whether the player is in the Lost Colosseum.</summary>
        public Func<bool> IsInside;

        /// <summary>Calamity's health bars, the enemy each one is for, and the life it takes as full. Null without Calamity.</summary>
        public Func<IList> Bars;
        public Func<object, int> EnemyOf;
        public Func<object, long> LifeOf;

        /// <summary>Who hears of every new enemy from Luminance. Null without Luminance.</summary>
        public Func<Delegate> Listeners;

        /// <summary>Infernum 2.0.1.35. Apart from the health bar it only writes to the new enemy.</summary>
        public readonly ReviewedMethod[] Reviewed =
            [new("InfernumMode", "InfernumMode.Core.ILEditingStuff.OverrideSystemHooks", "InternalBalancingManager_AfterHPBalancingEvent", "5EED2DF40C790A80A2540667A06F3DC0")];

        /// <summary>The ones that were looked at last.</summary>
        public Delegate Known;

        public readonly RandomState Before = new();
        public (object Bar, long Life)[] BarsBefore = [];
        public long Skipped, Inside, WithBar, Verified, Mismatched;
    }

    // UnCalamityModMusic 2.1.3
    const string AnswerIl = "26BCA834A91A636F33DC94BB7DE62F3B";

    // tModLoader 1.4.4.9, build 2026.10.3.1: the default values, and everything else the original calls.
    const string NewIl = "11C0C583268D8E38E6B4DF4F1A8D7BC6";
    const string DefaultsIl = "1A4C515511B68EDB150BA565C35397B8";
    const string DefaultsOfModsIl = "9FCC1A71769F0D2D377D552D726B1131";
    const string NextIl = "08A0158A2301B50B1C2922630D69E36B";
    const string BehindIl = "B7C6F610B54402E8AE361893C6AD0239";

    // InfernumMode 2.0.1.35 and CalamityMod 2.2.4: what draws the number, and that a new enemy is not a copy.
    const string VassalIl = "97867533737541D7861133B2AA2C4C5F";
    const string SmokeIl = "86851180589738C4FCC2FC1646EE079B";
    const string ParticlesIl = "4CB4832ABD9BEF707488F08DF4677DD9";
    const string CopiesIl = "FCC7DA4EB405B0000C42848656F18290";

    static State _state;
    static PatchManager _guard;
    static Patch _patch;

    public static long Skipped => _state?.Skipped ?? 0;

    /// <summary>In the order of the text Status.ColosseumCheckCounts.</summary>
    public static object[] Counts => [_state.Skipped, _state.Inside, _state.WithBar, _state.Verified, _state.Mismatched];

    public static bool Verifying => _state is { Verifying: true };

    /// <summary>Returns null when the mod is not loaded. Not before Mod.Load, see <see cref="IdleOutline"/>.</summary>
    /// <param name="codeOf">The code of a loaded mod, or null.</param>
    public static Patch Create(PatchManager guard, Func<string, Assembly> codeOf)
    {
        if (codeOf("UnCalamityModMusic") is not { } code)
            return null;

        var state = _state = new State();
        _guard = guard;
        const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var inside = code.GetType("UnCalamityModMusic.Common.MusicFlags")?.GetField("LostColosseum", Static);
        bool found = inside?.FieldType == typeof(bool);
        if (found)
            state.IsInside = Expression.Lambda<Func<bool>>(Expression.Field(null, inside)).Compile();
        if (codeOf("CalamityMod") is { } calamity)
        {
            var bar = calamity.GetType("CalamityMod.UI.BossHealthBarManager+BossHPUI");
            var (bars, enemy, life) = (calamity.GetType("CalamityMod.UI.BossHealthBarManager")?.GetField("Bars", Static), bar?.GetField("NPCIndex"), bar?.GetField("InitialMaxLife"));
            found &= typeof(IList).IsAssignableFrom(bars?.FieldType) && enemy?.FieldType == typeof(int) && life?.FieldType == typeof(long);
            if (found)
            {
                var one = Expression.Parameter(typeof(object));
                state.Bars = Expression.Lambda<Func<IList>>(Expression.Field(null, bars)).Compile();
                state.EnemyOf = Expression.Lambda<Func<object, int>>(Expression.Field(Expression.Convert(one, bar), enemy), one).Compile();
                state.LifeOf = Expression.Lambda<Func<object, long>>(Expression.Field(Expression.Convert(one, bar), life), one).Compile();
            }
        }
        Dependency[] drawing = [];
        if (codeOf("InfernumMode") is { } infernum)
        {
            var vassal = infernum.GetType("InfernumMode.Content.BehaviorOverrides.BossAIs.GreatSandShark.BereftVassal");
            var smoke = codeOf("CalamityMod")?.GetType("CalamityMod.Particles.ThanatosSmokeParticleSet");
            drawing =
            [
                Constructor(vassal, VassalIl),
                Constructor(smoke, SmokeIl, typeof(int), typeof(int), typeof(float), typeof(float), typeof(float)),
                Constructor(smoke?.BaseType, ParticlesIl, typeof(int), typeof(int)),
                new Dependency(vassal?.GetProperty("CloneNewInstances", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetMethod is { } copies ? MethodSpec.Of(copies) : new MethodSpec(typeof(ColosseumCheck), "get_CloneNewInstances", false, typeof(bool)), CopiesIl),
                new Dependency(new MethodSpec(typeof(Utils), nameof(Utils.NextFloat), true, typeof(float), typeof(UnifiedRandom), typeof(float), typeof(float)), NextIl),
            ];
        }
        if (codeOf("Luminance") is { } luminance)
        {
            var listeners = luminance.GetType("Luminance.Core.Balancing.InternalBalancingManager")?.GetField("AfterHPBalancingEvent", Static);
            found &= typeof(Delegate).IsAssignableFrom(listeners?.FieldType);
            if (found)
                state.Listeners = Expression.Lambda<Func<Delegate>>(Expression.Field(null, listeners)).Compile();
        }
        // A class without this method makes the guard say that it is missing.
        var owner = (found ? code.GetType("UnCalamityModMusic.Common.ModCompatibility.LostColosseum_Aftermath") : null) ?? typeof(ColosseumCheck);
        var target = new MethodSpec(owner, "IsSceneEffectActive", false, typeof(bool), typeof(Player));
        _patch = new Patch(Id, [], active => state.Active = active)
        {
            MoreEdits = [new Shortcut(target, Shortcut.Part.ReturnFalse, 1, ((Func<Player, bool>)IsOutside).Method, AnswerIl)],
            Dependencies =
            [
                new Dependency(MethodSpec.Of(typeof(NPC).GetConstructor([])), NewIl),
                new Dependency(new MethodSpec(typeof(NPC), "SetDefaults", false, typeof(void), typeof(int), typeof(NPCSpawnParams)), DefaultsIl),
                new Dependency(new MethodSpec(typeof(NPCLoader), "SetDefaults", true, typeof(void), typeof(NPC), typeof(bool)), DefaultsOfModsIl)
                {
                    // Luminance 1.0.14. It only sets the life of the new enemy, and then tells the listeners.
                    AllowedHooks = [new("Luminance", "Luminance.Core.Balancing.InternalBalancingManager", "SetDefaults_LuminanceHPBalancing", "E1ADF68E81A358C27AEBFC7069A36CDB")],
                },
                .. drawing,
                .. SkippedCode.Watch(CalledBy(target).Where(called => called.Name != "SetDefaults" && !called.IsConstructor), [typeof(Mod)], BehindIl),
            ],
            VerifyWraps = [new Wrap(target, typeof(ColosseumCheck).GetMethod(nameof(Verify), Static).MakeGenericMethod(owner), AnswerIl)],
            SetVerifying = verifying => state.Verifying = verifying,
        };
        return _patch;
    }

    public static void Clear()
    {
        _state = null;
        _guard = null;
        _patch = null;
    }

    static Dependency Constructor(Type owner, string fingerprint, params Type[] parameters) =>
        new(new MethodSpec(owner ?? typeof(ColosseumCheck), ConstructorInfo.ConstructorName, false, typeof(void), parameters), fingerprint);

    static IEnumerable<MethodBase> CalledBy(MethodSpec target) => IlReader.Read(target.Find()).Select(code => code.Callee).Where(callee => callee != null);

    // ---- The hooks ----

    static bool IsOutside(Player player)
    {
        if (!Program.IsMainThread)
            _guard.KeepHooks(_patch);
        var state = _state;
        if (!state.Active || state.Whole)
            return false;
        if (state.IsInside())
        {
            state.Inside++;
            return false;
        }
        if (!OnlyTouchesTheNewEnemy(state))
            return false;
        DrawAsTheNewEnemy(Main.rand);
        state.Skipped++;
        return true;
    }

    /// <summary>As the constructor of Calamity's ThanatosSmokeParticleSet does.</summary>
    static void DrawAsTheNewEnemy(UnifiedRandom random)
    {
        if (ModLoader.TryGetMod("InfernumMode", out _))
            random.NextFloat(-0.36f, 0.36f);
    }

    static bool OnlyTouchesTheNewEnemy(State state)
    {
        if (state.Listeners?.Invoke() is { } listeners && listeners != state.Known)
        {
            foreach (var listener in listeners.GetInvocationList())
            {
                if (ReviewedMethod.Judge(state.Reviewed, listener.Method, PatchReason.ForeignDetour) is var reason and not PatchReason.None)
                {
                    _guard.TurnOff(_patch, reason, $"{listener.Method.DeclaringType?.Name}.{listener.Method.Name}");
                    return false;
                }
            }
            state.Known = listeners;
        }
        if (state.Bars?.Invoke() is { } bars)
        {
            for (int i = 0; i < bars.Count; i++)
            {
                if (state.EnemyOf(bars[i]) == 0)
                {
                    state.WithBar++;
                    return false;
                }
            }
        }
        return true;
    }

    static (object, long)[] LivesOf(State state) => state.Bars?.Invoke() is { } bars ? [.. bars.Cast<object>().Select(bar => (bar, state.LifeOf(bar)))] : [];

    /// <summary>Only in place during verify mode.</summary>
    static bool Verify<T>(Func<T, Player, bool> original, T scene, Player player)
    {
        var state = _state;
        if (!state.Active || !state.Verifying || !Program.IsMainThread || state.IsInside())
            return original(scene, player);
        bool answer, compare = OnlyTouchesTheNewEnemy(state);
        state.Before.Remember(Main.rand);
        DrawAsTheNewEnemy(state.Before.Copy);
        state.BarsBefore = LivesOf(state);
        state.Whole = true;
        try
        {
            answer = original(scene, player);
        }
        finally
        {
            state.Whole = false;
        }
        if (!compare)
            return answer;
        state.Verified++;
        string wrong = answer ? "the original says yes" : !state.Before.IsNow(Main.rand) ? $"random numbers: {state.Before.CountTo(Main.rand)}"
            : !LivesOf(state).SequenceEqual(state.BarsBefore) ? "the original changes a health bar" : null;
        if (wrong != null)
        {
            state.Mismatched++;
            _guard.TurnOff(_patch, PatchReason.CheckFailed, wrong);
        }
        return answer;
    }
}

/// <summary>Remembers which random numbers come next, and can go on from there without touching the source.</summary>
// NoJIT: see NullProbe.
[NoJIT]
internal sealed class RandomState
{
    /// <summary>More than anything draws in one go.</summary>
    const int Most = 2000;

    UnifiedRandom _source;

    /// <summary>In the same state as the source was, until somebody draws from it.</summary>
    public UnifiedRandom Copy { get; } = new(0);

    public void Remember(UnifiedRandom source)
    {
        _source = source;
        (Next(Copy), NextOther(Copy)) = (Next(source), NextOther(source));
        Numbers(source).CopyTo(Numbers(Copy), 0);
    }

    /// <summary>Whether the source is where the copy is now.</summary>
    public bool IsNow(UnifiedRandom source) =>
        source == _source && Next(source) == Next(Copy) && NextOther(source) == NextOther(Copy) && Numbers(source).AsSpan().SequenceEqual(Numbers(Copy));

    /// <summary>For the message: how many more numbers the source has drawn than the copy. Draws them from the copy.</summary>
    public string CountTo(UnifiedRandom source)
    {
        for (int drawn = 0; drawn <= Most; drawn++)
        {
            if (IsNow(source))
                return $"{drawn} more than expected";
            Copy.Next();
        }
        return "fewer than expected, or from another source";
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "inext")]
    static extern ref int Next(UnifiedRandom source);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "inextp")]
    static extern ref int NextOther(UnifiedRandom source);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "SeedArray")]
    static extern ref int[] Numbers(UnifiedRandom source);
}
