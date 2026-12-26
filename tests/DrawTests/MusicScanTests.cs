using System;
using System.Collections;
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
using Terraria.ModLoader;

namespace DrawTests;

/// <summary>What the made-up kinds of music answer. Public, because their classes are in an assembly of their own.</summary>
public static class Answers
{
    public static Func<object, int> Type;
    public static Func<object, int[]> Others;
    public static Func<object, bool> Check;

    public static int TypeOf(object music) => Type(music);

    public static int[] OthersOf(object music) => Others(music);

    public static int? ModMusicOf(object music) => 5;

    public static bool CheckOf(object music) => Check == null || Check(music);
}

/// <summary>Every kind of boss music of the installed mods, with their real search for the boss.</summary>
static class MusicScanTests
{
    const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    public static void Every_music_gives_the_same_answer_as_without_the_patch() => OnGame(game =>
    {
        game.Expect("Active");
        Check.True(MusicScan.Constant.Count >= 36 && game.Music.All(music => MusicScan.Constant.Contains(music.GetType())), $"{MusicScan.Constant.Count} of {game.Music.Length} reviewed");
        var found = new Dictionary<Type, int>();
        int answers = 0, searches = 0;
        for (int seed = 0; seed < 250; seed++)
        {
            game.Fill(new Random(seed));
            long skipped = MusicScan.Skipped;
            var with = game.Music.Select(game.Ask).ToArray();
            Check.True(MusicScan.Skipped > skipped, $"seed {seed}: used");
            game.Switch(false);
            skipped = MusicScan.Skipped;
            for (int i = 0; i < with.Length; i++)
            {
                string without = game.Ask(game.Music[i]);
                Check.Equal(without, with[i], $"seed {seed}, {game.Music[i].GetType().Name}");
                searches++;
                if (without != "yes")
                    continue;
                answers++;
                found[game.Music[i].GetType()] = found.GetValueOrDefault(game.Music[i].GetType()) + 1;
            }
            Check.Equal(skipped, MusicScan.Skipped, "off");
            game.Switch(true);
        }
        Check.True(found.Count == game.Music.Length && found.Values.Min() >= 5 && answers < searches * 3 / 4, $"{answers} of {searches} found something, {found.Count} kinds, the rarest {found.Values.Min()} times");
        game.Expect("Active");
    });

    /// <summary>Its answers change from one question to the next, so that every question left out shows.</summary>
    public static void Music_that_nobody_reviewed_is_asked_as_often_as_before() => OnGame(game =>
    {
        foreach (var music in new[] { game.Unknown, game.OwnList })
        {
            Check.True(!MusicScan.Constant.Contains(music.GetType()), music.GetType().Name + " is not reviewed");
            Check.True(!MusicScan.Constant.Contains(game.Hiding), "its number has the name of the answer but is another method");
            var kinds = new HashSet<string>();
            for (int seed = 0; seed < 300; seed++)
            {
                game.Fill(new Random(seed));
                long skipped = MusicScan.Skipped;
                string with = Record(seed);
                Check.Equal(skipped, MusicScan.Skipped, "nothing skipped");
                game.Switch(false);
                Check.Equal(Record(seed), with, $"seed {seed}, {music.GetType().Name}");
                game.Switch(true);
                kinds.Add(with.Split(' ')[0]);
            }
            Check.True(kinds.IsSupersetOf(["yes", "no", "FormatException"]), string.Join(", ", kinds));

            string Record(int seed)
            {
                var random = new Random(seed);
                int questions = 0, last = random.Next(1, 100);
                Answers.Type = _ => Next(random.Next(1, 700));
                Answers.Others = _ => Next(Enumerable.Range(0, random.Next(3)).Select(_ => random.Next(1, 700)).ToArray());
                return $"{game.Ask(music)} after {questions} questions";

                T Next<T>(T answer) => ++questions == last ? throw new FormatException() : answer;
            }
        }
        game.Expect("Active");
    });

    public static void Music_that_inherits_reviewed_answers_counts_as_reviewed() => OnGame(game =>
    {
        Check.True(MusicScan.Constant.Contains(game.Heir.GetType()), "reviewed");
        game.Empty();
        int type = game.TypeOf(game.Heir);
        game.Put(150, type, near: true);
        long skipped = MusicScan.Skipped;
        Check.Equal(("yes", 150L), (game.Ask(game.Heir), MusicScan.Skipped - skipped), "starts at the boss");
        Main.npc[150].active = false;
        skipped = MusicScan.Skipped;
        Check.Equal(("no", (long)Main.maxNPCs), (game.Ask(game.Heir), MusicScan.Skipped - skipped), "without NPCs");
    });

