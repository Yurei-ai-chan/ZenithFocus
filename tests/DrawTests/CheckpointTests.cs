using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xna.Framework.Graphics;
using Mono.Cecil;
using ZenithFocusLab;
using Terraria;
using Terraria.Utilities;

namespace DrawTests;

static class CheckpointTests
{
    class Base
    {
        int _hidden = 1;

        public int Hidden
        {
            get => _hidden;
            set => _hidden = value;
        }
    }

    sealed class Thing : Base
    {
        public readonly int Fixed = 1;
        public string Text = "a";
        public int[] Numbers = [1, 2, 3];
        public int[,] Grid = new int[2, 2];
        public List<Thing> Others = [];
        public Dictionary<string, Pair> Pairs = [];
        public HashSet<int> Set = [1];
        public Pair Inside = new();
        public Pair? Maybe = new Pair();
        public Pair[] Many = [new(), new()];
        public Thing Self;
        public GpuThing Gpu = new();
        public GpuThing[] GpuThings = [new()];
        public Action Event = () => { };
        public object Anything;
    }

    struct Pair()
    {
        public int Number = 1;
        public List<int> List = [1];
    }

    sealed class GpuThing
    {
        public int Handle = 1;
    }

    sealed class Outsider
    {
        public int Number = 1;
    }

    static class Shared
    {
        public static int Number = 1;
        public static Pair Pair = new();
        public static readonly List<int> List = [1];
        public static Thing Thing = new();
        public const int Constant = 1;
    }

    static class Broken
    {
        public static int Number = int.Parse("no number");
    }

    static Checkpoint New(int limit = 1000) =>
        new(type => type != typeof(Outsider) && type.Assembly == typeof(Thing).Assembly, type => type == typeof(GpuThing)) { Limit = limit };

    public static void Fields_and_everything_they_refer_to_go_back()
    {
        var thing = new Thing { Anything = new Thing() };
        thing.Self = thing;
        thing.Others.Add(new Thing());
        thing.Pairs["a"] = new Pair();
        var (numbers, other, listInPair) = (thing.Numbers, thing.Others[0], thing.Pairs["a"].List);

        var checkpoint = New();
        checkpoint.Add(thing);
        Check.Equal(null, checkpoint.Take(), "taken");
        // Twice, because the copies must survive the first time.
        for (int round = 0; round < 2; round++)
        {
            thing.Hidden = 2;
            thing.Text = "b";
            numbers[1] = 9;
            thing.Numbers = null;
            thing.Grid[1, 1] = 9;
            other.Hidden = 9;
            thing.Others.Clear();
            thing.Others.Add(new Thing());
            listInPair.Add(2);
            for (int i = 0; i < 20; i++)
                thing.Pairs[i.ToString()] = new Pair();
            thing.Pairs.Remove("a");
            thing.Set.Add(2);
            thing.Inside.Number = 9;
            thing.Inside.List[0] = 9;
            thing.Maybe.Value.List[0] = 9;
            thing.Maybe = null;
            thing.Many[1].List.Clear();
            thing.Many[1].Number = 9;
            thing.Self = null;
            ((Thing)thing.Anything).Hidden = 9;
            thing.Event = null;

            checkpoint.Restore();
            Check.Equal((1, "a", 2, 0), (thing.Hidden, thing.Text, thing.Numbers[1], thing.Grid[1, 1]), "simple fields");
            Check.True(ReferenceEquals(numbers, thing.Numbers) && ReferenceEquals(thing, thing.Self), "the same objects");
            Check.True(thing.Others.Count == 1 && ReferenceEquals(other, thing.Others[0]) && other.Hidden == 1, "list");
            Check.True(thing.Pairs.Count == 1 && ReferenceEquals(listInPair, thing.Pairs["a"].List) && listInPair.Count == 1, "dictionary");
            Check.True(thing.Set.SetEquals([1]), "set");
            Check.Equal((1, 1), (thing.Inside.Number, thing.Inside.List[0]), "struct");
            Check.Equal(1, thing.Maybe.Value.List[0], "nullable struct");
            Check.Equal((1, 1), (thing.Many[1].Number, thing.Many[1].List.Count), "array of structs");
            Check.Equal(1, ((Thing)thing.Anything).Hidden, "behind a field of type object");
            Check.True(thing.Event != null, "event");
        }
    }

