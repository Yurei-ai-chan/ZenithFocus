using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using GuardTests;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using ZenithFocus.Adapters.Calamity;
using ZenithFocus.Guard;
using Terraria;
using Terraria.Graphics;
using Terraria.Graphics.Renderers;
using Terraria.ModLoader;

namespace DrawTests;

/// <summary>
/// The hidden drawings of NoxusBoss and CalamityHunt, with their real code and a renderer that only writes down what it is
/// asked to draw. These two patches are not exact: what may be missing is the drawing itself, and nothing else.
/// </summary>
static class HiddenPlayerTests
{
    const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    public static void Only_drawings_without_an_effect_are_left_out() => OnNoxusBoss(game =>
    {
        int left = 0, kept = 0;
        game.Switch(HiddenPlayer.Id, false);
        var without = Enumerable.Range(0, 400).Select(Frame).ToArray();
        game.Switch(HiddenPlayer.Id, true);
        for (int seed = 0; seed < without.Length; seed++)
        {
            var with = Frame(seed);
            var expected = without[seed].ToList();
            foreach (var player in Main.player.Where(player => player.active && game.MayBeLeftOut(player)))
            {
                Check.True(expected.Remove("hidden " + player.whoAmI), $"seed {seed}: the original draws player {player.whoAmI}");
                left++;
            }
            kept += expected.Count(line => line.StartsWith("hidden"));
            Check.Equal(string.Join(", ", expected), string.Join(", ", with), $"seed {seed}");
        }

        string[] Frame(int seed)
        {
            game.Fill(new Random(seed));
            return game.DrawFrame();
        }
        Check.True(left > 200 && kept > 200, $"{left} left out, {kept} kept");
        game.Expect(HiddenPlayer.Id, "Active");
    });

    /// <summary>One at a time, so that a failure says which condition is missing.</summary>
    public static void Each_reason_to_draw_counts_by_itself() => OnNoxusBoss(game =>
    {
        Hidden("nothing special", _ => { }, drawn: false);
        Hidden("an empty list", player => game.Apply(player, 0), drawn: false);
        Hidden("an effect", player => game.Apply(player, 1), drawn: true);
        Hidden("two effects", player => game.Apply(player, 2), drawn: true);
        Hidden("an action that is used up once", _ => game.ShaderDrawAction = () => { }, drawn: true);
        Hidden("the other picture is ready", _ => game.UseTargetDrawer = true, drawn: true);
        Hidden("holds a projectile of NoxusBoss", player => game.Hold(player, ofNoxusBoss: true), drawn: true);
        Hidden("holds another projectile", player => game.Hold(player, ofNoxusBoss: false), drawn: false);
        Hidden("holds a slot that does not exist", player => player.heldProj = Main.projectile.Length, drawn: false);
        if (game.HasCatalyst)
        {
            for (int piece = 0; piece < 7; piece++)
                Hidden("armor effect " + piece, player => game.WearEffect(player, piece), drawn: true);
            foreach (int slot in new[] { 0, 1, 2, 10, 11, 12 })
            {
                Hidden("augmented item in slot " + slot, player => game.WearItem(player, slot, augmented: true), drawn: true);
                Hidden("other item in slot " + slot, player => game.WearItem(player, slot, augmented: false), drawn: false);
            }
            Hidden("augmented accessory", player => game.WearItem(player, 5, augmented: true), drawn: false);
        }

        void Hidden(string what, Action<Player> change, bool drawn)
        {
            game.Empty();
            Main.player[0].active = true;
            change(Main.player[0]);
            long skipped = HiddenPlayer.Skipped, done = HiddenPlayer.Drawn;
            Check.Equal(drawn, game.DrawFrame().Contains("hidden 0"), what);
            Check.Equal(drawn ? (0L, 1L) : (1L, 0L), (HiddenPlayer.Skipped - skipped, HiddenPlayer.Drawn - done), what + ": counted");
        }
    });

