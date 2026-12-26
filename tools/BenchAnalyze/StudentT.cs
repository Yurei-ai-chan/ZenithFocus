using System;

namespace BenchAnalyze
{
	internal static class StudentT
	{
		/// <summary>Chance of a value at least as far from zero as <paramref name="t"/>.</summary>
		public static double TwoSidedP(double t, double df) => Beta(df / (df + t * t), df / 2, 0.5);

		/// <summary>The t whose two-sided chance is <paramref name="p"/>.</summary>
		public static double Critical(double p, double df)
		{
			double low = 0, high = 1;
			while (TwoSidedP(high, df) > p)
				high *= 2;
			for (int i = 0; i < 60; i++) {
				double mid = (low + high) / 2;
				if (TwoSidedP(mid, df) > p)
					low = mid;
				else
					high = mid;
			}
			return high;
		}

		/// <summary>Regularized incomplete beta function by its continued fraction (Lentz's method).</summary>
		private static double Beta(double x, double a, double b)
		{
			if (x <= 0)
				return 0;
			if (x >= 1)
				return 1;
			// The fraction converges quickly only on this side.
			if (x > (a + 1) / (a + b + 2))
				return 1 - Beta(1 - x, b, a);
			const double tiny = 1e-300;
			double c = 1, d = Invert(1 - (a + b) * x / (a + 1)), f = d;
			for (int m = 1; m < 1000; m++) {
				double even = m * (b - m) * x / ((a + 2 * m - 1) * (a + 2 * m));
				d = Invert(1 + even * d);
				c = NotZero(1 + even / c);
				f *= c * d;
				double odd = -(a + m) * (a + b + m) * x / ((a + 2 * m) * (a + 2 * m + 1));
				d = Invert(1 + odd * d);
				c = NotZero(1 + odd / c);
				f *= c * d;
				if (Math.Abs(c * d - 1) < 1e-14)
					break;
			}
			double front = Math.Exp(LogGamma(a + b) - LogGamma(a) - LogGamma(b) + a * Math.Log(x) + b * Math.Log(1 - x));
			return front * f / a;

			static double NotZero(double v) => Math.Abs(v) < tiny ? tiny : v;
			static double Invert(double v) => 1 / NotZero(v);
		}

		/// <summary>Stirling's series, after shifting the argument to where it is accurate.</summary>
		private static double LogGamma(double x)
		{
			double shift = 0;
			for (; x < 10; x++)
				shift += Math.Log(x);
			double inverse = 1 / x, square = inverse * inverse;
			double series = inverse * (1 / 12.0 - square * (1 / 360.0 - square * (1 / 1260.0 - square / 1680.0)));
			return (x - 0.5) * Math.Log(x) - x + 0.5 * Math.Log(2 * Math.PI) + series - shift;
		}
	}
}
