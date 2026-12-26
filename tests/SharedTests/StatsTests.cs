using ZenithFocus.Shared;
using static SharedTests.Check;

namespace SharedTests
{
	internal static class StatsTests
	{
		public static void Run()
		{
			Check.Run("stats: median", () => {
				Near(2, Stats.Median(new double[] { 1, 2, 9 }, 3), "odd");
				Near(3.5, Stats.Median(new double[] { 1, 3, 4, 9 }, 4), "even");
				Near(1.5, Stats.Median(new double[] { 1, 2, 99, 99 }, 2), "only the first values count");
				Near(0, Stats.Median(new double[0], 0), "empty");
			});
			Check.Run("stats: percentile", () => {
				double[] hundred = OneTo(100);
				Near(99, Stats.Percentile(hundred, 100, 99), "p99 of 1..100");
				Near(50, Stats.Percentile(hundred, 100, 50), "p50 of 1..100");
				Near(100, Stats.Percentile(hundred, 100, 100), "p100");
				Near(1, Stats.Percentile(hundred, 100, 0), "p0");
				Near(10, Stats.Percentile(OneTo(10), 10, 99), "p99 of 1..10");
				Near(7, Stats.Percentile(new double[] { 7 }, 1, 99), "single value");
				Near(693, Stats.Percentile(OneTo(700), 700, 99), "no floating point overshoot");
				Near(0, Stats.Percentile(new double[0], 0, 99), "empty");
			});
			Check.Run("stats: worst 1 % mean", () => {
				Near(199.5, Stats.WorstMean(OneTo(200), 200, 0.01), "two of 200");
				Near(100, Stats.WorstMean(OneTo(100), 100, 0.01), "one of 100");
				Near(5, Stats.WorstMean(OneTo(5), 5, 0.01), "at least one");
				Near(249.0, Stats.WorstMean(OneTo(250), 250, 0.01), "2.5 rounds up to three");
				Near(697, Stats.WorstMean(OneTo(700), 700, 0.01), "exactly seven of 700");
				Near(0, Stats.WorstMean(new double[0], 0, 0.01), "empty");
			});
		}

		private static double[] OneTo(int n)
		{
			var values = new double[n];
			for (int i = 0; i < n; i++)
				values[i] = i + 1;
			return values;
		}
	}
}
