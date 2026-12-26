using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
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
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.Core;

namespace DrawTests;

/// <summary>
/// Infernum's own search and drawing method, on projectiles whose parts tModLoader made. The entries are of every kind a mod
/// can register, and some projectiles are in a state the game should never bring about.
/// </summary>
public static class ShadowScanTests
{
    const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    public static void The_short_search_gives_the_same_answer_as_the_full_one() => OnGame(game =>
    {
        var answers = new Dictionary<string, int>();
        for (int seed = 0; seed < 150; seed++)
        {
            var random = new Random(seed);
            game.Load(random);
            game.Guard.SetEnabled(ShadowScan.Id, true);
            game.Guard.UpdateHooks();
            game.Expect("Active");
            var projectiles = Enumerable.Range(0, 200).Select(_ => game.NewProjectile(random)).ToArray();
            long skipped = ShadowScan.Skipped;
            var with = projectiles.Select(game.Ask).ToArray();
            Check.True(ShadowScan.Skipped > skipped + 50, $"seed {seed}: only {ShadowScan.Skipped - skipped} short searches");
            game.Guard.SetEnabled(ShadowScan.Id, false);
            game.Guard.UpdateHooks();
            skipped = ShadowScan.Skipped;
            for (int i = 0; i < projectiles.Length; i++)
            {
                string without = game.Ask(projectiles[i]);
                Check.Equal(without, with[i], $"seed {seed}, projectile {i}, type {projectiles[i].type}");
                answers[without] = answers.GetValueOrDefault(without) + 1;
            }
            Check.Equal(skipped, ShadowScan.Skipped, "off");
        }
        Check.True(answers.Keys.Order().SequenceEqual(["IndexOutOfRangeException", "no", "yes"]) && answers.Values.Min() > 300,
            "cases that prove something: " + string.Join(", ", answers));
    });

    /// <summary>The whole method, twice per frame in the game: what it draws, in which order, and what it tells the next step.</summary>
    public static void The_same_projectiles_are_drawn_in_the_same_order() => OnGame(game =>
    {
        int drawn = 0;
        for (int seed = 0; seed < 60; seed++)
        {
            var random = new Random(seed);
            game.Load(random);
            game.Fill(random, throwing: seed % 5 == 4);
            game.Guard.SetEnabled(ShadowScan.Id, false);
            game.Guard.UpdateHooks();
            string without = game.Draw();
            game.Guard.SetEnabled(ShadowScan.Id, true);
            game.Guard.UpdateHooks();
            long skipped = ShadowScan.Skipped;
            Check.Equal(without, game.Draw(), $"seed {seed}");
            Check.True(ShadowScan.Skipped > skipped, "used");
            drawn += without.Split("draw").Length - 1;
            Check.Equal(seed % 5 == 4, without.Contains("Exception"), $"seed {seed}: {without}");
        }
        Check.True(drawn > 500, $"only {drawn} drawn");
        game.Expect("Active");
    });

    /// <summary>One at a time, so that a failure says which condition is missing.</summary>
    public static void Unusual_projectiles_get_the_full_search() => OnGame(game =>
    {
        game.Load(new Random(3));
        Full("usual", _ => { }, "yes", expected: false);
        Full("no part of Infernum", projectile => game.PartsOf(projectile)[game.Slot] = null, "no", expected: false);
        Full("a type nobody lists, with the parts of another", projectile => projectile.type = ShadowGame.UnlistedType, "no");
        Full("parts that were never made", projectile => game.SetParts(projectile, null), "no");
        Full("the last slot is missing", projectile => game.SetParts(projectile, game.PartsOf(projectile)[..^1]), "yes");
        Full("no slots at all", projectile => game.SetParts(projectile, []), "IndexOutOfRangeException");
        Full("type 0", projectile => projectile.type = 0, "no");
        Full("negative type", projectile => projectile.type = -1, "IndexOutOfRangeException");
        Full("unknown type", projectile => projectile.type = ShadowGame.Types, "IndexOutOfRangeException");

        void Full(string what, Action<Projectile> change, string answer, bool expected = true)
        {
            var projectile = game.NewProjectile(5);
            change(projectile);
            long skipped = ShadowScan.Skipped, searched = (long)ShadowScan.Counts[1];
            string found = game.Ask(projectile);
            Check.Equal(expected ? (0L, 1L) : (1L, 0L), (ShadowScan.Skipped - skipped, (long)ShadowScan.Counts[1] - searched), what + ": short and full searches");
            Check.True(answer == null || answer == found, $"{what}: {found}");
        }
    });

