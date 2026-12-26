using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using MonoMod.RuntimeDetour;
using ReLogic.Content;
using ZenithFocus.Adapters.Calamity;
using ZenithFocus.Guard;
using Terraria.ModLoader;

namespace DrawTests;

/// <summary>
/// Runs the method that draws the particles, Calamity's own where it is installed, and looks at the corners the game's
/// sprite batch worked out for the graphics card.
/// </summary>
static class ArenaCullTests
{
    const int Width = 1924, Height = 1084;

    static readonly Matrix[] Matrices =
    [
        Matrix.Identity,
        Matrix.CreateTranslation(-962, -542, 0) * Matrix.CreateScale(2, 2, 1) * Matrix.CreateTranslation(962, 542, 0),
        // Upside down, as with a gravitation potion.
        Matrix.CreateScale(1.3f, -1.3f, 1) * Matrix.CreateTranslation(-250, 1200, 0),
        Matrix.CreateTranslation(-962, -542, 0) * Matrix.CreateRotationZ(0.7f) * Matrix.CreateScale(0.8f, 1.1f, 1) * Matrix.CreateTranslation(962, 542, 0),
    ];

    public static void What_is_left_out_misses_the_picture_and_the_rest_stays_in_order() => OnEach(game =>
    {
        foreach (var matrix in Matrices)
        {
            game.Matrix = matrix;
            game.Fill(new Random(5), 4000);
            var before = game.Particles.Cast<object>().ToArray();
            var values = before.Select(game.Values).ToArray();
            game.Guard.SetEnabled(ArenaCull.Id, false);
            game.Guard.UpdateHooks();
            var all = game.Draw();
            game.Guard.SetEnabled(ArenaCull.Id, true);
            game.Guard.UpdateHooks();
            var (skipped, drawn) = (ArenaCull.Skipped, ArenaCull.Drawn);
            var some = game.Draw();

            Check.Equal(4000, all.Count, "without the patch");
            Check.Equal((4000L - some.Count, (long)some.Count), (ArenaCull.Skipped - skipped, ArenaCull.Drawn - drawn), "counters");
            int next = 0, outside = 0, missed = 0;
            foreach (var quad in all)
            {
                bool isOutside = IsOutside(quad, matrix, 2);
                outside += isOutside ? 1 : 0;
                if (next < some.Count && quad == some[next])
                {
                    next++;
                    missed += isOutside ? 1 : 0;
                }
                else
                {
                    Check.True(isOutside, $"left out, but it is in the picture: {quad}");
                }
            }
            Check.Equal(some.Count, next, "drawn in the same order");
            Check.True(outside > 2000 && some.Count > 200, $"a scene that proves something: {outside} outside, {some.Count} drawn");
            Check.True(missed < outside / 20, $"{missed} of {outside} outside were drawn all the same");
            Check.True(before.SequenceEqual(game.Particles.Cast<object>(), ReferenceEqualityComparer.Instance), "the list is as it was");
            Check.True(values.SequenceEqual(before.Select(game.Values)), "and so are the particles");
        }
        game.Expect("Active");
    });

    public static void Without_a_sensible_place_a_particle_counts_as_visible() => OnEach(game =>
    {
        var far = new Vector2(1e6f, 0);
        foreach (float value in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            foreach (string field in new[] { "Center", "Scale", "Size", "rotation" })
            {
                game.Particles.Clear();
                game.Add(far, 16).Set(field, value);
                game.Add(far, 16);
                game.Add(far, 16);
                Check.Equal(2, game.Draw().Count, $"{field} = {value}: this one and the last one");
            }
        }
    });

    public static void Without_frames_it_fails_as_before() => OnEach(game =>
    {
        game.Add(new Vector2(1e6f, 0), 16).Set("MaxFrames", 0);
        game.Add(new Vector2(1e6f, 0), 16);
        try
        {
            game.Draw();
            Check.True(false, "drawn");
        }
        catch (TargetInvocationException e) when (e.InnerException is DivideByZeroException)
        {
        }
        game.Expect("Active");
    });

    public static void The_last_one_is_drawn_even_when_all_are_outside() => OnEach(game =>
    {
        Check.Equal(0, game.Draw().Count, "no particles");
        for (int i = 0; i < 5; i++)
            game.Add(new Vector2(-5000 - i * 100, 0), 16);
        Check.Equal(-5400f, MathF.Round(game.Draw().Single().Average(corner => corner.X)), "the last one");
        Check.Equal((4L, 1L), (ArenaCull.Skipped, ArenaCull.Drawn), "counters");
    });

