using System;
using System.Linq;
using BenchAnalyze;
using static AnalyzeTests.Check;

namespace AnalyzeTests
{
	/// <summary>The expected values come from SciPy.</summary>
	internal static class StatisticsTests
	{
		public static void Run()
		{
			Check.Run("t distribution", () => {
				Near(12.7062047364, StudentT.Critical(0.05, 1), "df 1", 1e-6);
				Near(3.5746548420, StudentT.Critical(0.05, 2.5), "df 2.5", 1e-6);
				Near(2.3646242516, StudentT.Critical(0.05, 7), "df 7", 1e-6);
				Near(2.3330396269, StudentT.Critical(0.05, 7.5), "df 7.5", 1e-6);
				Near(2.0422724563, StudentT.Critical(0.05, 30), "df 30", 1e-6);
				Near(3.1692726726, StudentT.Critical(0.01, 10), "1 %", 1e-6);
				Near(0.2384565730, StudentT.TwoSidedP(1.3, 6.4), "p", 1e-9);
				Near(0.2384565730, StudentT.TwoSidedP(-1.3, 6.4), "p of a negative t", 1e-9);
				Near(1, StudentT.TwoSidedP(0, 7), "p of zero");
			});
			double[] a = { 10, 12.5, 11, 13, 14, 12 };
			Check.Run("paired comparison", () => {
				Comparison c = Comparison.Of(a, new[] { 9.2, 11.9, 10.9, 11.8, 13.1, 11.8 });
				Near(0.0144407972, c.P, "p", 1e-9);
				Near(-1.0769190736, c.Low, "low", 1e-8);
				Near(-0.1897475930, c.High, "high", 1e-8);
			});
			Check.Run("unpaired comparison", () => {
				Comparison c = Comparison.Of(a, new[] { 9.2, 11.9, 10.9, 11.8, 13.1, 11.8, 12.6, 10.1 });
				Near(0.3945340569, c.P, "p", 1e-9);
				Near(-2.3033705901, c.Low, "low", 1e-8);
				Near(0.9867039234, c.High, "high", 1e-8);
			});
			Check.Run("comparison without spread", () => {
				True(!Comparison.Of(new[] { 1.0 }, new[] { 2.0 }).HasInterval, "one recording each has no interval");
				True(!Comparison.Of(new[] { 1.0 }, a).HasInterval, "nor has one against many");
				Near(1, Comparison.Of(new double[6], new double[6]).P, "all equal is no difference");
				Near(0, Comparison.Of(new double[6], Enumerable.Repeat(1.0, 7).ToArray()).P, "a constant shift is one");
			});
			Check.Run("verdict direction and minimum count", () => {
				double[] low = { 1, 1.1, 0.9, 1, 1.05 }, high = { 2, 2.1, 1.9, 2.05, 2 };
				Comparison up = Comparison.Of(low, high);
				Equal(Verdict.Slower, up.Judge(up.P, higherIsBetter: false), "more time is slower");
				Equal(Verdict.Faster, up.Judge(up.P, higherIsBetter: true), "more speed is faster");
				Equal(Verdict.Unclear, up.Judge(0.2, higherIsBetter: true), "weak evidence");
				Comparison few = Comparison.Of(low[..4], high[..4]);
				Equal(Verdict.TooFewRuns, few.Judge(few.P, higherIsBetter: true), "four are too few");
			});
			Check.Run("correction for many comparisons", () => {
				double[] p = Comparison.Holm(new[] { 0.01, 0.04, 0.03, 0.005 });
				foreach ((double expected, double actual) in new[] { 0.03, 0.06, 0.06, 0.02 }.Zip(p))
					Near(expected, actual, "Holm");
			});
			Check.Run("noise estimate", () => {
				Near(2.035, Comparison.NoiseUpperFactor(8), "eight recordings", 0.03);
				Near(2.874, Comparison.NoiseUpperFactor(5), "five recordings", 0.15);
				Near(2, Comparison.TypicalStep(new double[] { 1, 4, 3 }), "step between neighbours");
			});
		}
	}
}
