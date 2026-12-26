namespace BenchAnalyze
{
	internal static class Limits
	{
		public const double Alpha = 0.05;
		/// <summary>Fewer recordings than this on either side: numbers only, no verdict.</summary>
		public const int MinRuns = 5;
		/// <summary>The same for game launches. Plan 02, section 8.3 asks for as many.</summary>
		public const int MinLaunches = 3;

		// Plan 02, section 8.3 and 8.4.
		public const int PassPairs = 8;
		public const double ImprovePercent = 10;
		public const double ImproveMs = 0.5;
		public const double NoiseFactor = 2;
		public const double MedianWorsePercent = 3;
		public const double ResourceWorsePercent = 5;
		public const double IdleWorseMs = 0.1;

		// Our own choices, used for warnings only.
		public const double ShortSeconds = 30;
		public const double OutlierMads = 5;
		public const double OutlierPercent = 5;
		/// <summary>p99 and the worst 1 % rest on a few frames and jump around by themselves.</summary>
		public const double OutlierTailPercent = 10;
		public const double ContentPercent = 10;
		public const int TopPhases = 8;
		public const int TopTypes = 15;

		public const string ModUnderTest = "ZenithFocus";
	}
}
