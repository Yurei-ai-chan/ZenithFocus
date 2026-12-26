using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace BurnMod;

/// <summary>Plays the mod: each method burns the time it is given and notes how long it really took.</summary>
public static class Content
{
    public static readonly Dictionary<string, long> Spent = new();

    public static long PreUpdate(long ticks)
    {
        long start = Stopwatch.GetTimestamp(), end = start + ticks, x = 1;
        do { for (int i = 0; i < 4000; i++) x = x * 31 + i; } while (Stopwatch.GetTimestamp() < end);
        Note("BurnMod.Content::PreUpdate", start);
        return x;
    }

    /// <summary>Called by an instruction that an IL edit adds to the game's method.</summary>
    public static void Edited(long ticks)
    {
        long start = Stopwatch.GetTimestamp(), end = start + ticks / 2, x = 1;
        do { for (int i = 0; i < 4000; i++) x = x * 31 + i; } while (Stopwatch.GetTimestamp() < end);
        Note("BurnMod.Content::Edited", start);
        Sink = x;
    }

    public static long Sink;

    /// <summary>Far shorter than the sampling interval and without a loop.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static double Tiny(double x)
    {
        x = Math.Sqrt(x + 1.1) * 1.3; x = Math.Sqrt(x + 1.2) * 1.4; x = Math.Sqrt(x + 1.3) * 1.5;
        x = Math.Sqrt(x + 1.4) * 1.6; x = Math.Sqrt(x + 1.5) * 1.7; x = Math.Sqrt(x + 1.6) * 1.8;
        x = Math.Sqrt(x + 1.7) * 1.9; x = Math.Sqrt(x + 1.8) * 2.0; x = Math.Sqrt(x + 1.9) * 2.1;
        return x;
    }

    public static void Note(string name, long start)
    {
        Spent.TryGetValue(name, out long sum);
        Spent[name] = sum + Stopwatch.GetTimestamp() - start;
    }
}

public static class Hooks
{
    public static void First(Action<long> orig, long ticks) { Burn(ticks); orig(ticks); }

    public static void Second(Action<long> orig, long ticks)
    {
        long start = Stopwatch.GetTimestamp(), end = start + ticks / 2, x = 1;
        do { for (int i = 0; i < 4000; i++) x = x * 31 + i; } while (Stopwatch.GetTimestamp() < end);
        Content.Note("BurnMod.Hooks::Second", start);
        Content.Sink = x;
        orig(ticks);
    }

    public static void Npc(Action<long> orig, long ticks)
    {
        long start = Stopwatch.GetTimestamp(), end = start + ticks, x = 1;
        do { for (int i = 0; i < 4000; i++) x = x * 31 + i; } while (Stopwatch.GetTimestamp() < end);
        Content.Note("BurnMod.Hooks::Npc", start);
        Content.Sink = x;
        orig(ticks);
    }

    static void Burn(long ticks)
    {
        long start = Stopwatch.GetTimestamp(), end = start + ticks, x = 1;
        do { for (int i = 0; i < 4000; i++) x = x * 31 + i; } while (Stopwatch.GetTimestamp() < end);
        Content.Note("BurnMod.Hooks::Burn", start);
        Content.Sink = x;
    }
}