    /// <summary>A long wall whose ends and middle are far away from the picture, and still it goes through it.</summary>
    public static void A_wall_through_the_picture_stays() => OnEach(game =>
    {
        foreach (float rotation in new[] { 0, 0.3f, MathF.PI / 2 })
        {
            game.Particles.Clear();
            var along = new Vector2(-MathF.Sin(rotation), MathF.Cos(rotation));
            game.Add(new Vector2(Width, Height) / 2 + along * 4000, 1).Set("Scale", new Vector2(30, 10000)).Set("rotation", rotation);
            game.Add(new Vector2(1e6f, 0), 16);
            Check.Equal(2, game.Draw().Count, $"at {rotation}");
        }
    });

    /// <summary>Once for every particle would take longer than drawing all of them.</summary>
    public static void The_usual_picture_is_looked_up_once_per_call() => OnEach(game =>
    {
        for (int i = 0; i < 50; i++)
            game.Add(new Vector2(i * 100, 0), 16);
        int lookups = 0;
        using (new Hook(((Func<string, string>)AssetPathHelper.CleanPath).Method, (Func<string, string> original, string path) =>
        {
            lookups++;
            return original(path);
        }))
            game.Draw();
        Check.Equal(2, lookups, "one of the method and one of the patch");
    });

    public static void A_failure_turns_the_patch_off_and_draws_everything() => OnEach(game =>
    {
        game.Fill(new Random(5), 100);
        var device = game.Device;
        game.Device = null;
        Check.Equal(100, game.Draw().Count, "no device");
        game.Expect("AutoDisabled (PatchException: NullReferenceException)");
        game.Device = device;
        Check.Equal(100, game.Draw().Count, "afterwards");
    });

    /// <summary>What /stlab pixels does for its counterexample. It finds the method by name.</summary>
    public static void The_margin_can_be_replaced_by_a_careless_one() => OnEach(game =>
    {
        // 100 pixels inside the picture, at each side.
        foreach (var at in new Vector2[] { new(100, 500), new(Width - 100, 500), new(900, 100), new(900, Height - 100), new(900, 500), new(900, 500) })
            game.Add(at, 16);
        using (new Hook(typeof(ArenaCull).GetMethod("Margin", BindingFlags.Static | BindingFlags.NonPublic), (Func<float> original) => original() - 200))
            Check.Equal(2, game.Draw().Count, "as if the picture were smaller");
        Check.Equal(6, game.Draw().Count, "careful again");
    });

    public static void Drawing_on_another_thread_keeps_the_hooks_where_they_are() => OnEach(game =>
    {
        game.Add(new Vector2(-9000, 0), 10);
        game.Add(new Vector2(100, 100), 10);
        Check.Equal(1, game.Draw().Count, "left out one");
        Check.Equal(false, game.Guard.GetStatus(ArenaCull.Id).Value.HooksStay, "main thread");
        int drawn = 0;
        var thread = new Thread(() => drawn = game.Draw().Count);
        thread.Start();
        thread.Join();
        Check.Equal(1, drawn, "still works");
        Check.Equal(true, game.Guard.GetStatus(ArenaCull.Id).Value.HooksStay, "another thread");
        game.Guard.SetEnabled(ArenaCull.Id, false);
        game.Guard.UpdateHooks();
        Check.Equal(2, game.Draw().Count, "off by its flag");
        game.Expect("Standby (TurnedOff)");
    });

    public static void Unknown_code_is_left_alone()
    {
        using var game = new ArenaGame(typeof(CalamityMod.Graphics.Metaballs.ScalArenaMetaball).Assembly, allowUnverified: false);
        Check.True(game.Status.StartsWith("NotInstalled (UnknownFingerprint: ScalArenaMetaball.DrawInstances "), game.Status);
        game.Fill(new Random(5), 100);
        Check.Equal((100, 0L), (game.Draw().Count, ArenaCull.Skipped), "not hooked");
    }

    public static void Without_the_mod_there_is_no_patch()
    {
        using var guard = new PatchManager(_ => { }, _ => { });
        Check.True(ArenaCull.Create(guard, _ => null) == null, "nothing to register");
        Check.Equal((0L, 0L), (ArenaCull.Skipped, ArenaCull.Drawn), "counters can still be read");
    }

