using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using ZenithFocus.Guard;
using Terraria;
using Terraria.Graphics;
using Terraria.Graphics.Renderers;
using Terraria.ModLoader;

namespace ZenithFocus.Adapters.Calamity;

/// <summary>
/// NoxusBoss draws every player once more per frame, into a picture that is only shown while one of its effects is applied
/// to that player. This leaves out that drawing while there is no effect. The picture is still chosen and cleared.
/// </summary>
/// <remarks>
/// NOT the same as without the patch, and meant to be so: drawing a player also makes dust and moves a few timers, which
/// then happens once per frame and not twice, as if NoxusBoss did not have this drawing.
/// </remarks>
// NoJIT: see NullProbe.
[NoJIT]
internal static class HiddenPlayer
{
    public const string Id = "hidden-player";

    const string ModName = "NoxusBoss";

    const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    sealed class State
    {
        public volatile bool Active;

        /// <summary>The effects applied to a player. Null when there never was one.</summary>
        public Func<Player, ICollection> Effects;

        /// <summary>
        /// Another drawing of the player is prepared with an action that is used up by whichever full drawing comes first.
        /// </summary>
        public Func<bool> IsPending;

        public CatalystArmor Armor;
        public Assembly Mod;

        public long Skipped, Drawn;
    }

    // NoxusBoss 1.2.31
    const string UpdateTargetsIl = "3360AA23C11B62026D359A9F7D535E16";
    const string ApplyAllIl = "30099835F1D11C91D66FFB821F0E64D0";
    const string ApplyIl = "22CAB36BDC09BCA999FDE0A6D79D91C7";
    const string RenderPlayerIl = "4148DF70B24369756BA3074A52402B37";
    const string DrawWithTargetIl = "87DF50799A54B69C9EEC6562768DE9DD";
    const string PrepareDrawTargetIl = "C2E599493923EEA4B4B41A65EC43DE97";

    static State _state;
    static PatchManager _guard;
    static Patch _patch;

    /// <summary>Drawings left out, and drawings done.</summary>
    public static long Skipped => _state?.Skipped ?? 0;

    public static long Drawn => _state?.Drawn ?? 0;

    /// <summary>Returns null when the mod is not loaded. Not before Mod.Load, see <see cref="IdleOutline"/>.</summary>
    /// <param name="codeOf">The code of a loaded mod, or null.</param>
    public static Patch Create(PatchManager guard, Func<string, Assembly> codeOf)
    {
        if (codeOf(ModName) is not { } code)
            return null;

        var system = code.GetType("NoxusBoss.Core.Graphics.Players.PlayerPostProcessingShaderSystem");
        var manager = code.GetType("NoxusBoss.Core.Graphics.SpecificEffectManagers.LocalPlayerDrawManager");
        var effect = code.GetType("NoxusBoss.Core.Graphics.Players.PlayerPostProcessingEffect");
        var state = _state = new State
        {
            Mod = code,
            Effects = ReadEffects(code.GetType("NoxusBoss.Core.Utilities.Utilities"), effect),
            IsPending = ReadPending(manager),
            Armor = new CatalystArmor(codeOf),
        };
        _guard = guard;

        // A class without these methods makes the guard say that they are missing.
        var owner = system == null || state.Effects == null || state.IsPending == null || state.Armor.IsUnknown ? typeof(HiddenPlayer) : system;
        var full = new[] { typeof(On_LegacyPlayerRenderer.orig_DrawPlayerFull), typeof(LegacyPlayerRenderer), typeof(Camera), typeof(Player) };
        _patch = new Patch(Id,
            [
                new CallRedirect(new MethodSpec(owner, "UpdateTargets", true, typeof(void)),
                    new MethodSpec(typeof(IPlayerRenderer), nameof(IPlayerRenderer.DrawPlayers), false, typeof(void), typeof(Camera), typeof(IEnumerable<Player>)),
                    ((Action<IPlayerRenderer, Camera, IEnumerable<Player>>)DrawPlayers).Method, UpdateTargetsIl),
            ],
            active => state.Active = active)
        {
            Dependencies =
            [
                // Without an effect it returns no picture, and then the player is drawn as usual.
                new Dependency(new MethodSpec(owner, "ApplyAllPostProcessingEffects", true, ReturnTypeOf(system, "ApplyAllPostProcessingEffects"), typeof(Player)), ApplyAllIl),
                new Dependency(new MethodSpec(owner, "RenderPlayerWithPostProcessing", false, typeof(void), full), RenderPlayerIl),
                new Dependency(new MethodSpec(owner, "ApplyPostProcessingEffect", true, typeof(void), typeof(Player), effect ?? typeof(object)), ApplyIl),
                new Dependency(new MethodSpec(manager ?? owner, "DrawWithTargetIfNecessary", false, typeof(void), full), DrawWithTargetIl),
                new Dependency(new MethodSpec(manager ?? owner, "PrepareDrawTarget", false, typeof(void)), PrepareDrawTargetIl),
                .. state.Armor.Dependencies,
            ],
        };
        return _patch;
    }

