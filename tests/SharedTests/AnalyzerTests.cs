using ZenithFocus.Shared;
using static SharedTests.Check;

namespace SharedTests
{
	internal static class AnalyzerTests
	{
		public static void Run()
		{
			Check.Run("analysis: bad frame difference per phase", Difference);
			Check.Run("analysis: every frame bad", AllBad);
			Check.Run("analysis: no bad frame", NoneBad);
			Check.Run("analysis: draw-only frames are not a baseline", DrawOnly);
			Check.Run("analysis: paused and menu frames are left out", Excluded);
			Check.Run("analysis: exactly on the limit is not bad", OnTheLimit);
			Check.Run("analysis: slow only because of work outside the roots", SlowOutside);
			Check.Run("analysis: game speed", GameSpeed);
			Check.Run("analysis: overlap counts", Overlap);
			Check.Run("analysis: cpu share per second", Seconds);
			Check.Run("analysis: empty and fully paused recordings", Empty);
			Check.Run("detail: hook cost is subtracted", DetailCosts);
		}

		private static void Difference()
		{
			var f = new Frames(10);
			f.Add(updateOther: 1, npcs: 2, drawOther: 1, tiles: 4);
			f.Add(updateOther: 1, npcs: 4, drawOther: 1, tiles: 4);
			f.Add(updateOther: 2, npcs: 13, drawOther: 2, tiles: 5, present: 7);
			f.Add(updateOther: 2, npcs: 17, drawOther: 2, tiles: 5, present: 7);
			FrameReport r = f.Analyze();
			Equal(4, r.Frames, "frames");
			Equal(2, r.BadFrames, "bad");
			Equal(2, r.NormalFrames, "normal");
			True(r.HasDelta, "difference is valid");
			Near(15, r.Phases[Frames.Npcs].BadMs, "npcs bad");
			Near(3, r.Phases[Frames.Npcs].NormalMs, "npcs normal");
			Near(12, r.Phases[Frames.Npcs].DeltaMs, "npcs difference");
			Near(1, r.Phases[Frames.Tiles].DeltaMs, "tiles difference");
			Near(24, r.BadBusyMean, "bad busy mean");
			Near(26, r.BusyMax, "max");
			Near((8 + 10 + 22 + 26) / 4.0, r.BusyMean, "mean");
			Near(16, r.BusyMedian, "median");
			Near(4 / 24.0, r.UnattributedShare, "unattributed share of bad frames");
			int[] order = FrameAnalyzer.OrderByImpact(r, Frames.Phases, outsideRoots: false);
			Equal(4, order.Length, "only root phases");
			Equal(Frames.Npcs, order[0], "largest first");
			double sum = 0;
			foreach (int p in order)
				sum += r.Phases[p].BadMs;
			Near(r.BadBusyMean, sum, "phases add up to the busy time");
			int[] outside = FrameAnalyzer.OrderByImpact(r, Frames.Phases, outsideRoots: true);
			Equal(Frames.Present, outside[0], "present first among the rest");
		}

		private static void AllBad()
		{
			var f = new Frames(10);
			for (int i = 0; i < 5; i++)
				f.Add(updateOther: 1, npcs: 20 + i, drawOther: 2, tiles: 6, interval: 40);
			FrameReport r = f.Analyze();
			Equal(5, r.BadFrames, "bad");
			Equal(0, r.NormalFrames, "normal");
			True(!r.HasDelta, "no difference");
			Near(0, r.Phases[Frames.Npcs].DeltaMs, "difference stays 0");
			Near(22, r.Phases[Frames.Npcs].BadMs, "absolute value is there");
			int[] order = FrameAnalyzer.OrderByImpact(r, Frames.Phases, outsideRoots: false);
			Equal(Frames.Npcs, order[0], "ordered by absolute value");
			Equal(Frames.Tiles, order[1], "then the next largest");
			string text = SummaryText.Write(new SessionInfo(), r, Frames.Phases, Frames.Frequency);
			Contains(text, "沒有正常幀可以比較", "summary says so");
			Lacks(text, "多出來（ms）", "no difference column");
			Contains(text, "| 更新：NPC | 22.00 |", "absolute value in the summary");
			Lacks(text, "NaN", "no NaN");
		}

		private static void NoneBad()
		{
			var f = new Frames(10);
			f.Add(npcs: 2, tiles: 3).Add(npcs: 4, tiles: 3);
			FrameReport r = f.Analyze();
			Equal(0, r.BadFrames, "bad");
			True(!r.HasDelta, "no difference");
			Near(3, r.Phases[Frames.Npcs].AllMs, "mean of all frames");
			string text = SummaryText.Write(new SessionInfo(), r, Frames.Phases, Frames.Frequency);
			Contains(text, "沒有壞幀", "summary says so");
			Lacks(text, "NaN", "no NaN");
		}

		private static void DrawOnly()
		{
			var f = new Frames(10);
			f.Add(npcs: 4, tiles: 4);
			f.Add(tiles: 4, updates: 0);
			f.Add(npcs: 14, tiles: 4);
			FrameReport r = f.Analyze();
			Equal(1, r.NormalFrames, "only the frame that ran an update");
			Equal(1, r.FramesWithoutUpdate, "draw-only");
			Near(10, r.Phases[Frames.Npcs].DeltaMs, "not diluted by the draw-only frame");
		}

		private static void Excluded()
		{
			var f = new Frames(10);
			f.Add(npcs: 5);
			f.Add(npcs: 500, flags: FrameFlag.Paused);
			f.Add(npcs: 500, flags: FrameFlag.Menu);
			f.Add(npcs: 5, flags: FrameFlag.Unfocused);
			FrameReport r = f.Analyze();
			Equal(4, r.TotalFrames, "total");
			Equal(2, r.Frames, "analysed");
			Equal(1, r.PausedFrames, "paused");
			Equal(1, r.MenuFrames, "menu");
			Equal(1, r.UnfocusedFrames, "unfocused");
			Near(5, r.BusyMax, "excluded frames do not count");
			Near(0.032, r.Seconds, "nor does their time");
		}