    public static void Things_on_the_graphics_card_keep_what_they_have()
    {
        var thing = new Thing();
        var outsider = new Outsider();
        thing.Anything = outsider;
        var checkpoint = New();
        checkpoint.Add(thing);
        Check.Equal(null, checkpoint.Take(), "taken");
        var gpu = thing.Gpu = new GpuThing();
        thing.GpuThings[0].Handle = outsider.Number = 9;
        checkpoint.Restore();
        Check.True(ReferenceEquals(gpu, thing.Gpu), "not replaced by the old one");
        Check.Equal((9, 9), (thing.GpuThings[0].Handle, outsider.Number), "not followed");
    }

    public static void Static_fields_go_back()
    {
        var checkpoint = New();
        var fields = checkpoint.StaticFields([typeof(Shared), typeof(Broken), typeof(List<>)]);
        Check.Equal("List,Number,Number,Pair,Thing", string.Join(",", fields.Select(field => field.Name).Order()), "fields");
        Check.Equal(0, checkpoint.Unloadable.Count, "every type is there");
        checkpoint.AddStatics(fields);
        Check.Equal(null, checkpoint.Take(), "taken");
        Check.Equal(1, checkpoint.Unreadable, "classes that cannot start");
        Shared.Number = 9;
        Shared.Pair.Number = 9;
        Shared.Pair.List.Add(9);
        Shared.List.Add(9);
        Shared.Thing.Hidden = 9;
        Shared.Thing = null;
        checkpoint.Restore();
        Check.Equal((1, 1, 1, 1, 1), (Shared.Number, Shared.Pair.Number, Shared.Pair.List.Count, Shared.List.Count, Shared.Thing.Hidden), "values");
        Check.Equal(4, fields.Count(field => field != null), "the broken one is not read again");
    }

    /// <summary>CalamityEntropy has static fields for things of AlchemistNPCLite, and works without it.</summary>
    public static void Fields_of_a_missing_mod_are_left_out_and_named()
    {
        var type = TypeWithMissingMod();
        var checkpoint = new Checkpoint(each => each.Assembly == type.Assembly, _ => false);
        var fields = checkpoint.StaticFields([type]);
        Check.Equal("Numbers,Self", string.Join(",", fields.Select(field => field.Name).Order()), "fields");
        object self = RuntimeHelpers.GetUninitializedObject(type);
        FieldInfo numbers = type.GetField("Numbers"), number = type.GetField("Number");
        numbers.SetValue(null, new[] { 1, 2 });
        type.GetField("Self").SetValue(null, self);
        number.SetValue(self, 3);
        checkpoint.AddStatics(fields);
        Check.Equal(null, checkpoint.Take(), "taken");
        number.SetValue(self, 9);
        ((int[])numbers.GetValue(null))[1] = 9;
        checkpoint.Restore();
        Check.Equal((3, 2), ((int)number.GetValue(self), ((int[])numbers.GetValue(null))[1]), "everything else goes back");
        Check.Equal(2, checkpoint.StaticFields([type]).Length, "looked at once more");
        // One that is static and one that every object has, and each is counted once.
        Check.Equal("ModWithFields 2 from ModThatIsGone", string.Join("; ", checkpoint.Unloadable.Select(mod => $"{mod.Key} {mod.Value.Fields} from {string.Join(",", mod.Value.Missing)}")), "said");
        Check.Equal(0, checkpoint.Unreadable, "nothing else is lost");
    }

    static class Registry
    {
        public static Dictionary<int, Thing> Samples;
        public static List<Thing[]> Recipes;
        public static List<Thing> Particles;
        public static Thing Shown;
    }

