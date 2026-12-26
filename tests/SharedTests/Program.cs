using System;

namespace SharedTests
{
	internal static class Program
	{
		private static int Main()
		{
			Console.OutputEncoding = System.Text.Encoding.UTF8;
			TimerTests.Run();
			StatsTests.Run();
			BufferTests.Run();
			AnalyzerTests.Run();
			OutputTests.Run();
			TypeTests.Run();
			RuntimeTests.Run();
			WaitTests.Run();
			Console.WriteLine();
			foreach (string failure in Check.Failures)
				Console.WriteLine("FAILED " + failure);
			Console.WriteLine(Check.Passed + " checks passed, " + Check.Failures.Count + " failed");
			return Check.Failures.Count == 0 ? 0 : 1;
		}
	}
}
