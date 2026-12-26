using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using MonoMod.RuntimeDetour;
using ZenithFocusLab;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace DrawTests;

/// <summary>/stlab walk, on the game's own lists of hooks.</summary>
static class WalkTests
{
    const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Every_way_visits_what_tModLoader_calls_and_calls_nothing()
    {
        // Two types with an instance per entity, one with the same for all, and one that is only attached to some.
        using var world = new World(npcs: 10, projectiles: 6, perEntity: 2);
        GlobalWalk.Hook();
        Check.Equal(0, world.Calls, "preparing calls nothing");
        GlobalWalk.Start();
        for (int i = 0; i < 32; i++)
        {
            world.Update();
            GlobalWalk.NextUpdate();
        }
        GlobalWalk.Stop();
        for (int hook = 0; hook < 4; hook++)
        {
            int entities = hook == 3 ? 6 : 10;
            // Every second one has all four.
            int instances = entities * 3 + entities / 2;
            foreach (var way in Enum.GetValues<Way>())
            {
                Check.Equal(2, GlobalWalk.Take(hook, way).Count, $"{GlobalWalk.Names[hook]}, {way}: updates");
                foreach (var sample in GlobalWalk.Take(hook, way))
                    Check.Equal((entities, (long)instances), (sample.Entities, sample.Instances), $"{GlobalWalk.Names[hook]}, {way}");
            }
            Check.Equal($"DrawTests {instances / (double)entities:0.0}", string.Join(", ", GlobalWalk.Attached(hook).Select(mod => $"{mod.Mod} {mod.PerEntity:0.0}")), "by mod");
        }
        // The game itself: three hooks of NPCs and one of projectiles.
        Check.Equal(32 * (3 * 35 + 21), world.Calls, "the game's own calls, and no other");
        Check.True(GlobalWalk.Unhook(), "hooks out");
        ExpectNoHooks();
    }

