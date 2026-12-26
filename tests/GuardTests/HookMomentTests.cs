using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using MonoMod.RuntimeDetour;
using ZenithFocus;
using ZenithFocus.Adapters.V144;
using ZenithFocus.Guard;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace GuardTests;

/// <summary>What the real game says about when hooks may move, and what hit-filter does with calls from other threads.</summary>
static class HookMomentTests
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Hooks_move_on_the_title_screen_and_in_a_world_that_is_finished()
    {
        var before = (Main.gameMenu, Main.menuMode, Main.netMode);
        try
        {
            (Main.gameMenu, Main.menuMode, Main.netMode) = (true, MenuID.Title, NetmodeID.SinglePlayer);
            Check.True(HookMoment.IsSafe, "title screen");
            Check.True(!Elsewhere(() => HookMoment.IsSafe), "never on another thread");
            // Loading and saving a world, making one or loading mods, joining a server.
            foreach (int menu in new[] { 10, 888, 14 })
            {
                Main.menuMode = menu;
                Check.True(!HookMoment.IsSafe, "menu " + menu);
            }

            Main.gameMenu = false;
            Check.True(HookMoment.IsSafe, "in a world, whatever the menu was");
            Busy("making a world", busy => WorldGen.gen = busy);
            Busy("making a world, last part", busy => WorldGen.generatingWorld = busy);
            Busy("hardmode", busy => WorldGen.IsGeneratingHardMode = busy);

            Main.netMode = NetmodeID.MultiplayerClient;
            Check.True(HookMoment.IsSafe, "messages are handled on the main thread");
            Busy("messages are handled on another thread", busy => Netplay.Connection.ServerSpecialFlags[2] = busy);
        }
        finally
        {
            (Main.gameMenu, Main.menuMode, Main.netMode) = before;
        }

        static void Busy(string what, Action<bool> set)
        {
            set(true);
            Check.True(!HookMoment.IsSafe, what);
            set(false);
            Check.True(HookMoment.IsSafe, what + " is over");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Loading_mods_is_noticed()
    {
        var loading = typeof(ModLoader).GetField("isLoading", BindingFlags.Static | BindingFlags.NonPublic);
        Check.Equal(typeof(bool), loading?.FieldType, "tModLoader still has the field");
        Check.True(!HookMoment.ModsAreLoading, "not loading");
        loading.SetValue(null, true);
        Check.True(HookMoment.ModsAreLoading, "loading");
        loading.SetValue(null, false);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void The_loading_thread_gets_its_work_done_on_the_main_thread()
    {
        var consume = typeof(Main).GetMethod("ConsumeAllMainThreadActions", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).CreateDelegate<Action>();
        Thread ranOn = null;
        Exception caught = null;
        bool waited = false;
        var loader = new Thread(() =>
        {
            HookMoment.OnMainThread(() => ranOn = Thread.CurrentThread);
            waited = ranOn != null;
            try
            {
                HookMoment.OnMainThread(() => throw new FormatException());
            }
            catch (FormatException e)
            {
                caught = e;
            }
        });
        loader.Start();
        // What the end of every update does.
        while (!loader.Join(1))
            consume();
        Check.True(waited && ranOn == Thread.CurrentThread, "done here, and waited for");
        Check.True(caught != null, "the exception arrives over there");

        ranOn = null;
        HookMoment.OnMainThread(() => ranOn = Thread.CurrentThread);
        Check.True(ranOn == Thread.CurrentThread, "at once when it is already the main thread");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Damage_on_another_thread_keeps_the_hooks_of_hit_filter()
    {
        using var filter = new InstalledFilter();
        var shot = (Projectile)RuntimeHelpers.GetUninitializedObject(typeof(Projectile));
        int calls = 0;
        HitFilter.Damage(_ => calls++, shot);
        Check.Equal((1, false), (calls, HooksStay(filter)), "main thread");
        Elsewhere(() =>
        {
            HitFilter.Damage(_ => calls++, shot);
            return true;
        });
        Check.Equal((2, true), (calls, HooksStay(filter)), "another thread");
        ExpectSwitchedByFlagOnly(filter);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void A_collision_test_on_another_thread_does_the_same_in_verify_mode()
    {
        using var filter = new InstalledFilter();
        var shot = (Projectile)RuntimeHelpers.GetUninitializedObject(typeof(Projectile));
        Check.True(HitFilter.Colliding((_, _, _) => true, shot, default, default), "main thread");
        Check.Equal(false, HooksStay(filter), "main thread");
        Check.True(Elsewhere(() => HitFilter.Colliding((_, _, _) => true, shot, default, default)), "another thread");
        ExpectSwitchedByFlagOnly(filter);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void An_ai_on_another_thread_keeps_the_hooks_of_the_null_probe()
    {
        // The AIs themselves need a world.
        int calls = 0;
        using var npcs = new Hook(typeof(NPC).GetMethod("VanillaAI_Inner", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public), (Action<NPC> _, NPC _) => { calls++; });
        using var projectiles = new Hook(typeof(Projectile).GetMethod("VanillaAI"), (Action<Projectile> _, Projectile _) => { calls++; });
        foreach (string name in new[] { "NpcAi", "ProjectileAi" })
        {
            using var guard = new PatchManager(_ => { }, _ => { });
            guard.Register(NullProbe.Create(guard));
            var dispatcher = typeof(NullProbe).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic);
            var argument = RuntimeHelpers.GetUninitializedObject(dispatcher.GetParameters()[0].ParameterType);
            calls = 0;
            dispatcher.Invoke(null, [argument]);
            Check.Equal((1, false), (calls, guard.GetStatus(NullProbe.Id).Value.HooksStay), name + " on the main thread");
            Elsewhere(() => dispatcher.Invoke(null, [argument]) == null);
            Check.Equal((2, true), (calls, guard.GetStatus(NullProbe.Id).Value.HooksStay), name + " on another thread");
            NullProbe.Clear();
        }
    }

    static bool HooksStay(InstalledFilter filter) => filter.Guard.GetStatus(HitFilter.Id).Value.HooksStay;

    static void ExpectSwitchedByFlagOnly(InstalledFilter filter)
    {
        Check.Equal(true, HooksStay(filter), "hooks stay");
        filter.Guard.SetEnabled(HitFilter.Id, false);
        filter.Guard.UpdateHooks();
        filter.Expect("Standby (TurnedOff)");
        foreach (var hooked in filter.Patch.Needed)
            Check.True(DetourManager.GetDetourInfo(hooked.TargetMethod).IsDetoured, "still hooked: " + hooked.Target);
        Check.Equal(false, filter.Guard.SetVerifying(HitFilter.Id, true), "no verify mode");
    }

    static bool Elsewhere(Func<bool> action)
    {
        bool result = false;
        var thread = new Thread(() => result = action());
        thread.Start();
        thread.Join();
        return result;
    }
}