    public static void Clear()
    {
        _state = null;
        _guard = null;
        _patch = null;
    }

    static Type ReturnTypeOf(Type owner, string method) => owner?.GetMethod(method, Static)?.ReturnType ?? typeof(void);

    /// <summary>What ApplyAllPostProcessingEffects does to get the list. Null when something is not there.</summary>
    static Func<Player, ICollection> ReadEffects(Type utilities, Type effect)
    {
        if (effect == null)
            return null;
        var list = typeof(List<>).MakeGenericType(effect);
        var get = utilities?.GetMethods(Static).SingleOrDefault(method => method.Name == "GetValueRef" && method.GetGenericArguments().Length == 1
            && method.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual([typeof(Player), typeof(string)]))?.MakeGenericMethod(list);
        var value = get?.ReturnType.GetProperty("Value")?.GetMethod;
        if (value?.ReturnType != list)
            return null;
        var player = Expression.Parameter(typeof(Player));
        var found = Expression.Call(get, player, Expression.Constant("PostProcessingEffects"));
        return Expression.Lambda<Func<Player, ICollection>>(Expression.Call(found, value), player).Compile();
    }

    static Func<bool> ReadPending(Type manager)
    {
        var action = manager?.GetProperty("ShaderDrawAction", Static)?.GetMethod;
        var prepared = manager?.GetProperty("UseTargetDrawer", Static)?.GetMethod;
        if (action?.ReturnType != typeof(Action) || prepared?.ReturnType != typeof(bool))
            return null;
        var readAction = action.CreateDelegate<Func<Action>>();
        var readPrepared = prepared.CreateDelegate<Func<bool>>();
        return () => readPrepared() || readAction() != null;
    }

    // ---- The hook ----

    static void DrawPlayers(IPlayerRenderer renderer, Camera camera, IEnumerable<Player> players)
    {
        if (!Program.IsMainThread)
            _guard.KeepHooks(_patch);
        var state = _state;
        if (state.Active && MaySkip(state, players))
        {
            state.Skipped++;
            return;
        }
        state.Drawn++;
        renderer.DrawPlayers(camera, players);
    }

    static bool MaySkip(State state, IEnumerable<Player> players)
    {
        try
        {
            if (state.IsPending())
                return false;
            foreach (var player in players)
            {
                if (state.Effects(player) is { Count: > 0 } || HoldsPartOf(state.Mod, player) || state.Armor.IsWornBy(player))
                    return false;
            }
            return true;
        }
        catch (Exception e)
        {
            // Nothing has happened yet, so the players can still be drawn.
            _guard.ReportException(_patch, e);
            return false;
        }
    }

    /// <summary>
    /// Three beams of the mod apply an effect while they are drawn. None of them is held by a player today. If one were, the
    /// drawing left out here would apply it.
    /// </summary>
    static bool HoldsPartOf(Assembly mod, Player player) =>
        (uint)player.heldProj < (uint)Main.maxProjectiles && Main.projectile[player.heldProj].ModProjectile?.GetType().Assembly == mod;
}
