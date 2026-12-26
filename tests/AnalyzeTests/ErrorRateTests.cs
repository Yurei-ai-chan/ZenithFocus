using System;
using System.Collections.Generic;
using System.Linq;
using BenchAnalyze;
using ZenithFocus.Shared;
using static AnalyzeTests.Check;

namespace AnalyzeTests
{
	/// <summary>Repeats whole experiments with a fixed seed and counts how often the answer is wrong.</summary>
	internal static class ErrorRateTests
	{
		private const string Abba = "ABBABAABABBABAAB";

		public static void Run()
		{
			Check.Run("error rate: paired", () => {
				var s = new Synthetic(1);
				Rate("false alarms", 0.05, 0.007, 10000, () => {
					(double[] a, double[] b) = Runs(s, Abba, effect: 0, drift: 0);
					return Comparison.Of(a, b).P < Limits.Alpha;
				});
				// The drift cancels in the mean but still widens the interval, so the rate falls below the limit.
				Rate("false alarms with a slow drift", 0.04, 0.01, 10000, () => {
					(double[] a, double[] b) = Runs(s, Abba, effect: 0, drift: 0.5);
					return Comparison.Of(a, b).P < Limits.Alpha;
				});
			});
			Check.Run("error rate: unpaired, different counts and noise", () => {
				var s = new Synthetic(2);
				Rate("false alarms", 0.05, 0.01, 10000, () => {
					double[] a = Enumerable.Range(0, 8).Select(_ => s.Gauss()).ToArray(), b = Enumerable.Range(0, 5).Select(_ => 3 * s.Gauss()).ToArray();
					return Comparison.Of(a, b).P < Limits.Alpha;
				});
			});
			Check.Run("error rate: the promised smallest difference is found in 80 %", () => {
				var s = new Synthetic(3);
				double effect = Comparison.Detectable(1, 8);
				Rate("found", 0.8, 0.02, 10000, () => {
					(double[] a, double[] b) = Runs(s, Abba, effect, drift: 0);
					return Comparison.Of(a, b).P < Limits.Alpha;
				});
			});
			Check.Run("error rate: full report, no difference", () => {
				var s = new Synthetic(4);
				// The correction only promises an upper limit, and related metrics keep the rate well below it.
				double rate = Rate("headline claims a difference", 1000, () => !Headline(s, 1).Contains("分不出來"));
				True(rate <= Limits.Alpha, "at most 5 %");
			});
			Check.Run("error rate: full report, 5 % faster or slower", () => {
				var s = new Synthetic(5);
				Rate("found faster", 1, 0.02, 200, () => Headline(s, 0.95).Contains("變快"));
				Rate("found slower", 1, 0.02, 200, () => Headline(s, 1.05).Contains("變慢"));
			});
			Check.Run("error rate: every launch has a level of its own", () => {
				var s = new Synthetic(7);
				Rate("false alarms with recordings as samples", 0.31, 0.08, 300, () => ByLaunch(s, 3, 1).Run.P < Limits.Alpha);
				double rate = Rate("headline claims a difference, 3 launches each", 1000, () => !ByLaunch(s, 3, 1).Headline.Contains("分不出來"));
				True(rate <= 0.07, "close to 5 %");
				Rate("20 % faster is found, 3 launches each", 0.98, 0.03, 200, () => ByLaunch(s, 3, 0.8).Headline.Contains("變快"));
				Rate("10 % faster is found, 3 launches each", 0.5, 0.1, 200, () => ByLaunch(s, 3, 0.9).Headline.Contains("變快"));
				Rate("10 % faster is found, 5 launches each", 0.9, 0.1, 200, () => ByLaunch(s, 5, 0.9).Headline.Contains("變快"));
			});
			Check.Run("error rate: why a frame is not a sample", () => {
				var s = new Synthetic(6);
				Rate("false alarms with frames as samples", 0.75, 0.25, 300, () => Comparison.Of(Busy(s.Frames(1)), Busy(s.Frames(1))).P < Limits.Alpha);
			});
		}

		private static (double[] A, double[] B) Runs(Synthetic s, string order, double effect, double drift)
		{
			double[] all = order.Select((side, i) => 100 + drift * i + s.Gauss() + (side == 'B' ? effect : 0)).ToArray();
			return (all.Where((_, i) => order[i] == 'A').ToArray(), all.Where((_, i) => order[i] == 'B').ToArray());
		}

		/// <summary>Launches in ABBA order, three recordings each. A launch shifts all of its recordings by about 4 %, as seen on the real samples.</summary>
		private static (Comparison Run, string Headline) ByLaunch(Synthetic s, int launchesPerSide, double factorOfB)
		{
			var a = new List<Recording>();
			var b = new List<Recording>();
			for (int i = 0; i < launchesPerSide * 6; i += 3) {
				bool isB = Abba[i / 3] == 'B';
				double level = (isB ? factorOfB : 1) * (1 + 0.04 * s.Gauss());
				for (int run = 0; run < 3; run++)
					(isB ? b : a).Add(s.InMemory(level, i + run, "launch " + i));
			}
			Recording[] sideA = a.ToArray(), sideB = b.ToArray();
			return (Metric.Mean.Compare(sideA, sideB), Report.Compare(sideA, sideB, "A", "B").Split('\n')[4]);
		}

		private static string Headline(Synthetic s, double factorOfB)
		{
			var runs = Abba.Select((side, i) => (side, run: s.InMemory(side == 'B' ? factorOfB : 1, i))).ToArray();
			string text = Report.Compare(runs.Where(r => r.side == 'A').Select(r => r.run).ToArray(), runs.Where(r => r.side == 'B').Select(r => r.run).ToArray(), "A", "B");
			return text.Split('\n')[4];
		}

		private static double[] Busy(FrameBuffer frames) => Enumerable.Range(0, frames.Count).Select(i => FrameAnalyzer.BusyTicks(frames, i)).ToArray();

		private static void Rate(string what, double expected, double tolerance, int times, Func<bool> experiment) =>
			Near(expected, Rate(what, times, experiment), what, tolerance);

		private static double Rate(string what, int times, Func<bool> experiment)
		{
			int hits = Enumerable.Range(0, times).Count(_ => experiment());
			Console.WriteLine("      " + what + ": " + (100.0 * hits / times).ToString("0.0") + " % of " + times);
			return (double)hits / times;
		}
	}
}
