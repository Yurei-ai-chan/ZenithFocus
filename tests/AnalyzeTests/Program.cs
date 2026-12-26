using System;

namespace AnalyzeTests
{
	internal static class Program
	{
		private static int Main()
		{
			Console.OutputEncoding = System.Text.Encoding.UTF8;
			StatisticsTests.Run();
			ErrorRateTests.Run();
			CommandTests.Run();
			Console.WriteLine();
			foreach (string failure in Check.Failures)
				Console.WriteLine("FAILED " + failure);
			Console.WriteLine(Check.Passed + " checks passed, " + Check.Failures.Count + " failed");
			return Check.Failures.Count == 0 ? 0 : 1;
		}
	}
}
