using System;
using System.Collections.Generic;

namespace ZenithFocus.Shared
{
	public struct DetailProbe
	{
		public long Calls;
		/// <summary>Stopwatch ticks between entering and leaving the hook, nested calls of the same function counted once.</summary>
		public long Ticks;
	}

	/// <summary>Per call cost of the detail hooks, in nanoseconds.</summary>
	public struct DetailCost
	{
		/// <summary>Total added to the caller when the call is measured.</summary>
		public double Full;
		/// <summary>The part of <see cref="Full"/> that lands between the two timestamps.</summary>
		public double Inside;
		/// <summary>Total added to the caller when the update is not sampled.</summary>
		public double Pass;
		/// <summary>Total added by a hook that only counts.</summary>
		public double Count;
	}

	/// <summary>One entity kind: the loader function and the parts it calls. The rest of it is the giant vanilla function.</summary>
	public sealed class DetailGroup
	{
		public DetailProbe Outer;
		public DetailProbe PreAI;
		public DetailProbe AI;
		public DetailProbe PostAI;
		/// <summary>Times PreAI returned true, which is how often the giant function ran.</summary>
		public long PreAITrue;
		/// <summary>Calls worked out from entity state at the start of each sampled update.</summary>
		public long ExpectedCalls;
	}

	public sealed class DetailResult
	{
		public int SampleEvery;
		public int SampledUpdates;
		public DetailCost Cost;
		public DetailGroup Projectiles = new();
		public DetailGroup Npcs = new();
		public DetailProbe ProjectileDamage;
		public long CanHitCalls;

		/// <summary>Only the first draw after each sampled update is measured.</summary>
		public int SampledDraws;
		public DetailProbe NpcDraw;
		public DetailProbe ProjectileDraw;
		/// <summary>Every entity type that showed up, in no particular order; null when not collected.</summary>
		public List<TypeRow> Types;

		public static double RawMs(DetailProbe probe, double frequency) => probe.Ticks * 1000.0 / frequency;

		/// <summary>Removes the cost of the probe itself and of the measured hooks running inside it.</summary>
		public static double CorrectedMs(DetailProbe probe, long innerMeasured, long innerCounted, DetailCost cost, double frequency)
		{
			double overheadNs = probe.Calls * cost.Inside + innerMeasured * cost.Full + innerCounted * cost.Count;
			return Math.Max(0, RawMs(probe, frequency) - overheadNs / 1e6);
		}

		public static double PartsMs(DetailGroup g, DetailCost cost, double frequency) =>
			CorrectedMs(g.PreAI, 0, 0, cost, frequency) + CorrectedMs(g.AI, 0, 0, cost, frequency) + CorrectedMs(g.PostAI, 0, 0, cost, frequency);

		public static double OuterMs(DetailGroup g, DetailCost cost, double frequency) =>
			CorrectedMs(g.Outer, g.PreAI.Calls + g.AI.Calls + g.PostAI.Calls, 0, cost, frequency);

		public static double GiantMs(DetailGroup g, DetailCost cost, double frequency) =>
			Math.Max(0, OuterMs(g, cost, frequency) - PartsMs(g, cost, frequency));

		public static double GiantRawMs(DetailGroup g, double frequency) =>
			Math.Max(0, RawMs(g.Outer, frequency) - RawMs(g.PreAI, frequency) - RawMs(g.AI, frequency) - RawMs(g.PostAI, frequency));
	}
}