    public static void An_exception_is_the_same_and_turns_the_patch_off() => OnNoxusBoss(game =>
    {
        game.Empty();
        Main.player[0].active = true;
        typeof(Player).GetField("modPlayers", Any).SetValue(Main.player[0], null);
        Check.Equal("NullReferenceException", game.DrawFrame()[^1], "as without the patch");
        Check.True(game.Log.Contains("hidden 0"), "drawn first");
        Check.True(game.Status(HiddenPlayer.Id).StartsWith("AutoDisabled (PatchException: NullReferenceException"), game.Status(HiddenPlayer.Id));
    });

    public static void Drawing_on_another_thread_keeps_the_hooks_where_they_are() => OnNoxusBoss(game =>
    {
        game.Empty();
        Main.player[0].active = true;
        var thread = new Thread(() => game.DrawFrame());
        thread.Start();
        thread.Join();
        Check.Equal(true, game.Guard.GetStatus(HiddenPlayer.Id).Value.HooksStay, "noticed");
        game.Switch(HiddenPlayer.Id, false);
        Check.True(game.DrawFrame().Contains("hidden 0"), "off by its flag");
    });

    public static void It_goes_together_with_a_hook_of_another_mod_in_both_orders()
    {
        foreach (bool first in new[] { true, false })
        {
            int calls = 0;
            Hook hook = null;
            OnNoxusBoss(game =>
            {
                using (hook ??= Add(game))
                {
                    game.Empty();
                    Main.player[0].active = true;
                    Check.True(!game.DrawFrame().Contains("hidden 0"), $"first: {first}");
                    Check.Equal(1, calls, "calls");
                    game.Expect(HiddenPlayer.Id, "Active");
                }
            }, before: game => first ? hook = Add(game) : null);

            Hook Add(DrawGame game) => new(game.UpdateTargets, (Action original) =>
            {
                calls++;
                original();
            });
        }
    }

    public static void Other_changes_to_the_code_it_counts_on_turn_it_off()
    {
        static void Nothing(ILContext il) => il.IL.InsertBefore(il.Instrs[0], il.IL.Create(Mono.Cecil.Cil.OpCodes.Nop));
        foreach (string name in new[] { "UpdateTargets", "ApplyAllPostProcessingEffects", "RenderPlayerWithPostProcessing", "ApplyPostProcessingEffect", "DrawWithTargetIfNecessary", "PrepareDrawTarget", "ModifyDrawInfo" })
        {
            OnNoxusBoss(game =>
            {
                game.Expect(HiddenPlayer.Id, "Active");
                if (game.Method(name) is not { } method)
                    return;
                using (new ILHook(method, Nothing))
                {
                    Check.True(game.Status(HiddenPlayer.Id).StartsWith("AutoDisabled (ForeignIlEdit: "), name + ": " + game.Status(HiddenPlayer.Id));
                    game.Empty();
                    Main.player[0].active = true;
                    Check.True(game.DrawFrame().Contains("hidden 0"), "drawn again");
                }
            });
        }
    }

    /// <summary>As after an update.</summary>
    public static void Changed_code_of_NoxusBoss_is_left_alone()
    {
        if (InstalledMods.Find("NoxusBoss") is not { } mod)
            return;
        var changed = mod.With(mod.Code.GetType("NoxusBoss.Core.Graphics.Players.PlayerPostProcessingShaderSystem").GetMethod("UpdateTargets", Any), fromEnd: 7);
        Check.True(StatusWith(name => name == "NoxusBoss" ? changed : null).StartsWith("NotInstalled (UnknownFingerprint: PlayerPostProcessingShaderSystem.UpdateTargets"), "status");
    }