		private static void OnTheLimit()
		{
			var f = new Frames(4);
			f.Add(npcs: 10);
			f.Add(npcs: 10.001);
			FrameReport r = FrameAnalyzer.Analyze(f.Buffer, null, Frames.Phases, Frames.Frequency, badLimitMs: 10);
			Equal(1, r.BadFrames, "strictly above");
		}

		private static void SlowOutside()
		{
			var f = new Frames(4);
			f.Add(npcs: 10, outside: 10);
			f.Add(npcs: 10, present: 10);
			FrameReport r = f.Analyze();
			Equal(0, r.BadFrames, "busy time is fine");
			Equal(1, r.SlowOutsideFrames, "work counts, waiting for the screen does not");
		}

		private static void GameSpeed()
		{
			var f = new Frames(200);
			for (int i = 0; i < 60; i++)
				f.Add(npcs: 5, interval: 25);
			FrameReport r = f.Analyze();
			Near(1.5, r.Seconds, "seconds");
			Near(90, r.ExpectedUpdates, "expected");
			Near(60 / 90.0, r.GameSpeed, "speed");
			Near(5 / 25.0, r.BusyShare, "busy share");

			// The first row has no known interval: neither its updates nor its time may count.
			var g = new Frames(10);
			g.Add(npcs: 5, interval: 0).Add(npcs: 5, interval: 50, updates: 3);
			Near(1, g.Analyze().GameSpeed, "row without an interval", 1e-6);
			Near(3, g.Analyze().Updates, "updates shown next to the speed");
		}

		private static void Overlap()
		{
			var f = new Frames(10);
			f.Add(npcs: 20, gcMs: 6, jitMainMs: 0.05, loads: 2);
			f.Add(npcs: 20, jitMainMs: 3);
			f.Add(npcs: 5, gcMs: 1);
			f.Add(npcs: 5);
			FrameReport r = f.Analyze();
			Equal(1, r.Gc.BadFrames, "gc in bad");
			Equal(1, r.Gc.NormalFrames, "gc in normal");
			Near(3, r.Gc.BadMeanMs, "gc mean in bad");
			Near(0.5, r.Gc.NormalMeanMs, "gc mean in normal");
			Equal(1, r.Jit.BadFrames, "tiny compile time is not an overlap");
			Equal(1, r.BlockingLoads.BadFrames, "loads in bad");
			Equal(0, r.BlockingLoads.NormalFrames, "loads in normal");
			Equal(2L, r.BlockingLoadCount, "load count");
		}

		private static void Seconds()
		{
			var f = new Frames(4);
			f.Add(npcs: 5);
			var s = new SecondsBuffer(4);
			s.Add(1_000_000, 1_000_000, 9_000_000, 20_000_000, 100);
			s.Add(3_000_000, 2_000_000, -1, 40_000_000, 300);
			FrameReport r = f.Analyze(s);
			Near(0.9, r.MainCpuShare, "main thread, unreadable second skipped");
			Near(2, r.ProcessCpuCores, "process");
			Near(300, r.WorkingSetMaxBytes, "working set");
		}

		private static void Empty()
		{
			FrameReport none = new Frames(4).Analyze(new SecondsBuffer(1));
			Equal(0, none.Frames, "no frames");
			Contains(SummaryText.Write(new SessionInfo(), none, Frames.Phases, Frames.Frequency), "沒有可以分析的幀", "summary");
			FrameReport paused = new Frames(4).Add(npcs: 5, flags: FrameFlag.Paused).Analyze();
			string text = SummaryText.Write(new SessionInfo(), paused, Frames.Phases, Frames.Frequency);
			Contains(text, "沒有可以分析的幀", "summary of a paused recording");
			Lacks(text, "NaN", "no NaN");
		}

		private static void DetailCosts()
		{
			var cost = new DetailCost { Full = 100, Inside = 40, Pass = 10, Count = 20 };
			// 1 tick = 1 us. 1000 outer calls took 10 ms, the three parts 1 ms each.
			var g = new DetailGroup {
				Outer = new DetailProbe { Calls = 1000, Ticks = 10_000 },
				PreAI = new DetailProbe { Calls = 1000, Ticks = 1000 },
				AI = new DetailProbe { Calls = 1000, Ticks = 1000 },
				PostAI = new DetailProbe { Calls = 1000, Ticks = 1000 },
			};
			Near(10, DetailResult.RawMs(g.Outer, Frames.Frequency), "raw");
			// Own window 1000 * 40 ns, inner hooks 3000 * 100 ns.
			Near(10 - 0.04 - 0.3, DetailResult.OuterMs(g, cost, Frames.Frequency), "outer corrected");
			Near(3 * (1 - 0.04), DetailResult.PartsMs(g, cost, Frames.Frequency), "parts corrected");
			Near(9.66 - 2.88, DetailResult.GiantMs(g, cost, Frames.Frequency), "giant function");
			Near(7, DetailResult.GiantRawMs(g, Frames.Frequency), "giant function raw");
			Near(1 - 0.04 - 0.1, DetailResult.CorrectedMs(new DetailProbe { Calls = 1000, Ticks = 1000 }, 0, 5000, cost, Frames.Frequency), "counted hooks inside");
			Near(0, DetailResult.CorrectedMs(new DetailProbe { Calls = 1000, Ticks = 1 }, 0, 0, cost, Frames.Frequency), "never negative");
		}
	}
}
