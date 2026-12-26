using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace ZenithFocus.Adapters.V144;

/// <summary>
/// Says whether the game is busy with a fight. Meanwhile <see cref="LaterGrowth"/> puts plant growth off and
/// FewerChecks lets a few mods look things up less often.
/// </summary>
/// <remarks>NOT the same as without it, and meant to be so. The user agreed to that on 2026-12-26.</remarks>
// NoJIT: see NullProbe.
[NoJIT]
internal static class FightFirst
{
    /// <summary>Also the switch of all patches that listen to it.</summary>
    public const string Id = "fight-first";

    public enum Cause { None, Boss, Crowd }

    /// <summary>How often a check runs meanwhile. The game's "once per second" checks still find their update, because 60 is a multiple.</summary>
    public const uint CheckEvery = 6;

    const int CrowdStarts = 100, CrowdEnds = 80;
    const uint CountEvery = 30;

    static bool _crowd, _counted;
    static uint _countedAt, _since;

    public static Cause Now { get; private set; }

    /// <summary>Updates in which growth was put off, and checks left out.</summary>
    public static long Skipped { get; private set; }

    public static void CountSkip() => Skipped++;

    /// <summary>
    /// Once per update, before the players move. The game sets its boss flag later, after the enemies, so this sees the one
    /// of the update before.
    /// </summary>
    /// <param name="countsCrowds">Many enemies count as well.</param>
    public static void Update(bool countsCrowds)
    {
        var before = Now;
        if (Main.netMode != NetmodeID.SinglePlayer || Main.gameMenu)
        {
            Forget();
            return;
        }
        if (!countsCrowds)
            _crowd = _counted = false;
        else if (!_counted || Main.GameUpdateCount - _countedAt >= CountEvery)
        {
            (_counted, _countedAt) = (true, Main.GameUpdateCount);
            _crowd = CountHostile() >= (_crowd ? CrowdEnds : CrowdStarts);
        }
        Now = Main.CurrentFrameFlags.AnyActiveBossNPC ? Cause.Boss : _crowd ? Cause.Crowd : Cause.None;
        if (before == Cause.None)
            _since = Main.GameUpdateCount;
    }

    /// <summary>For another world.</summary>
    public static void Forget()
    {
        Now = Cause.None;
        _crowd = _counted = false;
    }

    /// <summary>
    /// Whether a check of a player can wait. The first update of a fight never leaves one out. This follows the game's own
    /// counter, which only goes up after all players have moved.
    /// </summary>
    /// <param name="turn">Which one of the six updates it is for. Different checks take different ones.</param>
    public static bool MayWait(uint turn) =>
        Now != Cause.None && Main.GameUpdateCount != _since && Main.GameUpdateCount % CheckEvery != turn;

    // Neither friends nor critters nor target dummies.
    static int CountHostile()
    {
        int count = 0;
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            var npc = Main.npc[i];
            if (npc.active && !npc.friendly && !npc.immortal && npc.lifeMax > 5)
                count++;
        }
        return count;
    }
}
