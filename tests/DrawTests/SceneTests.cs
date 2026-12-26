using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using MonoMod.RuntimeDetour;
using ZenithFocusLab;
using Terraria;
using Terraria.ModLoader;

namespace DrawTests;

/// <summary>/stlab scenes, with scenes whose cost is known.</summary>
static class SceneTests
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    static byte[] _garbage;

    public static void Every_question_gets_its_own_time_and_memory() => TimeTests.Repeat(() =>
    {
        var lines = Measure(_ => true);
        string text = string.Join("\n", lines), busy = Line(lines, ". DrawTests/BusyScene: "), quiet = Line(lines, ". DrawTests/FirstQuietScene: ");
        Check.True(lines.Single(line => line.Contains("1. ")).Contains("DrawTests/BusyScene"), text);
        // 10,000 bytes and what an array needs besides.
        Check.True(busy.Contains(" and 9.79 KB per update") && busy.EndsWith("Active in 100 %"), text);
        Check.True(quiet.Contains(" and 0.00 KB per update") && quiet.EndsWith("Active in 0 %"), text);
        Check.True(text.Contains("3 scenes: ") && text.Contains("DrawTests/QuietScene::IsSceneEffectActive ") && text.Contains("(2 scenes, "), text);
        double active = Number(busy, "IsSceneEffectActive "), visuals = Number(busy, "SpecialVisuals "), properties = Number(busy, "properties ");
        double all = Number(text, "UpdateSceneEffect: "), rest = Number(text, "in no scene: "), check = Number(text, "the whole took ");
        // The music is read twice, once to see whether there is any.
        bool good = active is > 0.099 and < 0.108 && visuals is > 0.049 and < 0.056 && properties is > 0.059 and < 0.068 && all is > 0.359 and < 0.4 && Math.Abs(rest) < 0.012 && Math.Abs(check - all) < 0.015;
        return (good, $"active {active}, visuals {visuals}, properties {properties}, all {all}, rest {rest}, check {check}");
    });

    public static void The_hook_of_another_mod_is_told_apart_from_the_scene() => TimeTests.Repeat(() =>
    {
        var lines = Measure(_ => true);
        string text = string.Join("\n", lines), wrapper = Line(lines, "wrapped by DrawTests: DrawTests/QuietScene::IsSceneEffectActive");
        Check.True(text.Contains("WRAPPED: 1 methods") && wrapper.Contains(", 2.0 calls per update of "), text);
        Check.True(Line(lines, ". DrawTests/FirstQuietScene: ").Contains("(from QuietScene, hooked or edited by DrawTests)"), text);
        double each = Number(wrapper, "per update of "), inside = Number(wrapper, "inside "), takes = Number(wrapper, "The hook takes ");
        return (each is > 73_000 and < 82_000 && inside is > 19_500 and < 24_000 && takes is > 0.106 and < 0.118, wrapper);
    });

    public static void Methods_that_ZenithFocus_watches_are_not_edited()
    {
        var lines = Measure(method => method.DeclaringType != typeof(QuietScene));
        string text = string.Join("\n", lines);
        Check.True(text.Contains("not looked inside, because ZenithFocus watches them: DrawTests.SceneTests+QuietScene::IsSceneEffectActive") && !text.Contains("wrapped by"), text);
    }

    public static void Nothing_stays_behind()
    {
        Measure(_ => true);
        TimeTests.ExpectNoHook(SceneTimer.Update);
        TimeTests.ExpectNoHook(typeof(QuietScene).GetMethod(nameof(ModSceneEffect.IsSceneEffectActive)));
        Check.True(!SceneTimer.IsHooked && SceneTimer.Take(default, default).Length == 0, "nothing is kept of the scenes");
    }

    /// <summary>One turn of the command. The two quiet scenes share a method, and another mod has a hook around that.</summary>
    static List<string> Measure(Func<MethodBase, bool> mayEdit)
    {
        using var menu = new TimeTests.Menu();
        var loader = new SceneEffectLoader();
        var scenes = (List<ModSceneEffect>)typeof(Loader<ModSceneEffect>).GetField("list", Any).GetValue(loader);
        scenes.AddRange([new FirstQuietScene(), new BusyScene(), new SecondQuietScene()]);
        var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
        var lines = new List<string>();
        using var foreign = new Hook(typeof(QuietScene).GetMethod(nameof(ModSceneEffect.IsSceneEffectActive)),
            (Func<ModSceneEffect, Player, bool> original, ModSceneEffect self, Player who) => { TimeTests.Busy(55); return original(self, who); });
        var run = new SceneRun(loader, mayEdit, seconds: 0.4);
        while (run.Update(lines.Add, lines.Add))
        {
            loader.UpdateSceneEffect(player);
            run.CountUpdate();
        }
        return lines;
    }

    static string Line(List<string> lines, string part) => lines.Single(line => line.Contains(part));

    static double Number(string text, string before) => double.Parse(text.Split(before, 2)[1].Split(' ')[0].TrimEnd('.', ',', ';'));

    [Autoload(false)]
    sealed class BusyScene : ModSceneEffect
    {
        public override int Music
        {
            get
            {
                TimeTests.Busy(30);
                return 5;
            }
        }

        public override bool IsSceneEffectActive(Player player)
        {
            _garbage = new byte[10_000];
            TimeTests.Busy(100);
            return true;
        }

        public override void SpecialVisuals(Player player, bool isActive) => TimeTests.Busy(isActive ? 50 : 500);
    }

    abstract class QuietScene : ModSceneEffect
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override bool IsSceneEffectActive(Player player)
        {
            TimeTests.Busy(20);
            return false;
        }
    }

    [Autoload(false)]
    sealed class FirstQuietScene : QuietScene;

    [Autoload(false)]
    sealed class SecondQuietScene : QuietScene;
}