    /// <summary>With a class that counts the questions, as if it had been reviewed.</summary>
    public static void Reviewed_music_is_asked_once_and_only_if_there_is_an_NPC() => OnGame(game =>
    {
        game.TrustUnknown();
        int types = 0, lists = 0;
        Answers.Type = _ => ++types * 0 + 7;
        Answers.Others = _ => ++lists > 0 ? [8, 9] : null;
        game.Empty();
        Check.Equal(("no", 0, 0), (game.Ask(game.Unknown), types, lists), "no NPC");
        foreach (int slot in new[] { 0, 3, 60, 199 })
            game.Put(slot, 5, near: true);
        long skipped = MusicScan.Skipped;
        Check.Equal(("no", 1, 1, 200L), (game.Ask(game.Unknown), types, lists, MusicScan.Skipped - skipped), "four others");
        game.Put(61, 9, near: false);
        game.Put(30, 7, near: true);
        Main.npc[30].active = false;
        skipped = MusicScan.Skipped;
        Check.Equal(("no", 61L), (game.Ask(game.Unknown), MusicScan.Skipped - skipped), "one too far away");
        // The game keeps a spare one behind the last NPC.
        game.Empty();
        game.Put(Main.maxNPCs, 7, near: true);
        Check.Equal("no", game.Ask(game.Unknown), "the spare NPC");
    });

    /// <summary>A search that begins inside another one, and one that fails there.</summary>
    public static void Music_may_ask_other_music_before_it_searches_itself() => OnGame(game =>
    {
        game.Empty();
        game.Put(20, game.TypeOf(game.Heir), near: true);
        var other = game.Music.First(music => game.TypeOf(music) != game.TypeOf(game.Heir) && game.Ask(music) == "no");
        foreach (bool failing in new[] { false, true })
        {
            int asked = 0;
            Answers.Type = _ => failing ? throw new FormatException() : game.TypeOf(other);
            Answers.Others = _ => [];
            Answers.Check = music =>
            {
                if (music != game.Heir)
                    return true;
                asked++;
                Check.Equal("no", game.Ask(other), "the other one");
                Check.Equal(failing ? "FormatException" : "no", game.Ask(game.Unknown), "one that is not reviewed");
                return true;
            };
            long skipped = MusicScan.Skipped;
            Check.Equal(("yes", 1), (game.Ask(game.Heir), asked), "still looks for its own boss");
            Check.Equal(Main.maxNPCs + 20L, MusicScan.Skipped - skipped, "two short searches");
            Check.True(game.State("Scene") == null, "nothing left behind");
        }
        game.Expect("Active");
    });

    public static void An_exception_is_the_same_and_turns_the_patch_off() => OnGame(game =>
    {
        game.Empty();
        game.Put(5, 3, near: true);
        game.Put(30, game.TypeOf(game.Heir), near: true);
        Main.npc[40] = null;
        Check.Equal("yes", game.Ask(game.Heir), "the search ends before the broken slot");
        game.Expect("Active");
        Main.npc[20] = null;
        Check.Equal("NullReferenceException", game.Ask(game.Heir), "as without the patch");
        Check.True(game.Status.StartsWith("AutoDisabled (PatchException: NullReferenceException"), game.Status);
        long skipped = MusicScan.Skipped;
        Check.Equal(("NullReferenceException", skipped), (game.Ask(game.Heir), MusicScan.Skipped), "off");
    });

