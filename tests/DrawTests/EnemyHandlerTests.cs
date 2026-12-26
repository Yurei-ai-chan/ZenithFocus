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
using Terraria.ModLoader.Core;

namespace DrawTests;

/// <summary>What five methods of other mods do for every enemy in every update, with their real code.</summary>
static class EnemyHandlerTests
{
    const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    static readonly string[] Ids = [TypeFirst.GoozmaId, TypeFirst.OldDukeId, LookupOnce.BossId, LookupOnce.IconId, DashCooldowns.Id];

    delegate void IconQuestion(NPC npc, ref int index);

    // ---- The same as without the patch ----

    public static void Everything_ends_the_same_as_without_the_patch()
    {
        foreach (string id in Ids)
        {
            OnGame(id, game =>
            {
                game.Expect("Active");
                var kinds = new HashSet<string>();
                for (int seed = 0; seed < 150; seed++)
                {
                    game.Switch(false);
                    long skipped = game.Skipped;
                    var without = game.Run(seed);
                    Check.Equal(skipped, game.Skipped, id + ": off");
                    game.Switch(true);
                    var with = game.Run(seed);
                    Check.True(game.Skipped > skipped, $"{id}, seed {seed}: used");
                    Check.Equal(without.Length, with.Length, id);
                    for (int i = 0; i < with.Length; i++)
                        Check.Equal(without[i], with[i], $"{id}, seed {seed}, {i}");
                    kinds.UnionWith(without.Select(line => line.Split(' ')[0]));
                }
                Check.True(kinds.IsSupersetOf(game.KindsToSee), $"{id}: {string.Join(", ", kinds.Take(20))}");
                game.Expect("Active");
            });
        }
    }

    /// <summary>Most enemies have to take the short way, or it is not worth it. And the one enemy that matters must not.</summary>
    public static void Only_what_does_nothing_is_skipped()
    {
        OnGame(TypeFirst.GoozmaId, game =>
        {
            game.Fill();
            game.Put(0, game.Astrageldon);
            game.Put(1, game.Goozma);
            game.Put(2, 1);
            Check.Equal("2 skipped, 1 asked: False True True", Ask(() => TypeFirst.Goozma.Counts, i => game.AskGoozma(Main.npc[i])), "Astrageldon and two others");
        });
        OnGame(TypeFirst.OldDukeId, game =>
        {
            game.Fill();
            game.SetInfernum(false);
            game.Put(0, game.OldDuke);
            game.Put(1, game.Goozma);
            game.Put(2, 1);
            Check.Equal("2 skipped, 1 asked: False True True", Ask(() => TypeFirst.OldDuke.Counts, i => game.AskOldDuke(Main.npc[i])), "the Old Duke and two others");
            Check.Equal("Old Duke 0", string.Join(", ", game.Log), "NoxusBoss took over");
        });
        OnGame(DashCooldowns.Id, game =>
        {
            for (int slot = 0; slot < 256; slot++)
            {
                game.Fill();
                game.Cooldowns(0)[slot] = 1;
                game.AskInfernum(Main.npc[0]);
                Check.Equal(0, game.Cooldowns(0)[slot], $"cooldown of player {slot}");
            }
        });

        static string Ask(Func<object[]> counts, Func<int, bool> ask)
        {
            var before = counts();
            string answers = string.Join(" ", Enumerable.Range(0, 3).Select(ask));
            return $"{(long)counts()[1] - (long)before[1]} skipped, {(long)counts()[2] - (long)before[2]} asked: {answers}";
        }
    }

    public static void Every_lookup_became_a_number()
    {
        OnGame(LookupOnce.BossId, game => Check.Equal(51, (int)LookupOnce.Boss.Counts[2], "enemies"));
        OnGame(LookupOnce.IconId, game => Check.Equal(5, (int)LookupOnce.Icon.Counts[2], "icons"));
    }

    // ---- Other mods ----

    public static void Nothing_another_mod_adds_to_the_skipped_part_is_lost()
    {
        foreach (string id in Ids)
        {
            foreach (bool first in new[] { true, false })
            {
                int calls = 0;
                OnGame(id, game =>
                {
                    if (!first)
                        game.Expect("Active");
                    using (first ? null : Add(game))
                    {
                        Check.True(game.Status.StartsWith(first ? "NotInstalled (ForeignIlEdit" : "AutoDisabled (ForeignIlEdit"), $"{id}, first {first}: {game.Status}");
                        int with = Count(game);
                        game.Guard.UpdateHooks();
                        int without = Count(game);
                        // The others are so small that the runtime has long put them into the methods that call them, and
                        // there a hook that comes this late does nothing. Code that we have edited is compiled again and has it.
                        Check.True(first ? with == without : with >= without, $"{id}, first {first}: {with} calls, {without} without any edit");
                        if (id is TypeFirst.GoozmaId or TypeFirst.OldDukeId)
                            Check.True(with > 10, $"{id}, first {first}: {with} calls");
                    }
                }, before: game => first ? Add(game) : null);

                int Count(EnemyGame game)
                {
                    long skipped = game.Skipped;
                    calls = 0;
                    game.Run(7);
                    Check.Equal(skipped, game.Skipped, id + ": nothing skipped");
                    return calls;
                }

                ILHook Add(EnemyGame game) => new(id switch
                {
                    TypeFirst.GoozmaId => typeof(NPC).GetMethod("AnyNPCs"),
                    TypeFirst.OldDukeId => game.InfernumMod.GetType().GetMethod("Call"),
                    LookupOnce.BossId => typeof(ModNPC).GetMethod("get_Type"),
                    LookupOnce.IconId => typeof(ModContent).GetMethod("GetModBossHeadSlot"),
                    _ => InstalledMods.Find("CalamityMod").Code.GetType("CalamityMod.CalamityUtils").GetMethod("Calamity", [typeof(NPC)]),
                }, il => new ILCursor(il).EmitDelegate(() => { calls++; }));
            }
        }
    }

