using System;

namespace ZenithFocus.Shared
{
	public struct PhaseStat
	{
		public int Phase;
		/// <summary>Mean ms per frame over every analysed frame.</summary>
		public double AllMs;
		public double BadMs;
		public double NormalMs;
		/// <summary>BadMs - NormalMs; meaningless unless <see cref="FrameReport.HasDelta"/>.</summary>
		public double DeltaMs;
	}

	public struct OverlapStat
	{
		public int BadFrames;
		public int NormalFrames;
		public double BadMeanMs;
		public double NormalMeanMs;
	}

	public sealed class FrameReport
	{
		public int TotalFrames;
		/// <summary>Frames in a world and not paused; everything below covers only these.</summary>
		public int Frames;
		public int MenuFrames;
		public int PausedFrames;
		public int UnfocusedFrames;
		public int FixedStepFrames;
		public int FramesWithoutUpdate;
		public int FramesWithSeveralUpdates;

		public double Seconds;
		/// <summary>Updates within <see cref="Seconds"/>; a frame without a known interval has no share in either.</summary>
		public long Updates;
		public double ExpectedUpdates;
		/// <summary>Updates that ran divided by updates that should have run at 60 per second.</summary>
		public double GameSpeed;

		public double BusyMean;
		public double BusyMedian;
		public double BusyP99;
		public double BusyWorst1;
		public double BusyMax;
		public double IntervalMedian;
		public double IntervalP99;
		public double IntervalWorst1;

		public double UpdateMean;
		public double DrawMean;
		public double UpdateBad;
		public double DrawBad;
		/// <summary>Busy time divided by wall time.</summary>
		public double BusyShare;
		/// <summary>Main thread CPU time divided by wall time; negative when unknown.</summary>
		public double MainCpuShare = -1;
		public double ProcessCpuCores = -1;
		public double WorkingSetMaxBytes;

		public double BadLimitMs;
		public int BadFrames;
		/// <summary>Frames within the limit that ran at least one update, the baseline for the difference.</summary>
		public int NormalFrames;
		public bool HasDelta;
		/// <summary>Frames that are not bad by busy time, yet the whole frame without waiting took longer than the limit.</summary>
		public int SlowOutsideFrames;

		/// <summary>Indexed by phase.</summary>
		public PhaseStat[] Phases = Array.Empty<PhaseStat>();
		public double BadBusyMean;
		/// <summary>Unattributed time (remainders and outside the roots) divided by busy time, in bad frames, or in all frames when none is bad.</summary>
		public double UnattributedShare;

		public OverlapStat Gc;
		public OverlapStat Jit;
		public OverlapStat BlockingLoads;

		public double GcPauseMs;
		public long Gc0;
		public long Gc1;
		public long Gc2;
		public long AllocMain;
		public long AllocAll;
		public long JitMethods;
		public double JitMs;
		public double JitMainMs;
		public long LockContentions;
		public long BlockingLoadCount;
		public double BlockingLoadMs;
		public long Mismatches;
		public double RecorderMeanMs;
		public double RecorderMaxMs;

		public int MaxNpcs;
		public int MaxProjectiles;
		public int MaxDusts;
		public int MaxGores;
		public int MaxItems;
		public double MeanAiCalls;
		public int MaxAiCalls;
	}

	public static class FrameAnalyzer
	{
		public const double DefaultBadLimitMs = 1000.0 / 60.0;
		/// <summary>Background recompilation touches most frames; only this much compile time on the main thread counts as an overlap.</summary>
		public const double JitOverlapMs = 0.1;

		private const double SpanTicksPerMs = 10000.0;

		public static double BusyTicks(FrameBuffer frames, int row) =>
			frames.Get(row, FrameCol.UpdateTicks) + frames.Get(row, FrameCol.DrawTicks);

		public static bool IsAnalysed(FrameBuffer frames, int row) =>
			(frames.Get(row, FrameCol.Flags) & (FrameFlag.Menu | FrameFlag.Paused)) == 0;

