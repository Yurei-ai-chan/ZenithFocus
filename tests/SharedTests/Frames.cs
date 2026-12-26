using ZenithFocus.Shared;

namespace SharedTests
{
	/// <summary>Builds frames through the real timer. One Stopwatch tick is one microsecond here.</summary>
	internal sealed class Frames
	{
		public const double Frequency = 1_000_000;

		public const int Outside = 0;
		public const int Present = 1;
		public const int UpdateOther = 2;
		public const int Npcs = 3;
		public const int DrawOther = 4;
		public const int Tiles = 5;

		public static readonly PhaseDef[] Phases = {
			new("outside", "根階段之外", PhaseGroup.Outside, remainder: true),
			new("present", "送出畫面", PhaseGroup.Outside, idle: true),
			new("update_other", "更新：其他", PhaseGroup.Update, remainder: true),
			new("npcs", "更新：NPC", PhaseGroup.Update),
			new("draw_other", "繪製：其他", PhaseGroup.Draw, remainder: true),
			new("tiles", "繪製：圖磚", PhaseGroup.Draw, extra: true),
		};

		public readonly FrameBuffer Buffer;
		private readonly PhaseTimer _timer = new(Phases.Length, 2);
		private long _now;

		public Frames(int capacity) => Buffer = new FrameBuffer(capacity, Phases.Length);

		/// <summary>Times in milliseconds. The frame interval is stretched to at least <paramref name="interval"/>.</summary>
		public Frames Add(double updateOther = 0, double npcs = 0, double drawOther = 0, double tiles = 0, double outside = 0, double present = 0,
			double interval = 16, int updates = 1, int flags = 0, double gcMs = 0, double jitMainMs = 0, int loads = 0, int mismatches = 0)
		{
			long start = _now;
			long now = start;
			_timer.BeginFrame(now, Outside);
			now += Us(outside);
			int root = _timer.EnterRoot(UpdateOther, 0, now);
			now += Us(updateOther);
			int inner = _timer.Enter(Npcs, now);
			now += Us(npcs);
			_timer.Exit(inner, now);
			_timer.ExitRoot(root, 0, now);
			root = _timer.EnterRoot(DrawOther, 1, now);
			now += Us(drawOther);
			inner = _timer.Enter(Tiles, now);
			now += Us(tiles);
			_timer.Exit(inner, now);
			_timer.ExitRoot(root, 1, now);
			inner = _timer.Enter(Present, now);
			now += Us(present);
			_timer.Exit(inner, now);
			_timer.EndFrame(now);

			long[] row = Buffer.Row;
			System.Array.Clear(row);
			row[FrameCol.StartTicks] = start;
			row[FrameCol.IntervalTicks] = Us(interval);
			row[FrameCol.TotalTicks] = now - start;
			row[FrameCol.UpdateTicks] = _timer.RootTicks(0);
			row[FrameCol.DrawTicks] = _timer.RootTicks(1);
			row[FrameCol.Updates] = updates;
			row[FrameCol.Flags] = flags;
			row[FrameCol.Mismatches] = mismatches;
			row[FrameCol.GcPauseSpan] = (long)(gcMs * 10000);
			row[FrameCol.JitMainSpan] = (long)(jitMainMs * 10000);
			row[FrameCol.BlockingLoads] = loads;
			Buffer.Commit(_timer);
			_now = System.Math.Max(now, start + Us(interval));
			return this;
		}

		public FrameReport Analyze(SecondsBuffer seconds = null) => FrameAnalyzer.Analyze(Buffer, seconds, Phases, Frequency);

		private static long Us(double ms) => (long)System.Math.Round(ms * 1000);
	}
}
