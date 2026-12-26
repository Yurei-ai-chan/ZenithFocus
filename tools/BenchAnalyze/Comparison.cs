using System;
using System.Linq;

namespace BenchAnalyze
{
	internal enum Verdict { TooFewRuns, Unclear, Faster, Slower }

	/// <summary>B minus A for one metric. Every input value stands for one whole recording, or for one game launch.</summary>
	internal sealed class Comparison
	{
		public double MeanA { get; private init; }
		public double MeanB { get; private init; }
		public int Fewest { get; private init; }
		/// <summary>95 % interval of <see cref="Diff"/>. NaN, like <see cref="P"/>, when a side has a single recording.</summary>
		public double Low { get; private init; }
		public double High { get; private init; }
		public double P { get; private init; }

		public double Diff => MeanB - MeanA;
		public bool HasInterval => !double.IsNaN(P);

		/// <summary>Both sides in time order. Equal counts are paired one by one, otherwise Welch's t test is used.</summary>
		public static Comparison Of(double[] a, double[] b)
		{
			double error, df;
			if (a.Length == b.Length) {
				error = Sd(a.Zip(b, (x, y) => y - x).ToArray()) / Math.Sqrt(a.Length);
				df = a.Length - 1;
			}
			else {
				double va = Sd(a) * Sd(a) / a.Length, vb = Sd(b) * Sd(b) / b.Length;
				error = Math.Sqrt(va + vb);
				df = error > 0 ? (va + vb) * (va + vb) / (va * va / (a.Length - 1) + vb * vb / (b.Length - 1)) : 1;
			}
			double meanA = a.Average(), meanB = b.Average(), diff = meanB - meanA;
			double margin = double.NaN, p = double.NaN;
			if (error == 0) {
				margin = 0;
				p = diff == 0 ? 1 : 0;
			}
			else if (!double.IsNaN(error)) {
				margin = StudentT.Critical(Limits.Alpha, df) * error;
				p = StudentT.TwoSidedP(diff / error, df);
			}
			return new Comparison { MeanA = meanA, MeanB = meanB, Fewest = Math.Min(a.Length, b.Length), Low = diff - margin, High = diff + margin, P = p };
		}

		public Verdict Judge(double p, bool higherIsBetter, int minimum = Limits.MinRuns)
		{
			if (Fewest < minimum)
				return Verdict.TooFewRuns;
			if (!(p < Limits.Alpha))
				return Verdict.Unclear;
			return Diff > 0 == higherIsBetter ? Verdict.Faster : Verdict.Slower;
		}

		/// <summary>Holm's correction: with all of them together, the chance of even one false alarm stays below the limit.</summary>
		public static double[] Holm(double[] p)
		{
			var order = Enumerable.Range(0, p.Length).OrderBy(i => p[i]).ToArray();
			var adjusted = new double[p.Length];
			double highest = 0;
			for (int i = 0; i < order.Length; i++) {
				highest = Math.Max(highest, Math.Min(1, p[order[i]] * (order.Length - i)));
				adjusted[order[i]] = highest;
			}
			return adjusted;
		}

		/// <summary>Sample standard deviation; NaN for a single value.</summary>
		public static double Sd(double[] values)
		{
			double mean = values.Average();
			return Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / (values.Length - 1));
		}

		/// <summary>Mean step between neighbouring recordings: how far apart two recordings of the same thing usually are.</summary>
		public static double TypicalStep(double[] values) =>
			values.Length < 2 ? double.NaN : values.Zip(values.Skip(1), (x, y) => Math.Abs(y - x)).Average();

		/// <summary>Smallest true difference that this many pairs would find in 80 % of attempts.</summary>
		public static double Detectable(double sd, int pairs) =>
			(StudentT.Critical(Limits.Alpha, pairs - 1) + StudentT.Critical(0.4, pairs - 1)) * sd * Math.Sqrt(2.0 / pairs);

		/// <summary>How many times larger the true noise may be than an estimate from this many recordings (95 %, Wilson-Hilferty).</summary>
		public static double NoiseUpperFactor(int runs)
		{
			double k = 2.0 / (9 * (runs - 1));
			return Math.Pow(1 - k - 1.96 * Math.Sqrt(k), -1.5);
		}
	}
}