    public static void Another_mod_without_the_class_is_reported()
    {
        using var guard = new PatchManager(_ => { }, _ => { });
        guard.Register(ArenaCull.Create(guard, _ => typeof(string).Assembly));
        guard.ApplySettings(_ => true);
        guard.Install(new InstallOptions(false, true, _ => false));
        var status = guard.GetStatus(ArenaCull.Id).Value;
        Check.Equal((PatchState.NotInstalled, PatchReason.TargetMissing), (status.State, status.Reason), "status");
        guard.Dispose();
        ArenaCull.Clear();
    }

    /// <summary>With a stand-in, and with the mod if it is here.</summary>
    static void OnEach(Action<ArenaGame> test)
    {
        using (var game = new ArenaGame(typeof(CalamityMod.Graphics.Metaballs.ScalArenaMetaball).Assembly).Expect("Active"))
            test(game);
        if (RealGame.Mod("CalamityMod") is not { } mod)
        {
            Console.WriteLine("      with a stand-in only: CalamityMod is not installed");
            return;
        }
        // Without permission to work with unknown code, so this also says whether the patch fits the installed version.
        using (var game = new ArenaGame(mod, allowUnverified: false).Expect("Active"))
            test(game);
    }

    static bool IsOutside(Quad quad, Matrix matrix, float margin)
    {
        var corners = quad.Select(corner => Vector2.Transform(corner, matrix)).ToArray();
        return corners.All(at => at.X < -margin) || corners.All(at => at.X > Width + margin)
            || corners.All(at => at.Y < -margin) || corners.All(at => at.Y > Height + margin);
    }

    /// <summary>The corners of one particle, before the matrix.</summary>
    sealed record Quad(Vector2 A, Vector2 B, Vector2 C, Vector2 D) : IEnumerable<Vector2>
    {
        public IEnumerator<Vector2> GetEnumerator() => new List<Vector2> { A, B, C, D }.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>One particle, whose class the compiler does not know.</summary>
    sealed class Particle(object particle)
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        public Particle Set(string name, object value)
        {
            var field = particle.GetType().GetField(name, Any);
            field.SetValue(particle, field.FieldType == typeof(Vector2) && value is float same ? new Vector2(same) : value);
            return this;
        }

        public string Values() => string.Join(" ", particle.GetType().GetFields(Any).Select(field => field.GetValue(particle)));
    }

    /// <summary>The patch in a guard, and as much of the game as drawing into a batch needs. Nothing reaches a graphics card.</summary>
    sealed class ArenaGame : IDisposable
    {
        const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        public readonly PatchManager Guard = new(_ => { }, _ => { });

        readonly SpriteBatch _batch = Bare<SpriteBatch>();
        readonly IDictionary<string, Mod> _mods;
        readonly MethodInfo _draw;
        readonly object _arena;
        readonly Texture2D[] _images;

        public ArenaGame(Assembly calamity, bool allowUnverified = true)
        {
            var arena = calamity.GetType("CalamityMod.Graphics.Metaballs.ScalArenaMetaball");
            _arena = RuntimeHelpers.GetUninitializedObject(arena);
            _draw = arena.GetMethod("DrawInstances", Any);
            Particles = (IList)arena.GetProperty("Particles", Any).GetValue(null);
            Particles.Clear();

            // The picture for particles without one comes from an asset, which answers with the default while it is not loaded.
            _images = [Image(64, 64), Image(1, 1000), Image(40, 120)];
            Asset<Texture2D>.DefaultValue = _images[0];
            var mod = (Mod)RuntimeHelpers.GetUninitializedObject(typeof(ModLoaderMod));
            typeof(Mod).GetProperty("Assets").SetValue(mod, new AssetRepository(null));
            _mods = (IDictionary<string, Mod>)typeof(ModLoader).GetField("modsByName", Any).GetValue(null);
            _mods["CalamityMod"] = mod;

            foreach (string name in new[] { "vertexInfo", "textureInfo", "spriteInfos", "sortedSpriteInfos" })
            {
                var field = typeof(SpriteBatch).GetField(name, Any);
                field.SetValue(_batch, Array.CreateInstance(field.FieldType.GetElementType(), 8192));
            }
            Matrix = Matrix.Identity;
            Device = Bare<GraphicsDevice>();
            typeof(GraphicsDevice).GetField("INTERNAL_viewport", Any).SetValue(Device, new Viewport(0, 0, Width, Height));
            Terraria.Main.spriteBatch = _batch;
            Terraria.Main.screenPosition = new Vector2(30000, 5000);

            Guard.Register(ArenaCull.Create(Guard, name => name == "CalamityMod" ? calamity : null));
            Guard.ApplySettings(_ => true);
            Guard.Install(new InstallOptions(false, allowUnverified, _ => false));
            Guard.FinishLoading();
        }