    public static void Hooks_around_the_method_and_edits_of_it_are_noticed_as_always()
    {
        foreach (string id in Ids)
        {
            OnGame(id, game =>
            {
                foreach (var target in game.Targets)
                {
                    Check.Equal(1, DetourManager.GetDetourInfo(target).ILHooks.Count(), "our edit in " + target.Name);
                    string name = target.GetParameters().Length == 2 ? nameof(AroundIcon) : target.IsStatic ? nameof(AroundStatic) : target.ReturnType == typeof(bool) ? nameof(AroundQuestion) : nameof(AroundReset);
                    var around = typeof(EnemyHandlerTests).GetMethod(name, Any);
                    using var hook = new Hook(target, target.IsStatic ? around : around.MakeGenericMethod(target.DeclaringType));
                    _around = 0;
                    game.Run(3);
                    Check.True(_around > 2, target.Name + " still goes through the other mod");
                    game.Expect("Active");
                }
                using (new ILHook(game.Targets[^1], _ => { }))
                    Check.True(game.Status.StartsWith("AutoDisabled (ForeignIlEdit"), game.Status);
            });
        }
    }

    static int _around;

    static bool AroundQuestion<T>(Func<T, NPC, bool> original, T self, NPC npc)
    {
        _around++;
        return original(self, npc);
    }

    static void AroundReset<T>(Action<T, NPC> original, T self, NPC npc)
    {
        _around++;
        original(self, npc);
    }

    static void AroundStatic(Action<NPC> original, NPC npc)
    {
        _around++;
        original(npc);
    }

    delegate void IconHandler<T>(T self, NPC npc, ref int index);

    static void AroundIcon<T>(IconHandler<T> original, T self, NPC npc, ref int index)
    {
        _around++;
        original(self, npc, ref index);
    }

    /// <summary>A fingerprint of everything behind the skipped part, so these are only the methods somebody would think of.</summary>
    public static void What_the_skipped_part_runs_is_watched()
    {
        Watched(TypeFirst.GoozmaId, "ModLoader.HasMod", "ModLoader.GetMod", "Mod.Find", "ModTypeLookup`1.Get", "ModNPC.get_Type", "NPC.FindFirstNPC", "NPC.AnyNPCs");
        Watched(TypeFirst.OldDukeId, "InfernumCompatibilitySystem.get_InfernumModeIsActive", "ModReferences.get_InfernumMod", "InfernumMode.Call", "ModCallManager.ProcessAllModCalls",
            "ModCall.ProcessInternal", "GetInfernumActiveModCall.SafeProcess", "InfernumMode.get_CanUseCustomAIs", "WorldSaveSystem.get_InfernumModeEnabled", "<GetCallCommands>d__0.MoveNext");
        Watched(LookupOnce.BossId, "ModContent.NPCType", "ModNPC.get_Type");
        Watched(LookupOnce.IconId, "ModContent.GetModBossHeadSlot", "NPCHeadLoader.GetBossHeadSlot");
        Watched(DashCooldowns.Id, "CalamityUtils.Calamity", "NPC.GetGlobalNPC", "GlobalType`1.TryGetGlobal", "GlobalType`1.get_PerEntityIndex");

        static void Watched(string id, params string[] names) => OnGame(id, game =>
        {
            var watched = game.Patch.Dependencies.Select(dependency => $"{dependency.Target.Owner.Name}.{dependency.Target.Name}").ToArray();
            foreach (string name in names)
                Check.True(watched.Contains(name), $"{id}: {name} in {string.Join(", ", watched)}");
        });
    }

    // ---- Whatever else can happen ----