    public static void Missing_mods_and_classes()
    {
        using var guard = new PatchManager(_ => { }, _ => { });
        Check.True(HiddenPlayer.Create(guard, _ => null) == null && HiddenPlayerHunt.Create(guard, _ => null) == null, "nothing to register");
        Check.Equal((0L, 0L, 0L, 0L), (HiddenPlayer.Skipped, HiddenPlayer.Drawn, HiddenPlayerHunt.Skipped, HiddenPlayerHunt.Drawn), "can still be read");
        Check.True(StatusWith(name => name == "NoxusBoss" ? typeof(string).Assembly : null).StartsWith("NotInstalled (TargetMissing: "), "another NoxusBoss");
        // A CatalystMod nobody has read may do anything while a player is drawn.
        if (InstalledMods.Find("NoxusBoss") is { } mod)
            Check.True(StatusWith(name => name == "NoxusBoss" ? mod.Code : name == "CatalystMod" ? typeof(string).Assembly : null).StartsWith("NotInstalled (TargetMissing: "), "another CatalystMod");
    }

    static string StatusWith(Func<string, Assembly> codeOf)
    {
        using var guard = new PatchManager(_ => { }, _ => { });
        guard.Register(HiddenPlayer.Create(guard, codeOf));
        guard.ApplySettings(_ => true);
        guard.Install(new InstallOptions(false, false, _ => false));
        string status = guard.GetStatus(HiddenPlayer.Id).ToString();
        HiddenPlayer.Clear();
        return status;
    }

    // ---- CalamityHunt ----

    public static void Hunt_every_combination_with_idle_outline_leaves_out_only_its_own_part() => OnHunt(game =>
    {
        foreach (float fade in new[] { 0f, 0.0099f, 0.01f, 0.5f, 1f })
        {
            game.Empty();
            Main.player[0].active = Main.player[7].active = true;
            game.Fade = fade;
            Set(false, false);
            string[] without = game.Combine();
            Check.True(without.Contains("hidden 0") && without.Contains("hidden 7") && without.Contains("tiles"), "the original draws both");
            // Either one last, because MonoMod applies the edits in that order.
            foreach (var (tiles, players, tilesFirst) in new[] { (true, false, true), (false, true, true), (true, true, true), (false, false, true), (true, true, false) })
            {
                Set(false, false);
                if (tilesFirst)
                    Set(tiles, players);
                else
                {
                    game.Switch(HiddenPlayerHunt.Id, players);
                    game.Switch(IdleOutline.Id, tiles);
                }
                long noTiles = IdleOutline.Skipped, noPlayers = HiddenPlayerHunt.Skipped;
                bool invisible = fade < 0.01f;
                var expected = without.Where(line => !(players && invisible && line.StartsWith("hidden")));
                Check.Equal(string.Join(", ", expected), string.Join(", ", game.Combine()), $"fade {fade}, tiles {tiles}, players {players}");
                Check.Equal((tiles && invisible ? 1L : 0L, players && invisible ? 2L : 0L), (IdleOutline.Skipped - noTiles, HiddenPlayerHunt.Skipped - noPlayers), "left out");
                game.Expect(IdleOutline.Id, tiles ? "Active" : "Standby (TurnedOff)");
                game.Expect(HiddenPlayerHunt.Id, players ? "Active" : "Standby (TurnedOff)");
            }
        }

        void Set(bool tiles, bool players)
        {
            game.Switch(IdleOutline.Id, tiles);
            game.Switch(HiddenPlayerHunt.Id, players);
        }
    });

    public static void Hunt_augmented_armor_is_drawn_for_that_player_only() => OnHunt(game =>
    {
        if (!game.HasCatalyst)
            return;
        game.Empty();
        Main.player[0].active = Main.player[7].active = true;
        game.WearEffect(Main.player[7], 3);
        var log = game.Combine();
        Check.Equal((false, true), (log.Contains("hidden 0"), log.Contains("hidden 7")), "drawn");
    });

