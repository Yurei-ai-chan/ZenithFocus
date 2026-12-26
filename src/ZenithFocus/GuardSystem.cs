using ZenithFocus.Adapters.Calamity;
using ZenithFocus.Adapters.V144;
using ZenithFocus.Config;
using ZenithFocus.Guard;
using ZenithFocus.Sections;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace ZenithFocus;

/// <summary>Tells the guard what the game is doing, and gives the patches without hooks their turn.</summary>
internal sealed class GuardSystem : ModSystem
{
    PatchManager Guard => ((ZenithFocusMod)Mod).Guard;

    // The last per-mod step of loading; every mod's PostSetupContent has run by now. This is the loading thread, so the
    // patches only start with the first PostUpdateInput on the title screen, or in a world if the game goes straight to one.
    public override void PostSetupRecipes()
    {
        HitFilter.BuildRules();
        ShadowScan.FindEntry();
        Guard.FinishLoading();
    }

    // Events alone are not enough: tModLoader's own handler runs before ours and throws for hooks whose owner it
    // cannot tell. Such a hook stays applied, but we never hear of it.
    // This is the thread that loads the world. It only looks and changes flags.
    public override void OnWorldLoad()
    {
        Guard.RecheckHooks();
        ForgetFight();
    }

    /// <summary>What was put off belongs to the world that is gone now.</summary>
    static void ForgetFight()
    {
        FightFirst.Forget();
        LaterGrowth.Forget();
    }

    // Before mods are unloaded, tModLoader clears the world. Right after that it takes out the hooks of every mod, on its
    // loading thread, while the main thread draws the menu. That runs one of the methods we hook, so ours go first.
    public override void ClearWorld()
    {
        ForgetFight();
        if (HookMoment.ModsAreLoading)
            HookMoment.OnMainThread(Guard.Dispose);
    }

    // Not while the game is paused. The players come next, and later the enemies and the world.
    public override void PreUpdateEntities() => FightFirst.Update(ModContent.GetInstance<ZenithFocusConfig>().FightFirstCrowdsEnabled);

    public override void PostUpdateEverything() => SectionSpread.Update();

    // Runs on the main menu, in a world and while the game is paused. It comes before anything moves, so none of the hooked
    // methods is running, and the first multiplayer update sees the right state. In single player the game skips it, and
    // everything after it, while another window is in front.
    public override void PostUpdateInput()
    {
        Guard.SetMultiplayer(Main.netMode != NetmodeID.SinglePlayer);
        Guard.UpdateHooks();
    }
}
