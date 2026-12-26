using System;
using System.Linq;

namespace BenchAnalyze
{
	internal enum Unit { Ms, Share, Count, Kilobytes, Megabytes }

	/// <summary>One number per recording.</summary>
	internal sealed record Metric(string Name, Unit Unit, Func<Recording, double> Get, bool HigherIsBetter = false)
	{
		public static readonly Metric Median = new("忙碌時間中位數", Unit.Ms, r => r.Updating.BusyMedian);
		public static readonly Metric Mean = new("忙碌時間平均", Unit.Ms, r => r.Updating.BusyMean);
		public static readonly Metric P99 = new("忙碌時間 p99", Unit.Ms, r => r.Updating.BusyP99);
		public static readonly Metric Worst1 = new("最差 1% 平均", Unit.Ms, r => r.Updating.BusyWorst1);
		public static readonly Metric BadShare = new("壞幀比例", Unit.Share, r => (double)r.Updating.BadFrames / r.Updating.Frames);
		public static readonly Metric Speed = new("遊戲速度", Unit.Share, r => r.Report.GameSpeed, HigherIsBetter: true);

		public static readonly Metric[] Main = { Median, Mean, P99, Worst1, BadShare, Speed };

		/// <summary>Share of all frames; tells how much the frames left out would have distorted.</summary>
		public static readonly Metric DrawOnly = new("只有繪製的幀", Unit.Share, r => (double)r.Report.FramesWithoutUpdate / r.Report.Frames);

		// Every frame counts here: a pause holds up the game wherever it lands.
		public static readonly Metric GcPause = new("GC 暫停（每千次更新）", Unit.Ms, r => r.Report.GcPauseMs / r.Report.Updates * 1000);
		// Per update and without the frames that only draw, or a faster game would look as if it allocated more.
		public static readonly Metric Allocated = new("配置量（每次更新）", Unit.Kilobytes, r => r.Updating.AllocAll / 1024.0 / r.Updating.Updates);
		public static readonly Metric Memory = new("記憶體峰值", Unit.Megabytes, r => r.WorkingSetPeak / 1048576);

		public double[] Values(Recording[] runs) => runs.Select(Get).ToArray();

		public Comparison Compare(Recording[] a, Recording[] b) => Comparison.Of(Values(a), Values(b));

		/// <summary>One value per game launch: the mean of its recordings.</summary>
		public double[] Values(Recording[][] launches) => launches.Select(l => Values(l).Average()).ToArray();

		public Comparison Compare(Launches launches) => Comparison.Of(Values(launches.A), Values(launches.B));

		public string Format(double value) => Unit switch {
			Unit.Ms => value.ToString("0.00") + " ms",
			Unit.Share => (value * 100).ToString("0.00") + "%",
			Unit.Kilobytes => value.ToString("0.0") + " KB",
			Unit.Megabytes => value.ToString("0") + " MB",
			_ => value.ToString("0.0"),
		};

		public string FormatDiff(double value) => Signed(value) + DiffUnit;

		public string FormatRange(double low, double high) => Signed(low) + " 到 " + Signed(high) + DiffUnit;

		private string Signed(double value) => Unit switch {
			Unit.Ms => value.ToString("+0.00;-0.00;0.00"),
			Unit.Share => (value * 100).ToString("+0.00;-0.00;0.00"),
			Unit.Megabytes => value.ToString("+0;-0;0"),
			_ => value.ToString("+0.0;-0.0;0.0"),
		};

		private string DiffUnit => Unit switch {
			Unit.Ms => " ms",
			Unit.Share => " 個百分點",
			Unit.Kilobytes => " KB",
			Unit.Megabytes => " MB",
			_ => "",
		};
	}
}