    public static void Hunt_an_exception_draws_the_player_and_turns_the_patch_off() => OnHunt(game =>
    {
        game.Empty();
        Main.player[0].active = true;
        game.Switch(IdleOutline.Id, false);
        game.Forget();
        Check.True(game.Combine().Contains("hidden 0"), "drawn");
        Check.True(game.Status(HiddenPlayerHunt.Id).StartsWith("AutoDisabled (PatchException: NullReferenceException"), game.Status(HiddenPlayerHunt.Id));
    });

    public static void Hunt_drawing_on_another_thread_keeps_the_hooks_where_they_are() => OnHunt(game =>
    {
        game.Empty();
        Main.player[0].active = true;
        var thread = new Thread(() => game.Combine());
        thread.Start();
        thread.Join();
        Check.Equal(true, game.Guard.GetStatus(HiddenPlayerHunt.Id).Value.HooksStay, "noticed");
        game.Switch(HiddenPlayerHunt.Id, false);
        Check.True(game.Combine().Contains("hidden 0"), "off by its flag");
    });

    public static void Hunt_other_changes_turn_it_off() => OnHunt(game =>
    {
        using (new ILHook(game.Method("DrawHighlight"), il => il.IL.InsertBefore(il.Instrs[0], il.IL.Create(Mono.Cecil.Cil.OpCodes.Nop))))
            Check.True(game.Status(HiddenPlayerHunt.Id).StartsWith("AutoDisabled (ForeignIlEdit: "), game.Status(HiddenPlayerHunt.Id));
    });


    static void OnNoxusBoss(Action<DrawGame> test, Func<DrawGame, IDisposable> before = null) => On("NoxusBoss", test, before);

    static void OnHunt(Action<DrawGame> test) => On("CalamityHunt", test, null);

    static void On(string mod, Action<DrawGame> test, Func<DrawGame, IDisposable> before)
    {
        if (InstalledMods.Find(mod) == null)
        {
            Console.WriteLine($"      SKIPPED: {mod} is not installed");
            return;
        }
        using var game = new DrawGame(before);
        test(game);
    }

    /// <summary>Both mods, and a renderer and a graphics card that only take notes.</summary>
    sealed class DrawGame : IDisposable, IPlayerRenderer
    {
        delegate void BeginBatch(SpriteBatch batch, SpriteSortMode sort, BlendState blend, SamplerState sampler, DepthStencilState depth, RasterizerState rasterizer, Effect effect, Matrix matrix);

        public readonly PatchManager Guard = new(_ => { }, _ => { });
        public readonly List<string> Log = [];
        public readonly MethodInfo UpdateTargets;
        public readonly bool HasCatalyst;

        readonly Assembly _noxus = InstalledMods.Find("NoxusBoss")?.Code, _hunt = InstalledMods.Find("CalamityHunt")?.Code, _catalyst = InstalledMods.Find("CatalystMod")?.Code;
        readonly List<IDisposable> _hooks = [];
        readonly List<Action> _restore = [];
        readonly Type _system, _manager, _effect, _data, _wearer, _item, _outline;
        readonly object _shader, _highlight;
        readonly Action _update;