    /// <summary>
    /// A recipe mod in small: what it filled while loading is left out, and everything else goes back. A particle list is as
    /// big, but drawing changes it.
    /// </summary>
    public static void Big_tables_are_left_out_and_compared()
    {
        Thing[] inventory = [new(), new()];
        Registry.Samples = Enumerable.Range(0, 300).ToDictionary(i => i, i => new Thing { Hidden = i });
        Registry.Recipes = [.. Enumerable.Range(0, 100).Select(i => new Thing[] { Registry.Samples[i], new(), new() })];
        Registry.Particles = [.. Enumerable.Range(0, 200).Select(_ => new Thing())];
        Registry.Shown = Registry.Samples[7];
        Registry.Samples[8] = inventory[1];
        var checkpoint = new Checkpoint(type => type.Assembly == typeof(Thing).Assembly && type != typeof(Outsider), type => type == typeof(GpuThing)) { LargestCollection = 150, LargestChanging = 10_000 };
        var fields = checkpoint.StaticFields([typeof(Registry)]);
        try
        {
            Check.True(!checkpoint.TablesAreCurrent, "nobody has looked");
            Take();
            string tables = checkpoint.Tables;
            foreach (string table in new[] { "Registry.Samples (Dictionary`2[Int32, Thing])", "Registry.Recipes (List`1[Thing[]])", "Registry.Particles (List`1[Thing])" })
                Check.True(tables.Contains(table), $"{table} in {tables}");
            Check.True(tables.Contains(" in 3 tables"), tables);

            // Only read, or changed where it is remembered.
            inventory[1].Hidden = 55;
            Registry.Shown = null;
            checkpoint.Restore();
            Check.Equal((1, Registry.Samples[7]), (inventory[1].Hidden, Registry.Shown), "what is in the world goes back, also when a table has it too");
            Check.Equal(null, checkpoint.FindChangedTables(), "nothing changed");
            Check.True(checkpoint.TablesAreCurrent, "current");

            // Deep inside, and only one number of many.
            Registry.Recipes[42][2].Hidden++;
            checkpoint.Restore();
            string changed = checkpoint.FindChangedTables();
            Check.True(changed.Contains("Registry.Recipes") && changed.EndsWith("at Thing._hidden") && !changed.Contains(";"), changed);
            Check.Equal(null, checkpoint.FindChangedTables(), "said once");
            Registry.Samples[299] = new Thing { Hidden = 299 };
            Check.True(checkpoint.FindChangedTables().Contains("Registry.Samples"), "another object that looks the same");

            // Drawing moves the particles, so from now on they go back.
            Registry.Particles[0].Hidden = 2;
            Registry.Particles.Add(new Thing());
            Check.True(!checkpoint.TablesAreCurrent, "changed");
            Take();
            Check.True(checkpoint.Tables == "", "all three have changed by now: " + checkpoint.Tables);
            Registry.Particles.Clear();
            checkpoint.Restore();
            Check.Equal((201, 2), (Registry.Particles.Count, Registry.Particles[0].Hidden), "remembered now");
        }
        finally
        {
            (Registry.Samples, Registry.Recipes, Registry.Particles, Registry.Shown) = (null, null, null, null);
        }

        void Take()
        {
            Check.Equal(null, checkpoint.FindTables(AddWorld, () => checkpoint.AddStatics(fields)), "looked");
            checkpoint.Clear();
            AddWorld();
            checkpoint.AddStatics(fields);
            Check.Equal(null, checkpoint.Take(), "taken");
        }

        void AddWorld()
        {
            checkpoint.Root = "the world";
            checkpoint.Add(inventory);
        }
    }

    public static void A_table_that_changes_and_is_too_big_stays_one()
    {
        Registry.Particles = [.. Enumerable.Range(0, 200).Select(_ => new Thing())];
        try
        {
            var checkpoint = new Checkpoint(type => type.Assembly == typeof(Thing).Assembly, _ => false) { LargestCollection = 50, LargestChanging = 100 };
            var fields = checkpoint.StaticFields([typeof(Registry)]);
            for (int round = 0; round < 3; round++)
            {
                Check.Equal(null, checkpoint.FindTables(() => { }, () => checkpoint.AddStatics(fields)), "looked");
                Check.True(checkpoint.Tables.Contains("Registry.Particles"), "left out: " + checkpoint.Tables);
                Registry.Particles[5].Hidden++;
                Check.True(checkpoint.FindChangedTables().Contains("Registry.Particles"), "noticed every time");
            }
            var small = new Checkpoint(type => type.Assembly == typeof(Thing).Assembly, _ => false) { MostFound = 100 };
            Check.Equal("there are more than 100 objects", small.FindTables(() => { }, () => small.AddStatics(fields)), "too many");
            Check.True(!small.TablesAreCurrent, "nothing is known then");
        }
        finally
        {
            Registry.Particles = null;
        }
    }

