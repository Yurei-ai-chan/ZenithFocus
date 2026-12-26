using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Content;
using ZenithFocus.Guard;
using Terraria;
using Terraria.ModLoader;

namespace ZenithFocus.Adapters.Calamity;

/// <summary>
/// Calamity draws the walls of the arena around Supreme Calamitas from thousands of particles, twice per frame, and most
/// of them are outside the screen. This hands the method that draws them a list without those, in the same order.
/// </summary>
/// <remarks>
/// Calamity also updates the particles from its own list, so that list is only read. The particles do not move while they
/// are drawn, and drawing one changes nothing but the picture.
/// </remarks>
// NoJIT: see NullProbe.
[NoJIT]
internal static class ArenaCull
{
    public const string Id = "arena-cull";

    const string ModName = "CalamityMod";

    // The picture of a particle that names none.
    const string UsualImage = "CalamityMod/ExtraTextures/BasicCircle";

    class State
    {
        public volatile bool Active;

        public long Skipped, Drawn;
    }

    /// <summary>The class of the particles is unknown to the compiler, so all code that touches one is generic.</summary>
    sealed class State<T> : State
    {
        public Func<List<T>> All;
        public Test<T> Misses;

        /// <summary>Filled anew for every call.</summary>
        public readonly List<T> Visible = [];
    }

    /// <summary>Whether the particle misses the picture.</summary>
    delegate bool Test<T>(T particle, in View view);

    // CalamityMod 2.2.4
    const string DrawIl = "A9F1312FD13E9F9CDD2A5B76EC816F1B";
    const string PrepareIl = "F31716A452ECAE0A30237B70E2B507D3";
    const string PrepareBatchIl = "E08A2DDBCBCF7CC412E5A5D10D7AAFB2";
    const string PrepareAnyBatchIl = "AC8C98E04E7D9BA7897B5762FE7190BB";

    static State _state;
    static PatchManager _guard;
    static Patch _patch;

    /// <summary>Particles left out, and particles drawn.</summary>
    public static long Skipped => _state?.Skipped ?? 0;

    public static long Drawn => _state?.Drawn ?? 0;

    /// <summary>Returns null when the mod is not loaded. Not before Mod.Load, see <see cref="IdleOutline"/>.</summary>
    /// <param name="codeOf">The code of a loaded mod, or null.</param>
    public static Patch Create(PatchManager guard, Func<string, Assembly> codeOf)
    {
        if (codeOf(ModName) is not { } code)
            return null;

        _guard = guard;
        var arena = code.GetType("CalamityMod.Graphics.Metaballs.ScalArenaMetaball");
        var particle = arena?.GetNestedType("Particle", BindingFlags.Public | BindingFlags.NonPublic) ?? typeof(object);
        var bound = (State)Generic(nameof(Bind), particle).Invoke(null, [arena]);
        var state = _state = bound ?? new State();

        // A class without these methods makes the guard say that they are missing.
        var owner = bound == null ? typeof(ArenaCull) : arena;
        var manager = code.GetType("CalamityMod.Graphics.Metaballs.MetaballManager") ?? typeof(ArenaCull);
        var draw = new MethodSpec(owner, "DrawInstances", false, typeof(void));
        var particles = new MethodSpec(owner, "get_Particles", true, typeof(List<>).MakeGenericType(particle));
        // It decides on the matrix and the render target, and draws in order and without an effect that could move the
        // particles. The other two run in between, and leave all that alone.
        var prepare = new MethodSpec(manager, "PrepareMetaballTargets", false, typeof(void));
        var prepareBatch = new MethodSpec(owner, "PrepareSpriteBatch", false, typeof(void), typeof(SpriteBatch));
        var prepareAnyBatch = new MethodSpec(owner.BaseType, "PrepareSpriteBatch", false, typeof(void), typeof(SpriteBatch));

        _patch = new Patch(Id,
            [new CallRedirect(draw, particles, Generic(nameof(Visible), particle), DrawIl)],
            active => state.Active = active)
        {
            Dependencies = [new Dependency(prepare, PrepareIl), new Dependency(prepareBatch, PrepareBatchIl), new Dependency(prepareAnyBatch, PrepareAnyBatchIl)],
        };
        return _patch;
    }

    public static void Clear()
    {
        _state = null;
        _guard = null;
        _patch = null;
    }