    public static void Another_thread_keeps_the_hooks_where_they_are()
    {
        foreach (string id in Ids)
        {
            OnGame(id, game =>
            {
                string[] there = null;
                var thread = new Thread(() => there = game.Run(5));
                thread.Start();
                thread.Join();
                Check.Equal(true, game.Guard.GetStatus(id).Value.HooksStay, id + ": noticed");
                Check.Equal(string.Join("|", game.Run(5)), string.Join("|", there), id);
                game.Switch(false);
                Check.Equal(1, DetourManager.GetDetourInfo(game.Targets[0]).ILHooks.Count(), id + ": stays");
                string counts = string.Join(" ", game.Counts);
                Check.Equal(string.Join("|", there), string.Join("|", game.Run(5)), id + ": the original code, with the edit still there");
                Check.Equal(counts, string.Join(" ", game.Counts), id + ": off by its flag");
            });
        }
        foreach (bool first in new[] { true, false })
        {
            OnGame(DashCooldowns.Id, game =>
            {
                game.Fill();
                var thread = new Thread(() =>
                {
                    if (first)
                        game.AskInfernum(Main.npc[0]);
                    else
                        game.MakeImmune(Main.npc[0]);
                });
                thread.Start();
                thread.Join();
                Check.Equal(true, game.Guard.GetStatus(DashCooldowns.Id).Value.HooksStay, $"noticed by {(first ? "the cooldowns" : "the immunities")}");
            });
        }
    }

    public static void Without_the_enemy_it_asks_for_it_fails_as_without_the_patch() => OnGame(TypeFirst.GoozmaId, game =>
    {
        var found = game.EnemiesOfCatalyst;
        var astrageldon = found["Astrageldon"];
        found.Remove("Astrageldon");
        try
        {
            foreach (bool on in new[] { false, true })
            {
                game.Switch(on);
                game.Fill();
                string result = "nothing";
                try
                {
                    game.AskGoozma(Main.npc[0]);
                }
                catch (Exception e)
                {
                    result = e.GetType().Name;
                }
                Check.Equal("KeyNotFoundException", result, $"on: {on}");
            }
        }
        finally
        {
            found["Astrageldon"] = astrageldon;
        }
        Check.True(game.Status.StartsWith("AutoDisabled (PatchException: KeyNotFoundException"), game.Status);
    });

    public static void An_array_that_is_too_short_or_missing_fails_as_without_the_patch() => OnGame(DashCooldowns.Id, game =>
    {
        foreach (var times in new[] { new int[255], new int[0], null })
        {
            foreach (bool on in new[] { false, true })
            {
                game.Switch(on);
                game.Fill();
                game.SetCooldowns(0, times);
                string result = "nothing";
                try
                {
                    game.AskInfernum(Main.npc[0]);
                }
                catch (Exception e)
                {
                    result = e.GetType().Name;
                }
                if (on && times != null)
                    game.Expect("Active");
                Check.Equal(times == null ? "NullReferenceException" : "IndexOutOfRangeException", result, $"{times?.Length}, on: {on}");
            }
        }
        Check.True(game.Status.StartsWith("AutoDisabled (PatchException: NullReferenceException"), "the last one was noticed: " + game.Status);
    });

    public static void Verify_mode_compares_and_skips_nothing()
    {
        foreach (string id in Ids)
        {
            OnGame(id, game =>
            {
                game.Switch(false);
                var expected = Enumerable.Range(0, 20).SelectMany(game.Run).ToArray();
                game.Switch(true);
                Check.True(game.Guard.SetVerifying(id, true), id + ": verify");
                long skipped = game.Skipped;
                Check.Equal(string.Join("|", expected), string.Join("|", Enumerable.Range(0, 20).SelectMany(game.Run)), id + ": same results");
                var counts = game.Counts;
                Check.True((long)counts[^2] > 50 && (long)counts[^1] == 0, $"{id}: verified {counts[^2]}, mismatches {counts[^1]}");
                Check.Equal(skipped, game.Skipped, id + ": skips nothing");
                game.Expect("Active");
                if (id == DashCooldowns.Id)
                {
                    long made = (long)game.Counts[2];
                    var immune = Main.npc[0].buffImmune = new bool[900];
                    game.MakeImmune(Main.npc[0]);
                    Check.Equal(made + 1, (long)game.Counts[2], "made immune by the loop, and once more to compare");
                    Check.True(ReferenceEquals(immune, Main.npc[0].buffImmune), "the same array as before");
                    // Infernum takes one back after the loop.
                    Check.Equal(899, immune.Count(one => one), "the result of the loop stays");
                    counts = game.Counts;
                }
                game.Guard.SetVerifying(id, false);
                game.Run(1);
                Check.True(game.Skipped > skipped && (long)game.Counts[^2] == (long)counts[^2], id + ": back to normal");
            });
        }
    }

    public static void Verify_mode_notices_a_wrong_number()
    {
        OnGame(LookupOnce.BossId, game =>
        {
            game.Guard.SetVerifying(game.Id, true);
            int number = game.ChangeNumber("CalamityMod.NPCs.DevourerofGods.DevourerofGodsHead", 5);
            try
            {
                game.Run(1);
                Check.Equal("AutoDisabled (CheckFailed: 2 numbers have changed)", game.Status, "status");
            }
            finally
            {
                game.ChangeNumber("CalamityMod.NPCs.DevourerofGods.DevourerofGodsHead", number);
            }
        });
    }

    public static void A_missing_icon_stays_missing() => OnGame(LookupOnce.IconId, game =>
    {
        var with = game.Run(4);
        Check.True(with.Any(line => line.StartsWith("-1 ")), "seen");
        game.Switch(false);
        Check.Equal(string.Join("|", game.Run(4)), string.Join("|", with), "same");
    }, before: game =>
    {
        game.RemoveIcon("DoGP2TailMapIcon");
        return null;
    });