    /// <summary>What a patch changes besides the picture has a name, and what changes anyway is said too.</summary>
    public static void Fields_that_differ_have_names()
    {
        var thing = new Thing { Text = "a" };
        thing.Pairs["a"] = new Pair();
        Shared.Number = 1;
        var checkpoint = New();
        checkpoint.Add(thing);
        checkpoint.AddStatics(checkpoint.StaticFields([typeof(Shared)]));
        Check.Equal(null, checkpoint.Take(), "taken");
        var first = Draw(false);
        var second = Draw(false);
        var with = Draw(true);
        var last = Draw(false);
        var (only, restless) = checkpoint.Compare(first, second, with, last);
        Check.Equal("Shared.Number,Thing._hidden", string.Join(",", only.Order()), "only with the patch");
        Check.Equal("Thing.Text", string.Join(",", restless), "every time");
        var (nothing, _) = checkpoint.Compare(first, first, first, first);
        Check.Equal(0, nothing.Length, "nothing");
        checkpoint.Restore();

        ulong[][] Draw(bool patch)
        {
            checkpoint.Restore();
            thing.Text = new string('x', 3);
            if (patch)
                (thing.Hidden, Shared.Number) = (7, 7);
            return checkpoint.Look();
        }
    }

    internal static Type TypeWithMissingMod()
    {
        using var made = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("ModWithFields", new Version(1, 0)), "ModWithFields", ModuleKind.Dll);
        var module = made.MainModule;
        var gone = new AssemblyNameReference("ModThatIsGone", new Version(1, 0));
        module.AssemblyReferences.Add(gone);
        var away = new TypeReference("Far", "Away", module, gone);
        var keeper = new TypeDefinition("", "Keeper", Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, module.TypeSystem.Object);
        module.Types.Add(keeper);
        const Mono.Cecil.FieldAttributes Static = Mono.Cecil.FieldAttributes.Public | Mono.Cecil.FieldAttributes.Static;
        keeper.Fields.Add(new FieldDefinition("Numbers", Static, new ArrayType(module.TypeSystem.Int32)));
        keeper.Fields.Add(new FieldDefinition("Self", Static, keeper));
        keeper.Fields.Add(new FieldDefinition("Gone", Static, away));
        keeper.Fields.Add(new FieldDefinition("Number", Mono.Cecil.FieldAttributes.Public, module.TypeSystem.Int32));
        keeper.Fields.Add(new FieldDefinition("AlsoGone", Mono.Cecil.FieldAttributes.Public, away));
        var take = new MethodDefinition("Take", Mono.Cecil.MethodAttributes.Public | Mono.Cecil.MethodAttributes.Static, module.TypeSystem.Void);
        take.Parameters.Add(new ParameterDefinition(away));
        take.Body.Instructions.Add(Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Ret));
        keeper.Methods.Add(take);
        using var bytes = new MemoryStream();
        made.Write(bytes);
        return Assembly.Load(bytes.ToArray()).GetType("Keeper");
    }

    sealed class Lists
    {
        public List<Thing> List = [new(), new(), new()];
        public Queue<Thing> Queue = new([new(), new(), new()]);
        public Stack<Thing> Stack = new([new(), new(), new()]);
        public Dictionary<int, Thing> Dictionary = new() { [1] = new(), [2] = new(), [3] = new() };
        public LinkedList<Thing> Linked = new([new(), new(), new()]);

        public IEnumerable<Thing>[] All => [List, Queue, Stack, Dictionary.Values, Linked];

        public void Empty()
        {
            List.RemoveAll(_ => true);
            Queue.Clear();
            Stack.Clear();
            Dictionary.Clear();
            Linked.Clear();
        }
    }

    /// <summary>
    /// Half a list ended the game: a mod emptied it while drawing, and then it got its length back, but not its elements.
    /// </summary>
    public static void With_any_limit_a_list_goes_back_as_a_whole_or_not_at_all()
    {
        int whole = 0, none = 0;
        for (int limit = 1; limit < 300; limit++)
        {
            var lists = new Lists();
            var before = lists.All.Select(list => list.ToArray()).ToArray();
            var checkpoint = New(limit);
            checkpoint.Add(lists);
            string problem = checkpoint.Take();
            lists.Empty();
            if (problem == null)
            {
                checkpoint.Restore();
                whole++;
                Check.True(lists.All.Zip(before).All(pair => pair.First.SequenceEqual(pair.Second)), $"back as they were with a limit of {limit}");
                continue;
            }
            none++;
            Check.True(problem.StartsWith($"too much to remember. {limit} objects need ") && problem.Contains(" Thing") | limit < 10, problem);
            Check.Equal(0, checkpoint.Objects, "nothing is kept");
            Throws<InvalidOperationException>(checkpoint.Restore);
            Check.True(lists.All.All(list => !list.Any()), $"left alone with a limit of {limit}");
        }
        Check.True(whole > 10 && none > 10, $"both happened: {whole}, {none}");
    }

    public static void Too_much_memory_is_reported_too()
    {
        var checkpoint = new Checkpoint(_ => true, _ => false) { MostBytes = 50_000 };
        checkpoint.Add(new List<int[]> { new int[10_000], new int[10_000], new int[10_000] });
        string problem = checkpoint.Take();
        Check.True(problem?.Contains("Int32[]") == true, problem);
        checkpoint.Clear();
        checkpoint.Add(new List<int[]> { new int[1000] });
        Check.Equal(null, checkpoint.Take(), "taken after that");
    }

    public static void A_list_of_things_on_the_graphics_card_stays_as_it_is()
    {
        var (list, queue) = (new List<GpuThing> { new(), new(), new() }, new Queue<GpuThing>([new(), new()]));
        var checkpoint = New();
        checkpoint.Add(list);
        checkpoint.Add(queue);
        Check.Equal(null, checkpoint.Take(), "taken");
        list.RemoveRange(1, 2);
        queue.Clear();
        checkpoint.Restore();
        Check.True(list.Count == 1 && list[0] != null && queue.Count == 0, "not only the length went back");
    }

    public static void A_list_needs_its_array_however_long_it_is()
    {
        var list = new List<byte>(new byte[Checkpoint.LongestArray + 1]);
        var array = new byte[Checkpoint.LongestArray + 1];
        var checkpoint = New();
        checkpoint.Add(list);
        checkpoint.Add(array);
        Check.Equal(null, checkpoint.Take(), "taken");
        list[5] = array[5] = 9;
        list.RemoveRange(10, 1000);
        checkpoint.Restore();
        Check.Equal((Checkpoint.LongestArray + 1, (byte)0, (byte)9), (list.Count, list[5], array[5]), "the list, but not a map on its own");
    }

    /// <summary>What it refers to could belong to the memory as well.</summary>
    sealed class OwnMemory
    {
        public IntPtr Memory = 1;
        public int Length = 1;
        public List<int> Used = [1];
    }

    public static void An_object_with_memory_of_its_own_stays_as_it_is()
    {
        var thing = new Thing { Anything = new OwnMemory() };
        var memory = (OwnMemory)thing.Anything;
        var checkpoint = New();
        checkpoint.Add(thing);
        Check.Equal(null, checkpoint.Take(), "taken");
        (memory.Memory, memory.Length) = (2, 2);
        memory.Used.Add(2);
        checkpoint.Restore();
        Check.Equal((2, 2, 2), ((int)memory.Memory, memory.Length, memory.Used.Count), "all or nothing");
    }

    /// <summary>An effect that runs over several frames may keep one of these. With another list it would throw.</summary>
    public static void An_enumerator_goes_back_together_with_its_list()
    {
        var list = new List<int> { 1, 2, 3 };
        var thing = new Thing { Anything = list.GetEnumerator() };
        var enumerator = (IEnumerator<int>)thing.Anything;
        enumerator.MoveNext();
        var checkpoint = New();
        checkpoint.Add(thing);
        Check.Equal(null, checkpoint.Take(), "taken");
        enumerator.MoveNext();
        checkpoint.Restore();
        Check.Equal(1, enumerator.Current, "back");
        Check.True(enumerator.MoveNext() && enumerator.Current == 2, "and it still works");
    }

    public static void A_change_by_another_thread_meanwhile_is_noticed()
    {
        var thing = new Thing { Others = [new Thing { Anything = new Thing { Anything = new Outsider() } }] };
        // The question comes in the middle of the walk, long after the list was copied.
        var checkpoint = new Checkpoint(type =>
        {
            if (type == typeof(Outsider))
                thing.Others.Clear();
            return true;
        }, type => type == typeof(GpuThing));
        checkpoint.Add(thing);
        Check.Equal("another thread is changing a List`1[Thing]", checkpoint.Take(), "problem");
        Throws<InvalidOperationException>(checkpoint.Restore);
    }

    public static void What_is_left_out_stays_as_it_is()
    {
        var thing = new Thing { Self = new Thing() };
        var checkpoint = New();
        checkpoint.LeaveOut(thing.Self);
        checkpoint.Add(thing);
        Check.Equal(null, checkpoint.Take(), "taken");
        thing.Hidden = thing.Self.Hidden = 9;
        thing.Self.Others.Add(null);
        checkpoint.Restore();
        Check.Equal((1, 9, 1), (thing.Hidden, thing.Self.Hidden, thing.Self.Others.Count), "values");
    }

    static void Throws<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }
        throw new Exception("no " + typeof(T).Name);
    }

    /// <summary>The code for copying is made at run time, and a mistake in it would end the game.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Code_can_be_made_for_every_class_of_the_game_and_of_Calamity()
    {
        Assembly[] assemblies = [typeof(Main).Assembly, RealGame.Mod("CalamityMod"), RealGame.Mod("CalamityHunt")];
        var checkpoint = new Checkpoint(type => assemblies.Contains(type.Assembly), type => typeof(GraphicsResource).IsAssignableFrom(type));
        var shapeOf = typeof(Checkpoint).GetMethod("ShapeOf", BindingFlags.Instance | BindingFlags.NonPublic);
        int made = 0;
        foreach (var type in assemblies.Where(assembly => assembly != null).SelectMany(Loadable))
        {
            if (type.IsInterface || type.ContainsGenericParameters || type.IsAbstract || type.IsByRefLike)
                continue;
            object shape = shapeOf.Invoke(checkpoint, [type]);
            // Compiles it. There is no object, so it stops at the first field.
            Compile(() => ((Action<object, object>)shape.GetType().GetField("Copy").GetValue(shape))?.Invoke(null, null), type);
            Compile(() => ((Action<object, Checkpoint>)shape.GetType().GetField("Visit").GetValue(shape))?.Invoke(null, checkpoint), type);
            made++;
        }
        Check.True(made > 3000, $"only {made} classes");

        static void Compile(Action run, Type type)
        {
            try
            {
                run();
            }
            catch (NullReferenceException)
            {
            }
            catch (Exception e)
            {
                throw new Exception($"{type.FullName}: {e.GetType().Name} {e.Message}");
            }
        }

        static Type[] Loadable(Assembly assembly)
        {
            try
            {
                return assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                return e.Types.Where(type => type != null).ToArray();
            }
        }
    }

    /// <summary>The whole way with the static fields of the real game. Most of it is empty here, but nothing may break.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void The_state_of_the_real_game_goes_back()
    {
        Main.rand = new UnifiedRandom(1);
        for (int i = 0; i < Main.dust.Length; i++)
            Main.dust[i] = new Dust { dustIndex = i };
        for (int i = 0; i < Main.gore.Length; i++)
            Main.gore[i] = new Gore();
        for (int i = 0; i < Main.player.Length; i++)
            Main.player[i] = new Player { whoAmI = i };
        for (int i = 0; i < Main.liquidBuffer.Length; i++)
            Main.liquidBuffer[i] = new LiquidBuffer();
        Main.dust[3].active = Main.player[0].active = true;
        (Main.sunCircle, Main.gamePaused) = (0.5f, false);
        var npc = Main.npc[4] = (NPC)RuntimeHelpers.GetUninitializedObject(typeof(NPC));
        var pillar = Main.npc[5] = (NPC)RuntimeHelpers.GetUninitializedObject(typeof(NPC));
        (npc.active, npc.ai) = (true, [1, 2, 3, 4]);

        var state = new GameState();
        state.FindLights();
        state.KeepLights();
        Check.Equal(null, state.Take(), "taken");
        string before = GameState.Describe();
        Main.rand.Next();
        Check.True(GameState.Describe() != before, "random numbers are part of the description");
        Main.dust[3].position.X++;
        Main.dust[7].active = true;
        Main.gore[2].active = pillar.active = Main.gamePaused = true;
        Main.sunCircle = 0.6f;
        npc.ai[2] = 9;
        npc.life = pillar.life = 9;
        Check.True(state.Restore(), "back");
        Check.Equal(before, GameState.Describe(), "random numbers, dust and gore");
        Check.Equal((0.5f, false), (Main.sunCircle, Main.gamePaused), "static fields");
        Check.Equal((3f, 0, true, false), (npc.ai[2], npc.life, npc.active, pillar.active), "NPCs");
        Check.Equal(9, pillar.life, "what is in an empty slot does not count");
        Console.WriteLine("      " + state.Description);
        // Each of the 255 empty slots has a player with more than 1,000 objects, and the water has 50,000 more.
        Check.True(int.Parse(state.Description.Split(' ')[0]) < 20_000, "only what drawing can change");

        // Nothing may happen while a thread could be in the middle of something.
        using var end = new ManualResetEventSlim();
        var worker = Task.Run(end.Wait);
        Check.Equal(GameState.StillAtWork, new GameState().Take(), "not taken");
        npc.life = 9;
        Check.True(!state.Restore() && npc.life == 9, "not put back");
        end.Set();
        worker.Wait();
        Check.True(state.Restore() && npc.life == 0, "put back afterwards");
    }
}