        public DrawGame(Func<DrawGame, IDisposable> before)
        {
            _system = _noxus?.GetType("NoxusBoss.Core.Graphics.Players.PlayerPostProcessingShaderSystem");
            _manager = _noxus?.GetType("NoxusBoss.Core.Graphics.SpecificEffectManagers.LocalPlayerDrawManager");
            _effect = _noxus?.GetType("NoxusBoss.Core.Graphics.Players.PlayerPostProcessingEffect");
            _data = _noxus?.GetType("NoxusBoss.Core.GlobalInstances.PlayerDataManager");
            _wearer = _catalyst?.GetType("CatalystMod.Items.AugmentPlayer");
            _item = _catalyst?.GetType("CatalystMod.Items.CatalystItem");
            _outline = _hunt?.GetType("CalamityHunt.Common.Systems.TileEdgeHighlight");
            HasCatalyst = _catalyst != null;

            Keep(typeof(Main), "instance", Blank(typeof(Main)));
            Keep(typeof(Main), "spriteBatch", Blank(typeof(SpriteBatch)));
            Keep(typeof(Main), "tileBatch", Blank(typeof(TileBatch)));
            Keep(typeof(Main), "PlayerRenderer", this);
            Keep(typeof(Main), "gameMenu", false);
            Keep(typeof(Main), "player", new Player[Main.player.Length]);
            Keep(typeof(Main), "projectile", new Projectile[Main.projectile.Length]);
            Keep(typeof(Main), "maxTilesX", 0);
            var device = (GraphicsDevice)Blank(typeof(GraphicsDevice));
            Replace(typeof(Game).GetProperty("GraphicsDevice").GetMethod, (Func<Game, GraphicsDevice> _, Game _) => device);
            Replace(typeof(GraphicsDevice).GetMethod("SetRenderTarget", [typeof(RenderTarget2D)]), (Action<GraphicsDevice, RenderTarget2D> _, GraphicsDevice _, RenderTarget2D _) => Log.Add("target"));
            Replace(typeof(GraphicsDevice).GetMethod("Clear", [typeof(Color)]), (Action<GraphicsDevice, Color> _, GraphicsDevice _, Color _) => Log.Add("clear"));
            Replace(typeof(SpriteBatch).GetMethod("End"), (Action<SpriteBatch> _, SpriteBatch _) => Log.Add("end"));
            Replace(typeof(SpriteBatch).GetMethods().Single(method => method.Name == "Begin" && method.GetParameters().Length == 7),
                (BeginBatch _, SpriteBatch _, SpriteSortMode _, BlendState _, SamplerState _, DepthStencilState _, RasterizerState _, Effect _, Matrix _) => Log.Add("begin"));
            Replace(typeof(SpriteBatch).GetMethod("Draw", [typeof(Texture2D), typeof(Vector2), typeof(Color)]), (Action<SpriteBatch, Texture2D, Vector2, Color> _, SpriteBatch _, Texture2D _, Vector2 _, Color _) => Log.Add("picture"));

            if (_noxus != null)
            {
                UpdateTargets = _system.GetMethod("UpdateTargets", Any);
                _update = UpdateTargets.CreateDelegate<Action>();
                _shader = RuntimeHelpers.GetUninitializedObject(_system);
                Replace(_system.GetMethod("VerifyPlayerTargetSizes", Any), (Action _) => { });
                var target = _system.GetProperty("PlayerTargets", Any).PropertyType.GetGenericArguments()[1];
                Replace(target.GetMethod("op_Implicit", Any), RenderTarget2D (Func<object, RenderTarget2D> _, object _) => null);
                foreach (string name in new[] { "PlayerTargets", "AuxiliaryTargets" })
                {
                    var pictures = (IDictionary)Activator.CreateInstance(_system.GetProperty(name, Any).PropertyType);
                    for (int i = 0; i < Main.player.Length; i++)
                        pictures[i] = Blank(target);
                    Keep(_system, $"<{name}>k__BackingField", pictures);
                }
                Keep(_manager, "<ShaderDrawAction>k__BackingField", null);
                Keep(_manager, "<UseTargetDrawer>k__BackingField", false);
                Register(_data, 0);
            }
            if (_catalyst != null)
            {
                Register(_wearer, 1);
                var item = Activator.CreateInstance(_item);
                typeof(GlobalType<GlobalItem>).GetProperty("PerEntityIndex").SetValue(item, (short)0);
                SetInstance(_item, item);
            }
            if (_hunt != null)
            {
                _highlight = RuntimeHelpers.GetUninitializedObject(_outline);
                _outline.GetField("tileTarget", Any).SetValue(_highlight, Blank(typeof(RenderTarget2D)));
                SetInstance(_outline, _highlight);
                // Part of the original, so that a hook on it is not a foreign one.
                var begin = new MethodSpec(typeof(TileBatch), "Begin", false, typeof(void));
                var end = new MethodSpec(typeof(TileBatch), "End", false, typeof(void));
                Guard.Register(new Patch("stand-in", [], _ => { })
                {
                    Wraps =
                    [
                        new Wrap(begin, ((Action<Action<TileBatch>, TileBatch>)NoTiles).Method, IlFingerprint.Compute(begin.Find())),
                        new Wrap(end, ((Action<Action<TileBatch>, TileBatch>)NoEnd).Method, IlFingerprint.Compute(end.Find())),
                    ],
                });
            }
            s_log = Log;
            Empty();
            if (before?.Invoke(this) is { } early)
                _hooks.Add(early);
            foreach (var patch in new[] { HiddenPlayer.Create(Guard, CodeOf), IdleOutline.Create(Guard, CodeOf), HiddenPlayerHunt.Create(Guard, CodeOf) }.Where(patch => patch != null))
                Guard.Register(patch);
            Guard.ApplySettings(_ => true);
            Guard.Install(new InstallOptions(false, false, _ => false));
            Guard.FinishLoading();
            Guard.UpdateHooks();
        }