    /// <summary>Nobody asks the parts of a projectile in the short search that the full one would not reach.</summary>
    public static void A_missing_slot_behind_Infernums_entry_changes_nothing() => OnGame(game =>
    {
        foreach (int at in new[] { 0, 3, 9 })
        {
            game.Load([.. Enumerable.Range(0, 10).Select(i => i == at ? game.NewPart() : new Slotted())]);
            for (int length = 0; length <= game.PartsOf(game.NewProjectile(5)).Length; length++)
            {
                var projectile = game.NewProjectile(5);
                game.SetParts(projectile, game.PartsOf(projectile)[..length]);
                Check.Equal(length > game.Slot ? "yes" : "IndexOutOfRangeException", game.Ask(projectile), $"entry {at}, {length} slots");
            }
        }
    });

    /// <summary>A mod may make the object for its slot itself. This is the only way for another entry to lead to Infernum's part.</summary>
    public static void With_an_answer_in_another_slot_the_patch_stays_off() => OnGame(game =>
    {
        var other = new Borrowing();
        other.Make = () =>
        {
            var part = game.NewPart();
            typeof(GlobalType<GlobalProjectile>).GetProperty("PerEntityIndex").SetValue(part, other.PerEntityIndex);
            return part;
        };
        game.Load([new Slotted(), other, game.NewPart()]);
        Check.True(game.Status.EndsWith($"(CheckFailed: projectile 1 has a GlobalProjectileOverrides in slot {game.Slot - 1}, not {game.Slot})"), game.Status);
        var projectile = game.NewProjectile(5);
        game.PartsOf(projectile)[game.Slot] = null;
        Check.Equal("yes", game.Ask(projectile), "only the full search finds it");
    });

    /// <summary>The search also says yes to a class made from Infernum's.</summary>
    public static void An_entry_of_a_derived_class_counts_as_a_second_one() => OnGame(game =>
    {
        game.Load([game.NewPart(), new Slotted(), game.NewDerivedPart()]);
        Check.True(game.Status.EndsWith("(CheckFailed: 2 globals are a GlobalProjectileOverrides)"), game.Status);
        var projectile = game.NewProjectile(5);
        game.PartsOf(projectile)[game.Slot] = null;
        Check.Equal("yes", game.Ask(projectile), "the search finds the other one");
    });

    /// <summary>Infernum's entry applies to everything today. The lists of the other types are not empty here.</summary>
    public static void An_entry_that_does_not_apply_to_every_type_gets_the_full_search_there() => OnGame(game =>
    {
        game.Load([new Slotted(), game.NewDerivedPart(onlyEvenTypes: true), new Slotted()]);
        game.Expect("Active");
        // One that knows its slot. Type 5 gets it too, although the entry is not for it.
        var part = game.PartsOf(game.NewProjectile(4))[game.Slot];
        foreach (int type in new[] { 4, 5 })
        {
            var projectile = game.NewProjectile(type);
            game.PartsOf(projectile)[game.Slot] = part;
            long skipped = ShadowScan.Skipped;
            Check.Equal(type == 4 ? ("yes", 1L) : ("no", 0L), (game.Ask(projectile), ShadowScan.Skipped - skipped), "type " + type);
        }
    });

    /// <summary>The methods between an entry and the part of the projectile it leads to.</summary>
    public static void Everything_the_proof_rests_on_is_compared_with_the_tested_version() => OnGame(game =>
    {
        var patch = (Patch)typeof(ShadowScan).GetField("_patch", Any).GetValue(null);
        Check.Equal("Projectile.get_Globals, EntityGlobalsEnumerator`1..ctor, EntityGlobalsEnumerator`1.MoveNext, GlobalTypeLookups`1.GetGlobalsForType, GlobalType`2.Instance, GlobalType`1.TryGetGlobal",
            string.Join(", ", patch.Dependencies.Select(each => each.Target)), "pinned");
    });

    public static void With_two_entries_or_none_the_patch_stays_off() => OnGame(game =>
    {
        game.Load([game.NewPart(), new Slotted(), game.NewPart()]);
        Check.True(game.Status.EndsWith("(CheckFailed: 2 globals are a GlobalProjectileOverrides)"), game.Status);
    }, game =>
    {
        game.Load([new Slotted()]);
        Check.True(game.Status.EndsWith("(CheckFailed: 0 globals are a GlobalProjectileOverrides)"), game.Status);
        Check.Equal("no", game.Ask(game.NewProjectile(5)), "the full search");
    });

