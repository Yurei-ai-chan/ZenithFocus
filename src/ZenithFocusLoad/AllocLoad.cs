using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;

namespace ZenithFocusLoad;

/// <summary>Garbage of the kind mod AI makes: direction arrays for bursts, target lists, lambdas, debug or tooltip strings.</summary>
internal static class AllocLoad
{
	// One unit in 16 stays alive for a while, like trail caches, so gen 1 gets work too.
	private static readonly object[] retained = new object[1024];
	private static int unit;

	public static void Run(int kilobytes)
	{
		if (kilobytes <= 0)
			return;
		long end = GC.GetAllocatedBytesForCurrentThread() + kilobytes * 1024L;
		while (GC.GetAllocatedBytesForCurrentThread() < end)
			OneUnit();
	}

	private static void OneUnit()
	{
		int n = unit++;
		NPC center = Main.npc[n % Main.maxNPCs];

		var burst = new Vector2[16];
		Vector2 step = (n * 0.1f).ToRotationVector2();
		for (int i = 0; i < burst.Length; i++)
			burst[i] = center.position + step * i;

		var near = new List<NPC>();
		for (int i = 0; i < 12; i++)
			near.Add(Main.npc[(n + i) % Main.maxNPCs]);
		int minLife = center.life / 2;
		NPC[] picked = near.FindAll(npc => npc.active && npc.life > minLife).ToArray();

		string label = $"{center.type}:{picked.Length}/{near.Count}";
		if (n % 16 == 0)
			retained[n / 16 % retained.Length] = (burst, label);
	}

	public static void Clear()
	{
		Array.Clear(retained);
		unit = 0;
	}
}
