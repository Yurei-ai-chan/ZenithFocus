using System;
using ZenithFocus.Shared;
using static SharedTests.Check;

namespace SharedTests
{
	/// <summary>All with a fake clock, so every expected value is worked out by hand.</summary>
	internal static class TimerTests
	{
		public static void Run()
		{
			Check.Run("timer: nested self time", Nested);
			Check.Run("timer: same phase twice adds up", Repeated);
			Check.Run("timer: recursion into the same phase", Recursion);
			Check.Run("timer: exception skips an end callback", LostEnd);
			Check.Run("timer: end callback without a begin", LostBegin);
			Check.Run("timer: exit of an already dropped mark", StaleMark);
			Check.Run("timer: phases left open at the end of the frame", LeftOpen);
			Check.Run("timer: next frame starts clean after a mismatch", RecoversNextFrame);
			Check.Run("timer: deeper than the stack", TooDeep);
			Check.Run("timer: end callback closes phases opened inside it", EndClosesInner);
			Check.Run("timer: base phase switch splits waiting from work", BaseSwitch);
			Check.Run("timer: nested root counted once", NestedRoot);
			Check.Run("timer: random sequences always add up to the total", RandomSum);
		}

		private static long Sum(PhaseTimer t)
		{
			long sum = 0;
			for (int i = 0; i < t.PhaseCount; i++)
				sum += t.SelfTicks(i);
			return sum;
		}

		private static void Nested()
		{
			var t = new PhaseTimer(4, 1);
			t.BeginFrame(100, 0);
			int a = t.EnterRoot(1, 0, 110);
			int b = t.Enter(2, 115);
			int c = t.Enter(3, 118);
			t.Exit(c, 125);
			t.Exit(b, 130);
			t.ExitRoot(a, 0, 150);
			t.EndFrame(155);
			Equal(15L, t.SelfTicks(0), "outside");
			Equal(25L, t.SelfTicks(1), "outer self");
			Equal(8L, t.SelfTicks(2), "middle self");
			Equal(7L, t.SelfTicks(3), "inner self");
			Equal(40L, t.RootTicks(0), "root inclusive");
			Equal(55L, Sum(t), "sum");
			Equal(0, t.Mismatches, "mismatches");
		}

		private static void Repeated()
		{
			var t = new PhaseTimer(2, 1);
			t.BeginFrame(0, 0);
			t.Exit(t.Enter(1, 10), 15);
			t.Exit(t.Enter(1, 20), 28);
			t.EndFrame(30);
			Equal(13L, t.SelfTicks(1), "phase");
			Equal(17L, t.SelfTicks(0), "outside");
		}

		private static void Recursion()
		{
			var t = new PhaseTimer(2, 1);
			t.BeginFrame(0, 0);
			int a = t.Enter(1, 10);
			int b = t.Enter(1, 20);
			t.Exit(b, 30);
			t.Exit(a, 40);
			t.EndFrame(50);
			Equal(30L, t.SelfTicks(1), "no double counting");
			Equal(0, t.Mismatches, "mismatches");
		}

		private static void LostEnd()
		{
			// Pre callback of phase 2 ran, then an exception escaped to the root's finally block.
			var t = new PhaseTimer(4, 1);
			t.BeginFrame(0, 0);
			int root = t.EnterRoot(1, 0, 10);
			t.Enter(2, 20);
			t.ExitRoot(root, 0, 50);
			Equal(1, t.Depth, "unwound to the base");
			int next = t.Enter(3, 60);
			t.Exit(next, 65);
			t.EndFrame(70);
			Equal(10L, t.SelfTicks(1), "root self");
			Equal(30L, t.SelfTicks(2), "the open phase keeps the time until the unwind");
			Equal(5L, t.SelfTicks(3), "the next phase is measured normally");
			Equal(25L, t.SelfTicks(0), "outside");
			Equal(40L, t.RootTicks(0), "root inclusive");
			Equal(1, t.Mismatches, "counted once");
		}

		private static void LostBegin()
		{
			var t = new PhaseTimer(3, 1);
			t.BeginFrame(0, 0);
			int root = t.Enter(1, 10);
			t.ExitPhase(2, 20);
			Equal(2, t.Depth, "nothing was popped");
			t.Exit(root, 30);
			t.EndFrame(40);
			Equal(20L, t.SelfTicks(1), "root keeps its time");
			Equal(0L, t.SelfTicks(2), "phase never opened");
			Equal(1, t.Mismatches, "counted");
		}

