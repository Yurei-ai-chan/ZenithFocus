using System.Linq;

namespace BenchAnalyze
{
	/// <summary>Recordings of one game launch resemble each other, so the launch is the safer unit when there are enough of them.</summary>
	internal sealed class Launches
	{
		/// <summary>One entry per launch, in time order.</summary>
		public Recording[][] A { get; }
		public Recording[][] B { get; }

		private Launches(Recording[] a, Recording[] b)
		{
			A = Split(a);
			B = Split(b);
		}

		/// <summary>Null when a recording does not say which launch it came from.</summary>
		public static Launches Of(Recording[] a, Recording[] b) => a.Concat(b).All(r => r.Launch != null) ? new Launches(a, b) : null;

		public bool CanCompare => A.Length >= 2 && B.Length >= 2;
		public bool Enough => A.Length >= Limits.MinLaunches && B.Length >= Limits.MinLaunches;
		public bool CanJudge => Enough && A.Sum(l => l.Length) >= Limits.MinRuns && B.Sum(l => l.Length) >= Limits.MinRuns;

		public Verdict Judge(Metric metric, Comparison comparison) =>
			CanJudge ? comparison.Judge(comparison.P, metric.HigherIsBetter, Limits.MinLaunches) : Verdict.TooFewRuns;

		private static Recording[][] Split(Recording[] runs) => runs.GroupBy(r => r.Launch).Select(g => g.ToArray()).ToArray();
	}
}
