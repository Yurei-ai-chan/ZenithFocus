using System;
using System.Diagnostics;

namespace ZenithFocus.Shared
{
	/// <summary>Measures what the measuring itself costs. Best of several rounds, since interruptions only ever make a round slower.</summary>
	public static class ClockCalibration
	{
		private const int Rounds = 7;
		private const int Calls = 20000;

		public static double TimestampNs()
		{
			long best = long.MaxValue;
			long sink = 0;
			for (int round = 0; round < Rounds; round++) {
				long start = Stopwatch.GetTimestamp();
				for (int i = 0; i < Calls; i++)
					sink ^= Stopwatch.GetTimestamp();
				best = Math.Min(best, Stopwatch.GetTimestamp() - start);
			}
			GC.KeepAlive(sink);
			return ToNs(best, Calls);
		}

		/// <summary>One enter and exit including both clock reads. Uses its own timer, so any thread may call it.</summary>
		public static double PhasePairNs()
		{
			var timer = new PhaseTimer(2, 1);
			long best = long.MaxValue;
			for (int round = 0; round < Rounds; round++) {
				long start = Stopwatch.GetTimestamp();
				timer.BeginFrame(start, 0);
				for (int i = 0; i < Calls; i++) {
					int mark = timer.Enter(1, Stopwatch.GetTimestamp());
					timer.Exit(mark, Stopwatch.GetTimestamp());
				}
				best = Math.Min(best, Stopwatch.GetTimestamp() - start);
			}
			return ToNs(best, Calls);
		}

		public static double ToNs(long ticks, long calls) => ticks * 1e9 / Stopwatch.Frequency / calls;
	}
}