        public IList Particles { get; }

        public string Status => Guard.GetStatus(ArenaCull.Id).ToString();

        public Matrix Matrix
        {
            get => (Matrix)typeof(SpriteBatch).GetField("transformMatrix", Any).GetValue(_batch);
            set => typeof(SpriteBatch).GetField("transformMatrix", Any).SetValue(_batch, value);
        }

        public GraphicsDevice Device
        {
            get => _batch.GraphicsDevice;
            set => typeof(GraphicsResource).GetField("graphicsDevice", Any).SetValue(_batch, value);
        }

        public ArenaGame Expect(string status)
        {
            Check.Equal(status, Status, "status");
            return this;
        }

        /// <param name="at">Where on the screen, before the matrix.</param>
        public Particle Add(Vector2 at, float size)
        {
            var type = Particles.GetType().GenericTypeArguments[0];
            object particle = Activator.CreateInstance(type, Any, null, [at + Terraria.Main.screenPosition, Vector2.Zero, size], null);
            Particles.Add(particle);
            return new Particle(particle);
        }

        public string Values(object particle) => new Particle(particle).Values();

        /// <summary>Particles of all kinds, most of them outside the picture, and many at its edges.</summary>
        public void Fill(Random random, int count)
        {
            Particles.Clear();
            var back = Matrix.Invert(Matrix);
            for (int i = 0; i < count; i++)
            {
                var at = new Vector2(random.NextSingle() * 3 - 1, random.NextSingle() * 3 - 1) * new Vector2(Width, Height);
                if (i % 4 == 0)
                    at.X = random.Next(2) * Width + random.NextSingle() * 80 - 40;
                var particle = Add(Vector2.Transform(at, back), random.NextSingle() * 50 - 10).Set("rotation", random.NextSingle() * 7)
                    .Set("Scale", new Vector2(random.NextSingle() * 3 - 1, random.NextSingle() * 2));
                if (i % 3 == 1)
                    particle.Set("TextureToUse", _images[1]).Set("Scale", new Vector2(1, 0.001f + random.NextSingle() * 0.002f));
                if (i % 3 == 2)
                    particle.Set("TextureToUse", _images[2]).Set("MaxFrames", 3).Set("CurrentFrame", random.Next(3));
            }
        }

        /// <summary>What a frame puts into the batch.</summary>
        public List<Quad> Draw()
        {
            typeof(SpriteBatch).GetField("numSprites", Any).SetValue(_batch, 0);
            typeof(SpriteBatch).GetField("beginCalled", Any).SetValue(_batch, true);
            _draw.Invoke(_arena, null);
            int count = (int)typeof(SpriteBatch).GetField("numSprites", Any).GetValue(_batch);
            var vertices = (Array)typeof(SpriteBatch).GetField("vertexInfo", Any).GetValue(_batch);
            var corners = Enumerable.Range(0, 4).Select(i => vertices.GetType().GetElementType().GetField("Position" + i, Any)).ToArray();
            return Enumerable.Range(0, count).Select(i => vertices.GetValue(i)).Select(quad =>
            {
                var at = corners.Select(corner => (Vector3)corner.GetValue(quad)).Select(corner => new Vector2(corner.X, corner.Y)).ToArray();
                return new Quad(at[0], at[1], at[2], at[3]);
            }).ToList();
        }

        static Texture2D Image(int width, int height)
        {
            var image = Bare<Texture2D>();
            typeof(Texture2D).GetProperty("Width").SetValue(image, width);
            typeof(Texture2D).GetProperty("Height").SetValue(image, height);
            return image;
        }

        // Its finalizer would try to free something on the graphics card.
        static T Bare<T>()
        {
            var bare = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
            GC.SuppressFinalize(bare);
            return bare;
        }

        public void Dispose()
        {
            Guard.Dispose();
            ArenaCull.Clear();
            _mods.Remove("CalamityMod");
            Particles.Clear();
            Check.Equal(0, DetourManager.GetDetourInfo(_draw).ILHooks.Count(), "left on DrawInstances");
        }

        sealed class ModLoaderMod : Mod;
    }
}
