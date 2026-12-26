using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using MonoMod.RuntimeDetour;
using ZenithFocusLab;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace DrawTests;

/// <summary>/stlab hooks, on the game's own loaders. Every override takes a known time.</summary>
static class HookTests
{
    const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Every_override_gets_its_own_time_and_the_rest_is_what_is_left()
    {
        using var world = new World(20, 40, 60, 0, 0, 0, 0);
        // As a mod does it that changes another one.
        using var foreign = new Hook(typeof(Second).GetMethod("PostAI"), (Action<GlobalNPC, NPC> original, GlobalNPC self, NPC npc) => { original(self, npc); Busy(10); });
        for (int attempt = 0; ; attempt++)
        {
            var (chat, log) = Run("NPC.PostAI", 1.5, () => Array.ForEach(world.Npcs, NPCLoader.PostAI), () =>
                Check.True(DetourManager.GetDetourInfo(typeof(Third).GetMethod("PostAI")) is { IsDetoured: false }, "the overrides are not touched"));
            foreach (string line in attempt == 0 ? chat.Append("only in the log:").Concat(log) : [])
                Console.WriteLine("      " + line);
            Check.True(chat[1].Contains(" ns per call, 5.0 calls per update, "), chat[1]);
            Check.True(chat[2].StartsWith("hooks: 7 classes ran, 8.0 calls in each call of the whole."), chat[2]);
            // Third 60, second 40 and 10 of the hook, the NPC's own one 30, first 20. The others return at once.
            string[] names = ["DrawTests/Third: ", "DrawTests/Second (hooked or edited by DrawTests): ", "the entity's own class, ModNPC: ", "DrawTests/First: "];
            double[] expected = [60, 50, 30, 20];
            bool good = true;
            for (int i = 0; i < 4; i++)
            {
                Check.True(chat[3 + i].StartsWith($"hooks: {i + 1}. {names[i]}5.0 calls per update, "), chat[3 + i]);
                double each = Number(chat[3 + i], "per update, ", " ns each") / 1000;
                good &= each > expected[i] * 0.98 && each < expected[i] * 1.12 + 1;
            }
            double all = Number(chat[1], "::PostAI: ", " ns per call"), sum = Number(chat[2], "they take ", " ns"), rest = Number(chat[2], "The other ", " ns"), idle = Number(chat[2], "the whole took ", " ns");
            good &= sum > 159_000 && Math.Abs(all - sum - rest) < 2 && Math.Abs(rest) < 4000 && Math.Abs(idle - all) < 0.05 * all;
            Check.True(chat[7..].Concat(log).Count(line => line.Contains("calls per update")) == 4 && !chat.Concat(log).Any(line => line.Contains("NOT OPTIMIZED:") || line.Contains("EXCEPTIONS:")), "the four that do nothing come last");
            if (good)
                break;
            Check.True(attempt < 8, string.Join("\n", chat));
        }
        ExpectNoHooks("NPC.PostAI");
    }

