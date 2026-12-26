using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime;
using System.Threading;
using ZenithFocus.Shared;
using static SharedTests.Check;

namespace SharedTests
{
	/// <summary>Facts about the runtime that the recorder relies on.</summary>
	internal static class RuntimeTests
	{
		private static long _sink;

		public static void Run()
		{
			Check.Run("runtime: recording a frame allocates nothing", NoAllocation);
			Check.Run("runtime: reading the per-frame counters allocates nothing", CountersDoNotAllocate);
			Check.Run("runtime: the main thread is found among the process threads", ThreadId);
			Check.Run("runtime: calibration gives plausible numbers", Calibration);
		}

		private static void NoAllocation()
		{
			var timer = new PhaseTimer(36, 2);
			var buffer = new FrameBuffer(500, 36);
			OneFrame(timer, buffer);
			long before = GC.GetAllocatedBytesForCurrentThread();
			for (int i = 0; i < 1000; i++)
				OneFrame(timer, buffer);
			long after = GC.GetAllocatedBytesForCurrentThread();
			Equal(0L, after - before, "bytes, also once the buffer is full");
			True(buffer.Dropped, "the full case was covered");
		}

		private static void OneFrame(PhaseTimer timer, FrameBuffer buffer)
		{
			timer.BeginFrame(Stopwatch.GetTimestamp(), 0);
			int root = timer.EnterRoot(1, 0, Stopwatch.GetTimestamp());
			timer.Enter(2, Stopwatch.GetTimestamp());
			timer.ExitPhase(2, Stopwatch.GetTimestamp());
			timer.ExitPhase(3, Stopwatch.GetTimestamp());
			timer.ExitRoot(root, 0, Stopwatch.GetTimestamp());
			timer.EndFrame(Stopwatch.GetTimestamp());
			buffer.Row[FrameCol.UpdateTicks] = timer.RootTicks(0);
			buffer.Commit(timer);
		}

		private static void CountersDoNotAllocate()
		{
			ReadCounters();
			long before = GC.GetAllocatedBytesForCurrentThread();
			long start = Stopwatch.GetTimestamp();
			for (int i = 0; i < 1000; i++)
				ReadCounters();
			double us = (Stopwatch.GetTimestamp() - start) * 1e6 / Stopwatch.Frequency / 1000;
			Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before, "bytes");
			Console.WriteLine("      counters cost " + us.ToString("0.00") + " us per frame");
			True(us < 50, "cheap enough");
		}

		private static void ReadCounters()
		{
			_sink ^= GC.GetTotalPauseDuration().Ticks;
			_sink ^= GC.CollectionCount(0) ^ GC.CollectionCount(1) ^ GC.CollectionCount(2);
			_sink ^= GC.GetAllocatedBytesForCurrentThread() ^ GC.GetTotalAllocatedBytes(false);
			_sink ^= JitInfo.GetCompiledMethodCount(false) ^ JitInfo.GetCompilationTime(false).Ticks ^ JitInfo.GetCompilationTime(true).Ticks;
			_sink ^= Monitor.LockContentionCount;
		}

		private static void ThreadId()
		{
			PropertyInfo property = typeof(Thread).GetProperty("CurrentOSThreadId", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
			True(property != null, "property exists on this runtime");
			if (property == null)
				return;
			long id = Convert.ToInt64(property.GetValue(null));
			ProcessThread found = null;
			using Process process = Process.GetCurrentProcess();
			foreach (ProcessThread thread in process.Threads)
				if (thread.Id == id)
					found = thread;
			True(found != null, "listed");
			if (found == null)
				return;
			TimeSpan before = found.TotalProcessorTime;
			long until = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 5;
			while (Stopwatch.GetTimestamp() < until)
				_sink++;
			double ms = (found.TotalProcessorTime - before).TotalMilliseconds;
			Console.WriteLine("      200 ms of spinning showed up as " + ms.ToString("0") + " ms of cpu time");
			True(ms > 100, "the same object keeps reporting fresh values");
		}

		private static void Calibration()
		{
			double timestamp = ClockCalibration.TimestampNs(), pair = ClockCalibration.PhasePairNs();
			Console.WriteLine("      timestamp " + timestamp.ToString("0.0") + " ns, enter+exit " + pair.ToString("0.0") + " ns");
			True(timestamp > 0 && timestamp < 5000, "timestamp");
			True(pair > timestamp && pair < 20000, "pair");
		}
	}
}