    static MethodInfo Generic(string name, Type particle) =>
        typeof(ArenaCull).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic).MakeGenericMethod(particle);

    /// <summary>Null when something is not there.</summary>
    static State<T> Bind<T>(Type arena)
    {
        var all = arena?.GetMethod("get_Particles", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, []);
        var misses = CompileTest<T>();
        return all?.ReturnType == typeof(List<T>) && misses != null
            ? new State<T> { All = all.CreateDelegate<Func<List<T>>>(), Misses = misses }
            : null;
    }

    static Test<T> CompileTest<T>()
    {
        string[] names = ["Center", "Scale", "Size", "rotation", "TextureToUse", "MaxFrames"];
        var fields = names.Select(name => typeof(T).GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)).ToArray();
        var misses = typeof(View).GetMethod(nameof(View.Misses));
        if (!misses.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(fields.Select(field => field?.FieldType)))
            return null;
        var particle = Expression.Parameter(typeof(T));
        var view = Expression.Parameter(typeof(View).MakeByRefType());
        return Expression.Lambda<Test<T>>(Expression.Call(view, misses, fields.Select(field => Expression.Field(particle, field))), particle, view).Compile();
    }

    // ---- The hook ----

    static List<T> Visible<T>()
    {
        if (!Program.IsMainThread)
            _guard.KeepHooks(_patch);
        var state = (State<T>)_state;
        var all = state.All();
        if (!state.Active)
            return all;
        try
        {
            return Select(state, all);
        }
        catch (Exception e)
        {
            // Nothing has been drawn yet.
            _guard.ReportException(_patch, e);
            return all;
        }
    }

    static List<T> Select<T>(State<T> state, List<T> all)
    {
        var batch = Main.spriteBatch;
        // Once per call: most particles name no picture, and looking it up takes longer than drawing one.
        var usualImage = ModContent.Request<Texture2D>(UsualImage, AssetRequestMode.ImmediateLoad).Value;
        var view = new View(MatrixOf(batch), batch.GraphicsDevice.Viewport, Margin(), usualImage);
        var visible = state.Visible;
        visible.Clear();
        for (int i = 0; i < all.Count; i++)
        {
            // The last one always stays, so that the graphics card is left with the same texture and states.
            if (i == all.Count - 1 || !state.Misses(all[i], view))
                visible.Add(all[i]);
        }
        state.Skipped += all.Count - visible.Count;
        state.Drawn += visible.Count;
        return visible;
    }

    /// <summary>Works out where a particle ends up, the way the method and the sprite batch do.</summary>
    /// <param name="usualImage">Of a particle that names none.</param>
    readonly struct View(Matrix matrix, Viewport picture, float margin, Texture2D usualImage)
    {
        readonly Vector2 _camera = Main.screenPosition;
        readonly float _right = picture.Width + margin, _bottom = picture.Height + margin;

        // How far a circle with a radius of 1 reaches.
        readonly float _reachX = MathF.Sqrt(matrix.M11 * matrix.M11 + matrix.M21 * matrix.M21);
        readonly float _reachY = MathF.Sqrt(matrix.M12 * matrix.M12 + matrix.M22 * matrix.M22);

        public bool Misses(Vector2 center, Vector2 scale, float size, float rotation, Texture2D image, int frames)
        {
            // The method divides by it.
            if (frames <= 0)
                return false;

            center -= _camera;
            float x = center.X * matrix.M11 + center.Y * matrix.M21 + matrix.M41;
            float y = center.X * matrix.M12 + center.Y * matrix.M22 + matrix.M42;
            // Half of both sides together is more than from the middle to a corner. So this circle covers the particle at
            // every rotation, and the rotation need not be worked out.
            image ??= usualImage;
            float radius = (MathF.Abs(scale.X) + MathF.Abs(scale.Y) * (image.Height / frames) / image.Width) * MathF.Abs(size) / 2;
            // Not a place at all: leave it to the graphics card.
            if (!float.IsFinite(x + y + radius + rotation))
                return false;

            float reachX = radius * _reachX, reachY = radius * _reachY;
            return x + reachX < -margin || x - reachX > _right || y + reachY < -margin || y - reachY > _bottom;
        }
    }

    /// <summary>The matrix the particles will really be drawn with.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "transformMatrix")]
    static extern ref Matrix MatrixOf(SpriteBatch batch);

    /// <summary>How far outside the picture a particle has to be, in pixels.</summary>
    // Not inlined, so that /stlab pixels can replace it with a wrong answer and see whether the comparison notices.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static float Margin() => 2;
}
