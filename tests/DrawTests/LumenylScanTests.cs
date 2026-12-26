using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using GuardTests;
using Microsoft.Xna.Framework;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using ZenithFocus.Adapters.Calamity;
using ZenithFocus.Guard;
using Terraria;
using Terraria.DataStructures;
using Terraria.ModLoader;

namespace DrawTests;

/// <summary>Infernum's search for crystals, with its real code on a real map of tiles.</summary>
static class LumenylScanTests
{
    const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    public static void The_same_crystals_are_found() => OnGame(game =>
    {
        int found = 0, nothing = 0;
        for (int seed = 0; seed < 600; seed++)
        {
            var random = new Random(seed);
            game.Fill(random);
            game.Stand(RandomPlace(random));
            game.Switch(false);
            string without = game.Search();
            game.Switch(true);
            long skipped = LumenylScan.Skipped;
            Check.Equal(without, game.Search(), $"seed {seed}");
            if (without == "")
                nothing++;
            else
                found++;
            Check.True(without == "" || LumenylScan.Skipped == skipped, $"seed {seed}: left out although there is one");
        }
        Check.True(found > 100 && nothing > 100, $"{found} with crystals, {nothing} without");
        game.Expect("Active");
    });

    static Vector2 RandomPlace(Random random) => random.Next(12) switch
    {
        0 => new(random.Next(-6000, 200), random.Next(0, 3200)),
        1 => new(random.Next(6000, 14000), random.Next(-3000, 6000)),
        2 => new(float.NaN, 800),
        3 => new(3200, float.PositiveInfinity),
        4 => new(-1e30f, 1e30f),
        _ => new(random.Next(0, 6720) + random.NextSingle(), random.Next(0, 3200) + random.NextSingle()),
    };

    /// <summary>One crystal, one tile inside and one tile outside of every side. Also where the map ends before the area does.</summary>
    public static void The_area_ends_where_the_original_one_does() => OnGame(game =>
    {
        int inside = 0, outside = 0;
        foreach (var place in new Vector2[] { new(3360, 1600), new(3367.99f, 1607.99f), new(3352.5f, 1592.01f), new(500, 300), new(6500, 3100), new(8, 8) })
        {
            int x = (int)(place.X / 16f), y = (int)(place.Y / 16f);
            game.Stand(place);
            foreach (int column in new[] { x - 161, x - 160, x - 159, x, x + 158, x + 159, x + 160, 0, 1, 2, Width - 3, Width - 2, Width - 1 })
            {
                foreach (int row in new[] { y - 51, y - 50, y - 49, y, y + 48, y + 49, y + 50, 0, 1, 2, Height - 3, Height - 2, Height - 1 })
                {
                    if (column is < 0 or >= Width || row is < 0 or >= Height)
                        continue;
                    game.Clear();
                    game.Put(column, row);
                    game.Switch(false);
                    string without = game.Search();
                    game.Switch(true);
                    long skipped = LumenylScan.Skipped;
                    Check.Equal(without, game.Search(), $"at {place}, crystal at {column}, {row}");
                    Check.Equal(without == "" ? 1L : 0L, LumenylScan.Skipped - skipped, $"at {place}, crystal at {column}, {row}: left out");
                    if (without == "")
                        outside++;
                    else
                        inside++;
                }
            }
        }
        Check.True(inside > 50 && outside > 50, $"{inside} inside, {outside} outside");
    });

    public static void In_the_menu_and_with_a_map_that_does_not_fit_the_original_runs() => OnGame(game =>
    {
        game.Clear();
        game.Stand(new(3360, 1600));
        game.Search();
        long searched = LumenylScan.Searched;
        Main.gameMenu = true;
        Check.Equal("", game.Search(), "menu");
        Main.gameMenu = false;
        Check.Equal(1L, LumenylScan.Searched - searched, "menu: searched");
        Main.maxTilesX = Width + 100;
        game.Stand(new(16 * Width, 1600));
        Check.Equal("IndexOutOfRangeException", game.Search(), "wider than the map");
        Main.maxTilesX = Width;
        Main.maxTilesY = Height + 100;
        game.Stand(new(3360, 16 * Height));
        Check.Equal("IndexOutOfRangeException", game.Search(), "higher than the map");
        game.Expect("Active");
    });

    public static void An_exception_leaves_the_search_to_the_original_and_turns_the_patch_off() => OnGame(game =>
    {
        game.Clear();
        Main.player[Main.myPlayer] = null;
        Check.Equal("NullReferenceException", game.Search(), "as without the patch");
        Check.True(game.Status.StartsWith("AutoDisabled (PatchException: NullReferenceException"), game.Status);
    });

