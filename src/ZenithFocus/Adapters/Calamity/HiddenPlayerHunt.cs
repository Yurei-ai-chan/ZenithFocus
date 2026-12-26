using System;
using System.Reflection;
using Microsoft.Xna.Framework;
using ZenithFocus.Guard;
using Terraria;
using Terraria.Graphics;
using Terraria.Graphics.Renderers;
using Terraria.ModLoader;

namespace ZenithFocus.Adapters.Calamity;

/// <summary>
/// For the outline <see cref="IdleOutline"/> is about, CalamityHunt also draws every player once more per frame. This leaves
/// out that drawing while the outline is invisible.
/// </summary>
/// <remarks>
/// NOT the same as without the patch, and meant to be so: see <see cref="HiddenPlayer"/>. That is why it has its own switch
/// and is not part of idle-outline, which changes nothing.
/// </remarks>
// NoJIT: see NullProbe.
[NoJIT]
internal static class HiddenPlayerHunt
{
    public const string Id = "hidden-player-hunt";

    sealed class State
    {
        public volatile bool Active;

        /// <summary>How visible the outline is, from 0 to 1.</summary>
        public Func<float> Fade;

        public CatalystArmor Armor;

        public long Skipped, Drawn;
    }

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
        if (codeOf(IdleOutline.ModName) is not { } code)
            return null;

        var system = code.GetType("CalamityHunt.Common.Systems.TileEdgeHighlight");
        var state = _state = new State { Fade = IdleOutline.ReadFade(system), Armor = new CatalystArmor(codeOf) };
        _guard = guard;
        // A class without these methods makes the guard say that they are missing.
        var owner = state.Fade == null || state.Armor.IsUnknown ? typeof(HiddenPlayerHunt) : system;
        _patch = new Patch(Id,
            [
                new CallRedirect(IdleOutline.Combine(owner),
                    new MethodSpec(typeof(IPlayerRenderer), nameof(IPlayerRenderer.DrawPlayer), false, typeof(void),
                        typeof(Camera), typeof(Player), typeof(Vector2), typeof(float), typeof(Vector2), typeof(float), typeof(float)),
                    ((Action<IPlayerRenderer, Camera, Player, Vector2, float, Vector2, float, float>)DrawPlayer).Method, IdleOutline.CombineIl),
            ],
            active => state.Active = active)
        {
            Dependencies = [.. IdleOutline.ReadersOf(owner), .. state.Armor.Dependencies],
        };
        return _patch;
    }

    public static void Clear()
    {
        _state = null;
        _guard = null;
        _patch = null;
    }

    // ---- The hook ----

    static void DrawPlayer(IPlayerRenderer renderer, Camera camera, Player player, Vector2 position, float rotation, Vector2 rotationOrigin, float shadow, float scale)
    {
        if (!Program.IsMainThread)
            _guard.KeepHooks(_patch);
        var state = _state;
        if (state.Active && MaySkip(state, player))
        {
            state.Skipped++;
            return;
        }
        state.Drawn++;
        renderer.DrawPlayer(camera, player, position, rotation, rotationOrigin, shadow, scale);
    }

    static bool MaySkip(State state, Player player)
    {
        try
        {
            return state.Fade() < 0.01f && !state.Armor.IsWornBy(player);
        }
        catch (Exception e)
        {
            // Nothing has happened yet, so the player can still be drawn.
            _guard.ReportException(_patch, e);
            return false;
        }
    }
}