        static List<string> s_log;

        static void NoTiles(Action<TileBatch> original, TileBatch batch) => s_log.Add("tiles");

        static void NoEnd(Action<TileBatch> original, TileBatch batch) => s_log.Add("tiles end");

        static Assembly CodeOf(string mod) => InstalledMods.Find(mod)?.Code;

        public string Status(string id) => Guard.GetStatus(id).ToString();

        public void Expect(string id, string status) => Check.Equal(status, Status(id), id);

        public void Switch(string id, bool on)
        {
            Guard.SetEnabled(id, on);
            Guard.UpdateHooks();
        }

        public MethodInfo Method(string name) => new[] { _system, _manager, _wearer, _outline }.Select(type => type?.GetMethod(name, Any | BindingFlags.DeclaredOnly)).FirstOrDefault(method => method != null);

        // ---- Players ----

        static readonly int[] s_used = [0, 1, 7, 254];

        public void Empty()
        {
            _changing.Clear();
            _effects.Clear();
            for (int i = 0; i < Main.projectile.Length; i++)
                Main.projectile[i] ??= new Projectile();
            for (int i = 0; i < Main.player.Length; i++)
            {
                // The others are never used, and making a player takes long.
                if (Main.player[i] != null && !s_used.Contains(i))
                    continue;
                Main.projectile[20 + i] = new Projectile();
                var player = Main.player[i] = new Player { whoAmI = i, heldProj = -1 };
                var parts = new ModPlayer[2];
                if (_noxus != null)
                    parts[0] = (ModPlayer)Activator.CreateInstance(_data);
                if (_catalyst != null)
                    parts[1] = (ModPlayer)Activator.CreateInstance(_wearer);
                typeof(Player).GetField("modPlayers", Any).SetValue(player, parts);
            }
            if (_noxus != null)
                (ShaderDrawAction, UseTargetDrawer) = (null, false);
        }

        public void Fill(Random random)
        {
            Empty();
            if (random.Next(6) == 0)
                ShaderDrawAction = () => Log.Add("action");
            UseTargetDrawer = random.Next(8) == 0;
            foreach (int slot in s_used)
            {
                var player = Main.player[slot];
                player.active = random.Next(4) != 0;
                if (random.Next(2) == 0)
                    Apply(player, random.Next(3));
                if (random.Next(3) == 0)
                    Hold(player, random.Next(2) == 0);
                if (HasCatalyst && random.Next(5) == 0)
                    WearEffect(player, random.Next(7));
                if (HasCatalyst && random.Next(3) == 0)
                    WearItem(player, random.Next(20), random.Next(2) == 0);
            }
        }

