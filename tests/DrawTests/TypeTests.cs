using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using MonoMod.RuntimeDetour;
using ZenithFocus.Adapters.V144;
using ZenithFocus.Guard;
using ZenithFocusLab;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace DrawTests;

/// <summary>/stlab types, on the game's own ProjectileAI and NPCAI. Everything they call takes a known time.</summary>
static class TypeTests
{
    const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    const int Bullet = ProjectileID.Bullet, Arrow = ProjectileID.WoodenArrowFriendly, Eye = NPCID.EyeofCthulhu;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Every_part_gets_its_own_time() => Repeat(() =>
    {
        using var world = new World();
        // Mods put these in while loading, one of them with a high priority. Ours comes later and still has to be the outermost.
        using var usual = new Hook(TypeTimer.ProjectileAi, (Action<Projectile> original, Projectile projectile) => { Busy(20); original(projectile); Busy(10); });
        using var high = new Hook(TypeTimer.NpcAi, (Action<NPC> original, NPC npc) => { Busy(30); original(npc); }, new DetourConfig("OtherMod", 1_000_000));
        var cost = Begin();
        for (int i = 0; i < 20; i++)
        {
            ProjectileLoader.ProjectileAI(world.Projectile(Bullet, own: 40));
            NPCLoader.NPCAI(world.Npc(Eye, own: 50));
        }
        End();
        var projectile = TypeTimer.Take(npcs: false, cost).Single();
        var npc = TypeTimer.Take(npcs: true, cost).Single();
        Check.Equal(("Terraria/Bullet", 20L, 20L), (projectile.Name, projectile.Calls, projectile.OwnCalls), "projectile");
        Check.Equal(("Terraria/EyeofCthulhu", 20L, 20L), (npc.Name, npc.Calls, npc.OwnCalls), "npc");
        Check.True(TypeTimer.MarksWork(npcs: false) && TypeTimer.MarksWork(npcs: true), "all marks were passed");
        // Three times its own one and the game's AI. The hooks wait for 10, 20 and 30.
        return (Near(projectile, around: 30, hooks: 60, own: 160) && Near(npc, around: 30, hooks: 60, own: 200), $"{Show(projectile)}; {Show(npc)}");
    });

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void A_mod_that_stops_the_AI_is_noticed() => Repeat(() =>
    {
        using var world = new World();
        var cost = Begin();
        for (int i = 0; i < 20; i++)
        {
            world.Global.Allow = i % 4 == 0;
            ProjectileLoader.ProjectileAI(world.Projectile(Bullet, own: 40));
        }
        End();
        var type = TypeTimer.Take(npcs: false, cost).Single();
        Check.Equal((20L, 5L), (type.Calls, type.OwnCalls), "own AI allowed in one of four");
        // Without it: only PostAI of its own, and the hooks of PreAI and PostAI.
        return (Near(type, around: 0, hooks: 40 + 20 / 4, own: 40 + 120 / 4), Show(type));
    });

