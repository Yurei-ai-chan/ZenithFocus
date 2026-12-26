using System;
using System.Reflection;
using ZenithFocus.Guard;
using Terraria;
using Terraria.ModLoader;

namespace ZenithFocus.Adapters.V144;

/// <summary>
/// The game and Calamity pick random tiles in every update and let something grow or spread there. During a fight
/// (<see cref="FightFirst"/>) this puts the picks off and makes up for them afterwards, with at most twice the usual number.
/// </summary>
/// <remarks>
/// Both places ask once how fast the world is, and use the answer only for the number of picks. An answer of 0 would also end
/// the rest of the method, which lets stars fall and counts the time until a town NPC may move in. So the answer is a number
/// that is not 0, but becomes 0 when it is multiplied as a float.
/// <para>In every 20th update the game's own picks also look for a home for a town NPC. That update always has its usual
/// picks: with none, nobody would move in, and with twice as many it would go faster.</para>
/// <para>The last of Calamity's three loops ends all by itself when it picks a certain place near the edge of the world.
/// So there it can be a few picks less than were put off.</para>
/// </remarks>
[NoJIT]
internal static class LaterGrowth
{
    public const string CalamityId = FightFirst.Id + "-calamity";

    /// <summary>One hour at the usual speed.</summary>
    public const double MostDebt = 60 * 60 * 60;

    /// <summary>Too small for a float.</summary>
    const double NoPicks = 1e-60;

    // tModLoader 1.4.4.9, build 2026.10.3.1
    const string UpdateWorldIl = "454AC4138E5D062A1FDDAB4EA1A7558E";

    // CalamityMod 2.1.1
    const string HandleTileGrowthIl = "A5468F5C8A9569BDD3ECECA0DA8180FD";

    // Read: neither has to do with how many tiles are picked.
    static readonly ReviewedMethod[] KnownEdits =
    [
        ReviewedMethod.EditOnly("InnoVault", "InnoVault.Scenarios.TileEntityFreezeTakeover", "Manipulate", "925A12532B26893DC7D563A8E35A8013"),
        new("NoxusBoss", "NoxusBoss.Core.World.GameScenes.RiftEclipse.RiftEclipseManagementSystem", "DisableWorldEvilSpreading", "96C5F887139625D2A6D00E714255FD0C"),
    ];

    static readonly MethodSpec Rate = new(typeof(WorldGen), nameof(WorldGen.GetWorldUpdateRate), true, typeof(double));

    sealed class Place
    {
        public volatile bool Active;

        /// <summary>How fast the world is. Asked every time, so that hooks of other mods on it count.</summary>
        public Func<double> Ask;

        /// <summary>In updates at the usual speed.</summary>
        public double Debt;

        public long PutOff;

        public Patch Patch;

        public void Switch(bool active)
        {
            Active = active;
            if (!active)
                Debt = 0;
        }
    }

    static Place _world, _calamity;
    static PatchManager _guard;

    public static long PutOff => (_world?.PutOff ?? 0) + (_calamity?.PutOff ?? 0);

    /// <summary>What is still to be made up for, in updates at the usual speed: the game's and Calamity's.</summary>
    public static (double World, double Calamity) Debts => (_world?.Debt ?? 0, _calamity?.Debt ?? 0);

    public static Patch Create(PatchManager guard)
    {
        _guard = guard;
        return Create(_world = new Place(), FightFirst.Id, new MethodSpec(typeof(WorldGen), "UpdateWorld_Inner", true, typeof(void)), RateOfWorld, UpdateWorldIl);
    }

    /// <summary>Returns null when the mod is not loaded. Not before Mod.Load, see IdleOutline.</summary>
    /// <param name="codeOf">The code of a loaded mod, or null.</param>
    public static Patch CreateCalamity(PatchManager guard, Func<string, Assembly> codeOf)
    {
        if (codeOf("CalamityMod") is not { } code)
            return null;
        _guard = guard;
        // A class without this method makes the guard say that it is missing.
        var owner = code.GetType("CalamityMod.Systems.WorldMiscUpdateSystem") ?? typeof(LaterGrowth);
        return Create(_calamity = new Place(), CalamityId, new MethodSpec(owner, "HandleTileGrowth", true, typeof(void)), RateOfCalamity, HandleTileGrowthIl);
    }

    static Patch Create(Place place, string id, MethodSpec target, Func<double> dispatcher, string fingerprint)
    {
        place.Ask = Rate.Find()?.CreateDelegate<Func<double>>();
        return place.Patch = new Patch(id, [new CallRedirect(target, Rate, dispatcher.Method, fingerprint) { AsksCallee = true, AllowedEdits = KnownEdits }], place.Switch)
        {
            Switch = FightFirst.Id,
        };
    }

    /// <summary>For another world.</summary>
    public static void Forget()
    {
        if (_world != null)
            _world.Debt = 0;
        if (_calamity != null)
            _calamity.Debt = 0;
    }

    public static void Clear()
    {
        _world = _calamity = null;
        _guard = null;
    }

    // ---- The hooks ----

    // The game counts right after it has asked, and starts over during an invasion or an eclipse.
    static double RateOfWorld() => RateOf(_world, WorldGen.spawnDelay >= 19 && Main.invasionType <= 0 && !Main.eclipse);

    static double RateOfCalamity() => RateOf(_calamity, false);

    static double RateOf(Place place, bool asUsual)
    {
        if (!Program.IsMainThread)
            _guard.KeepHooks(place.Patch);
        double rate = place.Ask();
        if (!place.Active || asUsual || !(rate > 0))
            return rate;
        if (FightFirst.Now != FightFirst.Cause.None)
        {
            place.Debt = Math.Min(place.Debt + rate, MostDebt);
            place.PutOff++;
            FightFirst.CountSkip();
            return NoPicks;
        }
        double more = Math.Min(rate, place.Debt);
        place.Debt -= more;
        return rate + more;
    }
}