        /// <summary>Said again in the words of the task, and not the way the patch does it.</summary>
        public bool MayBeLeftOut(Player player)
        {
            bool other = ShaderDrawAction != null || UseTargetDrawer;
            bool holds = player.heldProj >= 0 && Main.projectile[player.heldProj].ModProjectile is { } held && held.GetType().Assembly == _noxus;
            return !other && !holds && !_changing.Contains(player.whoAmI) && EffectsOf(player) == 0;
        }

        /// <summary>Players in armor that CatalystMod changes.</summary>
        readonly HashSet<int> _changing = [];

        public Action ShaderDrawAction
        {
            get => (Action)_manager.GetProperty("ShaderDrawAction", Any).GetValue(null);
            set => _manager.GetField("<ShaderDrawAction>k__BackingField", Any).SetValue(null, value);
        }

        public bool UseTargetDrawer
        {
            get => (bool)_manager.GetProperty("UseTargetDrawer", Any).GetValue(null);
            set => _manager.GetField("<UseTargetDrawer>k__BackingField", Any).SetValue(null, value);
        }

        int EffectsOf(Player player) => _effects.GetValueOrDefault(player);

        readonly Dictionary<Player, int> _effects = [];

        /// <summary>With the method of NoxusBoss. Zero leaves an empty list behind, as after the last effect has ended.</summary>
        public void Apply(Player player, int effects)
        {
            var add = _system.GetMethod("ApplyPostProcessingEffect", Any);
            for (int i = 0; i < Math.Max(effects, 1); i++)
            {
                int number = i;
                var constructor = _effect.GetConstructors(Any).First(found => found.GetParameters().Length > 1);
                add.Invoke(null, [player, constructor.Invoke([.. constructor.GetParameters().Select(parameter => parameter.ParameterType == typeof(bool) ? (object)true : (Action<Player>)(_ => Log.Add("effect " + number)))])]);
            }
            if (effects == 0)
                ((IList)ListOf(player)).Clear();
            _effects[player] = effects;
        }

        object ListOf(Player player)
        {
            var get = _noxus.GetType("NoxusBoss.Core.Utilities.Utilities").GetMethods(Any).Single(method => method.Name == "GetValueRef" && method.GetParameters()[0].ParameterType == typeof(Player));
            var list = get.MakeGenericMethod(typeof(List<>).MakeGenericType(_effect)).Invoke(null, [player, "PostProcessingEffects"]);
            return list.GetType().GetProperty("Value").GetValue(list);
        }

        public void Hold(Player player, bool ofNoxusBoss)
        {
            player.heldProj = 20 + player.whoAmI;
            var kind = ofNoxusBoss ? _noxus.GetType("NoxusBoss.Content.Projectiles.TerminusProjectiveBeam") : typeof(OtherProjectile);
            typeof(Projectile).GetProperty("ModProjectile").SetValue(Main.projectile[player.heldProj], RuntimeHelpers.GetUninitializedObject(kind));
        }

        public void WearEffect(Player player, int piece)
        {
            var fields = _wearer.GetFields(Any).Where(field => field.FieldType == typeof(bool) && field.Name.StartsWith("AugAuric")).ToArray();
            fields[piece].SetValue(((ModPlayer[])typeof(Player).GetField("modPlayers", Any).GetValue(player))[1], true);
            _changing.Add(player.whoAmI);
        }

        public void WearItem(Player player, int slot, bool augmented)
        {
            var part = (GlobalItem)Activator.CreateInstance(_item);
            _item.GetField("augmented", Any).SetValue(part, augmented);
            typeof(GlobalType<GlobalItem>).GetProperty("PerEntityIndex").SetValue(part, (short)0);
            var item = player.armor[slot] = new Item { type = 5, stack = 1 };
            typeof(Item).GetField("_globals", Any).SetValue(item, new GlobalItem[] { part });
            if (augmented && slot is < 3 or (> 9 and < 13))
                _changing.Add(player.whoAmI);
        }