    public static void Verify_mode_skips_nothing_and_notices_a_wrong_answer() => OnGame(game =>
    {
        Check.True(game.Guard.SetVerifying(MusicScan.Id, true) && MusicScan.Verifying, "on");
        for (int seed = 0; seed < 40; seed++)
        {
            game.Fill(new Random(seed));
            long skipped = MusicScan.Skipped;
            var with = game.Music.Select(game.Ask).ToArray();
            Check.Equal(skipped, MusicScan.Skipped, "nothing skipped");
            game.Switch(false);
            Check.True(with.SequenceEqual(game.Music.Select(game.Ask)), $"seed {seed}");
            game.Switch(true);
            game.Guard.SetVerifying(MusicScan.Id, true);
        }
        Check.True((long)MusicScan.Counts[2] > 10_000 && (long)MusicScan.Counts[3] == 0, string.Join(", ", MusicScan.Counts));
        game.Expect("Active");

        // As if a class had been reviewed by mistake.
        game.TrustUnknown();
        game.Empty();
        game.Put(3, 7, near: true);
        int questions = 0;
        Answers.Type = _ => ++questions == 2 ? 7 : 8;
        Answers.Others = _ => [];
        Check.Equal("no", game.Ask(game.Unknown), "the answer to the third question");
        game.Expect($"AutoDisabled (CheckFailed: {game.Unknown.GetType().Name} is about NPC 7)");
        Check.Equal(1L, (long)MusicScan.Counts[3], "mismatched");
    });

    public static void It_goes_together_with_a_hook_of_another_mod_in_both_orders()
    {
        foreach (bool first in new[] { true, false })
        {
            int calls = 0;
            Hook hook = null;
            OnGame(game =>
            {
                hook ??= Add(game);
                using (hook)
                {
                    game.Empty();
                    game.Put(150, game.TypeOf(game.Heir), near: true);
                    game.Expect("Active");
                    long skipped = MusicScan.Skipped;
                    Check.Equal(("yes", 1, 150L), (game.Ask(game.Heir), calls, MusicScan.Skipped - skipped), $"first: {first}");
                }
            }, before: game => first ? hook = Add(game) : null);

            Hook Add(MusicGame game) => new(game.Search, (Func<object, Player, bool> original, object music, Player player) =>
            {
                calls++;
                return original(music, player);
            });
        }
    }

    public static void Other_changes_to_the_code_it_counts_on_turn_it_off()
    {
        static void Nothing(ILContext il) => il.IL.InsertBefore(il.Instrs[0], il.IL.Create(Mono.Cecil.Cil.OpCodes.Nop));
        foreach (var (reason, add) in new (string, Func<MusicGame, IDisposable>)[]
        {
            ("ForeignIlEdit", game => new ILHook(game.Search, Nothing)),
            ("ForeignIlEdit", game => new ILHook(game.Heir.GetType().GetProperty("NPCType").GetMethod, Nothing)),
            ("ForeignDetour", game => new Hook(game.Heir.GetType().GetProperty("NPCType").GetMethod, (Func<object, int> original, object music) => original(music))),
            ("ForeignDetour", game => new Hook(game.Base.GetProperty("AdditionalNPCs").GetMethod, (Func<object, int[]> original, object music) => original(music))),
        })
        {
            OnGame(game =>
            {
                game.Expect("Active");
                game.Empty();
                game.Put(150, game.TypeOf(game.Heir), near: true);
                using (add(game))
                {
                    Check.True(game.Status.StartsWith($"AutoDisabled ({reason}: "), game.Status);
                    long skipped = MusicScan.Skipped;
                    Check.Equal(("yes", skipped), (game.Ask(game.Heir), MusicScan.Skipped), "the full search");
                }
            });
            OnGame(_ => { }, before: add, status: $"NotInstalled ({reason}: ");
        }
    }

    public static void Searching_on_another_thread_keeps_the_hooks_where_they_are() => OnGame(game =>
    {
        game.Empty();
        game.Put(150, game.TypeOf(game.Heir), near: true);
        string found = null;
        long skipped = MusicScan.Skipped;
        var thread = new Thread(() => found = game.Ask(game.Heir));
        thread.Start();
        thread.Join();
        Check.Equal(("yes", true, skipped), (found, game.Guard.GetStatus(MusicScan.Id).Value.HooksStay, MusicScan.Skipped), "another thread");
        game.Switch(false);
        Check.Equal(("yes", skipped), (game.Ask(game.Heir), MusicScan.Skipped), "off by its flag");
        game.Expect("Standby (TurnedOff)");
    });

    public static void Only_answers_made_of_constants_count_as_reviewed()
    {
        foreach (var (name, constant) in new[] { ("Number", true), ("List", true), ("OfMod", true), ("Counted", false), ("Choice", false), ("Called", false), ("Stored", false), ("Nothing", false), ("NotLoaded", false) })
        {
            var method = name == "NotLoaded" ? InstalledMods.Find("CalamityMod")?.Code.GetType("CalamityMod.CalamityMod").GetMethod("Load") : typeof(MusicScanTests).GetMethod(name, Any);
            if (method != null)
                Check.Equal(constant, MusicScan.IsConstant(method), name);
        }
    }