    public static void On_another_thread_the_original_runs_and_the_hooks_stay() => OnGame(game =>
    {
        game.Clear();
        game.Stand(new(3360, 1600));
        long skipped = LumenylScan.Skipped, searched = LumenylScan.Searched;
        var thread = new Thread(() => game.Search());
        thread.Start();
        thread.Join();
        Check.Equal((0L, 1L), (LumenylScan.Skipped - skipped, LumenylScan.Searched - searched), "searched");
        Check.Equal(true, game.Guard.GetStatus(LumenylScan.Id).Value.HooksStay, "noticed");
        game.Switch(false);
        game.Search();
        Check.Equal(0L, LumenylScan.Skipped - skipped, "off by its flag");
    });

    /// <summary>Leaving out the search would leave out the hook too, when it is the inner one.</summary>
    public static void A_hook_of_another_mod_always_runs_and_turns_the_patch_off()
    {
        foreach (bool first in new[] { true, false })
        {
            int calls = 0;
            Hook hook = null;
            OnGame(game =>
            {
                using (hook ??= Add(game))
                {
                    game.Clear();
                    game.Stand(new(3360, 1600));
                    Check.Equal("", game.Search(), $"first: {first}, nothing");
                    Check.Equal(1, calls, $"first: {first}, calls");
                    Check.True(game.Status.StartsWith((first ? "NotInstalled" : "AutoDisabled") + " (ForeignDetour: TileLightingSystem.UpdateUI"), $"first: {first}: {game.Status}");
                }
            }, game => first ? hook = Add(game) : null);

            Hook Add(Map game) => new(game.Method, (Action<object, GameTime> original, object system, GameTime time) =>
            {
                calls++;
                original(system, time);
            });
        }
    }