    /// <summary>With instances all over the memory and cold caches, the first pass has to be much slower.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void The_first_pass_waits_for_memory()
    {
        using var world = new World(npcs: 80, projectiles: 80, perEntity: 60, scattered: true);
        using var menu = new TimeTests.Menu();
        List<string> chat = [], log = [];
        byte[] other = new byte[96 << 20];
        var run = new WalkRun(seconds: 3);
        while (run.Update(chat.Add, log.Add))
        {
            world.Update(() =>
            {
                for (int i = 0; i < other.Length; i += 64)
                    other[i]++;
            });
            run.CountUpdate();
        }
        foreach (string line in chat.Append("only in the log:").Concat(log))
            Console.WriteLine("      " + line);
        Check.Equal((10, 16), (chat.Count, log.Count), "lines: two about the run, two per hook, and one per hook and way in the log");
        for (int hook = 0; hook < 4; hook++)
        {
            Check.True(chat[1 + 2 * hook].StartsWith($"walk: {GlobalWalk.Names[hook]}: 61.5 globals per "), chat[1 + 2 * hook]);
            double[] whole = Both("all at once "), type = Both("type by type "), alone = Both("right before each call ");
            Check.True(whole[0] > 2 * whole[1] && type[0] > 2 * type[1] && whole[1] > 0 && type[1] > 0, chat[2 + 2 * hook]);
            Check.True(Both("empty virtual call ")[1] > whole[1], "a call costs something: " + chat[2 + 2 * hook]);
            // UpdateLifeRegen and PostAI come right after ResetEffects of the same NPC, which has read the instances.
            Check.True(hook is 1 or 3 ? alone[0] > 3 * alone[1] : alone[0] < whole[0] / 3, chat[2 + 2 * hook]);

            double[] Both(string way) => [.. chat[2 + 2 * hook].Split(way)[1].Split(',')[0].Split(" / ").Select(double.Parse)];
        }
        ExpectNoHooks();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void A_method_that_a_mod_overrides_is_not_called()
    {
        using var world = new World(npcs: 2, projectiles: 2, perEntity: 1, statue: true);
        using var menu = new TimeTests.Menu();
        List<string> chat = [];
        var run = new WalkRun(seconds: 0.2);
        while (run.Update(chat.Add, _ => { }))
        {
            world.Update();
            run.CountUpdate();
        }
        Check.True(chat[2].Contains("empty virtual call: left out, ") && chat[2].Contains("is code of a mod"), chat[2]);
        Check.True(!chat[8].Contains("left out"), "projectiles are not concerned: " + chat[8]);
        ExpectNoHooks();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void A_problem_of_ours_does_not_reach_the_game()
    {
        using var world = new World(npcs: 2, projectiles: 0, perEntity: 1);
        GlobalWalk.Hook();
        GlobalWalk.Start();
        // There is no list for such a type.
        Main.npc[1].type = 1_000_000;
        NPCLoader.PostAI(Main.npc[0]);
        Check.Equal(3, world.Calls, "the game went on");
        Check.True(GlobalWalk.Problem?.StartsWith("NPCLoader.PostAI, ByEntity: IndexOutOfRange") == true, GlobalWalk.Problem ?? "no problem");
        Check.True(GlobalWalk.Unhook(), "hooks out");
        ExpectNoHooks();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void A_call_from_another_thread_keeps_the_hooks()
    {
        using var world = new World(npcs: 1, projectiles: 0, perEntity: 1);
        GlobalWalk.Hook();
        GlobalWalk.Start();
        var thread = new Thread(() => NPCLoader.PostAI(Main.npc[0]));
        thread.Start();
        thread.Join();
        GlobalWalk.NextUpdate();
        GlobalWalk.Stop();
        Check.Equal(0, GlobalWalk.Take(0, Way.ByEntity).Count, "not measured");
        Check.True(GlobalWalk.Others > 0 && !GlobalWalk.Unhook() && GlobalWalk.IsHooked, "noticed");
        GlobalWalk.Remove();
        ExpectNoHooks();
    }

    static void ExpectNoHooks()
    {
        foreach (var method in GlobalWalk.Methods)
            Check.True(!DetourManager.GetDetourInfo(method).IsDetoured, $"nothing left on {method.DeclaringType.Name}.{method.Name}");
        Check.True(!GlobalWalk.IsHooked, "nothing left");
        typeof(GlobalWalk).GetField("s_others", Any).SetValue(null, 0L);
    }

    /// <summary>NPCs and projectiles with globals as tModLoader would attach them.</summary>
    sealed class World : IDisposable
    {
        readonly List<Action> _undo = [];
        readonly Counter _counter = new();

        public int Calls => _counter.Calls;

        public World(int npcs, int projectiles, int perEntity, bool scattered = false, bool statue = false)
        {
            var (npcArray, projectileArray) = (Main.npc, Main.projectile);
            _undo.Add(() => (Main.npc, Main.projectile) = (npcArray, projectileArray));
            // One slot for each type, the last one is empty for every second entity. Type 1 has it and type 2 does not.
            int slots = perEntity + 1;
            var npcTypes = Enumerable.Range(0, slots + 1).Select(i => Npc(i < slots ? i : -1, i)).ToArray();
            var projectileTypes = Enumerable.Range(0, slots + 1).Select(i => OfProjectile(i < slots ? i : -1, i)).ToArray();
            foreach (string name in new[] { "HookPostAI", "HookResetEffects", "HookUpdateLifeRegen" })
                Plant(typeof(NPCLoader), name, npcTypes, NPCID.Count, perEntity);
            Plant(typeof(ProjectileLoader), "HookPreAI", projectileTypes, ProjectileID.Count, perEntity);

            Main.npc = [.. Enumerable.Range(0, npcs).Select(i => (NPC)Active(typeof(NPC), i)), Inactive<NPC>()];
            Main.projectile = [.. Enumerable.Range(0, projectiles).Select(i => (Projectile)Active(typeof(Projectile), i)), Inactive<Projectile>()];
            for (int i = 0; i < npcs; i++)
                typeof(NPC).GetField("_globals", Any).SetValue(Main.npc[i], new GlobalNPC[slots]);
            for (int i = 0; i < projectiles; i++)
                typeof(Projectile).GetField("_globals", Any).SetValue(Main.projectile[i], new GlobalProjectile[slots]);

            var places = Enumerable.Range(0, slots).SelectMany(slot => Enumerable.Range(0, Math.Max(npcs, projectiles)).Select(entity => (slot, entity))).Where(place => place.slot < perEntity || place.entity % 2 == 0).ToArray();
            if (scattered)
                new Random(1).Shuffle(places);
            var between = new List<byte[]>();
            foreach (var (slot, entity) in places)
            {
                if (entity < npcs)
                    ((GlobalNPC[])typeof(NPC).GetField("_globals", Any).GetValue(Main.npc[entity]))[slot] = Npc(slot, slot);
                if (entity < projectiles)
                    ((GlobalProjectile[])typeof(Projectile).GetField("_globals", Any).GetValue(Main.projectile[entity]))[slot] = OfProjectile(slot, slot);
                if (scattered)
                    between.Add(new byte[200]);
            }
            GC.KeepAlive(between);

            GlobalNPC Npc(int slot, int index) => Number<GlobalNPC>(statue ? new StatueNpc { Counter = _counter } : new CountingNpc { Counter = _counter }, slot, index);
            GlobalProjectile OfProjectile(int slot, int index) => Number<GlobalProjectile>(new CountingProjectile { Counter = _counter }, slot, index);
        }

        static T Number<T>(T global, int slot, int index) where T : GlobalType<T>
        {
            typeof(GlobalType<T>).GetProperty("PerEntityIndex").SetValue(global, (short)slot);
            typeof(GlobalType<T>).GetProperty("StaticIndex").SetValue(global, (short)index);
            return global;
        }

        static Entity Active(Type kind, int i)
        {
            var entity = (Entity)RuntimeHelpers.GetUninitializedObject(kind);
            entity.active = true;
            if (entity is NPC npc)
                npc.type = 1 + i % 2;
            else
                ((Projectile)entity).type = 1 + i % 2;
            return entity;
        }

        static T Inactive<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

        void Plant<T>(Type loader, string name, T[] globals, int types, int sometimes)
        {
            object list = loader.GetField(name, Any).GetValue(null);
            T[] others = [.. globals.Where((_, i) => i != sometimes)];
            foreach (var (field, value) in new (string, object)[] { ("hookGlobals", globals), ("hookGlobalsByType", Enumerable.Range(0, types).Select(type => type == 2 ? others : globals).ToArray()) })
            {
                var info = list.GetType().GetField(field, Any);
                object before = info.GetValue(list);
                info.SetValue(list, value);
                _undo.Add(() => info.SetValue(list, before));
            }
        }

        /// <summary>As the game does it: one entity after the other, and for each the hooks in this order.</summary>
        public void Update(Action before = null)
        {
            before?.Invoke();
            int damage = 0;
            foreach (var npc in Main.npc.Where(npc => npc.active))
            {
                NPCLoader.ResetEffects(npc);
                NPCLoader.UpdateLifeRegen(npc, ref damage);
                NPCLoader.PostAI(npc);
            }
            foreach (var projectile in Main.projectile.Where(projectile => projectile.active))
                ProjectileLoader.PreAI(projectile);
        }

        public void Dispose()
        {
            _undo.ForEach(undo => undo());
            if (GlobalWalk.IsHooked)
                GlobalWalk.Remove();
        }
    }

    sealed class Counter
    {
        public int Calls;
    }

    [Autoload(false)]
    class CountingNpc : GlobalNPC
    {
        public Counter Counter;

        public override void ResetEffects(NPC npc) => Counter.Calls++;

        public override void UpdateLifeRegen(NPC npc, ref int damage) => Counter.Calls++;

        public override void PostAI(NPC npc) => Counter.Calls++;
    }

    [Autoload(false)]
    sealed class StatueNpc : CountingNpc
    {
        public override void OnGoToStatue(NPC npc, bool toKingStatue) => throw new Exception("code of a mod was called");
    }

    [Autoload(false)]
    sealed class CountingProjectile : GlobalProjectile
    {
        public Counter Counter;

        public override bool PreAI(Projectile projectile)
        {
            Counter.Calls++;
            return true;
        }
    }
}