    /// <summary>A projectile runs an NPC, and that runs another projectile of the first type.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void An_AI_inside_of_another_one_counts_once_and_for_its_own_type() => Repeat(() =>
    {
        using var world = new World(global: false);
        var inner = world.Projectile(Bullet, own: 10);
        var other = world.Projectile(Arrow, own: 20);
        var npc = world.Npc(Eye, own: 30, inside: () => { ProjectileLoader.ProjectileAI(inner); ProjectileLoader.ProjectileAI(other); });
        var outer = world.Projectile(Bullet, own: 40, inside: () => NPCLoader.NPCAI(npc));
        var cost = Begin();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < 20; i++)
            ProjectileLoader.ProjectileAI(outer);
        double wall = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        End();
        var projectiles = TypeTimer.Take(npcs: false, cost);
        var npcs = TypeTimer.Take(npcs: true, cost);
        Check.Equal("Terraria/Bullet 40, Terraria/WoodenArrowFriendly 20, Terraria/EyeofCthulhu 20", string.Join(", ", projectiles.Concat(npcs).Select(type => $"{type.Name} {type.Calls}")), "calls");
        double all = projectiles.Concat(npcs).Sum(type => type.All);
        Check.True(all <= wall, $"{all} ms booked in {wall} ms");
        // Four times own each: 160 and 40 for the two bullets, 80 for the arrow, 120 for the NPC.
        return (Near(projectiles[0], 0, 0, 100) && Near(projectiles[1], 0, 0, 80) && Near(npcs[0], 0, 0, 120) && all > wall * 0.95,
            string.Join("; ", projectiles.Concat(npcs).Select(Show)) + $"; {all:0.00} of {wall:0.00} ms");
    });

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void The_type_at_the_start_counts()
    {
        using var world = new World(global: false);
        var cost = Begin();
        var changing = world.Projectile(Bullet, own: 1);
        world.OnInside(changing, () => changing.type = Arrow);
        ProjectileLoader.ProjectileAI(changing);
        foreach (int type in new[] { -5, 1_000_000 })
            ProjectileLoader.ProjectileAI(world.Projectile(type, own: 1));
        End();
        Check.Equal("Terraria/Bullet 1, Terraria/None 2", string.Join(", ", TypeTimer.Take(npcs: false, cost).OrderBy(type => type.Name).Select(type => $"{type.Name} {type.Calls}")), "types");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void An_exception_gives_the_clock_back()
    {
        using var world = new World(global: false);
        var cost = Begin();
        var broken = world.Projectile(Arrow, own: 1);
        world.OnInside(broken, () => throw new FormatException());
        // The first exception of a process takes some milliseconds.
        try
        {
            ProjectileLoader.ProjectileAI(broken);
        }
        catch (FormatException)
        {
        }
        TypeTimer.Start();
        var outer = world.Projectile(Bullet, own: 100, inside: () =>
        {
            try
            {
                ProjectileLoader.ProjectileAI(broken);
            }
            catch (FormatException)
            {
            }
        });
        ProjectileLoader.ProjectileAI(outer);
        long before = TypeTimer.Take(npcs: false, cost).Sum(type => type.Calls);
        Busy(3000);
        ProjectileLoader.ProjectileAI(world.Projectile(Arrow, own: 1));
        End();
        var types = TypeTimer.Take(npcs: false, cost);
        Check.Equal((2L, 3L), (before, types.Sum(type => type.Calls)), "calls");
        Check.True(types.Single(type => type.Name.EndsWith("Bullet")).All > 0.35, "goes on for the outer one");
        Check.True(types.Single(type => type.Name.EndsWith("Friendly")).All < 2, "and stands still between them: " + string.Join("; ", types.Select(Show)));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Our_own_share_is_taken_off() => Repeat(() =>
    {
        const int Calls = 20_000;
        using var world = new World(global: false, wait: false);
        var projectile = world.Projectile(Bullet, own: 0);
        double alone = Enumerable.Range(0, 7).Select(_ => Loop(projectile)).Order().ElementAt(3);
        double whole = Timed(noParts: "not wanted", out double wholeShare), split = Timed(noParts: null, out double splitShare);
        // The split makes the game run copies, which are slower than what is there without us.
        return (Math.Abs(whole - alone) < 40 && Math.Abs(split - alone) < 200 && wholeShare > 50 && splitShare > wholeShare,
            $"an AI that does nothing takes {alone:0} ns alone, {whole:0} timed, {split:0} timed with parts; our own share is {wholeShare:0} ns per AI, with parts {splitShare:0}");

        double Timed(string noParts, out double share)
        {
            var cost = Begin(noParts);
            double timed = Enumerable.Range(0, 7).Select(_ =>
            {
                TypeTimer.Start();
                Loop(projectile);
                return TypeTimer.Take(npcs: false, cost).Single().All * 1e6 / Calls;
            }).Order().ElementAt(3);
            End();
            share = MethodTimer.ToMs(cost.Total) * 1e6;
            return timed;
        }

        static double Loop(Projectile projectile)
        {
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < Calls; i++)
                ProjectileLoader.ProjectileAI(projectile);
            return MethodTimer.ToMs(Stopwatch.GetTimestamp() - start) * 1e6 / Calls;
        }
    });

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void A_whole_run_ranks_the_types_and_leaves_nothing_behind()
    {
        using var world = new World();
        using var menu = new TimeTests.Menu();
        List<string> chat = [], log = [];
        // Eighteen types, and each one takes longer than the one before.
        var projectiles = Enumerable.Range(1, 18).Select(type => world.Projectile(type, own: 10 * type)).ToArray();
        var (npcs, others) = (Main.npc, Main.projectile);
        (Main.npc, Main.projectile) = ([], projectiles);
        Array.ForEach(projectiles, projectile => projectile.active = true);
        try
        {
            string order = "";
            var run = new TypeRun(seconds: 0.4, null, () => { order += $"out {TypeTimer.IsHooked} "; return () => order += $"in {TypeTimer.IsHooked}"; });
            while (run.Update(chat.Add, log.Add))
            {
                Array.ForEach(projectiles, ProjectileLoader.ProjectileAI);
                run.CountUpdate();
            }
            Check.Equal("out False in False", order, "other hooks of ours go out before and come back after ours");
        }
        finally
        {
            (Main.npc, Main.projectile) = (npcs, others);
        }
        foreach (string line in chat.Append("only in the log:").Concat(log))
            Console.WriteLine("      " + line);
        Check.Equal((9, 10), (chat.Count, log.Count), "lines: two about the run, one per kind, five types here and ten there");
        Check.True(chat[1].StartsWith("types: PROJECTILE: ") && chat[1].Contains(" 18 types, 18.0 calls per update with 18.0 active. The first 15 below take 9") && !chat[1].Contains("MISSING"), chat[1]);
        for (int i = 0; i < 15; i++)
        {
            string line = i < 5 ? chat[2 + i] : log[i - 5];
            Check.True(line.StartsWith($"types: PROJECTILE {i + 1}. Terraria/{ProjectileID.Search.GetName(18 - i)}: 1.0 calls per update, "), line);
        }
        Check.True(chat[7] == "types: NPC: no AI ran", chat[7]);
        ExpectNoHooks();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Without_parts_ZenithFocuss_patches_stay_as_they_are()
    {
        using var menu = new TimeTests.Menu();
        using var guard = new PatchManager(_ => { }, _ => { });
        guard.Register(NullProbe.Create(guard));
        guard.ApplySettings(_ => true);
        guard.Install(new InstallOptions(false, true, _ => false));
        guard.FinishLoading();
        // ZenithFocus does not like foreign hooks on the game's own AI. Style 0 does nothing there.
        using var world = new World(vanilla: false);
        Check.Equal("null-probe Active", PatchSwitch.Statuses(guard), "status before");
        // Its own method is hooked by us too, but not edited.
        Check.Equal("null-probe", string.Join(", ", PatchSwitch.Watching(guard, TypeTimer.ProjectileAi)), "an edit would be noticed");
        Check.Equal("", string.Join(", ", TypeTimer.Inside.SelectMany(method => PatchSwitch.Watching(guard, method))), "the marks do not bother it");
        var chat = new List<string>();
        var run = new TypeRun(0.1, "because of a test");
        while (run.Update(chat.Add, chat.Add))
        {
            ProjectileLoader.ProjectileAI(world.Projectile(Bullet, own: 5));
            run.CountUpdate();
        }
        Check.Equal("null-probe Active", PatchSwitch.Statuses(guard), "status");
        Check.True(chat[2].StartsWith("types: PROJECTILE 1. Terraria/Bullet: 1.0 calls per update, ") && !chat[2].Contains("hooks"), chat[2]);
        Check.Equal("types: the times are not split into parts: because of a test", chat[^1], "why");
        guard.Dispose();
        NullProbe.Clear();
        ExpectNoHooks();
    }

    /// <summary>Nothing says so by itself when the game was compiled with a copy of a method.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Missing_calls_are_reported()
    {
        var run = new TypeRun(1);
        Check.Equal("NPC: no AI ran", run.Lines("NPC", [], 0, parts: true).Single(), "nobody there");
        Check.True(run.Lines("NPC", [], 90, parts: true).Single().Contains("although"), "somebody is there");
        List<TypeTime> types = [new("A", 50, 50, 0, 1, 1)];
        Check.True(run.Lines("NPC", types, 100, parts: true).First().Contains("SOME CALLS ARE MISSING"), "half of them");
        Check.True(!run.Lines("NPC", types, 50, parts: true).First().Contains("MISSING"), "all of them");
        Check.True(run.Lines("NPC", types, 50, parts: false).First().Contains("the marks were not passed"), "no marks");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void An_AI_on_another_thread_keeps_the_hooks()
    {
        using var world = new World(global: false);
        Begin();
        var thread = new Thread(() => ProjectileLoader.ProjectileAI(world.Projectile(Bullet, own: 1)));
        thread.Start();
        thread.Join();
        TypeTimer.Stop();
        Check.Equal(0, TypeTimer.Take(npcs: false, default).Count, "not timed");
        Check.True(TypeTimer.Others > 0 && !TypeTimer.Unhook() && TypeTimer.IsHooked, "noticed");
        TypeTimer.Remove();
        ExpectNoHooks();
    }

    static TypeCost Begin(string noParts = null)
    {
        TimeRun.KeepVisible([TypeTimer.ProjectileAi, TypeTimer.NpcAi, .. TypeTimer.Inside]);
        TypeTimer.Hook(noParts);
        Check.Equal(noParts, TypeTimer.NoParts, "marks fit");
        var cost = TypeTimer.MeasureCost(marks: noParts == null);
        TypeTimer.Start();
        return cost;
    }

    static void End()
    {
        TypeTimer.Stop();
        Check.True(TypeTimer.Unhook(), "hooks out");
    }

    static void ExpectNoHooks()
    {
        foreach (var method in TypeTimer.Inside.Append(TypeTimer.ProjectileAi).Append(TypeTimer.NpcAi))
            Check.True(!DetourManager.GetDetourInfo(method).IsDetoured, $"nothing left on {method.DeclaringType.Name}.{method.Name}");
    }

    /// <summary>Microseconds per call, with some room for the wait that ends a little late.</summary>
    static bool Near(TypeTime type, double around, double hooks, double own) => Fits(type.Around / type.Calls, around) && Fits(type.Hooks / type.Calls, hooks) && Fits(type.Own / type.Calls, own);

    static bool Fits(double ms, double expected) => ms * 1000 >= expected * 0.97 - 0.25 && ms * 1000 <= expected * 1.12 + 3;

    static string Show(TypeTime type) => $"{type.Name} {type.Around * 1000 / type.Calls:0.0} around, {type.Hooks * 1000 / type.Calls:0.0} hooks, {type.Own * 1000 / type.Calls:0.0} own";

    static void Busy(int microseconds)
    {
        long end = Stopwatch.GetTimestamp() + microseconds * Stopwatch.Frequency / 1_000_000;
        while (Stopwatch.GetTimestamp() < end)
        {
        }
    }

    static void Repeat(Func<(bool Good, string What)> measure)
    {
        string what = "";
        for (int i = 0; i < 10; i++)
        {
            (bool good, what) = measure();
            if (!good)
                continue;
            Console.WriteLine("      " + what);
            return;
        }
        throw new Exception(what);
    }

    /// <summary>
    /// Projectiles and NPCs with an AI of a mod, and one global hook for each kind. PreAI, AI and PostAI of an entity wait
    /// as long as it says, and so does the game's own AI.
    /// </summary>
    sealed class World : IDisposable
    {
        public readonly WaitingGlobal Global = new();

        readonly List<IDisposable> _hooks = [];
        readonly List<Action> _undo = [];
        readonly WaitingGlobalNpc _globalNpc = new();

        public World(bool global = true, bool wait = true, bool vanilla = true)
        {
            if (vanilla)
            {
                _hooks.Add(new Hook(typeof(Projectile).GetMethod("VanillaAI"), (Action<Projectile> _, Projectile projectile) => { if (wait) ((WaitingProjectile)projectile.ModProjectile).Vanilla(); }));
                _hooks.Add(new Hook(typeof(NPC).GetMethod("VanillaAI"), (Action<NPC> _, NPC npc) => ((WaitingNpc)npc.ModNPC).Vanilla()));
            }
            if (!global)
                return;
            foreach (string name in new[] { "HookPreAI", "HookAI", "HookPostAI" })
            {
                Plant(typeof(ProjectileLoader), name, Global, ProjectileID.Count);
                Plant(typeof(NPCLoader), name, _globalNpc, NPCID.Count);
            }
        }

        void Plant<T>(Type loader, string name, T global, int types)
        {
            object list = loader.GetField(name, Any).GetValue(null);
            T[] globals = [global];
            foreach (var (field, value) in new (string, object)[] { ("hookGlobals", globals), ("hookGlobalsByType", Enumerable.Repeat(globals, types).ToArray()) })
            {
                var info = list.GetType().GetField(field, Any);
                object before = info.GetValue(list);
                info.SetValue(list, value);
                _undo.Add(() => info.SetValue(list, before));
            }
        }

        public Projectile Projectile(int type, int own, Action inside = null)
        {
            var projectile = (Projectile)RuntimeHelpers.GetUninitializedObject(typeof(Projectile));
            projectile.type = type;
            typeof(Projectile).GetField("_globals", Any).SetValue(projectile, new GlobalProjectile[] { Global });
            typeof(Projectile).GetProperty("ModProjectile").SetValue(projectile, new WaitingProjectile { Own = own, Inside = inside });
            return projectile;
        }

        public void OnInside(Projectile projectile, Action inside) => ((WaitingProjectile)projectile.ModProjectile).Inside = inside;

        public NPC Npc(int type, int own, Action inside = null)
        {
            var npc = (NPC)RuntimeHelpers.GetUninitializedObject(typeof(NPC));
            npc.type = type;
            typeof(NPC).GetField("_globals", Any).SetValue(npc, new GlobalNPC[] { _globalNpc });
            typeof(NPC).GetProperty("ModNPC").SetValue(npc, new WaitingNpc { Own = own, Inside = inside });
            return npc;
        }

        public void Dispose()
        {
            _undo.ForEach(undo => undo());
            _hooks.ForEach(hook => hook.Dispose());
            if (TypeTimer.IsHooked)
                TypeTimer.Remove();
        }
    }

    [Autoload(false)]
    sealed class WaitingProjectile : ModProjectile
    {
        public int Own;
        public Action Inside;

        public override bool PreAI()
        {
            Busy(Own);
            return true;
        }

        public void Vanilla() => Busy(Own);

        public override void AI()
        {
            Busy(Own);
            Inside?.Invoke();
        }

        public override void PostAI() => Busy(Own);
    }

    [Autoload(false)]
    sealed class WaitingNpc : ModNPC
    {
        public int Own;
        public Action Inside;

        public override bool PreAI()
        {
            Busy(Own);
            return true;
        }

        public void Vanilla() => Busy(Own);

        public override void AI()
        {
            Busy(Own);
            Inside?.Invoke();
        }

        public override void PostAI() => Busy(Own);
    }

    [Autoload(false)]
    sealed class WaitingGlobal : GlobalProjectile
    {
        public bool Allow = true;

        public override bool PreAI(Projectile projectile)
        {
            Busy(10);
            return Allow;
        }

        public override void AI(Projectile projectile) => Busy(20);

        public override void PostAI(Projectile projectile) => Busy(30);
    }

    [Autoload(false)]
    sealed class WaitingGlobalNpc : GlobalNPC
    {
        public override bool PreAI(NPC npc)
        {
            Busy(10);
            return true;
        }

        public override void AI(NPC npc) => Busy(20);

        public override void PostAI(NPC npc) => Busy(30);
    }
}