    static int s_counter;
    static int Number() => 113;
    static int[] List() => [114, 113];
    static int OfMod() => ModContent.NPCType<ModNPC>();
    static int Counted() => s_counter++;
    static int Choice() => s_counter > 3 ? 1 : 2;
    static int[] Called() => Array.Empty<int>();
    static int Stored() => s_counter;
    static int[] Nothing() => null;

    /// <summary>As after an update.</summary>
    public static void Changed_code_of_Calamity_is_left_alone()
    {
        if (InstalledMods.Find("CalamityMod") is not { } mod)
            return;
        var code = mod.With(mod.Code.GetType("CalamityMod.Systems.BaseMusicSceneEffect").GetMethod("SetSceneEffect", Any));
        using var guard = new PatchManager(_ => { }, _ => { });
        guard.Register(MusicScan.Create(guard, _ => code, []));
        guard.ApplySettings(_ => true);
        guard.Install(new InstallOptions(false, false, _ => false));
        string status = guard.GetStatus(MusicScan.Id).ToString();
        MusicScan.Clear();
        Check.True(status.StartsWith("NotInstalled (UnknownFingerprint: BaseMusicSceneEffect.SetSceneEffect"), status);
    }

    public static void Without_the_mod_there_is_no_patch()
    {
        using var guard = new PatchManager(_ => { }, _ => { });
        Check.True(MusicScan.Create(guard, _ => null, []) == null, "nothing to register");
        Check.Equal((0L, false), (MusicScan.Skipped, MusicScan.Verifying), "can still be read");
    }

    public static void Another_mod_without_the_class_is_reported()
    {
        using var guard = new PatchManager(_ => { }, _ => { });
        guard.Register(MusicScan.Create(guard, _ => typeof(string).Assembly, typeof(string).Assembly.GetTypes()));
        guard.ApplySettings(_ => true);
        guard.Install(new InstallOptions(false, true, _ => false));
        var status = guard.GetStatus(MusicScan.Id).Value;
        MusicScan.Clear();
        Check.Equal((PatchState.NotInstalled, PatchReason.TargetMissing), (status.State, status.Reason), "status");
    }

    static void OnGame(Action<MusicGame> test, Func<MusicGame, IDisposable> before = null, string status = "Active")
    {
        if (InstalledMods.Find("CalamityMod") is not { } mod)
        {
            Console.WriteLine("      SKIPPED: CalamityMod is not installed");
            return;
        }
        using var game = new MusicGame(mod.Code, before);
        Check.True(game.Status.StartsWith(status), game.Status);
        test(game);
    }

    /// <summary>The classes of a mod whose own dependencies may be missing.</summary>
    public static Type[] TypesOf(string mod)
    {
        try
        {
            return InstalledMods.Find(mod)?.Code.GetTypes() ?? [];
        }
        catch (ReflectionTypeLoadException e)
        {
            return e.Types.Where(type => type != null).ToArray();
        }
    }

    /// <summary>The patch in a guard, one object of each kind of music, and a world with NPCs.</summary>
    internal sealed class MusicGame : IDisposable
    {
        const BindingFlags Declared = Any | BindingFlags.DeclaredOnly;

        public readonly PatchManager Guard = new(_ => { }, _ => { });
        public readonly Type Base;
        public readonly MethodInfo Search;
        public readonly object[] Music;

        /// <summary>From a mod nobody has seen. The second one only has its own list, the third one inherits everything.</summary>
        public readonly object Unknown, OwnList, Heir;

        /// <summary>Has a constant with the name of the inherited answer, which still gives the answer.</summary>
        public readonly Type Hiding;

        readonly MethodInfo _type;
        readonly int[] _bosses;
        readonly Player _player = new();
        readonly List<IDisposable> _hooks = [];
        readonly Dictionary<object, (bool Check, int? OfMod, int Vanilla)> _setup = [];
        readonly NPC[] _npcs = [.. Main.npc];
        readonly Projectile[] _projectiles = [.. Main.projectile];
        readonly Vector2 _screen = Main.screenPosition;

