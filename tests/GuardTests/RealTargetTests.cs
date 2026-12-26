using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Threading;
using Microsoft.Xna.Framework;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using MonoMod.Utils;
using ZenithFocus.Adapters.V144;
using ZenithFocus.Guard;
using ZenithFocus.Sections;
using Terraria;
using Terraria.ModLoader;

namespace GuardTests;

/// <summary>
/// Checks the V144 hook points against the installed tModLoader.dll. The assembly is only loaded and its methods are
/// hooked in this process's memory; none of them is called here.
/// </summary>
static class RealTargetTests
{
    public static void UseGameFolder(string folder)
    {
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            string file = name.Name + ".dll";
            string path = Path.Combine(folder, file);
            if (!File.Exists(path))
                path = Directory.EnumerateFiles(Path.Combine(folder, "Libraries"), file, SearchOption.AllDirectories).FirstOrDefault();
            return path == null ? null : context.LoadFromAssemblyPath(path);
        };
        PrepareGame();
    }

    // Without these, Terraria.Main cannot be used at all outside the game. Nothing is written to the folder.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void PrepareGame()
    {
        Terraria.Program.SavePath = Path.GetTempPath();
        typeof(Terraria.Program).GetProperty(nameof(Terraria.Program.MainThread)).SetValue(null, Thread.CurrentThread);
    }

    public static void Null_probe_dispatchers_compile_against_the_real_game()
    {
        // Compiling resolves the private accessor; nothing is run.
        const BindingFlags Own = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var methods = typeof(NullProbe).GetMethods(Own);
        Check.True(methods.Any(method => method.Name == "VanillaAiInner"), "accessor included");
        foreach (var method in methods)
            RuntimeHelpers.PrepareMethod(method.MethodHandle);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Null_probe_installs_and_leaves_the_real_methods()
    {
        string log = "";
        var guard = new PatchManager(line => log += line + "\n", line => log += line + "\n");
        var patch = NullProbe.Create(guard);
        guard.Register(patch);
        guard.ApplySettings(_ => true);
        guard.Install(new InstallOptions(SafeMode: false, AllowUnverifiedVersions: false, _ => false));
        guard.FinishLoading();
        Check.Equal("Active", guard.GetStatus(NullProbe.Id).Value.ToString(), "status on the installed tModLoader");
        foreach (var redirect in patch.Redirects)
            Check.Equal(1, DetourManager.GetDetourInfo(redirect.TargetMethod).ILHooks.Count(), "our hook on " + redirect.Target);

        guard.Dispose();
        NullProbe.Clear();
        foreach (var redirect in patch.Redirects)
            Check.Equal(0, DetourManager.GetDetourInfo(redirect.TargetMethod).ILHooks.Count(), "left on " + redirect.Target);
    }
    public static void Hit_filter_compiles_against_the_real_game()
    {
        const BindingFlags Own = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        foreach (var method in new[] { typeof(HitFilter), typeof(HitRules), typeof(HitJump) }.SelectMany(type => type.GetMethods(Own)))
            RuntimeHelpers.PrepareMethod(method.MethodHandle);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Hit_filter_installs_and_leaves_the_real_methods()
    {
        using var filter = new InstalledFilter();
        const string Installed = "Damage 2, Damage_GetHitbox 1, CanHitNPCWithProj 0, Colliding 0";
        Check.Equal(Installed, Hooks(), "our hooks");
        filter.Guard.SetEnabled(HitFilter.Id, false);
        filter.Guard.UpdateHooks();
        Check.Equal("Damage 0, Damage_GetHitbox 0, CanHitNPCWithProj 0, Colliding 0", Hooks(), "turned off");
        filter.Guard.SetEnabled(HitFilter.Id, true);
        filter.Guard.UpdateHooks();
        Check.Equal(Installed, Hooks(), "turned on again");

        Check.True(filter.Guard.SetVerifying(HitFilter.Id, true), "verify on");
        Check.Equal("Damage 2, Damage_GetHitbox 1, CanHitNPCWithProj 0, Colliding 1", Hooks(), "with verify mode");
        filter.Expect("Active");
        Check.True(filter.Guard.RecheckHooks(), "our own hooks are fine");
        Check.True(filter.Guard.SetVerifying(HitFilter.Id, false), "verify off");
        Check.Equal(Installed, Hooks(), "without verify mode");

        filter.Dispose();
        foreach (var method in filter.Patch.Hooked.Concat<GameMethod>(filter.Patch.Dependencies))
            Check.Equal(0, HooksOn(method.TargetMethod), "left on " + method.Target);

        static string Hooks() => string.Join(", ", new[]
        {
            typeof(Projectile).GetMethod("Damage"),
            typeof(Projectile).GetMethod("Damage_GetHitbox", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public),
            typeof(CombinedHooks).GetMethod("CanHitNPCWithProj"),
            typeof(Projectile).GetMethod("Colliding"),
        }.Select(method => $"{method.Name} {HooksOn(method)}"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Section_spread_goes_under_the_guard()
    {
        var target = typeof(WorldGen).GetMethod("SectionTileFrame");
        Type[] arguments = [typeof(Action<int, int, int, int>), typeof(int), typeof(int), typeof(int), typeof(int)];
        Expect("Active", null);
        Expect("Active", () => new Hook(target, FakeMod("ZenithFocusBench", "AnyClass", "SectionTileFrame", typeof(void), arguments)));
        Expect("Active", () => new Hook(target, FakeMod("ZenithFocusLab", "AnyClass", "Time", typeof(void), arguments)));
        Expect("AutoDisabled (ForeignDetour: WorldGen.SectionTileFrame <- OtherMod)",
            () => new Hook(target, FakeMod("OtherMod", "AnyClass", "Time", typeof(void), arguments)));
        Expect("AutoDisabled (ForeignIlEdit: WorldGen.SectionTileFrame <- ZenithFocusLab)",
            () => new ILHook(target, FakeMod("ZenithFocusLab", "AnyClass", "Time", typeof(void), typeof(ILContext)).CreateDelegate<ILContext.Manipulator>()));

        using var guard = Install();
        SectionSpread.Failed(new InvalidOperationException());
        Check.Equal("AutoDisabled (PatchException: InvalidOperationException)", guard.GetStatus(SectionSpread.Id).Value.ToString(), "after a failure");
        SectionSpread.Reset();

        static void Expect(string status, Func<IDisposable> change)
        {
            using var guard = Install();
            using (change?.Invoke())
                Check.Equal(status, guard.GetStatus(SectionSpread.Id).Value.ToString(), "status");
        }

        static PatchManager Install()
        {
            var guard = new PatchManager(_ => { }, _ => { });
            guard.Register(SectionPatch.Create(guard));
            guard.ApplySettings(_ => true);
            guard.Install(new InstallOptions(SafeMode: false, AllowUnverifiedVersions: false, _ => false));
            guard.FinishLoading();
            guard.SetMultiplayer(true);
            Check.Equal("Standby (Multiplayer)", guard.GetStatus(SectionSpread.Id).Value.ToString(), "single player only");
            guard.SetMultiplayer(false);
            return guard;
        }
    }

    /// <summary>
    /// The filter asks mods first and then compares rectangles. This follows the real method the way it goes for every
    /// projectile the rules let through, and there must be nothing else on that way.
    /// </summary>
    public static void The_real_collision_test_asks_mods_first_and_then_only_compares_rectangles()
    {
        using var colliding = new DynamicMethodDefinition(typeof(Projectile).GetMethod("Colliding"));
        var code = colliding.Definition.Body.Instructions;
        Check.Equal(0, colliding.Definition.Body.ExceptionHandlers.Count, "try blocks");

        // A mod's answer is the result.
        var at = code[0];
        Next(i => i.MatchLdarg(0));
        Next(i => i.MatchLdarg(1));
        Next(i => i.MatchLdarg(2));
        Next(i => i.MatchCall(typeof(ProjectileLoader), "Colliding"));
        int answer = -1, result = -1;
        Next(i => i.MatchStloc(out answer));
        Next(i => i.MatchLdloca(answer));
        Next(i => i.MatchCall<bool?>("get_HasValue"));
        var noAnswer = (Instruction)at.Operand;
        Next(i => i.OpCode.Code is Code.Brfalse or Code.Brfalse_S);
        Next(i => i.MatchLdloca(answer));
        Next(i => i.MatchCall<bool?>("GetValueOrDefault"));
        Next(i => i.MatchStloc(out result));
        Next(i => i.MatchLdloc(result));
        Next(i => i.MatchRet());

        at = noAnswer;
        int tests = SkipTests();
        Next(i => i.MatchLdarga(1));
        Next(i => i.MatchLdarg(2));
        Next(i => i.MatchCall<Rectangle>("Intersects"));
        var apart = (Instruction)at.Operand;
        Next(i => i.OpCode.Code is Code.Brfalse or Code.Brfalse_S);
        Next(i => i.MatchLdcI4(1));
        Next(i => i.MatchRet());
        at = apart;
        tests += SkipTests();
        Next(i => i.MatchLdcI4(0));
        Next(i => i.MatchRet());
        Check.True(tests > 50, "tests passed on the way: " + tests);

        // Every test for a type, an AI style or a whip is a "no" for the projectiles we let through.
        int SkipTests()
        {
            for (int passed = 0; ; passed++)
            {
                while (at.OpCode.Code is Code.Br or Code.Br_S)
                    at = (Instruction)at.Operand;
                if (at.MatchLdsfld(typeof(Terraria.ID.ProjectileID.Sets), "IsAWhip"))
                {
                    Next(_ => true);
                    Next(i => i.MatchLdarg(0));
                    Next(i => i.MatchLdfld<Projectile>("type"));
                    Next(i => i.OpCode.Code == Code.Ldelem_U1);
                    Follow(jumps: at.OpCode.Code is Code.Brfalse or Code.Brfalse_S, stays: at.OpCode.Code is Code.Brtrue or Code.Brtrue_S);
                    continue;
                }
                if (!at.MatchLdarg(0))
                    return passed;
                Next(_ => true);
                int[] listed = at.MatchLdfld<Projectile>("type") ? HitRules.SpecialTypes : HitRules.SpecialAiStyles;
                Next(i => i.MatchLdfld<Projectile>("type") || i.MatchLdfld<Projectile>("aiStyle"));
                int number = -1;
                Next(i => i.MatchLdcI4(out number));
                Check.True(listed.Contains(number), $"{number} is on our list");
                Follow(jumps: at.OpCode.Code is Code.Bne_Un or Code.Bne_Un_S, stays: at.OpCode.Code is Code.Beq or Code.Beq_S);
            }
        }

        void Next(Func<Instruction, bool> expected)
        {
            Check.True(expected(at), "unexpected on the way: " + at);
            at = at.Next;
        }

        void Follow(bool jumps, bool stays)
        {
            Check.True(jumps || stays, "not a comparison: " + at);
            at = jumps ? (Instruction)at.Operand : at.Next;
        }
    }

    public static void Hit_filter_allows_only_the_changes_that_were_read()
    {
        var colliding = typeof(Projectile).GetMethod("Colliding");
        var getRect = typeof(NPC).GetMethod("getRect");
        var damage = typeof(Projectile).GetMethod("Damage");

        const string Avatar = "NoxusBoss.Content.NPCs.Bosses.Avatar.SecondPhaseForm.AvatarOfEmptiness";
        Type[] arguments = [typeof(Func<NPC, Rectangle>), typeof(NPC)];
        Known(FakeMod("NoxusBoss", Avatar, "FixHurtbox", typeof(Rectangle), arguments), fake => new Hook(getRect, fake));
        Expect("ForeignDetour: NPC.getRect <- OtherMod", new Hook(getRect, FakeMod("OtherMod", Avatar, "FixHurtbox", typeof(Rectangle), arguments), false));
        Expect("ForeignDetour: NPC.getRect <- NoxusBoss", new Hook(getRect, FakeMod("NoxusBoss", Avatar, "FixSomething", typeof(Rectangle), arguments), false));
        Expect("ForeignIlEdit: NPC.getRect <- NoxusBoss", Edit(getRect, FakeEdit("NoxusBoss", Avatar, "FixHurtbox")));

        const string Whips = "FancyWhips.FancyWhipsSystem";
        arguments = [typeof(Func<Projectile, Rectangle, Rectangle, bool>), typeof(Projectile), typeof(Rectangle), typeof(Rectangle)];
        Known(FakeMod("FancyWhips", Whips, "OnProjectileColliding", typeof(bool), arguments), fake => new Hook(colliding, fake));
        Expect(null, new Hook(colliding, FakeMod("ZenithFocusLab", "AnyClass", "CountColliding", typeof(bool), arguments), false));
        Expect("ForeignDetour: Projectile.Colliding <- NoxusBoss", new Hook(colliding, FakeMod("NoxusBoss", Whips, "OnProjectileColliding", typeof(bool), arguments), false));
        Expect("ForeignIlEdit: Projectile.Colliding <- FancyWhips", Edit(colliding, FakeEdit("FancyWhips", Whips, "OnProjectileColliding")));

        // The question may be skipped, so nobody else may count on it.
        var question = typeof(CombinedHooks).GetMethod("CanHitNPCWithProj");
        Expect("ForeignDetour: CombinedHooks.CanHitNPCWithProj <- OtherMod", new Hook(question, FakeMod("OtherMod", "Any", "Thing",
            typeof(bool?), typeof(Func<Projectile, NPC, bool?>), typeof(Projectile), typeof(NPC)), false));
        Expect("ForeignIlEdit: CombinedHooks.CanHitNPCWithProj <- OtherMod", Edit(question, FakeEdit("OtherMod", "Any", "Thing")));

        const string Changes = "CalamityMod.ILEditing.ILChanges";
        foreach (string name in new[] { "PreventVanillaWhipTagCrits", "VanillaBossResistChanges" })
            Known(FakeEdit("CalamityMod", Changes, name), fake => new ILHook(damage, fake.CreateDelegate<ILContext.Manipulator>()));
        Expect(null, new Hook(damage, FakeMod("OtherMod", "Any", "Thing", typeof(void), typeof(Action<Projectile>), typeof(Projectile)), false));
        Expect("ForeignIlEdit: Projectile.Damage <- CalamityMod", Edit(damage, FakeEdit("CalamityMod", Changes, "SomethingNew")));
        Expect("ForeignIlEdit: Projectile.Damage <- OtherMod", Edit(damage, FakeEdit("OtherMod", Changes, "VanillaBossResistChanges")));

        // The right names with some other code. Only after somebody has read that code it is fine.
        static void Known(MethodInfo fake, Func<MethodInfo, IDisposable> apply)
        {
            using (var filter = new InstalledFilter())
            using (apply(fake))
            {
                filter.Expect($"AutoDisabled (UncheckedModVersion: {fake.Module.Assembly.GetName().Name})");
                Check.True(filter.Log.Contains($"{fake.DeclaringType}.{fake.Name} now {ReviewedMethod.Fingerprint(fake)}"), filter.Log);
            }
            using (var filter = new InstalledFilter(read: [fake]))
            using (apply(fake))
                filter.Expect("Active");
        }

        static void Expect(string problem, IDisposable hook)
        {
            using var filter = new InstalledFilter();
            using (hook)
            {
                if (hook is Hook detour)
                    detour.Apply();
                else
                    ((ILHook)hook).Apply();
                filter.Expect(problem == null ? "Active" : $"AutoDisabled ({problem})");
            }
        }

        static ILHook Edit(MethodInfo target, MethodInfo edit) => new(target, edit.CreateDelegate<ILContext.Manipulator>(), applyByDefault: false);

        static MethodInfo FakeEdit(string mod, string className, string name) => FakeMod(mod, className, name, typeof(void), typeof(ILContext));
    }

    public static void Special_types_and_styles_are_those_the_game_compares_with()
    {
        using var colliding = new DynamicMethodDefinition(typeof(Projectile).GetMethod("Colliding"));
        var types = new SortedSet<int>();
        var aiStyles = new SortedSet<int>();
        int other = 0;
        foreach (var load in colliding.Definition.Body.Instructions)
        {
            bool type = load.MatchLdfld<Projectile>("type");
            if (!type && !load.MatchLdfld<Projectile>("aiStyle"))
                continue;
            if (load.Next.MatchLdcI4(out int number) && load.Next.Next.OpCode.Code is Code.Beq or Code.Beq_S or Code.Bne_Un or Code.Bne_Un_S)
                (type ? types : aiStyles).Add(number);
            else
                other++;
        }
        Check.Equal(string.Join(" ", types), string.Join(" ", HitRules.SpecialTypes), "types");
        Check.Equal(string.Join(" ", aiStyles), string.Join(" ", HitRules.SpecialAiStyles), "AI styles");
        Check.Equal(1, other, "other uses of type or aiStyle: IsAWhip[type]");
    }

    public static void Only_one_npc_type_gets_a_bigger_rectangle()
    {
        using var damage = new DynamicMethodDefinition(typeof(Projectile).GetMethod("Damage"));
        var code = damage.Definition.Body.Instructions;
        var getRects = Enumerable.Range(0, code.Count).Where(i => code[i].MatchCallOrCallvirt<NPC>("getRect")).ToArray();
        Check.Equal(2, getRects.Length, "calls to NPC.getRect");
        int question = code.IndexOf(code.Single(i => i.MatchCallOrCallvirt(typeof(CombinedHooks), "CanHitNPCWithProj")));
        Check.True(question < getRects[0], "the question comes first");
        // if (npc.type == 414) { bigger } else { getRect }
        var number = code[getRects[0] - 5];
        Check.True(number.MatchLdcI4(HitRules.EnlargedNpc) && number.Previous.MatchLdfld<NPC>("type"), "compared with " + HitRules.EnlargedNpc);
        Check.Equal(414, HitRules.EnlargedNpc, "as the specification says");
    }

    internal static int HooksOn(MethodBase method)
    {
        var info = DetourManager.GetDetourInfo(method);
        return info.ILHooks.Count() + info.Detours.Count();
    }

    /// <summary>An IL edit that belongs to a method with this name in an assembly with this name.</summary>
    internal static ILContext.Manipulator FakeEdit(string assembly, string className, string name, ILContext.Manipulator edit)
    {
        var type = DefineType(assembly, className);
        var il = type.DefineMethod(name, MethodAttributes.Public | MethodAttributes.Static, typeof(void), [typeof(ILContext)]).GetILGenerator();
        il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
        il.Emit(System.Reflection.Emit.OpCodes.Call, edit.Method);
        il.Emit(System.Reflection.Emit.OpCodes.Ret);
        return type.CreateType().GetMethod(name).CreateDelegate<ILContext.Manipulator>();
    }

    static TypeBuilder DefineType(string assembly, string className) => AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(assembly), AssemblyBuilderAccess.Run)
        .DefineDynamicModule(assembly).DefineType(className, TypeAttributes.Public);

    /// <summary>A static method in an assembly with the given name. It does nothing; nobody calls it.</summary>
    static MethodInfo FakeMod(string assembly, string className, string name, Type returns, params Type[] arguments)
    {
        var type = DefineType(assembly, className);
        var il = type.DefineMethod(name, MethodAttributes.Public | MethodAttributes.Static, returns, arguments).GetILGenerator();
        if (returns == typeof(void))
        {
            il.Emit(System.Reflection.Emit.OpCodes.Ret);
        }
        else
        {
            il.Emit(System.Reflection.Emit.OpCodes.Ldnull);
            il.Emit(System.Reflection.Emit.OpCodes.Throw);
        }
        return type.CreateType().GetMethod(name);
    }
}