    public static void Without_the_mods_there_is_nothing()
    {
        using var guard = new PatchManager(_ => { }, _ => { });
        foreach (string missing in new[] { "CalamityHunt", "CatalystMod", "NoxusBoss", "InfernumMode", "CalamityMod" })
        {
            int[] gone = [.. Ids.Select((id, i) => EnemyGame.Create(id, guard, name => name == missing ? null : InstalledMods.Find(name).Code) == null ? i : -1).Where(i => i >= 0)];
            Check.Equal(missing switch { "CalamityHunt" or "CatalystMod" => "0", "NoxusBoss" => "1", "InfernumMode" => "1 3 4", _ => "2 4" }, string.Join(" ", gone), missing);
        }
        TypeFirst.Clear();
        LookupOnce.Clear();
        DashCooldowns.Clear();
    }

    /// <summary>The answer for everyone else is now false.</summary>
    public static void Changed_code_is_refused()
    {
        if (InstalledMods.Find("CalamityHunt") is not { } hunt)
            return;
        var changed = hunt.With(hunt.Code.GetType("CalamityHunt.Common.GlobalNPCs.LobotomizeAstrageldon").GetMethod("PreAI"), fromEnd: 4);
        using var guard = new PatchManager(_ => { }, _ => { });
        guard.Register(TypeFirst.CreateGoozma(guard, name => name == "CalamityHunt" ? changed : InstalledMods.Find(name).Code));
        guard.ApplySettings(_ => true);
        guard.Install(new InstallOptions(false, false, _ => false));
        Check.True(guard.GetStatus(TypeFirst.GoozmaId).ToString().StartsWith("NotInstalled (UnknownFingerprint: LobotomizeAstrageldon.PreAI"), guard.GetStatus(TypeFirst.GoozmaId).ToString());
        TypeFirst.Clear();
    }

