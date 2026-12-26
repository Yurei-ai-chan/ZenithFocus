using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using ZenithFocus.Shared;

namespace ZenithFocusBench
{
	/// <summary>Once per second, on its own thread: how much CPU time the main thread and the whole game really got.</summary>
	internal sealed class Sampler
	{
		private const int PeriodMs = 1000;

		private readonly SecondsBuffer _buffer;
		private readonly long _mainThreadId;
		private readonly SystemLoad _before;
		private readonly ManualResetEventSlim _stop = new(false);
		private readonly Thread _thread;
		private long _start;

		/// <param name="before">From <see cref="LookAround"/>, before the recording begins.</param>
		public Sampler(SecondsBuffer buffer, long mainThreadId, SystemLoad before)
		{
			_before = before;
			_buffer = buffer;
			_mainThreadId = mainThreadId;
			_thread = new Thread(Run) { IsBackground = true, Name = "ZenithFocusBench sampler" };
		}

		/// <summary>Valid once <see cref="Stop"/> has returned.</summary>
		public string Source { get; private set; } = "unavailable";

		/// <summary>As <see cref="Source"/>.</summary>
		public ComputerLoad ComputerLoad { get; private set; }

		public void Start(long start)
		{
			_start = start;
			_thread.Start();
		}

		public void Stop()
		{
			_stop.Set();
			if (_thread.ThreadState.HasFlag(System.Threading.ThreadState.Unstarted))
				return;
			_thread.Join(TimeSpan.FromSeconds(5));
		}

		private void Run()
		{
			Sample();
			// The last frame is recorded by now: only then the writer calls Stop.
			ComputerLoad = SystemLoad.Between(_before, LookAround());
		}

		/// <summary>Never while frames count: it lists all processes, and keeps one core busy for some milliseconds.</summary>
		public static SystemLoad LookAround()
		{
			try {
				return SystemLoad.Look();
			}
			catch (Exception e) {
				ZenithFocusBench.Warn("Could not see what else the computer does: " + ZenithFocusBench.Describe(e));
				return null;
			}
		}

		private void Sample()
		{
			try {
				using Process process = Process.GetCurrentProcess();
				ProcessThread main = FindMainThread(process);
				Dictionary<int, TimeSpan> threads = main == null ? new Dictionary<int, TimeSpan>() : null;
				if (threads != null)
					BusiestThread(process, threads);
				Source = main != null ? "main_thread" : "busiest_thread";

				long last = Stopwatch.GetTimestamp();
				TimeSpan lastMain = main?.TotalProcessorTime ?? TimeSpan.Zero;
				TimeSpan lastProcess = process.TotalProcessorTime;
				bool stopping;
				do {
					stopping = _stop.Wait(PeriodMs);
					long now = Stopwatch.GetTimestamp();
					// A short leftover would only add noise: the system counts CPU time in steps of about 16 ms.
					if (stopping && now - last < Stopwatch.Frequency / 2)
						break;
					long mainSpan = -1, processSpan = -1;
					try {
						if (main != null) {
							TimeSpan current = main.TotalProcessorTime;
							mainSpan = (current - lastMain).Ticks;
							lastMain = current;
						}
						else {
							mainSpan = BusiestThread(process, threads);
						}
						TimeSpan total = process.TotalProcessorTime;
						processSpan = (total - lastProcess).Ticks;
						lastProcess = total;
					}
					catch (Exception) {
						// The cell stays empty.
					}
					_buffer.Add(now - _start, now - last, mainSpan, processSpan, Environment.WorkingSet);
					last = now;
				} while (!stopping);
			}
			catch (Exception e) {
				Source = "unavailable";
				ZenithFocusBench.Warn("CPU time sampling stopped: " + ZenithFocusBench.Describe(e));
			}
		}

		private ProcessThread FindMainThread(Process process)
		{
			if (_mainThreadId == 0)
				return null;
			try {
				foreach (ProcessThread thread in process.Threads) {
					if (thread.Id != _mainThreadId)
						continue;
					_ = thread.TotalProcessorTime;
					return thread;
				}
			}
			catch (Exception) {
				// Fall back to the busiest thread.
			}
			return null;
		}

		private static long BusiestThread(Process process, Dictionary<int, TimeSpan> last)
		{
			long best = 0;
			process.Refresh();
			foreach (ProcessThread thread in process.Threads) {
				try {
					TimeSpan total = thread.TotalProcessorTime;
					if (last.TryGetValue(thread.Id, out TimeSpan before))
						best = Math.Max(best, (total - before).Ticks);
					last[thread.Id] = total;
				}
				catch (Exception) {
					// The thread ended in between.
				}
			}
			return best;
		}
	}
}
