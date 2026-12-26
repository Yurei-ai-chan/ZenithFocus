using System;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ZenithFocus.Guard;
using Terraria;
using Terraria.ModLoader;

namespace ZenithFocus.Adapters.Calamity;

/// <summary>
/// Calamity draws the rain of the Old Duke in every frame of every world: 54 large sheets and every drop. Everywhere else it is
/// fully transparent. This leaves both out while their color is 0. The rain still falls, because it uses random numbers.
/// </summary>
// NoJIT: see NullProbe.
[NoJIT]
internal static class ClearRain
{
    public const string Id = "clear-rain";

    /// <summary>One of the two methods.</summary>
    sealed class Part
    {
        /// <summary>The first times it draws as always, so that the images are loaded at the same moment as without us. The first drop comes in the second frame.</summary>
        public int Before = 2;

        public long LeftOut, Drawn;
    }

    sealed class State
    {
        public volatile bool Active;

        /// <summary>How strong the rain is, and how strong it can get.</summary>
        public Func<object, float> Strength, Strongest;

        public readonly Part Sheets = new(), Drops = new();
    }

    // CalamityMod 2.2.4
    const string SheetsIl = "C8C174903D5C31B85796F2C08BAB3F62";
    const string DropsIl = "343A175CE6D32B0177D8AA5E7CC275F3";
    const string DropIl = "68ACA696C6E3E3A7D44E60DAF302EE02";

    // tModLoader 1.4.4.9, build 2026.10.3.1
    const string DrawIl = "5BA8BCF8B5C86A55396A8E8754B8EED9";
    const string DrawScaledIl = "A05EC93275D352EBC0AEBB5E7019E1F7";
    const string BatchIl = "6C9CA58D6FE55288534607E6CBF7DEDF";

    static State _state;
    static PatchManager _guard;
    static Patch _patch;

    /// <summary>How often the sheets or the drops were not drawn.</summary>
    public static long Skipped => _state == null ? 0 : _state.Sheets.LeftOut + _state.Drops.LeftOut;

    /// <summary>In the order of the text Status.ClearRainCounts.</summary>
    public static object[] Counts => [_state.Sheets.LeftOut, _state.Drops.LeftOut, _state.Sheets.Drawn + _state.Drops.Drawn];

    /// <summary>Returns null when the mod is not loaded. Not before Mod.Load, see <see cref="IdleOutline"/>.</summary>
    /// <param name="codeOf">The code of a loaded mod, or null.</param>
    public static Patch Create(PatchManager guard, Func<string, Assembly> codeOf)
    {
        if (codeOf("CalamityMod") is not { } code)
            return null;

        var state = _state = new State();
        _guard = guard;
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var rain = code.GetType("CalamityMod.ForegroundDrawing.LoopingTextures.LoopingTextureForeground");
        var torrent = code.GetType("CalamityMod.ForegroundDrawing.LoopingTextures.NuclearTorrentForeground");
        var drop = torrent?.GetNestedType("NuclearRaindrop", BindingFlags.Public | BindingFlags.NonPublic);
        var (strength, strongest) = (rain?.GetField("Intensity", Any), rain?.GetMethod("get_IntensityMaximum", Any, []));
        bool found = drop != null && torrent.IsSubclassOf(rain) && strength?.FieldType == typeof(float) && strongest?.ReturnType == typeof(float);
        if (found)
        {
            var self = Expression.Parameter(typeof(object));
            state.Strength = Expression.Lambda<Func<object, float>>(Expression.Field(Expression.Convert(self, rain), strength), self).Compile();
            state.Strongest = Expression.Lambda<Func<object, float>>(Expression.Call(Expression.Convert(self, rain), strongest), self).Compile();
        }
        // A class without the method makes the guard say that it is missing.
        var (sheets, drops) = found ? (rain, torrent) : (typeof(ClearRain), typeof(ClearRain));
        Type[] sprite = [typeof(Texture2D), typeof(Vector2), typeof(Rectangle?), typeof(Color), typeof(float), typeof(Vector2)];
        _patch = new Patch(Id, [], active => state.Active = active)
        {
            MoreEdits =
            [
                new Shortcut(new MethodSpec(sheets, "Draw", false, typeof(void)), Shortcut.Part.Return, 0, Question(nameof(SheetsAreClear), sheets), SheetsIl),
                new Shortcut(new MethodSpec(drops, "PostDraw", false, typeof(void)), Shortcut.Part.Return, 0, Question(nameof(DropsAreClear), drops), DropsIl),
            ],
            Dependencies =
            [
                new Dependency(new MethodSpec(drop ?? typeof(ClearRain), "Draw", false, typeof(void), drop ?? typeof(object), torrent ?? typeof(object)), DropIl),
                new Dependency(new MethodSpec(typeof(Main), nameof(Main.EntitySpriteDraw), true, typeof(void), [.. sprite, typeof(float), typeof(SpriteEffects), typeof(float)]), DrawIl),
                new Dependency(new MethodSpec(typeof(Main), nameof(Main.EntitySpriteDraw), true, typeof(void), [.. sprite, typeof(Vector2), typeof(SpriteEffects), typeof(float)]), DrawScaledIl),
                new Dependency(new MethodSpec(typeof(SpriteBatch), nameof(SpriteBatch.Draw), false, typeof(void), [.. sprite, typeof(Vector2), typeof(SpriteEffects), typeof(float)]), BatchIl),
            ],
        };
        return _patch;
    }

    static MethodInfo Question(string name, Type owner) => typeof(ClearRain).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic).MakeGenericMethod(owner);

    public static void Clear()
    {
        _state = null;
        _guard = null;
        _patch = null;
    }

    // ---- The hooks. The colors are worked out as in the two methods. ----

    static bool SheetsAreClear<T>(T rain) where T : class => IsClear(_state.Sheets, rain, (state, self) =>
    {
        float strength = state.Strength(self);
        return new Color(strength, strength, strength, 0f);
    });

    static bool DropsAreClear<T>(T rain) where T : class => IsClear(_state.Drops, rain, (state, self) =>
    {
        float strength = state.Strength(self) / state.Strongest(self) / 4f;
        return Color.White.MultiplyRGBA(new Color(strength, strength, strength, strength));
    });

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool IsGone(Color color) => color.PackedValue == 0;

    static bool IsClear(Part part, object rain, Func<State, object, Color> colorOf)
    {
        if (!Program.IsMainThread)
            _guard.KeepHooks(_patch);
        var state = _state;
        if (!state.Active)
            return false;
        try
        {
            if (part.Before == 0 && IsGone(colorOf(state, rain)) && Main.CurrentDrawnEntityShader <= 0 && InvisibleSprites.LeaveNoTrace(Main.spriteBatch))
            {
                part.LeftOut++;
                return true;
            }
            part.Before = Math.Max(part.Before - 1, 0);
            part.Drawn++;
        }
        catch (Exception e)
        {
            // Nothing has been drawn yet.
            _guard.ReportException(_patch, e);
        }
        return false;
    }
}