        sealed class OtherProjectile : ModProjectile;

        // ---- Drawing ----

        /// <summary>The hidden drawings, and then the visible ones with the hook NoxusBoss has there.</summary>
        public string[] DrawFrame()
        {
            Log.Clear();
            try
            {
                _update();
                var render = _system.GetMethod("RenderPlayerWithPostProcessing", Any);
                On_LegacyPlayerRenderer.orig_DrawPlayerFull draw = (_, _, player) => Log.Add("visible " + player.whoAmI);
                foreach (var player in Main.player.Where(player => player.active))
                    render.Invoke(_shader, BindingFlags.DoNotWrapExceptions, null, [draw, null, null, player], null);
                Log.Add("lists " + string.Join(" ", Main.player.Where(player => player.active).Select(player => ((ICollection)ListOf(player))?.Count ?? -1)));
            }
            catch (Exception e)
            {
                Log.Add(e.GetType().Name);
            }
            return [.. Log];
        }

        public float Fade
        {
            set => _outline.GetField("_fade", Any).SetValue(_highlight, value);
        }

        public void Forget() => SetInstance(_outline, null);

        public string[] Combine()
        {
            Log.Clear();
            On_Main.orig_UpdateAtmosphereTransparencyToSkyColor original = () => Log.Add("original");
            _outline.GetMethod("CombineTileTargets", Any).Invoke(_highlight, BindingFlags.DoNotWrapExceptions, null, [original], null);
            return [.. Log];
        }

        void IPlayerRenderer.DrawPlayers(Camera camera, IEnumerable<Player> players) => Log.AddRange(players.Select(player => "hidden " + player.whoAmI));

        void IPlayerRenderer.DrawPlayer(Camera camera, Player drawPlayer, Vector2 position, float rotation, Vector2 rotationOrigin, float shadow, float scale) => Log.Add("hidden " + drawPlayer.whoAmI);

        void IPlayerRenderer.DrawPlayerHead(Camera camera, Player drawPlayer, Vector2 position, float alpha, float scale, Color borderColor) => Log.Add("head");

        // ---- Setting up ----

        static object Blank(Type type)
        {
            object made = RuntimeHelpers.GetUninitializedObject(type);
            // It would try to free something on the graphics card.
            GC.SuppressFinalize(made);
            return made;
        }

        void Keep(Type owner, string name, object value)
        {
            var field = owner.GetField(name, Any);
            object old = field.GetValue(null);
            field.SetValue(null, value);
            _restore.Add(() => field.SetValue(null, old));
        }

        void Replace(MethodBase method, Delegate hook) => _hooks.Add(new Hook(method, hook));

        void SetInstance(Type type, object instance)
        {
            var property = typeof(ContentInstance<>).MakeGenericType(type).GetProperty("Instance");
            object old = property.GetValue(null);
            property.SetValue(null, instance);
            _restore.Add(() => property.SetValue(null, old));
        }

        void Register(Type player, ushort index)
        {
            var instance = Activator.CreateInstance(player);
            typeof(ModPlayer).GetProperty("Index", Any).SetValue(instance, index);
            SetInstance(player, instance);
        }

        public void Dispose()
        {
            Guard.Dispose();
            _hooks.ForEach(hook => hook.Dispose());
            Enumerable.Reverse(_restore).ToList().ForEach(restore => restore());
            HiddenPlayer.Clear();
            HiddenPlayerHunt.Clear();
            IdleOutline.Clear();
            Check.True(ShadowScanTests.NothingLeft(typeof(HiddenPlayer)) && ShadowScanTests.NothingLeft(typeof(HiddenPlayerHunt)), "still holds on to the mods");
            foreach (var method in new[] { UpdateTargets, Method("CombineTileTargets") }.Where(method => method != null))
                Check.Equal(0, DetourManager.GetDetourInfo(method).ILHooks.Count(), "left on " + method.Name);
        }
    }
}
