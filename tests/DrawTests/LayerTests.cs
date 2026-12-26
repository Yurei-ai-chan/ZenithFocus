using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using MonoMod.RuntimeDetour;
using ZenithFocusLab;
using Terraria;
using Terraria.ModLoader;
using Terraria.UI;

namespace DrawTests;

/// <summary>/stlab layers, with layers whose cost is known. Without a graphics card a layer only does its own work.</summary>
static class LayerTests
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic;

    static byte[] _garbage;

    public static void Every_layer_gets_its_own_time_and_memory() => TimeTests.Repeat(() =>
    {
        var lines = Measure(out _);
        double inside = Ms(lines, "Test: Inside"), outer = Ms(lines, "Test: Outer"), twice = Ms(lines, "Test: Twice"), all = Ms(lines, "Main.DrawInterface: ");
        string text = string.Join("\n", lines);
        Check.True(text.Contains("[DrawTests]") && text.Contains("[Terraria]: ") == false, text);
        Check.True(text.Contains("LayerTests") == false && lines.Any(line => line.Contains(". Test: Twice [DrawTests]: ") && line.Contains(", 2.0 draws per frame")), text);
        // 10,000 bytes and what an array needs besides. Nobody else allocates in there.
        Check.True(lines.Any(line => line.Contains("Test: Outer [DrawTests]: ") && line.Contains(" and 9.8 KB per frame")), text);
        Check.True(lines.Any(line => line.Contains("Test: Inside [DrawTests]: ") && line.Contains(" and 0.0 KB per frame")), text);
        Check.True(lines.Any(line => line.Contains("ModifyInterfaceLayers by mod") && line.Contains("DrawTests 0.0") && line.Contains("(ChangingSystem")), text);
        Check.True(!text.Contains("MISSING"), text);
        double modify = Number(text, "of all mods: "), rest = Number(text, "The rest, in no layer: ");
        // The outer one has 100 us of its own and the other one inside.
        bool good = inside is > 0.199 and < 0.215 && outer is > 0.099 and < 0.112 && twice is > 0.099 and < 0.112 && modify is > 0.029 and < 0.036 && rest is > 0.048 and < 0.062 && all is > 0.478 and < 0.53;
        return (good, $"inside {inside}, outer {outer}, twice {twice}, modify {modify}, rest {rest}, all {all}");
    });

    public static void Nothing_stays_behind()
    {
        Measure(out var before);
        Check.True(before, "the layers were drawn the whole time");
        foreach (var method in new MethodBase[] { LayerRun.Interface, LayerRun.Modify, LayerTimer.Draw })
            TimeTests.ExpectNoHook(method);
        Check.True(!LayerTimer.IsHooked && !HookTimer.IsHooked && LayerTimer.Take().Length == 0, "nothing is kept of the layers");
    }

    /// <summary>One turn of the command, with 20 frames in each of 50 updates or so.</summary>
    static List<string> Measure(out bool drawn)
    {
        using var menu = new TimeTests.Menu();
        int draws = 0;
        var inside = new LegacyGameInterfaceLayer("Test: Inside", () => { TimeTests.Busy(200); draws++; return true; });
        var outer = new LegacyGameInterfaceLayer("Test: Outer", () => { _garbage = new byte[10_000]; inside.Draw(); TimeTests.Busy(100); return true; });
        var self = typeof(GameInterfaceLayer).GetMethod("DrawSelf", Any).CreateDelegate<Func<GameInterfaceLayer, bool>>();
        var game = (Main)RuntimeHelpers.GetUninitializedObject(typeof(Main));
        GC.SuppressFinalize(game);
        var lines = new List<string>();
        using (new HookTests.Planted(typeof(SystemLoader), "HookModifyInterfaceLayers", ("defaultInstances", new ModSystem[] { new ChangingSystem() })))
        using (new Hook(LayerTimer.Draw, (Func<GameInterfaceLayer, bool> original, GameInterfaceLayer layer) => self(layer)))
        using (new Hook(LayerRun.Interface, (Action<Main, GameTime> original, Main main, GameTime time) =>
        {
            List<GameInterfaceLayer> layers = [outer];
            SystemLoader.ModifyInterfaceLayers(layers);
            layers.ForEach(layer => layer.Draw());
            TimeTests.Busy(50);
        }))
        {
            var draw = LayerRun.Interface.CreateDelegate<Action<GameTime>>(game);
            var run = new LayerRun(seconds: 0.4);
            while (run.Update(lines.Add, lines.Add))
            {
                for (int frame = 0; frame < 2; frame++)
                {
                    draw(null);
                    TimeTests.Frame();
                }
                run.CountUpdate();
            }
        }
        drawn = draws > 100;
        return lines;
    }

    static double Ms(List<string> lines, string name) => Number(lines.Single(line => line.Contains(name + (name.EndsWith(' ') ? "" : " ["))), name.EndsWith(' ') ? name : "]: ");

    static double Number(string text, string before) => double.Parse(text.Split(before, 2)[1].Split(' ')[0]);

    [Autoload(false)]
    sealed class ChangingSystem : ModSystem
    {
        public override void ModifyInterfaceLayers(List<GameInterfaceLayer> layers)
        {
            TimeTests.Busy(30);
            // New ones in every frame, as many mods do it.
            for (int i = 0; i < 2; i++)
                layers.Add(new LegacyGameInterfaceLayer("Test: Twice", () => { TimeTests.Busy(50); return true; }));
        }
    }
}
