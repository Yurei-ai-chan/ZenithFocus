using System;

namespace ZenithFocus.Shared
{
	/// <summary>Column indexes of <see cref="FrameBuffer"/>. "Ticks" are Stopwatch ticks, "Span" are 100 ns TimeSpan ticks.</summary>
	public static class FrameCol
	{
		public const int StartTicks = 0;
		/// <summary>From the start of the previous frame to the start of this one; 0 when unknown.</summary>
		public const int IntervalTicks = 1;
		public const int TotalTicks = 2;
		public const int UpdateTicks = 3;
		public const int DrawTicks = 4;
		public const int RecorderTicks = 5;
		public const int Updates = 6;
		public const int Flags = 7;
		public const int Mismatches = 8;
		public const int GcPauseSpan = 9;
		public const int Gc0 = 10;
		public const int Gc1 = 11;
		public const int Gc2 = 12;
		public const int AllocMain = 13;
		public const int AllocAll = 14;
		public const int JitMethods = 15;
		public const int JitSpan = 16;
		public const int JitMainSpan = 17;
		public const int LockContentions = 18;
		public const int BlockingLoads = 19;
		public const int BlockingLoadSpan = 20;
		public const int Npcs = 21;
		public const int Projectiles = 22;
		public const int Dusts = 23;
		public const int Gores = 24;
		public const int Items = 25;
		public const int AiCalls = 26;
		public const int Count = 27;
	}

	public static class FrameFlag
	{
		public const int Menu = 1;
		public const int Paused = 2;
		public const int Unfocused = 4;
		public const int FixedStep = 8;
		public const int DetailSampled = 16;
	}

	/// <summary>One row per frame in flat arrays, allocated once. Integers only, so sums stay exact.</summary>
	public sealed class FrameBuffer
	{
		private readonly long[] _columns;
		private readonly int[] _phases;

		public FrameBuffer(int capacity, int phaseCount)
		{
			Capacity = capacity;
			PhaseCount = phaseCount;
			_columns = new long[capacity * FrameCol.Count];
			_phases = new int[capacity * phaseCount];
			Row = new long[FrameCol.Count];
		}

		public int Capacity { get; }

		public int PhaseCount { get; }

		public int Count { get; private set; }

		public bool IsFull => Count >= Capacity;

		/// <summary>True once a row had to be dropped because the buffer was full.</summary>
		public bool Dropped { get; private set; }

		/// <summary>Fill this, then call <see cref="Commit"/>.</summary>
		public long[] Row { get; }

		/// <summary>Also touches every page, so the first recorded frames do not pay for page faults.</summary>
		public void Reset()
		{
			Array.Clear(_columns, 0, _columns.Length);
			Array.Clear(_phases, 0, _phases.Length);
			Array.Clear(Row, 0, Row.Length);
			Count = 0;
			Dropped = false;
		}

		public bool Commit(PhaseTimer timer)
		{
			if (Count >= Capacity) {
				Dropped = true;
				return false;
			}
			Array.Copy(Row, 0, _columns, Count * FrameCol.Count, FrameCol.Count);
			int offset = Count * PhaseCount;
			for (int i = 0; i < PhaseCount; i++) {
				long ticks = timer.SelfTicks(i);
				_phases[offset + i] = ticks > int.MaxValue ? int.MaxValue : (int)ticks;
			}
			Count++;
			return true;
		}

		public long Get(int row, int column) => _columns[row * FrameCol.Count + column];

		public int PhaseTicks(int row, int phase) => _phases[row * PhaseCount + phase];

		public bool Has(int row, int flag) => (Get(row, FrameCol.Flags) & flag) != 0;
	}

	/// <summary>One row per second, written by the sampler thread.</summary>
	public sealed class SecondsBuffer
	{
		public SecondsBuffer(int capacity)
		{
			TimeTicks = new long[capacity];
			SpanTicks = new long[capacity];
			MainCpuSpan = new long[capacity];
			ProcessCpuSpan = new long[capacity];
			WorkingSet = new long[capacity];
		}

		/// <summary>Stopwatch ticks at the end of the interval.</summary>
		public long[] TimeTicks { get; }

		/// <summary>Real length of the interval in Stopwatch ticks.</summary>
		public long[] SpanTicks { get; }

		/// <summary>CPU time in 100 ns units during the interval; -1 when it could not be read.</summary>
		public long[] MainCpuSpan { get; }

		public long[] ProcessCpuSpan { get; }

		public long[] WorkingSet { get; }

		public int Capacity => TimeTicks.Length;

		public int Count { get; private set; }

		public void Reset() => Count = 0;

		public void Add(long time, long span, long mainCpu, long processCpu, long workingSet)
		{
			int i = Count;
			if (i >= Capacity)
				return;
			TimeTicks[i] = time;
			SpanTicks[i] = span;
			MainCpuSpan[i] = mainCpu;
			ProcessCpuSpan[i] = processCpu;
			WorkingSet[i] = workingSet;
			Count = i + 1;
		}
	}
}
