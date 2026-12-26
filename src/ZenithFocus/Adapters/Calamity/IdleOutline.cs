using System;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework.Graphics;
using ZenithFocus.Guard;
using Terraria;
using Terraria.Graphics;
using Terraria.ModLoader;

namespace ZenithFocus.Adapters.Calamity;

/// <summary>
/// For an outline around tiles that belongs to one attack of one boss, CalamityHunt copies every tile on the screen into a
/// picture of its own, in every frame. While the outline is invisible, this leaves out the tiles. Everything else the
/// method does stays: drawing the players can make dust and use random numbers, and the frame goes on with the render
/// target and the device states it leaves behind. Leaving out the players too is <see cref="HiddenPlayerHunt"/>.
/// </summary>
/// <remarks>
/// The picture has one reader, DrawHighlight, which returns early while the outline is invisible. How visible it is only
/// changes in PostUpdateDusts, so both see the same value in one frame.
/// </remarks>
// NoJIT: see NullProbe.
[NoJIT]
internal static class IdleOutline
{
    public const string Id = "idle-outline";

    internal const string ModName = "CalamityHunt";

    sealed class State
    {
        public volatile bool Active;

        /// <summary>How visible the outline is, from 0 to 1.</summary>
        public Func<float> Fade;

        /// <summary>For the tiles that follow. Decided once per frame.</summary>
        public bool Skip;

        public long Skipped, Drawn;
    }

    // CalamityHunt 1.2.3
    internal const string CombineIl = "88D344291D4DF739403B06022F77FE30";
    const string HighlightIl = "F588BB679E3ED7FF3050DF965B85A534";
    const string PostUpdateDustsIl = "F88368A91FA5139203889903B7F62B2D";

    static State _state;
    static PatchManager _guard;
    static Patch _patch;

    /// <summary>Frames without the tiles, and frames with them.</summary>
    public static long Skipped => _state?.Skipped ?? 0;

    public static long Drawn => _state?.Drawn ?? 0;

    /// <summary>
    /// Returns null when the mod is not loaded: then there is nothing to do and nothing to report. Other mods' code is
    /// first available in Mod.Load, so this cannot run in the constructor.
    /// </summary>
    /// <param name="codeOf">The code of a loaded mod, or null.</param>
    public static Patch Create(PatchManager guard, Func<string, Assembly> codeOf)
    {
        if (codeOf(ModName) is not { } code)
            return null;

        var state = _state = new State();
        _guard = guard;
        var system = code.GetType("CalamityHunt.Common.Systems.TileEdgeHighlight");
        state.Fade = ReadFade(system);
        // A class without these methods makes the guard say that they are missing.
        var owner = state.Fade == null ? typeof(IdleOutline) : system;

        var combine = Combine(owner);
        var begin = new MethodSpec(typeof(TileBatch), "Begin", false, typeof(void));
        var inWorld = new MethodSpec(typeof(WorldGen), "InWorld", true, typeof(bool), typeof(int), typeof(int), typeof(int));

        // The method uses the tile batch for the tiles only, and asks for each one first whether it is in the world.
        _patch = new Patch(Id,
            [
                new CallRedirect(combine, begin, ((Action<TileBatch>)Begin).Method, CombineIl),
                new CallRedirect(combine, inWorld, ((Func<int, int, int, bool>)InWorld).Method, CombineIl),
            ],
            active => state.Active = active)
        {
            Dependencies = ReadersOf(owner),
        };
        return _patch;
    }

    internal static MethodSpec Combine(Type owner) =>
        new(owner, "CombineTileTargets", false, typeof(void), typeof(On_Main.orig_UpdateAtmosphereTransparencyToSkyColor));

    /// <summary>The only method that shows the picture, and the only one that changes how visible the outline is.</summary>
    internal static Dependency[] ReadersOf(Type owner) =>
    [
        new(new MethodSpec(owner, "DrawHighlight", false, typeof(void), typeof(On_Main.orig_DrawPlayers_AfterProjectiles), typeof(Main)), HighlightIl),
        new(new MethodSpec(owner, "PostUpdateDusts", false, typeof(void)), PostUpdateDustsIl),
    ];

    public static void Clear()
    {
        _state = null;
        _guard = null;
        _patch = null;
    }

    /// <summary>The field is private and its class is unknown to the compiler. Null when it is not there.</summary>
    internal static Func<float> ReadFade(Type system)
    {
        var fade = system?.GetField("_fade", BindingFlags.Instance | BindingFlags.NonPublic);
        if (fade?.FieldType != typeof(float))
            return null;
        // What ModContent.GetInstance does.
        var instance = Expression.Property(null, typeof(ContentInstance<>).MakeGenericType(system), "Instance");
        return Expression.Lambda<Func<float>>(Expression.Field(instance, fade)).Compile();
    }

    // ---- The hooks ----

    static void Begin(TileBatch batch)
    {
        if (!Program.IsMainThread)
            _guard.KeepHooks(_patch);
        // Sets device states even when nothing is drawn.
        batch.Begin();
        var state = _state;
        state.Skip = state.Active && IsIdle(state);
        if (state.Skip)
            state.Skipped++;
        else
            state.Drawn++;
    }

    static bool IsIdle(State state)
    {
        try
        {
            return MaySkip(state.Fade());
        }
        catch (Exception e)
        {
            // Nothing has happened yet, so the tiles can still be drawn.
            _guard.ReportException(_patch, e);
            return false;
        }
    }

    /// <summary>Not being in the world is why the method leaves out a tile.</summary>
    static bool InWorld(int x, int y, int fluff) => !_state.Skip && WorldGen.InWorld(x, y, fluff);

    // Not inlined, so that /stlab pixels can replace it with a wrong answer and see whether the comparison notices.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool MaySkip(float fade) => fade < 0.01f;
}