        public MusicGame(Assembly calamity, Func<MusicGame, IDisposable> before)
        {
            Base = calamity.GetType("CalamityMod.Systems.BaseMusicSceneEffect");
            Search = Base.GetMethod("SetSceneEffect", Any);
            _type = Base.GetMethod("get_NPCType", Any);
            var real = new[] { "CalamityMod", "InfernumMode", "HypnosMod" }.SelectMany(TypesOf).Where(type => type.IsSubclassOf(Base) && !type.IsAbstract).ToArray();
            var reviewed = real.First(type => type.Name == "DevourerofGodsPhase1MusicScene");
            var module = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("UnknownMod"), AssemblyBuilderAccess.RunAndCollect).DefineDynamicModule("UnknownMod");
            Type[] made = [Make(module, "UnknownMusic", Base), Make(module, "OwnListMusic", reviewed, "get_AdditionalNPCs"), Make(module, "HeirMusic", reviewed)];
            Hiding = Make(module, "HidingMusic", Make(module, "OwnTypeMusic", reviewed, "get_NPCType"), "new get_NPCType");
            Music = real.Select(Activator.CreateInstance).ToArray();
            (Unknown, OwnList, Heir) = (Activator.CreateInstance(made[0]), Activator.CreateInstance(made[1]), Activator.CreateInstance(made[2]));
            _bosses = Number(real).ToArray();

            // What they check before the search is about the state of the world. Here the test decides.
            foreach (var type in real.Append(Base))
            {
                Replace(type, "AdditionalCheck", (Func<object, bool> _, object music) => SetupOf(music).Check && Answers.CheckOf(music));
                Replace(type, "get_MusicModMusic", (Func<object, int?> _, object music) => SetupOf(music).OfMod);
                Replace(type, "get_VanillaMusic", (Func<object, int> _, object music) => SetupOf(music).Vanilla);
            }
            if (before?.Invoke(this) is { } early)
                _hooks.Add(early);
            Guard.Register(MusicScan.Create(Guard, name => name == "CalamityMod" ? calamity : null, real.Concat(made).Append(Hiding).Append(Base).Append(typeof(string))));
            Guard.ApplySettings(_ => true);
            Guard.Install(new InstallOptions(false, false, _ => false));
            Guard.FinishLoading();
            Guard.UpdateHooks();
        }

        public string Status => Guard.GetStatus(MusicScan.Id).ToString();

        public void Expect(string status) => Check.Equal(status, Status, "status");

        public object State(string name)
        {
            object state = typeof(MusicScan).GetField("_state", Any).GetValue(null);
            return state.GetType().GetField(name).GetValue(state);
        }

        /// <summary>As if somebody had read it.</summary>
        public void TrustUnknown()
        {
            var constant = (IDictionary)State("Constant");
            constant[Unknown.GetType()] = constant.Values.Cast<object>().First();
        }

        public void Switch(bool on)
        {
            Guard.SetEnabled(MusicScan.Id, on);
            Guard.UpdateHooks();
        }

        public int TypeOf(object music) => (int)_type.Invoke(music, null);

        public string Ask(object music)
        {
            try
            {
                return (bool)Search.Invoke(music, BindingFlags.DoNotWrapExceptions, null, [_player], null) ? "yes" : "no";
            }
            catch (Exception e)
            {
                return e.GetType().Name;
            }
        }

        public void Empty()
        {
            _setup.Clear();
            Answers.Check = null;
            Main.screenPosition = new Vector2(40_000, 8_000);
            for (int i = 0; i < Main.npc.Length; i++)
                Main.npc[i] = new NPC();
            for (int i = 0; i < Main.projectile.Length; i++)
                Main.projectile[i] = new Projectile();
        }

        public void Put(int slot, int type, bool near)
        {
            var npc = Main.npc[slot];
            (npc.active, npc.type) = (true, type);
            npc.position = Main.screenPosition + (near ? new Vector2(300, -200) : new Vector2(12_000, 0));
        }

        /// <summary>A few bosses among other NPCs, near and far, some of them gone.</summary>
        public void Fill(Random random)
        {
            Empty();
            foreach (object music in Music)
                _setup[music] = (random.Next(8) != 0, random.Next(3) == 0 ? null : 5, random.Next(3) == 0 ? -1 : 7);
            int npcs = random.Next(4) switch { 0 => 0, 1 => 5, 2 => 60, _ => Main.npc.Length };
            for (int i = 0; i < npcs; i++)
            {
                Put(random.Next(Main.npc.Length), random.Next(6) == 0 ? _bosses[random.Next(_bosses.Length)] : random.Next(1, 700), random.Next(3) != 0);
                Main.npc[random.Next(Main.npc.Length)].active = false;
            }
            for (int i = 0; i < 100; i++)
            {
                var projectile = Main.projectile[random.Next(Main.projectile.Length)];
                (projectile.active, projectile.type) = (random.Next(2) == 0, random.Next(3) == 0 ? _bosses[random.Next(_bosses.Length)] : 14);
                projectile.position = Main.screenPosition + new Vector2(random.Next(2) * 12_000, 0);
            }
        }

