using System;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace ZenithFocus;

/// <summary>
/// When hooks can go in and out safely: MonoMod can crash the process when another thread calls the same method at that
/// moment. Also part of ZenithFocusLab, which moves hooks of its own.
/// </summary>
internal static class HookMoment
{
    static readonly FieldInfo Loading = typeof(ModLoader).GetField("isLoading", BindingFlags.Static | BindingFlags.NonPublic);

    /// <summary>
    /// This is the main thread, and no other thread loads, makes or saves a world, runs mods' loading code or handles
    /// network messages.
    /// </summary>
    public static bool IsSafe
    {
        get
        {
            if (!Program.IsMainThread)
                return false;
            // The game leaves the title screen for all of these, and only comes back when they are done.
            if (Main.gameMenu)
                return Main.menuMode == MenuID.Title;
            // Hardmode changes tiles on another thread in the middle of the game. Saving in the background does not get to
            // any method we hook.
            if (WorldGen.gen || WorldGen.generatingWorld || WorldGen.IsGeneratingHardMode)
                return false;
            // A server can ask for this. Messages about projectiles then run Projectile.Damage over there.
            return Main.netMode != NetmodeID.MultiplayerClient || !Netplay.Connection.ServerWantsToRunCheckBytesInClientLoopThread;
        }
    }

    /// <summary>tModLoader is loading or unloading mods, on a thread of its own.</summary>
    public static bool ModsAreLoading => Loading?.GetValue(null) is true;

    /// <summary>
    /// Runs this between two updates and waits until it is done. Only for the loading thread, because the main thread
    /// never waits for that one.
    /// </summary>
    public static void OnMainThread(Action action)
    {
        if (Program.IsMainThread)
        {
            action();
            return;
        }
        // An exception would end the game over there, and this thread would wait forever.
        var failure = Main.RunOnMainThread(() =>
        {
            try
            {
                action();
                return null;
            }
            catch (Exception e)
            {
                return ExceptionDispatchInfo.Capture(e);
            }
        }).GetAwaiter().GetResult();
        failure?.Throw();
    }
}