    /// <summary>What has to be read again and written down after an update of one of the mods.</summary>
    internal static void PrintFingerprints()
    {
        using var guard = new PatchManager(_ => { }, _ => { });
        foreach (string id in Ids)
        {
            if (EnemyGame.Create(id, guard, name => InstalledMods.Find(name)?.Code) is not { } patch)
                continue;
            foreach (var edit in patch.MoreEdits)
                Console.WriteLine($"{id}: {(edit.Resolve() ? IlFingerprint.Compute(edit.TargetMethod) : "missing")} {edit.Target}");
            bool found = patch.Dependencies.All(dependency => dependency.Resolve());
            Console.WriteLine($"{id}: {(found ? SkippedCode.Fingerprint(patch.Dependencies.Select(dependency => dependency.TargetMethod)) : "missing")} all of the skipped code:");
            foreach (var dependency in patch.Dependencies)
                Console.WriteLine("    " + dependency.Target);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void OnGame(string id, Action<EnemyGame> test, Func<EnemyGame, IDisposable> before = null)
    {
        if (new[] { "CalamityMod", "InfernumMode", "NoxusBoss", "CalamityHunt", "CatalystMod" }.FirstOrDefault(name => InstalledMods.Find(name) == null) is { } missing)
        {
            Console.WriteLine($"      SKIPPED: {missing} is not installed");
            return;
        }
        using (var game = new EnemyGame(id, before))
            test(game);
    }

    /// <summary>A few enemies with the real methods of the five mods, one of which is patched.</summary>
    internal sealed class EnemyGame : IDisposable
    {
        const int Enemies = 60;

        static readonly Dictionary<Type, int> Numbers = [];
        static Assembly _calamity, _infernum, _noxus, _hunt;
        static Type _part, _overrides;
        static Mod _infernumMod, _catalystMod;

        public readonly string Id;
        public readonly PatchManager Guard = new(_ => { }, _ => { });
        public readonly Patch Patch;
        public readonly MethodInfo[] Targets;
        public readonly List<string> Log = [];

        readonly NPC[] _npcs = [.. Main.npc];
        readonly IDictionary<string, Mod> _mods = Field<IDictionary<string, Mod>>(typeof(ModLoader), "modsByName");
        readonly IDictionary<string, int> _icons = Field<IDictionary<string, int>>(typeof(NPCHeadLoader), "bossHeads");
        readonly List<IDisposable> _hooks = [];
        readonly (FieldInfo Field, object Value)[] _slots;
        readonly Func<NPC, bool> _goozma, _oldDuke;
        readonly IconQuestion _icon;
        readonly Action<NPC> _immune;
        readonly MethodInfo _reset, _preAi;

        public EnemyGame(string id, Func<EnemyGame, IDisposable> before)
        {
            Id = id;
            if (_calamity == null)
                SetUp();
            _slots = [.. _part.GetFields(Any).Where(field => field.IsStatic && field.FieldType == typeof(int) && !field.IsLiteral && !field.IsInitOnly).Select(field => (field, field.GetValue(null)))];
            _mods["CatalystMod"] = _catalystMod;
            foreach (string name in new[] { "P1Head", "P1Tail", "P2Head", "P2Body", "P2Tail" })
                _icons[$"InfernumMode/Content/BehaviorOverrides/BossAIs/DoG/DoG{name}MapIcon"] = 300 + _icons.Count;

            var goozma = _hunt.GetType("CalamityHunt.Common.GlobalNPCs.LobotomizeAstrageldon");
            var oldDuke = _noxus.GetType("NoxusBoss.Core.World.GameScenes.OldDukeDeath.FUCKYOUOLDDUKESystem");
            var head = _infernum.GetType("InfernumMode.Content.BehaviorOverrides.BossAIs.DoG.DoGPhase1HeadBehaviorOverride");
            var segment = _infernum.GetType("InfernumMode.Content.BehaviorOverrides.BossAIs.DoG.DoGPhase1BodyBehaviorOverride");
            var (ask, take, icon, immune) = (goozma.GetMethod("PreAI"), oldDuke.GetMethod("KillOldDukeWrapper", Any), head.GetMethod("RedefineMapSlotConditions", Any), segment.GetMethod("KillUnbalancedDebuffs", Any));
            _reset = _part.GetMethod("ResetEffects", Any, [typeof(NPC)]);
            _preAi = _overrides.GetMethod("PreAI", Any, [typeof(NPC)]);
            Targets = id switch { TypeFirst.GoozmaId => [ask], TypeFirst.OldDukeId => [take], LookupOnce.BossId => [_reset], LookupOnce.IconId => [icon], _ => [_preAi, immune] };
            _goozma = ask.CreateDelegate<Func<NPC, bool>>(Raw(goozma));
            _oldDuke = take.CreateDelegate<Func<NPC, bool>>(Raw(oldDuke));
            _icon = icon.CreateDelegate<IconQuestion>(Raw(head));
            _immune = immune.CreateDelegate<Action<NPC>>();

            // What NoxusBoss does with the Old Duke needs a world. Here it only counts that it does.
            _hooks.Add(new Hook(oldDuke.GetMethod("DoBehavior_OldDukeAI", Any), (Action<NPC> _, NPC npc) => Log.Add("Old Duke " + npc.whoAmI)));
            var avatar = (ModNPC)Raw(_noxus.GetType("NoxusBoss.Content.NPCs.Bosses.Avatar.SecondPhaseForm.AvatarOfEmptiness"));
            _hooks.Add(new Hook(typeof(ModContent).GetMethod("GetModNPC"), (Func<int, ModNPC> _, int _) => avatar));
            if (before?.Invoke(this) is { } early)
                _hooks.Add(early);
            Patch = Create(id, Guard, name => InstalledMods.Find(name)?.Code);
            Guard.Register(Patch);
            Guard.ApplySettings(_ => true);
            Guard.Install(new InstallOptions(false, false, _ => false));
            Guard.FinishLoading();
        }

        public static Patch Create(string id, PatchManager guard, Func<string, Assembly> codeOf) => id switch
        {
            TypeFirst.GoozmaId => TypeFirst.CreateGoozma(guard, codeOf),
            TypeFirst.OldDukeId => TypeFirst.CreateOldDuke(guard, codeOf, code => code.GetTypes()),
            LookupOnce.BossId => LookupOnce.CreateBoss(guard, codeOf),
            LookupOnce.IconId => LookupOnce.CreateIcon(guard, codeOf),
            _ => DashCooldowns.Create(guard, codeOf),
        };

        public Mod InfernumMod => _infernumMod;

        public int Astrageldon => ModLoader.GetMod("CatalystMod").Find<ModNPC>("Astrageldon").Type;

        public int Goozma => Number("CalamityHunt.Content.NPCs.Bosses.GoozmaBoss.Goozma");

        public int OldDuke => Number("CalamityMod.NPCs.OldDuke.OldDuke");

        public string Status => Guard.GetStatus(Id).ToString();

        public object[] Counts => Id switch { TypeFirst.GoozmaId => TypeFirst.Goozma.Counts, TypeFirst.OldDukeId => TypeFirst.OldDuke.Counts, LookupOnce.BossId => LookupOnce.Boss.Counts, LookupOnce.IconId => LookupOnce.Icon.Counts, _ => DashCooldowns.Counts };

        public long Skipped => Id switch { TypeFirst.GoozmaId => TypeFirst.Goozma.Skipped, TypeFirst.OldDukeId => TypeFirst.OldDuke.Skipped, LookupOnce.BossId => LookupOnce.Boss.Skipped, LookupOnce.IconId => LookupOnce.Icon.Skipped, _ => DashCooldowns.Skipped };

        /// <summary>How the lines of <see cref="Run"/> begin that a comparison has to have seen.</summary>
        public string[] KindsToSee => Id switch
        {
            TypeFirst.GoozmaId or TypeFirst.OldDukeId => ["True", "False"],
            LookupOnce.BossId => ["kept", "forgotten"],
            LookupOnce.IconId => ["-1", .. _icons.Where(icon => icon.Key.Contains("/DoGP")).Select(icon => icon.Value.ToString())],
            _ => ["False", "immune"],
        };

        public void Expect(string status) => Check.Equal(status, Status, Id);

        public void Switch(bool on)
        {
            Guard.SetEnabled(Id, on);
            Guard.UpdateHooks();
        }

        public bool AskGoozma(NPC npc) => _goozma(npc);

        public bool AskOldDuke(NPC npc) => _oldDuke(npc);

        public bool AskInfernum(NPC npc) => _preAi.CreateDelegate<Func<NPC, bool>>(PartsOf(npc)[1])(npc);

        public void MakeImmune(NPC npc) => _immune(npc);

        public Dictionary<string, ModNPC> EnemiesOfCatalyst => (Dictionary<string, ModNPC>)Field<IDictionary>(typeof(ModTypeLookup<ModNPC>), "tieredDict")["CatalystMod"];

        public int[] Cooldowns(int slot) => (int[])_part.GetField("dashImmunityTime", Any).GetValue(PartsOf(Main.npc[slot])[0]);

        public void SetCooldowns(int slot, int[] times) => _part.GetField("dashImmunityTime", Any).SetValue(PartsOf(Main.npc[slot])[0], times);

        public void SetInfernum(bool on) => _infernum.GetType("InfernumMode.Core.GlobalInstances.Systems.WorldSaveSystem").GetField("infernumModeEnabled", Any).SetValue(null, on);

        public void RemoveIcon(string name) => _icons.Remove("InfernumMode/Content/BehaviorOverrides/BossAIs/DoG/" + name);

        public int ChangeNumber(string type, int number)
        {
            var npc = ((ModNPC)InstanceOf(Numbers.Keys.Single(known => known.FullName == type)).GetValue(null)).NPC;
            (int before, npc.type) = (npc.type, number);
            return before;
        }

        public void Put(int slot, int type)
        {
            (Main.npc[slot].active, Main.npc[slot].type) = (true, type);
            Main.npc[slot].velocity = new Vector2(3, 4);
        }

        public void Fill()
        {
            Log.Clear();
            SetInfernum(true);
            foreach (var (field, _) in _slots)
                field.SetValue(null, -1);
            for (int i = 0; i < Main.npc.Length; i++)
            {
                var npc = Main.npc[i] = new NPC { whoAmI = i, buffImmune = new bool[1300] };
                var parts = new[] { Part(_part, 0), Part(_overrides, 1) };
                _part.GetField("dashImmunityTime", Any).SetValue(parts[0], new int[256]);
                _overrides.GetField("ExtraAI", Any).SetValue(parts[1], new float[100]);
                _overrides.GetField("TotalPlayersAtStart", Any).SetValue(parts[1], (int?)1);
                typeof(NPC).GetField("_globals", Any).SetValue(npc, parts);
            }
            Put(0, Number("CalamityMod.NPCs.DevourerofGods.DevourerofGodsHead"));
        }

        /// <summary>Calls what is patched for all enemies of a random world. Each line starts with a word about what happened.</summary>
        public string[] Run(int seed)
        {
            var random = new Random(seed);
            Fill();
            var types = Numbers.Values.ToArray();
            for (int i = 0; i < Enemies; i++)
            {
                int type = random.Next(4) switch
                {
                    0 => random.Next(1, 690),
                    1 => types[random.Next(types.Length)],
                    2 => Number("CalamityMod.NPCs.DevourerofGods.DevourerofGods" + random.Next(3) switch { 0 => "Head", 1 => "Body", _ => "Tail" }),
                    _ => random.Next(3) switch { 0 when random.Next(3) == 0 => Goozma, 1 => OldDuke, _ => Astrageldon },
                };
                Put(i, type);
                Main.npc[i].active = random.Next(5) != 0;
                Main.npc[i].alpha = random.Next(3) switch { 0 => 0, 1 => 255, _ => random.Next(256) };
                Main.npc[i].velocity = new Vector2(random.NextSingle() * 20 - 10, random.NextSingle());
            }
            SetInfernum(random.Next(2) == 0 || Id is DashCooldowns.Id);
            ((float[])_overrides.GetField("ExtraAI", Any).GetValue(PartsOf(Main.npc[0])[1]))[6] = random.Next(2);
            return Id switch
            {
                TypeFirst.GoozmaId => ForAll(npc => $"{AskGoozma(npc)} {npc.velocity}"),
                TypeFirst.OldDukeId => [.. RunOldDuke(random), .. Log],
                LookupOnce.BossId => RunReset(random),
                LookupOnce.IconId => RunIcons(random),
                _ => RunInfernum(random),
            };

            static string[] ForAll(Func<NPC, string> ask) => [.. Main.npc.Take(Enemies).Select(ask)];

            string[] RunOldDuke(Random random)
            {
                Property("NoxusBoss.Core.World.WorldSaving.WorldSaveSystem", "AvatarHasKilledOldDuke", random.Next(4) == 0);
                Field<ICollection<string>>(_noxus.GetType("NoxusBoss.Core.World.WorldSaving.BossDownedSaveSystem"), "downedRegistry").Clear();
                if (random.Next(4) == 0)
                    Field<ICollection<string>>(_noxus.GetType("NoxusBoss.Core.World.WorldSaving.BossDownedSaveSystem"), "downedRegistry").Add("AvatarOfEmptiness");
                return ForAll(npc => $"{AskOldDuke(npc)} {npc.velocity}");
            }

            string[] RunReset(Random random)
            {
                foreach (var (field, _) in _slots)
                    field.SetValue(null, random.Next(3) == 0 ? -1 : random.Next(Enemies));
                // Some of them where they belong.
                foreach (int i in Enumerable.Range(0, Enemies))
                {
                    var known = Numbers.FirstOrDefault(number => number.Value == Main.npc[i].type).Key;
                    if (known != null && _slots.FirstOrDefault(slot => string.Equals(slot.Field.Name.Replace("DoG", "DevourerofGods"), known.Name, StringComparison.OrdinalIgnoreCase)).Field is { } own)
                        own.SetValue(null, i);
                }
                var flags = _part.GetFields(Any | BindingFlags.DeclaredOnly).Where(field => !field.IsStatic && (field.FieldType == typeof(bool) || field.FieldType == typeof(int) || field.FieldType == typeof(float))).ToArray();
                var part = PartsOf(Main.npc[1])[0];
                foreach (var field in flags)
                    field.SetValue(part, field.FieldType == typeof(bool) ? random.Next(2) == 0 : field.FieldType == typeof(int) ? random.Next(-2, 400) : (object)random.NextSingle());
                var before = _slots.Select(slot => (int)slot.Field.GetValue(null)).ToArray();
                for (int i = 0; i < 3; i++)
                    _reset.CreateDelegate<Action<NPC>>(part)(Main.npc[1]);
                return [.. _slots.Select((slot, i) => $"{(before[i] == (int)slot.Field.GetValue(null) ? "kept" : "forgotten")} {slot.Field.Name} {slot.Field.GetValue(null)}"), .. flags.Select(field => $"flag {field.Name} {field.GetValue(part)}")];
            }

            string[] RunIcons(Random random)
            {
                _part.GetField("DoGHead", Any).SetValue(null, random.Next(3) == 0 ? -1 : 0);
                return ForAll(npc =>
                {
                    int index = 7;
                    _icon(npc, ref index);
                    return index.ToString() + " " + npc.type;
                });
            }

            string[] RunInfernum(Random random)
            {
                foreach (int i in Enumerable.Range(0, Enemies))
                {
                    var times = Cooldowns(i);
                    for (int n = random.Next(4) switch { 0 => 0, 1 => 1, 2 => 5, _ => 0 }; n > 0; n--)
                        times[random.Next(times.Length)] = random.Next(5) switch { 0 => -1, 1 => int.MinValue, 2 => 1, 3 => int.MaxValue, _ => random.Next(1, 30) };
                    for (int buff = 0; buff < 1300; buff += random.Next(1, 90))
                        Main.npc[i].buffImmune[buff] = true;
                    if (i == 5)
                        Main.npc[i].buffImmune = new bool[901];
                }
                return
                [
                    .. ForAll(npc => $"{AskInfernum(npc)} {string.Join(",", Cooldowns(npc.whoAmI))}"),
                    .. ForAll(npc =>
                    {
                        _immune(npc);
                        return "immune " + string.Concat(npc.buffImmune.Select(immune => immune ? '1' : '0'));
                    }),
                ];
            }
        }

        public void Dispose()
        {
            _hooks.ForEach(hook => hook.Dispose());
            Guard.Dispose();
            foreach (var target in Targets)
                Check.Equal(false, DetourManager.GetDetourInfo(target).IsDetoured, "left on " + target.Name);
            TypeFirst.Clear();
            LookupOnce.Clear();
            DashCooldowns.Clear();
            foreach (var adapter in new[] { typeof(TypeFirst), typeof(LookupOnce), typeof(DashCooldowns) })
                Check.True(adapter.GetFields(Any).All(field => field.IsLiteral || !field.IsStatic || field.GetValue(null) == null), adapter.Name + " still holds on to the mod");
            _npcs.CopyTo(Main.npc, 0);
            _mods.Remove("CatalystMod");
            foreach (string icon in _icons.Keys.Where(icon => icon.Contains("/DoG/")).ToArray())
                _icons.Remove(icon);
            foreach (var (field, value) in _slots)
                field.SetValue(null, value);
            SetInfernum(false);
        }

        // ---- What loading the mods would have done ----

        static void SetUp()
        {
            (_calamity, _infernum, _noxus, _hunt) = (Code("CalamityMod"), Code("InfernumMode"), Code("NoxusBoss"), Code("CalamityHunt"));
            _part = _calamity.GetType("CalamityMod.NPCs.CalamityGlobalNPC");
            _overrides = _infernum.GetType("InfernumMode.Core.GlobalInstances.GlobalNPCOverrides");
            var astrageldon = Code("CatalystMod").GetTypes().Single(type => type.Name == "Astrageldon" && type.IsSubclassOf(typeof(ModNPC)));
            int next = 20_000;
            foreach (var type in _calamity.GetTypes().Append(_hunt.GetType("CalamityHunt.Content.NPCs.Bosses.GoozmaBoss.Goozma")).Append(astrageldon)
                .Where(type => type.IsSubclassOf(typeof(ModNPC)) && !type.IsAbstract && !type.ContainsGenericParameters))
            {
                var loaded = InstanceOf(type);
                if (loaded.GetValue(null) is not ModNPC content)
                {
                    content = (ModNPC)Raw(type);
                    typeof(ModType<NPC, ModNPC>).GetProperty("Entity").SetValue(content, new NPC { type = next++ });
                    loaded.SetValue(null, content);
                }
                Numbers[type] = content.Type;
            }
            foreach (var (type, index) in new[] { (_part, 0), (_overrides, 1) })
                InstanceOf(type).SetValue(null, Part(type, (short)index));
            _calamity.GetType("CalamityMod.CalamityServerConfig").GetField("Instance", Any).SetValue(null, Raw(_calamity.GetType("CalamityMod.CalamityServerConfig")));

            _catalystMod = Named("CatalystMod.CatalystMod", Code("CatalystMod"));
            Field<IDictionary>(typeof(ModTypeLookup<ModNPC>), "tieredDict")["CatalystMod"] = new Dictionary<string, ModNPC> { ["Astrageldon"] = (ModNPC)InstanceOf(astrageldon).GetValue(null) };
            _infernumMod = Named("InfernumMode.InfernumMode", _infernum);
            var call = _infernum.GetType("InfernumMode.Core.ModCalls.InfernumCalls.GetInfernumActiveModCall").BaseType;
            foreach (var type in _infernum.GetTypes().Where(type => type.IsSubclassOf(call) && !type.IsAbstract).OrderBy(type => type.FullName, StringComparer.InvariantCulture))
                call.GetMethod("Load", Any).Invoke(Activator.CreateInstance(type), [_infernumMod]);
            Property("NoxusBoss.Core.CrossCompatibility.Inbound.ModReferences", "InfernumMod", _infernumMod);
            Property("NoxusBoss.Core.World.GameScenes.OldDukeDeath.FUCKYOUOLDDUKESystem", "OldDukeID", Number("CalamityMod.NPCs.OldDuke.OldDuke"));

            // An AI of Infernum that does nothing, for every enemy.
            var overriding = _infernum.GetType("InfernumMode.Core.OverridingSystem.NPCBehaviorOverride");
            var made = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("QuietAi"), AssemblyBuilderAccess.RunAndCollect).DefineDynamicModule("QuietAi").DefineType("QuietAi", TypeAttributes.Public, overriding);
            foreach (var method in overriding.GetMethods(Any).Where(method => method.IsAbstract || method.IsVirtual && method.Name == "PreAI"))
            {
                var own = made.DefineMethod(method.Name, method.Attributes & ~(MethodAttributes.Abstract | MethodAttributes.NewSlot), method.ReturnType, [.. method.GetParameters().Select(parameter => parameter.ParameterType)]);
                var il = own.GetILGenerator();
                if (method.ReturnType != typeof(void))
                    il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Ret);
            }
            var container = _infernum.GetType("InfernumMode.Core.OverridingSystem.NPCBehaviorOverrideContainer");
            var all = Array.CreateInstance(container, 30_000);
            object quiet = Activator.CreateInstance(container, Activator.CreateInstance(made.CreateType()), true, false);
            for (int i = 0; i < all.Length; i++)
                all.SetValue(quiet, i);
            overriding.GetField("BehaviorOverrideSet", Any).SetValue(null, all);
        }

        static Assembly Code(string mod) => InstalledMods.Find(mod).Code;

        static PropertyInfo InstanceOf(Type type) => typeof(ContentInstance<>).MakeGenericType(type).GetProperty("Instance");

        static object Raw(Type type) => RuntimeHelpers.GetUninitializedObject(type);

        internal static int Number(string type) => Numbers.First(known => known.Key.FullName == type).Value;

        internal static GlobalNPC[] PartsOf(NPC npc) => (GlobalNPC[])typeof(NPC).GetField("_globals", Any).GetValue(npc);

        static GlobalNPC Part(Type type, short index)
        {
            var part = (GlobalNPC)Raw(type);
            typeof(GlobalType<GlobalNPC>).GetProperty("PerEntityIndex", Any).SetValue(part, index);
            return part;
        }

        static Mod Named(string type, Assembly code)
        {
            var mod = (Mod)Raw(code.GetType(type));
            var file = Raw(typeof(TmodFile));
            typeof(TmodFile).GetField("<Name>k__BackingField", Any).SetValue(file, type.Split('.')[^1]);
            typeof(Mod).GetField("<File>k__BackingField", Any).SetValue(mod, file);
            return mod;
        }

        static T Field<T>(Type owner, string name) => (T)owner.GetField(name, Any).GetValue(null);

        static void Property(string type, string name, object value) => _noxus.GetType(type).GetField($"<{name}>k__BackingField", Any).SetValue(null, value);
    }
}