        public void Dispose()
        {
            Answers.Type = null;
            Answers.Others = null;
            Answers.Check = null;
            _hooks.ForEach(hook => hook.Dispose());
            Guard.Dispose();
            MusicScan.Clear();
            _npcs.CopyTo(Main.npc, 0);
            _projectiles.CopyTo(Main.projectile, 0);
            Main.screenPosition = _screen;
            Check.True(ShadowScanTests.NothingLeft(typeof(MusicScan)), "still holds on to the mod");
            Check.Equal(false, DetourManager.GetDetourInfo(Search).IsDetoured, "left on the search");
        }

        (bool Check, int? OfMod, int Vanilla) SetupOf(object music) => _setup.GetValueOrDefault(music, (true, 5, 7));

        void Replace(Type type, string name, Delegate hook)
        {
            if (type.GetMethod(name, Declared) is { IsAbstract: false } method)
                _hooks.Add(new Hook(method, hook));
        }

        /// <summary>The NPCs and projectiles they are about get numbers, as when mods are loaded.</summary>
        static HashSet<int> Number(Type[] music)
        {
            var numbers = new HashSet<int>();
            foreach (var answer in music.SelectMany(type => new[] { "get_NPCType", "get_AdditionalNPCs", "get_ProjType" }.Select(name => type.GetMethod(name, Declared))).Where(answer => answer != null))
            {
                foreach (var callee in IlReader.Read(answer).Select(each => each.Callee).Where(callee => callee is { IsGenericMethod: true } && callee.DeclaringType == typeof(ModContent)))
                {
                    var type = callee.GetGenericArguments()[0];
                    var loaded = typeof(ContentInstance<>).MakeGenericType(type).GetProperty("Instance");
                    if (loaded.GetValue(null) is not { } content)
                    {
                        content = RuntimeHelpers.GetUninitializedObject(type);
                        object entity = content is ModNPC ? new NPC { type = 700 + type.MetadataToken % 5_000 } : new Projectile { type = 700 + type.MetadataToken % 5_000 };
                        typeof(ModType<,>).MakeGenericType(entity.GetType(), content is ModNPC ? typeof(ModNPC) : typeof(ModProjectile)).GetProperty("Entity").SetValue(content, entity);
                        loaded.SetValue(null, content);
                    }
                    numbers.Add(content is ModNPC npc ? npc.Type : ((ModProjectile)content).Type);
                }
            }
            return numbers;
        }

        /// <summary>A class that asks <see cref="Answers"/>, for the named answers and those the base class does not give.</summary>
        static Type Make(ModuleBuilder module, string name, Type parent, params string[] own)
        {
            var type = module.DefineType(name, TypeAttributes.Public, parent);
            foreach (var answer in parent.GetMethods(Any).Where(method => method.IsAbstract || own.Contains(method.Name) || own.Contains("new " + method.Name) || parent.IsAbstract && method.Name == "get_AdditionalNPCs"))
            {
                bool hides = own.Contains("new " + answer.Name);
                var method = type.DefineMethod(answer.Name, (answer.Attributes & MethodAttributes.MemberAccessMask) | MethodAttributes.Virtual | MethodAttributes.HideBySig | (hides ? MethodAttributes.NewSlot : 0),
                    answer.ReturnType, answer.GetParameters().Select(parameter => parameter.ParameterType).ToArray());
                var il = method.GetILGenerator();
                string from = hides ? null : answer.Name switch { "get_NPCType" => nameof(Answers.TypeOf), "get_AdditionalNPCs" => nameof(Answers.OthersOf), "get_MusicModMusic" => nameof(Answers.ModMusicOf), _ => null };
                if (from == null)
                    il.Emit(OpCodes.Ldc_I4_5);
                else
                {
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Call, typeof(Answers).GetMethod(from));
                }
                il.Emit(OpCodes.Ret);
            }
            return type.CreateType();
        }
    }
}