		private static void StaleMark()
		{
			var t = new PhaseTimer(3, 1);
			t.BeginFrame(0, 0);
			int outer = t.Enter(1, 10);
			int inner = t.Enter(2, 20);
			t.Exit(outer, 30);
			t.Exit(inner, 40);
			t.EndFrame(50);
			Equal(10L, t.SelfTicks(1), "outer");
			Equal(10L, t.SelfTicks(2), "inner");
			Equal(30L, t.SelfTicks(0), "outside");
			Equal(2, t.Mismatches, "one for the early exit, one for the stale one");
		}

		private static void LeftOpen()
		{
			var t = new PhaseTimer(3, 1);
			t.BeginFrame(0, 0);
			t.Enter(1, 10);
			t.Enter(2, 20);
			t.EndFrame(40);
			Equal(1, t.Mismatches, "counted");
			Equal(1, t.Depth, "reset");
			Equal(40L, Sum(t), "sum");
		}

		private static void RecoversNextFrame()
		{
			var t = new PhaseTimer(3, 1);
			t.BeginFrame(0, 0);
			t.EnterRoot(1, 0, 10);
			t.EndFrame(40);
			t.BeginFrame(100, 0);
			Equal(0, t.Mismatches, "cleared");
			int root = t.EnterRoot(1, 0, 105);
			t.ExitRoot(root, 0, 120);
			t.EndFrame(130);
			Equal(15L, t.SelfTicks(1), "phase");
			Equal(15L, t.RootTicks(0), "root is not stuck open");
			Equal(15L, t.SelfTicks(0), "outside");
			Equal(0, t.Mismatches, "clean");
		}

		private static void TooDeep()
		{
			var t = new PhaseTimer(3, 1);
			t.BeginFrame(0, 0);
			var marks = new int[PhaseTimer.MaxDepth + 5];
			long now = 0;
			for (int i = 0; i < marks.Length; i++)
				marks[i] = t.Enter(i < PhaseTimer.MaxDepth - 1 ? 1 : 2, ++now);
			for (int i = marks.Length - 1; i >= 0; i--)
				t.Exit(marks[i], ++now);
			t.EndFrame(++now);
			Equal(1, t.Depth, "balanced");
			Equal(0L, t.SelfTicks(2), "time past the limit stays with the enclosing phase");
			Equal(2L, t.SelfTicks(0), "outside");
			Equal(now, Sum(t), "sum");
			Equal(6, t.Mismatches, "each entry past the limit is reported");
		}

		private static void EndClosesInner()
		{
			var t = new PhaseTimer(4, 1);
			t.BeginFrame(0, 0);
			t.Enter(1, 10);
			t.Enter(2, 20);
			t.Enter(3, 30);
			t.ExitPhase(2, 45);
			Equal(2, t.Depth, "back inside the first phase");
			t.ExitPhase(1, 50);
			t.EndFrame(60);
			Equal(15L, t.SelfTicks(1), "outer");
			Equal(10L, t.SelfTicks(2), "middle");
			Equal(15L, t.SelfTicks(3), "inner");
			Equal(1, t.Mismatches, "only the skipped one");
		}

		private static void BaseSwitch()
		{
			var t = new PhaseTimer(3, 1);
			t.BeginFrame(0, 2);
			t.SetBase(0, 100);
			int root = t.Enter(1, 100);
			t.SetBase(0, 110);
			t.Exit(root, 130);
			t.EndFrame(135);
			Equal(100L, t.SelfTicks(2), "waiting");
			Equal(30L, t.SelfTicks(1), "work is not cut by a switch inside it");
			Equal(5L, t.SelfTicks(0), "outside");
		}

		private static void NestedRoot()
		{
			var t = new PhaseTimer(2, 2);
			t.BeginFrame(0, 0);
			int a = t.EnterRoot(1, 1, 10);
			int b = t.EnterRoot(1, 1, 20);
			t.ExitRoot(b, 1, 30);
			t.ExitRoot(a, 1, 40);
			t.EndFrame(50);
			Equal(30L, t.RootTicks(1), "inclusive");
			Equal(0L, t.RootTicks(0), "other root");
		}

		private static void RandomSum()
		{
			var random = new Random(12345);
			var t = new PhaseTimer(6, 1);
			var marks = new int[8];
			bool ok = true;
			for (int frame = 0; frame < 2000; frame++) {
				long start = random.Next(1000), now = start;
				t.BeginFrame(now, 0);
				for (int step = 0; step < 60; step++) {
					now += random.Next(20);
					switch (random.Next(4)) {
						case 0:
						case 1:
							marks[random.Next(marks.Length)] = t.Enter(random.Next(1, 6), now);
							break;
						case 2:
							t.Exit(marks[random.Next(marks.Length)], now);
							break;
						default:
							t.ExitPhase(random.Next(1, 6), now);
							break;
					}
				}
				now += 3;
				t.EndFrame(now);
				ok &= Sum(t) == now - start && t.Depth == 1;
			}
			True(ok, "sum of self times equals the frame length");
		}
	}
}