    public static void Verify_mode_asks_both_ways_and_acts_on_the_full_search() => OnGame(game =>
    {
        game.Load(new Random(4));
        var random = new Random(4);
        var projectiles = Enumerable.Range(0, 300).Select(_ => game.NewProjectile(random)).ToArray();
        var before = projectiles.Select(game.Ask).ToArray();
        Check.True(game.Guard.SetVerifying(ShadowScan.Id, true), "verify on");
        Check.True(before.SequenceEqual(projectiles.Select(game.Ask)), "same answers");
        int threw = before.Count(answer => answer.EndsWith("Exception"));
        Check.Equal((300L - threw, 0L), ((long)ShadowScan.Counts[2], (long)ShadowScan.Counts[3]), "verified and mismatched");
        Check.True(threw > 0, "with exceptions");
        game.Expect("Active");
        var broken = game.NewProjectile(5);
        broken.type = ShadowGame.Types;
        Check.Equal("IndexOutOfRangeException", game.Ask(broken), "the last one fails");
        Check.True(game.Guard.SetVerifying(ShadowScan.Id, false), "verify off");
        long skipped = ShadowScan.Skipped;
        Check.Equal(("yes", 1L), (game.Ask(game.NewProjectile(5)), ShadowScan.Skipped - skipped), "short again");
        Check.True(game.Guard.SetVerifying(ShadowScan.Id, true), "verify on again");

        // The list with the wrong entry.
        var state = typeof(ShadowScan).GetField("_state", Any).GetValue(null);
        state.GetType().GetField("Own").SetValue(state, new GlobalProjectile[] { new Slotted() });
        Check.Equal("yes", game.Ask(game.NewProjectile(5)), "still the full search");
        game.Expect("AutoDisabled (CheckFailed: projectile 5 (vanilla): the full search says yes)");
        Check.Equal(1L, (long)ShadowScan.Counts[3], "mismatched");
        game.Guard.UpdateHooks();
        Check.True(!DetourManager.GetDetourInfo(game.Search).IsDetoured, "all hooks are gone");
    });

    public static void It_goes_together_with_a_hook_of_another_mod_in_both_orders() => OnGame(game =>
    {
        var random = new Random(8);
        foreach (bool first in new[] { true, false })
        {
            game.Guard.SetEnabled(ShadowScan.Id, false);
            game.Guard.UpdateHooks();
            int calls = 0;
            Hook hook = first ? Add() : null;
            game.Guard.SetEnabled(ShadowScan.Id, true);
            game.Guard.UpdateHooks();
            hook ??= Add();
            using (hook)
            {
                game.Load(random);
                game.Expect("Active");
                long skipped = ShadowScan.Skipped;
                Check.Equal(("yes", 1, 1L), (game.Ask(game.NewProjectile(5)), calls, ShadowScan.Skipped - skipped), $"first: {first}");
            }

            Hook Add() => new(game.Search, (Func<Projectile, bool> original, Projectile projectile) =>
            {
                calls++;
                return original(projectile);
            });
        }
    });

    /// <summary>The other methods it counts on belong to generic classes. MonoMod cannot hook those.</summary>
    public static void Other_changes_to_the_code_it_counts_on_turn_it_off()
    {
        static void Nothing(ILContext il) => il.IL.InsertBefore(il.Instrs[0], il.IL.Create(Mono.Cecil.Cil.OpCodes.Nop));
        foreach (var (reason, add) in new (string, Func<ShadowGame, IDisposable>)[]
        {
            ("ForeignIlEdit", game => new ILHook(game.Search, Nothing)),
            ("ForeignIlEdit", game => new ILHook(typeof(Projectile).GetProperty("Globals").GetMethod, Nothing)),
            ("ForeignDetour", game => new Hook(typeof(Projectile).GetProperty("Globals").GetMethod, (GetGlobals original, Projectile projectile) => original(projectile))),
        })
        {
            OnGame(game =>
            {
                game.Load(new Random(1));
                game.Expect("Active");
                using (add(game))
                {
                    Check.True(game.Status.StartsWith($"AutoDisabled ({reason}: "), game.Status);
                    long skipped = ShadowScan.Skipped;
                    Check.Equal(("yes", skipped), (game.Ask(game.NewProjectile(5)), ShadowScan.Skipped), "the full search");
                }
            });
            OnGame(game => { }, before: add, status: $"NotInstalled ({reason}: ");
        }
    }