		public static FrameReport Analyze(FrameBuffer frames, SecondsBuffer seconds, PhaseDef[] phases, double frequency, double badLimitMs = DefaultBadLimitMs)
		{
			var r = new FrameReport { TotalFrames = frames.Count, BadLimitMs = badLimitMs };
			double toMs = 1000.0 / frequency;
			double badTicks = badLimitMs * frequency / 1000.0;
			int phaseCount = phases.Length;

			var all = new double[phaseCount];
			var bad = new double[phaseCount];
			var normal = new double[phaseCount];
			var busy = new double[frames.Count];
			var intervals = new double[frames.Count];
			int intervalCount = 0;
			double intervalSum = 0, busySum = 0, busyBad = 0;
			double updateSum = 0, drawSum = 0, updateBad = 0, drawBad = 0, recorderSum = 0, aiSum = 0;
			double busyWithInterval = 0;
			long updatesWithInterval = 0;

			for (int i = 0; i < frames.Count; i++) {
				if (frames.Has(i, FrameFlag.Menu))
					r.MenuFrames++;
				else if (frames.Has(i, FrameFlag.Paused))
					r.PausedFrames++;
				if (frames.Has(i, FrameFlag.Unfocused))
					r.UnfocusedFrames++;
				r.Mismatches += frames.Get(i, FrameCol.Mismatches);
				double recorderMs = frames.Get(i, FrameCol.RecorderTicks) * toMs;
				recorderSum += recorderMs;
				r.RecorderMaxMs = Math.Max(r.RecorderMaxMs, recorderMs);
				if (!IsAnalysed(frames, i))
					continue;

				double busyTicks = BusyTicks(frames, i);
				long updates = frames.Get(i, FrameCol.Updates);
				busy[r.Frames++] = busyTicks * toMs;
				busySum += busyTicks;
				updateSum += frames.Get(i, FrameCol.UpdateTicks);
				drawSum += frames.Get(i, FrameCol.DrawTicks);
				if (updates == 0)
					r.FramesWithoutUpdate++;
				else if (updates > 1)
					r.FramesWithSeveralUpdates++;
				if (frames.Has(i, FrameFlag.FixedStep))
					r.FixedStepFrames++;

				long interval = frames.Get(i, FrameCol.IntervalTicks);
				if (interval > 0) {
					intervals[intervalCount++] = interval * toMs;
					intervalSum += interval;
					busyWithInterval += busyTicks;
					updatesWithInterval += updates;
				}

				double gcMs = frames.Get(i, FrameCol.GcPauseSpan) / SpanTicksPerMs;
				double jitMainMs = frames.Get(i, FrameCol.JitMainSpan) / SpanTicksPerMs;
				double loadMs = frames.Get(i, FrameCol.BlockingLoadSpan) / SpanTicksPerMs;
				long loads = frames.Get(i, FrameCol.BlockingLoads);
				r.GcPauseMs += gcMs;
				r.Gc0 += frames.Get(i, FrameCol.Gc0);
				r.Gc1 += frames.Get(i, FrameCol.Gc1);
				r.Gc2 += frames.Get(i, FrameCol.Gc2);
				r.AllocMain += frames.Get(i, FrameCol.AllocMain);
				r.AllocAll += frames.Get(i, FrameCol.AllocAll);
				r.JitMethods += frames.Get(i, FrameCol.JitMethods);
				r.JitMs += frames.Get(i, FrameCol.JitSpan) / SpanTicksPerMs;
				r.JitMainMs += jitMainMs;
				r.LockContentions += frames.Get(i, FrameCol.LockContentions);
				r.BlockingLoadCount += loads;
				r.BlockingLoadMs += loadMs;
				r.MaxNpcs = Math.Max(r.MaxNpcs, (int)frames.Get(i, FrameCol.Npcs));
				r.MaxProjectiles = Math.Max(r.MaxProjectiles, (int)frames.Get(i, FrameCol.Projectiles));
				r.MaxDusts = Math.Max(r.MaxDusts, (int)frames.Get(i, FrameCol.Dusts));
				r.MaxGores = Math.Max(r.MaxGores, (int)frames.Get(i, FrameCol.Gores));
				r.MaxItems = Math.Max(r.MaxItems, (int)frames.Get(i, FrameCol.Items));
				r.MaxAiCalls = Math.Max(r.MaxAiCalls, (int)frames.Get(i, FrameCol.AiCalls));
				aiSum += frames.Get(i, FrameCol.AiCalls);

				// Draw-only frames would make every update phase look like an excess of the bad frames.
				bool isBad = busyTicks > badTicks;
				bool isNormal = !isBad && updates > 0;
				double workTicks = busyTicks;
				double[] group = isBad ? bad : isNormal ? normal : null;
				for (int p = 0; p < phaseCount; p++) {
					int ticks = frames.PhaseTicks(i, p);
					all[p] += ticks;
					if (group != null)
						group[p] += ticks;
					if (phases[p].Group == PhaseGroup.Outside && !phases[p].IsIdle)
						workTicks += ticks;
				}
				if (isBad) {
					r.BadFrames++;
					busyBad += busyTicks;
					updateBad += frames.Get(i, FrameCol.UpdateTicks);
					drawBad += frames.Get(i, FrameCol.DrawTicks);
				}
				else {
					if (workTicks > badTicks)
						r.SlowOutsideFrames++;
					if (isNormal)
						r.NormalFrames++;
				}
				AddOverlap(ref r.Gc, isBad, isNormal, gcMs > 0, gcMs);
				AddOverlap(ref r.Jit, isBad, isNormal, jitMainMs >= JitOverlapMs, jitMainMs);
				AddOverlap(ref r.BlockingLoads, isBad, isNormal, loads > 0, loadMs);
			}

			if (frames.Count > 0)
				r.RecorderMeanMs = recorderSum / frames.Count;
			AddSeconds(r, seconds, frequency);
			r.Phases = new PhaseStat[phaseCount];
			if (r.Frames == 0)
				return r;

			Array.Sort(busy, 0, r.Frames);
			Array.Sort(intervals, 0, intervalCount);
			r.BusyMean = busySum * toMs / r.Frames;
			r.BusyMedian = Stats.Median(busy, r.Frames);
			r.BusyP99 = Stats.Percentile(busy, r.Frames, 99);
			r.BusyWorst1 = Stats.WorstMean(busy, r.Frames, 0.01);
			r.BusyMax = busy[r.Frames - 1];
			r.IntervalMedian = Stats.Median(intervals, intervalCount);
			r.IntervalP99 = Stats.Percentile(intervals, intervalCount, 99);
			r.IntervalWorst1 = Stats.WorstMean(intervals, intervalCount, 0.01);
			r.UpdateMean = updateSum * toMs / r.Frames;
			r.DrawMean = drawSum * toMs / r.Frames;
			r.MeanAiCalls = aiSum / r.Frames;

			r.Seconds = intervalSum / frequency;
			r.Updates = updatesWithInterval;
			r.ExpectedUpdates = r.Seconds * 60.0;
			if (intervalSum > 0) {
				r.GameSpeed = updatesWithInterval / r.ExpectedUpdates;
				r.BusyShare = busyWithInterval / intervalSum;
			}

			r.HasDelta = r.BadFrames > 0 && r.NormalFrames > 0;
			if (r.BadFrames > 0) {
				r.BadBusyMean = busyBad * toMs / r.BadFrames;
				r.UpdateBad = updateBad * toMs / r.BadFrames;
				r.DrawBad = drawBad * toMs / r.BadFrames;
			}
			double unattributed = 0;
			for (int p = 0; p < phaseCount; p++) {
				var stat = new PhaseStat { Phase = p, AllMs = all[p] * toMs / r.Frames };
				if (r.BadFrames > 0)
					stat.BadMs = bad[p] * toMs / r.BadFrames;
				if (r.NormalFrames > 0)
					stat.NormalMs = normal[p] * toMs / r.NormalFrames;
				if (r.HasDelta)
					stat.DeltaMs = stat.BadMs - stat.NormalMs;
				r.Phases[p] = stat;
				if (phases[p].IsRemainder)
					unattributed += r.BadFrames > 0 ? stat.BadMs : stat.AllMs;
			}
			double busyBase = r.BadFrames > 0 ? r.BadBusyMean : r.BusyMean;
			r.UnattributedShare = busyBase > 0 ? unattributed / busyBase : 0;

			FinishOverlap(ref r.Gc, r);
			FinishOverlap(ref r.Jit, r);
			FinishOverlap(ref r.BlockingLoads, r);
			return r;
		}