    /// <summary>/stlab threads counts the calls, and the switching of features needs it.</summary>
    public static void The_counter_of_ZenithFocusLab_changes_nothing() => OnGame(game =>
    {
        foreach (var (assembly, allowed) in new[] { ("ZenithFocusLab", true), ("SomeMod", false) })
        {
            var type = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(assembly), AssemblyBuilderAccess.Run).DefineDynamicModule(assembly).DefineType("ThreadCount", TypeAttributes.Public);
            var il = type.DefineMethod("CountLumenyl", MethodAttributes.Public | MethodAttributes.Static, typeof(void), [typeof(Action<object, GameTime>), typeof(object), typeof(GameTime)]).GetILGenerator();
            foreach (var code in new[] { OpCodes.Ldarg_0, OpCodes.Ldarg_1, OpCodes.Ldarg_2 })
                il.Emit(code);
            il.Emit(OpCodes.Callvirt, typeof(Action<object, GameTime>).GetMethod("Invoke"));
            il.Emit(OpCodes.Ret);
            using (new Hook(game.Method, type.CreateType().GetMethod("CountLumenyl")))
                Check.True(game.Status.StartsWith(allowed ? "Active" : "AutoDisabled (ForeignDetour: "), assembly + ": " + game.Status);
        }
    });

    public static void Other_changes_to_the_code_it_counts_on_turn_it_off()
    {
        static void Nothing(ILContext il) => il.IL.InsertBefore(il.Instrs[0], il.IL.Create(Mono.Cecil.Cil.OpCodes.Nop));
        foreach (int which in Enumerable.Range(0, 4))
        {
            OnGame(game =>
            {
                game.Expect("Active");
                var method = which switch
                {
                    0 => game.Method,
                    1 => typeof(WorldGen).GetMethod(nameof(WorldGen.InWorld), [typeof(int), typeof(int), typeof(int)]),
                    2 => typeof(Tilemap).GetMethod("get_Item", [typeof(int), typeof(int)]),
                    _ => typeof(Tile).GetMethod("get_TileType", Any),
                };
                using (new ILHook(method, Nothing))
                    Check.True(game.Status.StartsWith("AutoDisabled (ForeignIlEdit: "), method.Name + ": " + game.Status);
            });
        }
    }

    public static void Missing_mods_and_classes()
    {
        using var guard = new PatchManager(_ => { }, _ => { });
        Check.True(LumenylScan.Create(guard, _ => null) == null, "nothing to register");
        Check.Equal((0L, 0L), (LumenylScan.Skipped, LumenylScan.Searched), "can still be read");
        guard.Register(LumenylScan.Create(guard, name => name == "InfernumMode" ? typeof(string).Assembly : null));
        guard.ApplySettings(_ => true);
        guard.Install(new InstallOptions(false, false, _ => false));
        Check.True(guard.GetStatus(LumenylScan.Id).ToString().StartsWith("NotInstalled (TargetMissing: "), guard.GetStatus(LumenylScan.Id).ToString());
        LumenylScan.Clear();
    }


    const int Width = 420, Height = 200;

    static void OnGame(Action<Map> test, Func<Map, IDisposable> before = null)
    {
        if (InstalledMods.Find("InfernumMode") == null || InstalledMods.Find("CalamityMod") == null)
        {
            Console.WriteLine("      SKIPPED: InfernumMode or CalamityMod is not installed");
            return;
        }
        using var game = new Map(before);
        test(game);
    }

    sealed class Map : IDisposable
    {
        const ushort Crystal = 600;

        public readonly PatchManager Guard = new(_ => { }, _ => { });
        public readonly MethodInfo Method;

        readonly object _system;
        readonly Action<GameTime> _search;
        readonly List<DrawData> _found = [];
        readonly List<Action> _restore = [];
        readonly IDisposable _early;

        public Map(Func<Map, IDisposable> before)
        {
            var infernum = InstalledMods.Find("InfernumMode").Code;
            var system = infernum.GetType("InfernumMode.Core.GlobalInstances.Systems.TileLightingSystem");
            Method = system.GetMethod("UpdateUI", Any);
            _system = RuntimeHelpers.GetUninitializedObject(system);
            _search = Method.CreateDelegate<Action<GameTime>>(_system);
            Keep(infernum.GetType("InfernumMode.Core.GlobalInstances.Systems.ScreenOverlaysSystem"), "<ThingsToDrawOnTopOfBlur>k__BackingField", _found);

            var crystals = InstalledMods.Find("CalamityMod").Code.GetType("CalamityMod.Tiles.Abyss.LumenylCrystals");
            var tile = RuntimeHelpers.GetUninitializedObject(crystals);
            typeof(ModBlockType).GetProperty("Type").SetValue(tile, Crystal);
            var instance = typeof(ContentInstance<>).MakeGenericType(crystals).GetProperty("Instance");
            object old = instance.GetValue(null);
            instance.SetValue(null, tile);
            _restore.Add(() => instance.SetValue(null, old));

            Keep(typeof(Main), "tile", Activator.CreateInstance(typeof(Tilemap), Any, null, [(ushort)Width, (ushort)Height], null));
            Keep(typeof(Main), "maxTilesX", Width);
            Keep(typeof(Main), "maxTilesY", Height);
            Keep(typeof(Main), "gameMenu", false);
            Keep(typeof(Main), "player", Main.player.ToArray());
            var picture = typeof(Terraria.GameContent.TextureAssets).GetField("Tile", Any);
            var pictures = (Array)picture.GetValue(null);
            object oldPicture = pictures.GetValue(Crystal);
            pictures.SetValue(RuntimeHelpers.GetUninitializedObject(picture.FieldType.GetElementType()), Crystal);
            _restore.Add(() => pictures.SetValue(oldPicture, Crystal));
            Stand(new(3360, 1600));

            _early = before?.Invoke(this);
            Guard.Register(LumenylScan.Create(Guard, name => InstalledMods.Find(name)?.Code));
            Guard.ApplySettings(_ => true);
            Guard.Install(new InstallOptions(false, false, _ => false));
            Guard.FinishLoading();
            Guard.UpdateHooks();
        }

        public string Status => Guard.GetStatus(LumenylScan.Id).ToString();

        public void Expect(string status) => Check.Equal(status, Status, "status");

        public void Switch(bool on)
        {
            Guard.SetEnabled(LumenylScan.Id, on);
            Guard.UpdateHooks();
        }

        public void Stand(Vector2 center) => Main.player[Main.myPlayer] = new Player { position = center, width = 0, height = 0 };

        public void Clear() => Array.Clear(Main.tile.GetData<TileTypeData>());

        public void Put(int x, int y)
        {
            Main.tile[x, y].TileType = Crystal;
            Main.tile[x, y].TileFrameX = (short)(x * 18);
        }

        public void Fill(Random random) => Fill(random, random.Next(4) switch { 0 => 0, 1 => 1, 2 => 3, _ => random.Next(300) });

        public void Fill(Random random, int crystals)
        {
            var types = Main.tile.GetData<TileTypeData>();
            for (int i = 0; i < types.Length; i++)
                types[i].Type = (ushort)(random.Next(3) == 0 ? Crystal + random.Next(2) * 2 - 1 : random.Next(500));
            for (int i = 0; i < crystals; i++)
                Put(random.Next(Width), random.Next(Height));
        }

        public void Run(GameTime time)
        {
            _found.Clear();
            _search(time);
        }

        /// <summary>What it wants to draw, or how it failed.</summary>
        public string Search()
        {
            _found.Clear();
            try
            {
                _search(new GameTime());
            }
            catch (Exception e)
            {
                return e.GetType().Name;
            }
            return string.Join(" ", _found.Select(each => $"{each.position.X},{each.position.Y},{each.sourceRect},{each.color}"));
        }

        void Keep(Type owner, string name, object value)
        {
            var field = owner.GetField(name, Any);
            object old = field.GetValue(null);
            field.SetValue(null, value);
            _restore.Add(() => field.SetValue(null, old));
        }

        public void Dispose()
        {
            Guard.Dispose();
            _early?.Dispose();
            Enumerable.Reverse(_restore).ToList().ForEach(restore => restore());
            LumenylScan.Clear();
            Check.True(ShadowScanTests.NothingLeft(typeof(LumenylScan)), "still holds on to the mods");
            Check.Equal(0, DetourManager.GetDetourInfo(Method).Detours.Count(), "left on it");
        }
    }
}