    delegate EntityGlobalsEnumerator<GlobalProjectile> GetGlobals(Projectile projectile);

    public static void Searching_on_another_thread_keeps_the_hooks_where_they_are() => OnGame(game =>
    {
        game.Load(new Random(1));
        game.Ask(game.NewProjectile(5));
        Check.Equal(false, game.Guard.GetStatus(ShadowScan.Id).Value.HooksStay, "main thread");
        string found = null;
        var thread = new Thread(() => found = game.Ask(game.NewProjectile(5)));
        thread.Start();
        thread.Join();
        Check.Equal(("yes", true), (found, game.Guard.GetStatus(ShadowScan.Id).Value.HooksStay), "another thread");
        game.Guard.SetEnabled(ShadowScan.Id, false);
        game.Guard.UpdateHooks();
        long skipped = ShadowScan.Skipped;
        Check.Equal(("yes", skipped), (game.Ask(game.NewProjectile(5)), ShadowScan.Skipped), "off by its flag");
        game.Expect("Standby (TurnedOff)");
    });

    /// <summary>As after an update.</summary>
    public static void Changed_code_of_Infernum_is_left_alone()
    {
        if (InstalledMods.Find("InfernumMode") is not { } mod)
            return;
        var search = mod.Code.GetType("InfernumMode.Common.Graphics.ScreenEffects.ShadowIllusionDrawSystem").GetMethods(Any).Single(method => method.Name.Contains("hasInfernumGlobalProj"));
        using var game = new ShadowGame(mod.With(search));
        Check.True(game.Status.StartsWith("NotInstalled (UnknownFingerprint: ShadowIllusionDrawSystem.<DrawShadowProjectiles>"), game.Status);
        game.Load(new Random(1));
        Check.Equal(("yes", 0L), (game.Ask(game.NewProjectile(5)), ShadowScan.Skipped), "not hooked");
    }

    public static void Without_the_mod_there_is_no_patch()
    {
        using var guard = new PatchManager(_ => { }, _ => { });
        Check.True(ShadowScan.Create(guard, _ => null) == null, "nothing to register");
        Check.Equal(0L, ShadowScan.Skipped, "can still be read");
        ShadowScan.FindEntry();
    }

    public static void Another_mod_without_the_class_is_reported()
    {
        using var guard = new PatchManager(_ => { }, _ => { });
        guard.Register(ShadowScan.Create(guard, _ => typeof(string).Assembly));
        guard.ApplySettings(_ => true);
        guard.Install(new InstallOptions(false, true, _ => false));
        ShadowScan.FindEntry();
        var status = guard.GetStatus(ShadowScan.Id).Value;
        Check.Equal((PatchState.NotInstalled, PatchReason.TargetMissing), (status.State, status.Reason), "status");
        guard.Dispose();
        ShadowScan.Clear();
    }

    static void OnGame(params Action<ShadowGame>[] tests)
    {
        foreach (var test in tests)
            OnGame(test, before: null, status: "Standby (StillLoading)");
    }

    static void OnGame(Action<ShadowGame> test, Func<ShadowGame, IDisposable> before, string status)
    {
        if (InstalledMods.Find("InfernumMode") is not { } mod)
        {
            Console.WriteLine("      SKIPPED: InfernumMode is not installed");
            return;
        }
        using var game = new ShadowGame(mod.Code, before);
        Check.True(game.Status.StartsWith(status), game.Status);
        test(game);
    }


    /// <summary>Otherwise the unloaded mods would stay in memory.</summary>
    internal static bool NothingLeft(Type adapter) =>
        adapter.GetFields(Any).All(field => field.IsLiteral || field.GetValue(null) == null);

    // ---- Entries of all kinds ----

    public static bool IsEven(Projectile projectile) => projectile.type % 2 == 0;

    class Slotted : GlobalProjectile
    {
        public override bool InstancePerEntity => true;
    }

    sealed class Copied : Slotted
    {
        protected override bool CloneNewInstances => true;
    }

    /// <summary>One object for all projectiles, without a slot.</summary>
    class Shared : GlobalProjectile;

    sealed class SharedInSlots : GlobalProjectile
    {
        public override bool SlotPerEntity => true;
    }