    /// <summary>Fifty overrides that do nothing: none of them may seem to take anything.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Our_own_share_is_taken_off()
    {
        using var world = new World(Enumerable.Repeat(0, 50).ToArray());
        Array.ForEach(world.Npcs, npc => typeof(NPC).GetProperty("ModNPC").SetValue(npc, null));
        for (int attempt = 0; ; attempt++)
        {
            var (chat, _) = Run("NPC.PostAI", 1, () => { for (int i = 0; i < 40; i++) Array.ForEach(world.Npcs, NPCLoader.PostAI); });
            double all = Number(chat[1], "::PostAI: ", " ns per call"), sum = Number(chat[2], "they take ", " ns"), idle = Number(chat[2], "the whole took ", " ns");
            string what = $"50 empty overrides take {all:0} ns, {idle:0} with our marks, and {sum:0} of them in the overrides";
            if (Math.Abs(sum) < 0.35 * all && Math.Abs(idle - all) < 0.35 * all)
            {
                Console.WriteLine("      " + what);
                return;
            }
            Check.True(attempt < 8, what);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void A_hook_inside_of_an_override_is_part_of_it()
    {
        using var world = new World(20, 40);
        var loader = HookTimer.Find("NPCLoader::postai", out _);
        world.Inside = (type, npc) =>
        {
            if (type == typeof(First) && npc == world.Npcs[0])
                NPCLoader.PostAI(world.Npcs[1]);
        };
        HookTimer.Hook(loader);
        try
        {
            HookTimer.Start();
            int[] updates = new int[HookTimer.Groups];
            long[] wholes = new long[HookTimer.Groups];
            for (int i = 0; i < 40; i++)
            {
                NPCLoader.PostAI(world.Npcs[0]);
                if (HookTimer.Mode < HookTimer.Groups)
                {
                    updates[HookTimer.Mode]++;
                    wholes[HookTimer.Mode]++;
                }
                HookTimer.NextUpdate();
            }
            var times = HookTimer.Take(0, updates, wholes);
            // The first override also has all of the other NPC in it, with 30 of its own class.
            Check.Equal("First 1, Second 1, own 1", string.Join(", ", times.OrderBy(time => time.Type?.Name ?? "z").Select(time => $"{time.Type?.Name ?? "own"} {time.CallsPerUpdate}")), "calls");
            double first = MethodTimer.ToMs(times.Single(time => time.Type == typeof(First)).Each) * 1000;
            Check.True(first is > 108 and < 1000, $"{first} us");
        }
        finally
        {
            HookTimer.Remove();
        }
        ExpectNoHooks("NPC.PostAI");
    }

    /// <summary>NPCLoader.CanHitNPC asks the same classes for CanHitNPC and then for CanBeHitByNPC, which is another hook.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Other_hooks_in_the_same_loader_are_left_out()
    {
        using var world = new World(1, 1);
        HookTimer.Hook(HookTimer.Find("NPC.CanHitNPC", out _));
        HookTimer.Start();
        for (int i = 0; i < 20; i++)
        {
            Check.True(NPCLoader.CanHitNPC(world.Npcs[0], world.Npcs[1]), "allowed");
            HookTimer.NextUpdate();
        }
        var times = HookTimer.Take(0, [4, 4, 4, 4], [4, 4, 4, 4]);
        Check.Equal("First 1, Second 1, own 1", string.Join(", ", times.OrderBy(time => time.Type?.Name ?? "z").Select(time => $"{time.Type?.Name ?? "own"} {time.CallsPerUpdate}")), "calls");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void After_an_exception_the_next_update_is_timed_again()
    {
        using var world = new World(5);
        bool broken = true;
        world.Inside = (_, _) =>
        {
            if (broken)
                throw new FormatException();
        };
        HookTimer.Hook(HookTimer.Find("NPC.PostAI", out _));
        try
        {
            HookTimer.Start();
            for (int i = 0; i < 20; i++)
            {
                try
                {
                    NPCLoader.PostAI(world.Npcs[0]);
                }
                catch (FormatException)
                {
                }
                broken = false;
                HookTimer.NextUpdate();
            }
            var times = HookTimer.Take(0, [4, 4, 4, 4], [4, 4, 4, 4]);
            Check.Equal("own 1, First 1", string.Join(", ", times.OrderByDescending(time => time.CallsPerUpdate).ThenBy(time => time.Type != null).Select(time => $"{time.Type?.Name ?? "own"} {time.CallsPerUpdate}")), "calls");
        }
        finally
        {
            HookTimer.Remove();
        }
    }

    /// <summary>
    /// The loader of the players catches what an override throws and goes on. Those behind it are timed all the same.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Hooks_of_players()
    {
        var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
        using var hooks = new Planted(typeof(PlayerLoader), "HookPostUpdate", ("indices", new[] { 0, 1, 2 }));
        // Behind the last one there is nobody who could notice it.
        ModPlayer[] middle = [new BusyPlayer(), new ThrowingPlayer(), new PatientPlayer()], last = [new BusyPlayer(), new PatientPlayer(), new ThrowingPlayer()];
        for (int attempt = 0; ; attempt++)
        {
            typeof(Player).GetField("modPlayers", Any).SetValue(player, attempt % 2 == 0 ? middle : last);
            var (chat, log) = Run("Player.PostUpdate", 1, () => PlayerLoader.PostUpdate(player));
            Check.True(chat[2].StartsWith("hooks: 2 classes ran, 2.0 calls in each call of the whole."), string.Join("\n", chat));
            Check.True(chat.Single(line => line.StartsWith("hooks: EXCEPTIONS: ")).StartsWith("hooks: EXCEPTIONS: DrawTests/ThrowingPlayer. "), string.Join("\n", chat));
            double patient = Each(chat, "PatientPlayer"), busy = Each(chat, "BusyPlayer");
            if (attempt > 0 && patient is > 58 and < 68 && busy is > 29 and < 35)
                break;
            Check.True(attempt < 8, string.Join("\n", chat));
        }
        ExpectNoHooks("Player.PostUpdate");
    }

    /// <summary>The updates are counted inside of the very method that is measured.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Hooks_of_systems()
    {
        var counter = new CountingSystem();
        ModSystem[] all = [new BusySystem(), counter, new PatientSystem()];
        using var hooks = new Planted(typeof(SystemLoader), "HookPostUpdateEverything", ("defaultInstances", all));
        for (int attempt = 0; ; attempt++)
        {
            var (chat, log) = Run("System.PostUpdateEverything", 1, SystemLoader.PostUpdateEverything, counted: run => counter.Run = run);
            Check.True(chat[1].Contains(" 1.0 calls per update, ") && chat[2].StartsWith("hooks: 3 classes ran, 3.0 calls in each call of the whole."), string.Join("\n", chat));
            double patient = Each(chat, "PatientSystem"), busy = Each(chat, "BusySystem");
            if (patient is > 58 and < 68 && busy is > 29 and < 35)
                break;
            Check.True(attempt < 8, string.Join("\n", chat));
        }
        ExpectNoHooks("System.PostUpdateEverything");
    }

    /// <summary>In microseconds. Every one is called once per update.</summary>
    static double Each(List<string> chat, string type)
    {
        string line = chat.Single(line => line.Contains($"DrawTests/{type}: "));
        Check.True(line.Contains(": 1.0 calls per update, "), line);
        return Number(line, "per update, ", " ns each") / 1000;
    }

    /// <summary>Other instances in one of the lists of tModLoader.</summary>
    internal sealed class Planted : IDisposable
    {
        readonly Action _undo;

        public Planted(Type loader, string list, (string Field, object Value) planted)
        {
            object hooks = loader.GetField(list, Any).GetValue(null);
            var field = hooks.GetType().GetField(planted.Field, Any);
            object before = field.GetValue(hooks);
            field.SetValue(hooks, planted.Value);
            _undo = () => field.SetValue(hooks, before);
        }

        public void Dispose()
        {
            _undo();
            HookTimer.Remove();
        }
    }

    [Autoload(false)]
    sealed class BusyPlayer : ModPlayer
    {
        public override void PostUpdate() => Busy(30);
    }

    [Autoload(false)]
    sealed class ThrowingPlayer : ModPlayer
    {
        public override void PostUpdate() => throw new FormatException();
    }

    [Autoload(false)]
    sealed class PatientPlayer : ModPlayer
    {
        public override void PostUpdate() => Busy(60);
    }

    [Autoload(false)]
    sealed class BusySystem : ModSystem
    {
        public override void PostUpdateEverything() => Busy(30);
    }

    [Autoload(false)]
    sealed class CountingSystem : ModSystem
    {
        public HookRun Run;

        public override void PostUpdateEverything() => Run.CountUpdate();
    }

    [Autoload(false)]
    sealed class PatientSystem : ModSystem
    {
        public override void PostUpdateEverything() => Busy(60);
    }

    /// <summary>With other parameters and results: they arrive and come back as without the marks.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Arguments_and_results_stay_the_same()
    {
        using var world = new World(1, 1);
        string plain = Results();
        Check.True(plain.Contains("PreAI False") && plain.Contains("damage 22"), plain);
        foreach (string hook in new[] { "NPC.PreAI", "NPC.UpdateLifeRegen", "NPC.DrawEffects", "NPC.PostDraw" })
        {
            HookTimer.Hook(HookTimer.Find(hook, out _));
            HookTimer.Start();
            for (int mode = 0; mode <= HookTimer.Groups; mode++)
            {
                Check.Equal(plain, Results(), $"{hook}, mode {HookTimer.Mode}");
                HookTimer.NextUpdate();
            }
            Check.True(HookTimer.Take(0, [1, 1, 1, 1], [1, 1, 1, 1]).Count(time => time.CallsPerUpdate == 1) >= 2, hook + " was timed");
            HookTimer.Remove();
        }

        string Results()
        {
            world.Seen = "";
            int damage = 0;
            var color = Color.Black;
            bool pre = NPCLoader.PreAI(world.Npcs[0]);
            NPCLoader.UpdateLifeRegen(world.Npcs[0], ref damage);
            NPCLoader.DrawEffects(world.Npcs[0], ref color);
            NPCLoader.PostDraw(world.Npcs[0], null, new Vector2(3, 4), Color.Red);
            return $"PreAI {pre}, damage {damage}, {color}, {world.Seen}";
        }
    }

    /// <summary>The edit has to work on every one of them, or say that it cannot.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void All_hooks_of_the_loaders_can_be_edited()
    {
        int edited = 0;
        List<string> not = [];
        foreach (var loader in HookTimer.All)
        {
            try
            {
                HookTimer.Hook(loader);
                edited++;
            }
            catch (InvalidOperationException e) when (e.Message == "it does not call overrides directly")
            {
                not.Add(loader.Name);
            }
            finally
            {
                HookTimer.Remove();
            }
        }
        Console.WriteLine($"      {edited} edited; do not call overrides directly: {string.Join(", ", not)}");
        Check.True(edited > 250 && not.Count < 25, $"{edited} and {not.Count}");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Code_without_optimizations_is_named()
    {
        using var world = new World(3, 0);
        world.Add<Slow>();
        var (chat, _) = Run("NPC.PostAI", 0.5, () => Array.ForEach(world.Npcs, NPCLoader.PostAI));
        Check.True(chat.Single(line => line.Contains("DrawTests/Slow")).Contains("DrawTests/Slow (NOT OPTIMIZED): "), string.Join("\n", chat));
        Check.True(chat.Any(line => line.StartsWith("hooks: NOT OPTIMIZED: ")), string.Join("\n", chat));
    }

    /// <summary>What works without STLAB_HOOKS=1, as the message of the command says.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Few_hooks_work_in_every_launch()
    {
        var always = TypeTimer.Inside.Concat(GlobalWalk.Methods).Distinct().ToArray();
        Check.Equal("NPCLoader.AI, NPCLoader.PostAI, NPCLoader.PreAI, NPCLoader.ResetEffects, NPCLoader.UpdateLifeRegen, ProjectileLoader.AI, ProjectileLoader.PostAI, ProjectileLoader.PreAI",
            string.Join(", ", always.Select(method => $"{method.DeclaringType.Name}.{method.Name}").Order(StringComparer.Ordinal)), "always");
        Check.True(always.All(method => HookTimer.All.Contains(method)), "the switch adds to them");
        var other = typeof(HookTests).GetMethod(nameof(Names_of_hooks));
        Check.True(!TimeRun.IsKeptVisible(other), "nobody asked");
        TimeRun.KeepVisible([other]);
        Check.True(TimeRun.IsKeptVisible(other), "asked");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Names_of_hooks()
    {
        foreach (var (text, expected) in new[] { ("NPC.PostAI", "NPCLoader.PostAI"), ("npc.postai", "NPCLoader.PostAI"), ("Projectile.PreAI", "ProjectileLoader.PreAI"), ("NPCLoader::DrawEffects", "NPCLoader.DrawEffects"), ("Player.PostUpdate", "PlayerLoader.PostUpdate"), ("system.postupdateeverything", "SystemLoader.PostUpdateEverything"), ("Terraria.ModLoader.NPCLoader.AI", "NPCLoader.AI") })
            Check.Equal(expected, HookTimer.Find(text, out string problem) is { } found ? $"{found.DeclaringType.Name}.{found.Name}" : problem, text);
        Check.Equal("System.PostUpdateEverything", HookTimer.HookOf(typeof(BusySystem).GetMethod("PostUpdateEverything")), "the other way round");
        Check.Equal(null, HookTimer.HookOf(((Action<int>)Busy).Method), "no hook");
        foreach (string text in new[] { "PostAI", "Item.PostUpdate", "NPC.Nothing", "N.PostAI", "" })
            Check.True(HookTimer.Find(text, out string problem) == null && problem.Length > 0, text);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void A_call_from_another_thread_keeps_the_hooks()
    {
        using var world = new World(1);
        HookTimer.Hook(HookTimer.Find("NPC.PostAI", out _));
        HookTimer.Start();
        HookTimer.NextUpdate();
        var thread = new Thread(() => NPCLoader.PostAI(world.Npcs[0]));
        thread.Start();
        thread.Join();
        HookTimer.Stop();
        Check.Equal(0, HookTimer.Take(0, [1, 1, 1, 1], [1, 1, 1, 1]).Count, "not timed");
        Check.True(HookTimer.Others > 0 && !HookTimer.Unhook() && HookTimer.IsHooked, "noticed");
        using (new TimeTests.Menu())
        {
            List<string> chat = [];
            Check.True(!new HookRun(HookTimer.Find("NPC.PostAI", out _), 1).Update(chat.Add, chat.Add) && chat.Single().Contains("Reload mods first"), "no second run on top of that: " + string.Join("; ", chat));
        }
        HookTimer.Remove();
        typeof(HookTimer).GetField("s_others", Any).SetValue(null, 0L);
        ExpectNoHooks("NPC.PostAI");
    }

    /// <param name="counted">Gets the run when <paramref name="update"/> itself counts the updates.</param>
    static (List<string> Chat, List<string> Log) Run(string hook, double seconds, Action update, Action meanwhile = null, Action<HookRun> counted = null)
    {
        TimeRun.KeepVisible(HookTimer.All);
        using var menu = new TimeTests.Menu();
        List<string> chat = [], log = [];
        var run = new HookRun(HookTimer.Find(hook, out _), seconds);
        counted?.Invoke(run);
        while (run.Update(chat.Add, log.Add))
        {
            update();
            if (counted == null)
                run.CountUpdate();
            if (HookTimer.IsHooked)
                meanwhile?.Invoke();
        }
        ExpectNoHooks(hook);
        return (chat, log);
    }

    static double Number(string line, string before, string after) => double.Parse(line.Split(before, 2)[1].Split(after)[0]);

    static void ExpectNoHooks(string hook) => Check.True(!DetourManager.GetDetourInfo(HookTimer.Find(hook, out _)).IsDetoured && !HookTimer.IsHooked, "nothing left on " + hook);

    static void Busy(int microseconds)
    {
        if (microseconds == 0)
            return;
        long end = Stopwatch.GetTimestamp() + microseconds * Stopwatch.Frequency / 1_000_000;
        while (Stopwatch.GetTimestamp() < end)
        {
        }
    }

    /// <summary>Five NPCs with an own class, and as many global classes as there are times. After the seventh they repeat.</summary>
    sealed class World : IDisposable
    {
        static readonly Func<Waiting>[] s_kinds = [() => new First(), () => new Second(), () => new Third(), () => new Fourth(), () => new Fifth(), () => new Sixth(), () => new Seventh()];

        readonly List<Action> _undo = [];
        readonly List<Waiting> _globals = [];

        public readonly NPC[] Npcs;

        /// <summary>What else an override does.</summary>
        public Action<Type, NPC> Inside;

        public string Seen = "";

        public World(params int[] microseconds)
        {
            Npcs = [.. Enumerable.Range(0, 5).Select(_ => (NPC)RuntimeHelpers.GetUninitializedObject(typeof(NPC)))];
            foreach (var npc in Npcs)
            {
                (npc.type, npc.active) = (NPCID.BlueSlime, true);
                typeof(NPC).GetProperty("ModNPC").SetValue(npc, new OwnNpc());
                typeof(NPC).GetField("_globals", Any).SetValue(npc, Array.Empty<GlobalNPC>());
            }
            for (int i = 0; i < microseconds.Length; i++)
                Add(s_kinds[i % s_kinds.Length](), microseconds[i]);
        }

        public void Add<T>() where T : Waiting, new() => Add(new T(), 0);

        void Add(Waiting global, int microseconds)
        {
            (global.World, global.Microseconds) = (this, microseconds);
            typeof(GlobalType<GlobalNPC>).GetProperty("PerEntityIndex").SetValue(global, (short)-1);
            _globals.Add(global);
            GlobalNPC[] all = [.. _globals];
            foreach (string name in new[] { "HookPostAI", "HookPreAI", "HookUpdateLifeRegen", "HookDrawEffects", "HookPostDraw", "HookCanHitNPC", "HookCanBeHitByNPC" })
            {
                object list = typeof(NPCLoader).GetField(name, Any).GetValue(null);
                foreach (var (field, value) in new (string, object)[] { ("hookGlobals", all), ("hookGlobalsByType", Enumerable.Repeat(all, NPCID.Count).ToArray()) })
                {
                    var info = list.GetType().GetField(field, Any);
                    object before = info.GetValue(list);
                    info.SetValue(list, value);
                    _undo.Insert(0, () => info.SetValue(list, before));
                }
            }
        }

        public void Dispose()
        {
            _undo.ForEach(undo => undo());
            HookTimer.Remove();
        }
    }

    [Autoload(false)]
    sealed class OwnNpc : ModNPC
    {
        public override void PostAI() => Busy(30);
    }

    abstract class Waiting : GlobalNPC
    {
        public World World;
        public int Microseconds;

        protected void Work(NPC npc)
        {
            if (Microseconds > 0)
                Busy(Microseconds);
            World.Inside?.Invoke(GetType(), npc);
        }

        public override bool PreAI(NPC npc) => Microseconds != 1;

        public override void UpdateLifeRegen(NPC npc, ref int damage) => damage += 11;

        public override void DrawEffects(NPC npc, ref Color drawColor) => drawColor.G += 7;

        public override void PostDraw(NPC npc, SpriteBatch spriteBatch, Vector2 screenPos, Color drawColor) => World.Seen += $"{GetType().Name} {spriteBatch == null} {screenPos} {drawColor}; ";
    }

    // Every class has its own code, as in the game. With one for all, the processor would always guess right.
    [Autoload(false)] sealed class First : Waiting { public override void PostAI(NPC npc) => Work(npc); }
    [Autoload(false)] sealed class Second : Waiting { public override void PostAI(NPC npc) => Work(npc); }
    [Autoload(false)] sealed class Third : Waiting { public override void PostAI(NPC npc) => Work(npc); }
    [Autoload(false)] sealed class Fourth : Waiting { public override void PostAI(NPC npc) => Work(npc); }
    [Autoload(false)] sealed class Fifth : Waiting { public override void PostAI(NPC npc) => Work(npc); }
    [Autoload(false)] sealed class Sixth : Waiting { public override void PostAI(NPC npc) => Work(npc); }
    [Autoload(false)] sealed class Seventh : Waiting { public override void PostAI(NPC npc) => Work(npc); }

    [Autoload(false)]
    sealed class Slow : Waiting
    {
        [MethodImpl(MethodImplOptions.NoOptimization)]
        public override void PostAI(NPC npc)
        {
        }
    }
}