		/// <summary>Phases ordered by what they add to bad frames, or by plain size when there is no baseline.</summary>
		public static int[] OrderByImpact(FrameReport report, PhaseDef[] phases, bool outsideRoots)
		{
			int n = 0;
			var order = new int[phases.Length];
			for (int p = 0; p < phases.Length; p++)
				if (phases[p].Group == PhaseGroup.Outside == outsideRoots)
					order[n++] = p;
			Array.Resize(ref order, n);
			var keys = new double[n];
			for (int i = 0; i < n; i++) {
				PhaseStat s = report.Phases[order[i]];
				keys[i] = -(report.HasDelta ? s.DeltaMs : report.BadFrames > 0 ? s.BadMs : s.AllMs);
			}
			Array.Sort(keys, order);
			return order;
		}

		private static void AddSeconds(FrameReport r, SecondsBuffer seconds, double frequency)
		{
			if (seconds == null)
				return;
			double mainSpan = 0, mainTicks = 0, processSpan = 0, processTicks = 0;
			for (int i = 0; i < seconds.Count; i++) {
				if (seconds.MainCpuSpan[i] >= 0) {
					mainSpan += seconds.MainCpuSpan[i];
					mainTicks += seconds.SpanTicks[i];
				}
				if (seconds.ProcessCpuSpan[i] >= 0) {
					processSpan += seconds.ProcessCpuSpan[i];
					processTicks += seconds.SpanTicks[i];
				}
				r.WorkingSetMaxBytes = Math.Max(r.WorkingSetMaxBytes, seconds.WorkingSet[i]);
			}
			if (mainTicks > 0)
				r.MainCpuShare = mainSpan / 1e7 / (mainTicks / frequency);
			if (processTicks > 0)
				r.ProcessCpuCores = processSpan / 1e7 / (processTicks / frequency);
		}

		private static void AddOverlap(ref OverlapStat s, bool isBad, bool isNormal, bool hit, double ms)
		{
			if (isBad) {
				s.BadMeanMs += ms;
				if (hit)
					s.BadFrames++;
			}
			else if (isNormal) {
				s.NormalMeanMs += ms;
				if (hit)
					s.NormalFrames++;
			}
		}

		private static void FinishOverlap(ref OverlapStat s, FrameReport r)
		{
			s.BadMeanMs = r.BadFrames > 0 ? s.BadMeanMs / r.BadFrames : 0;
			s.NormalMeanMs = r.NormalFrames > 0 ? s.NormalMeanMs / r.NormalFrames : 0;
		}
	}
}