    sealed class SharedForSome : Shared
    {
        public override bool AppliesToEntity(Projectile projectile, bool late) => projectile.type % 3 == 0;
    }

    sealed class SlottedForSome : Slotted
    {
        public override bool AppliesToEntity(Projectile projectile, bool late) => late && projectile.type % 2 == 0;
    }

    /// <summary>Leaves its slot empty.</summary>
    sealed class Empty : Slotted
    {
        public override GlobalProjectile NewInstance(Projectile projectile) => null;
    }

    /// <summary>Forgets to say which slot its objects belong to, so that all of them lead to the first one.</summary>
    sealed class Lost : Slotted
    {
        public override GlobalProjectile NewInstance(Projectile projectile) => new Lost();
    }

    sealed class Borrowing : Slotted
    {
        public Func<GlobalProjectile> Make;

        public override GlobalProjectile NewInstance(Projectile projectile) => Make();
    }

    sealed class PlainProjectile : ModProjectile;

    /// <summary>The patch in a guard, and as much of tModLoader as projectiles with parts need.</summary>
    sealed class ShadowGame : IDisposable
    {
        public const int Types = 40;

        /// <summary>No entry applies to it, as with the types the game has given up.</summary>
        public const int UnlistedType = 7;

        delegate void SetDefaults(Projectile projectile, ref GlobalProjectile[] parts, Action<Projectile> setUp);

        delegate void BeginBatch(SpriteBatch batch, SpriteSortMode sort, BlendState blend, SamplerState sampler, DepthStencilState depth, RasterizerState rasterizer, Effect effect, Matrix matrix);

        public readonly PatchManager Guard = new(_ => { }, _ => { });
        public readonly MethodInfo Search;

        static readonly FieldInfo Parts = typeof(Projectile).GetField("_globals", Any);

        readonly Func<Projectile, bool> _search;
        readonly Action _draw;
        readonly Func<bool> _exist;
        readonly Type _part, _additive;
        readonly SetDefaults _setDefaults;
        readonly List<IDisposable> _hooks = [];
        readonly List<string> _log = [];
        readonly Projectile[] _before = [.. Terraria.Main.projectile];
        readonly SpriteBatch _batchBefore = Terraria.Main.spriteBatch;
        readonly Terraria.Main _gameBefore = Terraria.Main.instance;
        bool _first = true;
        int _throwAt;

        public ShadowGame(Assembly infernum, Func<ShadowGame, IDisposable> before = null)
        {
            var system = infernum.GetType("InfernumMode.Common.Graphics.ScreenEffects.ShadowIllusionDrawSystem");
            _part = infernum.GetType("InfernumMode.Core.GlobalInstances.GlobalProjectileOverrides");
            Search = system.GetMethods(Any).Single(method => method.Name.Contains("hasInfernumGlobalProj"));
            _search = Search.CreateDelegate<Func<Projectile, bool>>();
            _draw = system.GetMethod("DrawShadowProjectiles", Any).CreateDelegate<Action>();
            _exist = system.GetProperty("ShadowProjectilesExist", Any).GetMethod.CreateDelegate<Func<bool>>();
            _additive = InstalledMods.Find("CalamityMod").Code.GetTypes().First(type => !type.IsAbstract && type.IsSubclassOf(typeof(ModProjectile))
                && type.GetInterface("CalamityMod.DataStructures.IAdditiveDrawer") != null);
            _setDefaults = typeof(GlobalLoaderUtils<GlobalProjectile, Projectile>).GetMethod("SetDefaults", Any).CreateDelegate<SetDefaults>();

            Terraria.Main.spriteBatch = (SpriteBatch)RuntimeHelpers.GetUninitializedObject(typeof(SpriteBatch));
            Terraria.Main.instance = (Terraria.Main)RuntimeHelpers.GetUninitializedObject(typeof(Terraria.Main));
            // They would try to free something on the graphics card.
            GC.SuppressFinalize(Terraria.Main.spriteBatch);
            GC.SuppressFinalize(Terraria.Main.instance);
            _hooks.Add(new Hook(typeof(SpriteBatch).GetMethod("End"), (Action<SpriteBatch> _, SpriteBatch _) => _log.Add("end")));
            _hooks.Add(new Hook(typeof(SpriteBatch).GetMethods().Single(method => method.Name == "Begin" && method.GetParameters().Length == 7),
                (BeginBatch _, SpriteBatch _, SpriteSortMode sort, BlendState blend, SamplerState sampler, DepthStencilState depth, RasterizerState _, Effect _, Matrix _) =>
                    _log.Add($"begin {sort} {blend?.Name} {sampler?.Name} {depth?.Name}")));
            _hooks.Add(new Hook(typeof(Terraria.Main).GetMethod("DrawProj", Any, [typeof(int)]), (Action<Terraria.Main, int> _, Terraria.Main _, int index) =>
            {
                _log.Add("draw " + index);
                if (index == _throwAt)
                    throw new FormatException();
            }));

            if (before?.Invoke(this) is { } early)
                _hooks.Add(early);
            Guard.Register(ShadowScan.Create(Guard, name => name == "InfernumMode" ? infernum : null));
            Guard.ApplySettings(_ => true);
            Guard.Install(new InstallOptions(false, false, _ => false));
        }

