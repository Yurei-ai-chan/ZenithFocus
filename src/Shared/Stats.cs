using System;

namespace ZenithFocus.Shared
{
	/// <summary>All methods expect the first <c>count</c> values sorted ascending and return 0 for an empty set.</summary>
	public static class Stats
	{
		public static double Median(double[] sorted, int count)
		{
			if (count <= 0)
				return 0;
			int mid = count / 2;
			return (count & 1) == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) * 0.5;
		}

		/// <summary>Nearest rank: the smallest value that at least <paramref name="percent"/> % of the set does not exceed.</summary>
		public static double Percentile(double[] sorted, int count, double percent)
		{
			if (count <= 0)
				return 0;
			int rank = CeilCount(count * percent / 100.0);
			return sorted[Math.Clamp(rank, 1, count) - 1];
		}

		/// <summary>Mean of the largest <paramref name="fraction"/> of the set, at least one value.</summary>
		public static double WorstMean(double[] sorted, int count, double fraction)
		{
			if (count <= 0)
				return 0;
			int take = Math.Clamp(CeilCount(count * fraction), 1, count);
			double sum = 0;
			for (int i = count - take; i < count; i++)
				sum += sorted[i];
			return sum / take;
		}

		// 700 * 0.01 is slightly above 7 in binary; without the slack that would round up to 8.
		private static int CeilCount(double value) => (int)Math.Ceiling(value - 1e-9);
	}
}
