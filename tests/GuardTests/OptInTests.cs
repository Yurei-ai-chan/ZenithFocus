using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using MonoMod.RuntimeDetour;
using ZenithFocus.Adapters.V144;
using ZenithFocus.Guard;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.Core;

namespace GuardTests;

/// <summary>When the one test that was read is not asked, and everything that makes it one like any other.</summary>
static class OptInTests
{
    static readonly MethodInfo Colliding = typeof(TargetMod).GetMethod("Colliding");
    static readonly InstallOptions Normal = new(SafeMode: false, AllowUnverifiedVersions: false, _ => false);

    /// <summary>A mod like CalamityEntropy with one projectile, and who asks its test.</summary>
    sealed class World : IDisposable
    {
        public readonly RealHits Game = new(ModTest.Target);
        public readonly PatchManager Guard;
        public string Log = "";

        public World(ReviewedMethod read = null, InstallOptions options = null, Func<string, bool> isEnabled = null)
        {
            Guard = new PatchManager(line => Log += line + "\n", line => Log += line + "\n");
            var filter = HitFilter.Create(Guard, line => Log += line + "\n");
            Guard.Register(HitJump.Create(Guard, filter));
            Guard.Register(filter);
            Guard.Register(OptInTest.Create(_ => typeof(TargetMod).Assembly, read ?? Review.Of(Colliding)));
            Guard.ApplySettings(isEnabled ?? (_ => true));
            Guard.Install(options ?? Normal);
            HitFilter.Rules = RealHits.Rules(HitRule.OptIn);
            OptInTest.Find(HitFilter._state, GlobalList<GlobalProjectile>.Globals);
            Guard.FinishLoading();
        }

        public string Status => Guard.GetStatus(OptInTest.Id).Value.ToString();

        /// <summary>How often mods are asked for a projectile that touches nothing, and for its next one.</summary>
        public int Asked(int target = -1, Action<Projectile> change = null)
        {
            int asked = 0;
            Game.TestThrows = _ => ++asked < 0;
            // Nobody is close to the target.
            Game.Play(npc => (npc.active, npc.position) = npc.whoAmI == target ? (false, new Vector2(9000)) : (npc.whoAmI < 100, new Vector2(3000, npc.whoAmI * 100)), (_, _) => { }, shot =>
            {
                shot.usesLocalNPCImmunity = false;
                TargetMod.Of(shot).hittingTarget = target;
                change?.Invoke(shot);
            });
            return asked;
        }

        public void Dispose()
        {
            Guard.Dispose();
            HitFilter.Clear();
            HitJump.Clear();
            Game.Dispose();
        }
    }

    public static void Only_a_number_below_0_keeps_it_from_being_asked()
    {
        using var world = new World();
        Check.Equal("Active", world.Status, "status");
        foreach (int without in new[] { -1, -2, int.MinValue })
            Check.Equal(0, world.Asked(without), "without a target, " + without);
        foreach (int with in new[] { 0, 1, 150, 199 })
            Check.True(world.Asked(with) >= 99, "with a target, " + with);
    }