        public string Status => Guard.GetStatus(ShadowScan.Id).ToString();

        /// <summary>Infernum's slot.</summary>
        public int Slot { get; private set; }

        public void Expect(string status) => Check.Equal(status, Status, "status");

        public GlobalProjectile NewPart() => (GlobalProjectile)Activator.CreateInstance(_part, true);

        public GlobalProjectile NewDerivedPart(bool onlyEvenTypes = false)
        {
            var module = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("UnknownMod"), AssemblyBuilderAccess.RunAndCollect).DefineDynamicModule("UnknownMod");
            var type = module.DefineType("DerivedPart", TypeAttributes.Public, _part);
            if (onlyEvenTypes)
            {
                var il = type.DefineMethod("AppliesToEntity", MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig, typeof(bool), [typeof(Projectile), typeof(bool)]).GetILGenerator();
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Call, typeof(ShadowScanTests).GetMethod(nameof(IsEven)));
                il.Emit(OpCodes.Ret);
            }
            return (GlobalProjectile)Activator.CreateInstance(type.CreateType());
        }

        /// <summary>As if the mods had been loaded with up to 30 random entries and Infernum's somewhere in between.</summary>
        public void Load(Random random)
        {
            var entries = Enumerable.Range(0, random.Next(4, 30)).Select(_ => (GlobalProjectile)(random.Next(8) switch
            {
                0 => new Slotted(),
                1 => new Copied(),
                2 => new Shared(),
                3 => new SharedInSlots(),
                4 => new SharedForSome(),
                5 => new SlottedForSome(),
                6 => new Empty(),
                _ => new Lost(),
            })).ToList();
            entries.Insert(random.Next(entries.Count + 1), NewPart());
            Load([.. entries]);
        }

        public void Load(GlobalProjectile[] entries)
        {
            bool on = Guard.GetStatus(ShadowScan.Id).Value.State == PatchState.Active;
            Guard.SetEnabled(ShadowScan.Id, false);
            var reset = typeof(LoaderUtils).GetMethod("ResetStaticMembers", Any);
            foreach (var type in new[] { typeof(GlobalList<GlobalProjectile>), typeof(GlobalTypeLookups<GlobalProjectile>) })
                reset.Invoke(null, [type, true]);
            // The game forgets to set this back, so after a reload the first slots belong to nobody.
            typeof(GlobalList<GlobalProjectile>).GetProperty("SlotsPerEntity").SetValue(null, 3);
            var register = typeof(GlobalList<GlobalProjectile>).GetMethod("Register", Any);
            foreach (var entry in entries)
            {
                var (index, slot) = ((short, short))register.Invoke(null, [entry]);
                typeof(GlobalType<GlobalProjectile>).GetProperty("StaticIndex").SetValue(entry, index);
                typeof(GlobalType<GlobalProjectile>).GetProperty("PerEntityIndex").SetValue(entry, slot);
            }
            typeof(GlobalList<GlobalProjectile>).GetMethod("FinishLoading", Any).Invoke(null, [Types]);
            typeof(GlobalLoaderUtils<GlobalProjectile, Projectile>).GetMethod("BuildTypeLookups", Any).Invoke(null, [(Action<int>)(type => NewProjectile(type == UnlistedType ? 0 : type))]);
            var part = entries.FirstOrDefault(_part.IsInstanceOfType);
            Slot = part?.PerEntityIndex ?? -1;
            typeof(ContentInstance<>).MakeGenericType(_part).GetProperty("Instance").SetValue(null, part);

            var samples = ContentSamples.ProjectilesByType;
            samples.Clear();
            for (int type = 1; type < Types; type++)
                samples[type] = NewProjectile(type);
            ShadowScan.FindEntry();
            Guard.FinishLoading();
            Guard.SetEnabled(ShadowScan.Id, on || _first);
            Guard.UpdateHooks();
            _first = false;
        }

        /// <summary>The way tModLoader does it, without what the game sets for each type.</summary>
        public Projectile NewProjectile(int type)
        {
            var projectile = new Projectile { type = type };
            var parts = PartsOf(projectile);
            _setDefaults(projectile, ref parts, made => Parts.SetValue(made, parts));
            Parts.SetValue(projectile, parts);
            return projectile;
        }

        /// <summary>Now and then one that is not as it should be.</summary>
        public Projectile NewProjectile(Random random)
        {
            var projectile = NewProjectile(random.Next(1, Types));
            var parts = PartsOf(projectile);
            switch (random.Next(16))
            {
                case 0:
                    SetParts(projectile, null);
                    break;
                case 1:
                    SetParts(projectile, parts[..random.Next(parts.Length)]);
                    break;
                case 2:
                    parts[Slot] = null;
                    break;
                case 3:
                    parts[random.Next(parts.Length)] = null;
                    break;
                case 4:
                    projectile.type = random.Next(4) switch { 0 => 0, 1 => UnlistedType, 2 => -1, _ => Types + 5 };
                    break;
                case 5:
                    // As in the middle of ProjectileLoader.ProjectileAI.
                    projectile.type = random.Next(1, Types);
                    break;
                case 6:
                    projectile = new Projectile { type = random.Next(2) * 5 };
                    break;
            }
            return projectile;
        }

        public GlobalProjectile[] PartsOf(Projectile projectile) => (GlobalProjectile[])Parts.GetValue(projectile);

        public void SetParts(Projectile projectile, GlobalProjectile[] parts) => Parts.SetValue(projectile, parts);

        public string Ask(Projectile projectile)
        {
            try
            {
                return _search(projectile) ? "yes" : "no";
            }
            catch (Exception e)
            {
                return e.GetType().Name;
            }
        }

        /// <summary>All 1,000 places. A few projectiles are marked as shadows.</summary>
        /// <param name="throwing">Drawing one of them fails.</param>
        public void Fill(Random random, bool throwing)
        {
            var shadow = _part.GetField("DrawAsShadow", Any);
            var marked = new List<int>();
            for (int i = 0; i < Terraria.Main.maxProjectiles; i++)
            {
                Projectile projectile;
                do
                    projectile = NewProjectile(random);
                // These make Infernum's method throw. The other test covers them.
                while (Ask(projectile).EndsWith("Exception"));
                Terraria.Main.projectile[i] = projectile;
                projectile.active = random.Next(4) != 0;
                if (random.Next(4) != 0)
                {
                    var kind = random.Next(3) == 0 ? _additive : typeof(PlainProjectile);
                    typeof(Projectile).GetProperty("ModProjectile").SetValue(projectile, RuntimeHelpers.GetUninitializedObject(kind));
                }
                if (Slot < PartsOf(projectile)?.Length && PartsOf(projectile)[Slot] is { } part && random.Next(10) == 0)
                {
                    shadow.SetValue(part, true);
                    if (projectile.active && projectile.ModProjectile != null && Ask(projectile) == "yes")
                        marked.Add(i);
                }
            }
            _throwAt = throwing ? marked[random.Next(marked.Count)] : -1;
        }

        public string Draw()
        {
            _log.Clear();
            try
            {
                _draw();
            }
            catch (Exception e)
            {
                _log.Add(e.GetType().Name);
            }
            return string.Join(", ", _log) + (_exist() ? ", some" : ", none");
        }

        public void Dispose()
        {
            _hooks.ForEach(hook => hook.Dispose());
            Guard.Dispose();
            ShadowScan.Clear();
            _before.CopyTo(Terraria.Main.projectile, 0);
            Terraria.Main.spriteBatch = _batchBefore;
            Terraria.Main.instance = _gameBefore;
            ContentSamples.ProjectilesByType.Clear();
            Check.True(NothingLeft(typeof(ShadowScan)), "still holds on to the mod");
            Check.Equal(false, DetourManager.GetDetourInfo(Search).IsDetoured, "left on the search");
        }
    }
}
