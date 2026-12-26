using ZenithFocus.Shared;
using static SharedTests.Check;

namespace SharedTests
{
	internal static class BufferTests
	{
		public static void Run()
		{
			Check.Run("buffer: a full buffer drops rows and says so", Full);
			Check.Run("buffer: reset forgets everything", Reset);
			Check.Run("buffer: very long phases are clamped, not wrapped", Clamp);
			Check.Run("buffer: seconds stop at capacity", Seconds);
		}

		private static PhaseTimer Timer(long phase1)
		{
			var t = new PhaseTimer(2, 1);
			t.BeginFrame(0, 0);
			t.Exit(t.Enter(1, 5), 5 + phase1);
			t.EndFrame(5 + phase1);
			return t;
		}

		private static void Full()
		{
			var b = new FrameBuffer(3, 2);
			for (int i = 0; i < 3; i++) {
				b.Row[FrameCol.StartTicks] = 100 + i;
				b.Row[FrameCol.AllocMain] = long.MaxValue - i;
				True(b.Commit(Timer(10 + i)), "row " + i);
				True(!b.Dropped, "nothing dropped yet");
			}
			True(b.IsFull, "full");
			b.Row[FrameCol.StartTicks] = 999;
			True(!b.Commit(Timer(99)), "rejected");
			True(b.Dropped, "flag");
			Equal(3, b.Count, "count");
			Equal(102L, b.Get(2, FrameCol.StartTicks), "last row intact");
			Equal(long.MaxValue - 2, b.Get(2, FrameCol.AllocMain), "64 bit value");
			Equal(12, b.PhaseTicks(2, 1), "phase of the last row");
			Equal(5, b.PhaseTicks(0, 0), "phase of the first row");
		}

		private static void Reset()
		{
			var b = new FrameBuffer(1, 2);
			b.Commit(Timer(10));
			b.Commit(Timer(10));
			b.Reset();
			Equal(0, b.Count, "count");
			True(!b.Dropped && !b.IsFull, "flags");
			Equal(0, b.PhaseTicks(0, 1), "old data gone");
		}

		private static void Clamp()
		{
			var b = new FrameBuffer(1, 2);
			b.Commit(Timer(5_000_000_000));
			Equal(int.MaxValue, b.PhaseTicks(0, 1), "clamped");
		}

		private static void Seconds()
		{
			var s = new SecondsBuffer(2);
			s.Add(1, 1, 1, 1, 1);
			s.Add(2, 1, 1, 1, 1);
			s.Add(3, 1, 1, 1, 1);
			Equal(2, s.Count, "count");
			Equal(2L, s.TimeTicks[1], "last");
		}
	}
}