    public static void Whatever_is_not_as_it_was_read_is_asked()
    {
        using var world = new World();
        world.Asked();
        var shot = Main.projectile[0];
        Check.True(OptInTest.HasNoOpinion(HitFilter._state, shot), "with its own object");
        // The game cannot get along without it either, but that has to be the game's exception.
        foreach (var globals in new GlobalProjectile[][] { [null], [], null, [new QuietGlobalProjectile()] })
        {
            typeof(Projectile).GetField("_globals", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(shot, globals);
            Check.True(!OptInTest.HasNoOpinion(HitFilter._state, shot), "with " + (globals == null ? "nothing" : string.Join(" ", globals.Select(global => global?.GetType().Name ?? "null"))));
        }

        shot = RealHits.WithGlobals(new Projectile());
        Check.True(OptInTest.Find(HitFilter._state, []) == null && !OptInTest.HasNoOpinion(HitFilter._state, shot), "the class is not loaded");
        Check.True(OptInTest.Find(HitFilter._state, [WithIndex(new TargetMod(), -1)]) == null, "one object for all projectiles");
        var second = WithIndex(new TargetMod(), 1);
        Check.True(OptInTest.Find(HitFilter._state, [WithIndex(new QuietGlobalProjectile(), 0), second]) == second && HitFilter._state.OptInIndex == 1, "behind another mod's");
    }

    static GlobalProjectile WithIndex(GlobalProjectile global, short index)
    {
        typeof(GlobalType<GlobalProjectile>).GetField("<PerEntityIndex>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(global, index);
        return global;
    }

    public static void Code_that_was_not_read_is_asked_whatever_the_settings_say()
    {
        var old = new ReviewedMethod("GuardTests", typeof(TargetMod).FullName, "Colliding", "fingerprint of the old version");
        using (var world = new World(old))
        {
            Check.True(world.Status.StartsWith("NotInstalled (UnknownFingerprint: TargetMod.Colliding "), world.Status);
            Check.Equal(100, world.Asked(), "another version");
            Check.Equal("Active", world.Guard.GetStatus(HitFilter.Id).Value.ToString(), "the filter");
        }
        using (var world = new World(old, new(SafeMode: false, AllowUnverifiedVersions: true, _ => false)))
            Check.Equal(100, world.Asked(), "another version, although unknown versions are allowed");
        using (var world = new World(new ReviewedMethod("GuardTests", "GuardTests.Gone", "Colliding", "fingerprint")))
        {
            Check.Equal("NotInstalled (TargetMissing: OptInTest.Colliding)", world.Status, "without the class");
            Check.Equal(100, world.Asked(), "without the class");
        }
        Check.True(OptInTest.Create(_ => null) == null, "without the mod there is nothing to say");
    }

    public static void Another_mods_hook_on_it_means_it_is_asked()
    {
        var nothing = typeof(GlobalProjectile).GetMethod("Colliding");
        Func<IDisposable>[] hooks =
        [
            () => new Hook(Colliding, (Func<TargetMod, Projectile, Rectangle, Rectangle, bool?> orig, TargetMod self, Projectile projectile, Rectangle hitbox, Rectangle target) => orig(self, projectile, hitbox, target)),
            () => new ILHook(Colliding, _ => { }),
            () => new Hook(nothing, (Func<GlobalProjectile, Projectile, Rectangle, Rectangle, bool?> orig, GlobalProjectile self, Projectile projectile, Rectangle hitbox, Rectangle target) => orig(self, projectile, hitbox, target)),
            () => new ILHook(nothing, _ => { }),
        ];
        foreach (var hook in hooks)
        {
            using (var world = new World())
            {
                Check.Equal(0, world.Asked(), "before");
                using (hook())
                {
                    Check.True(world.Status.StartsWith("AutoDisabled (Foreign"), world.Status);
                    Check.Equal(100, world.Asked(), "at once");
                    world.Guard.UpdateHooks();
                    Check.Equal(100, world.Asked(), "one update later");
                    Check.Equal("Active Active", $"{world.Guard.GetStatus(HitFilter.Id)} {world.Guard.GetStatus(HitJump.Id)}", "the filter and the jump");
                    Check.True((long)HitJump.Counts[0] > 0, "still jumps");
                }
            }
            using (hook())
            {
                using var world = new World();
                Check.True(world.Status.StartsWith("NotInstalled (Foreign"), world.Status);
                Check.Equal(100, world.Asked(), "hooked before");
            }
        }
    }

    /// <summary>A hook by a mod that is asked or told about a hit. The next NPC of the same call counts already.</summary>
    public static void A_hook_in_the_middle_of_a_call_counts_at_once()
    {
        using var world = new World();
        ILHook hook = null;
        var asked = new List<int>();
        world.Game.TestThrows = target =>
        {
            asked.Add(target.Y / 100);
            return false;
        };
        world.Game.Play(npc => (npc.active, npc.position) = (npc.whoAmI < 100, npc.whoAmI == 40 ? default : new Vector2(3000, npc.whoAmI * 100)), (name, npc) =>
        {
            if (name.StartsWith("OnHitNPC"))
                hook ??= new ILHook(Colliding, _ => { });
        });
        hook.Dispose();
        // 40 is asked about by the game itself, before it is hit.
        Check.Equal("0 " + string.Join(" ", Enumerable.Range(41, 59)), string.Join(" ", asked), "asked");
    }

    public static void It_comes_and_goes_with_the_setting_of_the_filter()
    {
        using (var world = new World())
        {
            world.Guard.SetEnabled(OptInTest.Id, false);
            Check.Equal(100, world.Asked(), "off");
            world.Guard.SetEnabled(OptInTest.Id, true);
            world.Guard.UpdateHooks();
            Check.Equal(0, world.Asked(), "on");
            world.Guard.SetMultiplayer(true);
            Check.Equal("Standby (Multiplayer)", world.Status, "multiplayer");
        }
        using (var world = new World(isEnabled: id => id != OptInTest.Id))
            Check.Equal(100, world.Asked(), "off at load");
    }

    public static void Only_types_without_any_other_test_count()
    {
        var (target, quiet, testing) = (new TargetMod(), new QuietGlobalProjectile(), new TestingGlobalProjectile());
        ModProjectile[] projectiles = [new FakeModProjectile(), new OwnTestProjectile(), new BusyTestProjectile()];
        var globals = Enumerable.Range(0, ProjectileID.Count + projectiles.Length).Select(_ => new GlobalProjectile[] { quiet, target }).ToArray();
        globals[5] = [quiet, testing, target];
        globals[6] = [quiet];
        globals[7] = [testing];
        Check.Equal("OptIn AskMods Rectangles AskMods Leave, OptIn AskMods Leave", Rules(target), "with the one that was read");
        Check.Equal("AskMods AskMods Rectangles AskMods Leave, AskMods AskMods Leave", Rules(null), "without a review");
        Check.Equal("AskMods AskMods Rectangles OptIn Leave, AskMods AskMods Leave", Rules(testing), "another one that was read");

        string Rules(GlobalProjectile optIn)
        {
            using var loaded = new HitFilterTests.LoadedContent(projectiles, [], globals);
            var rules = HitRules.Build(new ReadOnlyCheck(typeof(Terraria.Utilities.UnifiedRandom), [typeof(TargetMod)]), [target, quiet, testing], 0, [], [], optIn);
            return string.Join(" ", new[] { 1, 5, 6, 7, 85 }.Select(type => rules.For(HitFilterTests.Shot(type)))) + ", "
                + string.Join(" ", projectiles.Select((mod, i) => rules.For(HitFilterTests.WithMod(HitFilterTests.Shot(ProjectileID.Count + i), mod))));
        }
    }

    /// <summary>
    /// The field is read by code made at run time, and that may not keep the other mod in memory after a reload. The guard is
    /// left out here: MonoMod never lets go of a method that somebody asked it about, whoever that was.
    /// </summary>
    public static void Nothing_of_the_mod_stays_after_an_unload()
    {
        var mod = LoadAndUnload();
        for (int i = 0; i < 10 && mod.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Check.True(!mod.IsAlive, "the mod's code is still in memory");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference LoadAndUnload()
    {
        var type = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("CalamityEntropy"), AssemblyBuilderAccess.RunAndCollect)
            .DefineDynamicModule("CalamityEntropy").DefineType("CalamityEntropy.Common.EGlobalProjectile", TypeAttributes.Public, typeof(GlobalProjectile));
        type.DefineField("hittingTarget", typeof(int), FieldAttributes.Public);
        var test = typeof(GlobalProjectile).GetMethod("Colliding");
        var il = type.DefineMethod(test.Name, MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig, test.ReturnType,
            Array.ConvertAll(test.GetParameters(), parameter => parameter.ParameterType)).GetILGenerator();
        il.DeclareLocal(test.ReturnType);
        il.Emit(OpCodes.Ldloc_0);
        il.Emit(OpCodes.Ret);
        var made = type.CreateType();

        var guard = new PatchManager(_ => { }, _ => { });
        HitFilter.Create(guard, _ => { });
        guard.Register(OptInTest.Create(_ => made.Assembly, Review.Of(made.GetMethod("Colliding"))));
        var global = WithIndex((GlobalProjectile)Activator.CreateInstance(made), 0);
        Check.True(OptInTest.Find(HitFilter._state, [global]) == global, "found");
        made.GetField("hittingTarget").SetValue(global, -1);
        var shot = new Projectile();
        typeof(Projectile).GetField("_globals", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(shot, new[] { global });
        HitFilter._state.OptInWatched = true;
        Check.True(OptInTest.HasNoOpinion(HitFilter._state, shot), "no opinion");
        guard.Dispose();
        HitFilter.Clear();
        return new WeakReference(made.Assembly);
    }
}
