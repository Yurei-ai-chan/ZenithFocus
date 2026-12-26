using System;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using ZenithFocus.Guard;
using Terraria;
using Terraria.ModLoader;

namespace ZenithFocus.Adapters.Calamity;

/// <summary>
/// In every update, Infernum looks at 32,000 tiles around the player for Lumenyl crystals, which are only found in the Abyss.
/// This searches the same tiles many at a time first. Only when there is a crystal does Infernum's own search run, unchanged.
/// </summary>
/// <remarks>A search that finds nothing does nothing. So it may be left out, and nothing else has to be copied.</remarks>
// NoJIT: see NullProbe.
[NoJIT]
internal static class LumenylScan
{
    public const string Id = "lumenyl-scan";

    const string ModName = "InfernumMode";

    const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;

    sealed class State
    {
        public volatile bool Active;
        public Func<int> CrystalType;
        public long Skipped, Searched;
    }

    // InfernumMode 2.0.1.35
    const string SearchIl = "83DE5BE3B227A58F6A3A2854046F3472";

    // tModLoader 1.4.4.9, build 2026.10.3.1
    const string InWorldIl = "0E643C764CEA8C5DD2F7537028FD8ED9";
    const string GetTileIl = "007F7276095773E63B17A7E8DBC7B265";
    const string GetTypeIl = "A7C9FFEA4731C69BD8D50B69766B861A";

    static State _state;
    static PatchManager _guard;
    static Patch _patch;

    /// <summary>Searches left out, and searches done.</summary>
    public static long Skipped => _state?.Skipped ?? 0;

    public static long Searched => _state?.Searched ?? 0;

    /// <summary>Returns null when the mod is not loaded. Not before Mod.Load, see <see cref="IdleOutline"/>.</summary>
    /// <param name="codeOf">The code of a loaded mod, or null.</param>
    public static Patch Create(PatchManager guard, Func<string, Assembly> codeOf)
    {
        if (codeOf(ModName) is not { } code)
            return null;

        var system = code.GetType("InfernumMode.Core.GlobalInstances.Systems.TileLightingSystem");
        var crystals = codeOf("CalamityMod")?.GetType("CalamityMod.Tiles.Abyss.LumenylCrystals");
        bool found = system?.IsSubclassOf(typeof(ModSystem)) == true && crystals?.IsSubclassOf(typeof(ModTile)) == true;
        _guard = guard;
        _state = new State
        {
            CrystalType = found ? typeof(ModContent).GetMethod(nameof(ModContent.TileType), []).MakeGenericMethod(crystals).CreateDelegate<Func<int>>() : null,
        };
        // A class without this method makes the guard say that it is missing.
        var owner = found ? system : typeof(ModTile);
        var state = _state;
        var search = new MethodSpec(owner, "UpdateUI", false, typeof(void), typeof(GameTime));
        _patch = new Patch(Id, [], active => state.Active = active)
        {
            Wraps = [new Wrap(search, typeof(LumenylScan).GetMethod(nameof(UpdateUI), Static).MakeGenericMethod(owner), SearchIl)],
            Dependencies =
            [
                // Leaving out the search would leave out what other mods added to it too.
                new Dependency(search, SearchIl) { AllowedHooks = [ReviewedMethod.OwnTool("ZenithFocusLab", "CountLumenyl")] },
                new Dependency(new MethodSpec(typeof(WorldGen), nameof(WorldGen.InWorld), true, typeof(bool), typeof(int), typeof(int), typeof(int)), InWorldIl),
                new Dependency(new MethodSpec(typeof(Tilemap), "get_Item", false, typeof(Tile), typeof(int), typeof(int)), GetTileIl),
                new Dependency(new MethodSpec(typeof(Tile), "get_TileType", false, typeof(ushort).MakeByRefType()), GetTypeIl),
            ],
        };
        return _patch;
    }

    public static void Clear()
    {
        _state = null;
        _guard = null;
        _patch = null;
    }

    // ---- The hook ----

    static void UpdateUI<T>(Action<T, GameTime> original, T system, GameTime time)
    {
        if (!Program.IsMainThread)
            _guard.KeepHooks(_patch);
        var state = _state;
        if (state.Active && Program.IsMainThread && !Main.gameMenu && FindsNothing(state))
        {
            state.Skipped++;
            return;
        }
        state.Searched++;
        original(system, time);
    }

    static bool FindsNothing(State state)
    {
        try
        {
            var types = MemoryMarshal.Cast<TileTypeData, ushort>(Main.tile.GetData<TileTypeData>());
            int height = Main.tile.Height;
            // Otherwise the search may leave the map, and fail.
            if (Main.maxTilesX > Main.tile.Width || Main.maxTilesY > height || types.Length < Main.tile.Width * height)
                return false;
            var center = Main.LocalPlayer.Center;
            // The same steps as in the search, so that they are rounded in the same way. Between them it only grows.
            int left = Math.Max((int)(center.X / 16f + -160), 1), right = Math.Min((int)(center.X / 16f + 159), Main.maxTilesX - 2);
            int top = Math.Max((int)(center.Y / 16f + -50), 1), bottom = Math.Min((int)(center.Y / 16f + 49), Main.maxTilesY - 2);
            if (bottom < top)
                return true;
            ushort crystal = checked((ushort)state.CrystalType());
            for (int x = left; x <= right; x++)
            {
                // The tiles of a column are next to each other.
                if (types.Slice(x * height + top, bottom - top + 1).Contains(crystal))
                    return false;
            }
            return true;
        }
        catch (Exception e)
        {
            // Nothing has happened yet, so the search can still run.
            _guard.ReportException(_patch, e);
            return false;
        }
    }
}
