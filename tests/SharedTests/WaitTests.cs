using System.Linq;
using ZenithFocusBench;
using static SharedTests.Check;

namespace SharedTests
{
	/// <summary>Waits of the control channel, with a made up world and clock.</summary>
	internal static class WaitTests
	{
		public static void Run()
		{
			Check.Run("wait: numbers of updates", Numbers);
			Check.Run("wait: seconds do not look at the world", Seconds);
			Check.Run("wait: the same moment at every speed", EverySpeed);
			Check.Run("wait: from the mark on", FromMark);
			Check.Run("wait: always comes to an end", AlwaysEnds);
		}

		private static void Numbers()
		{
			Equal("420 1 0 0 0 0 0 0 0", string.Join(" ", new[] { "420u", "1U", "0u", "420", "u", "", "-5u", "4 u", "99999999999u" }.Select(text => GameWait.TryParseUpdates(text, out int updates) ? updates : 0)), "values");
			foreach (string text in new[] { "wait:", "wait:u", "wait:@", "wait:@12", "wait:-3", "wait:x", "wait:1e3", "wait:0u", "wait:99999" }) {
				Equal(null, GameWait.Parse(text, 5, 5, 0, out string problem), text);
				Equal("wrong_wait", problem, text);
			}
		}

		private static void Seconds()
		{
			GameWait wait = GameWait.Parse("wait:2.5", 0, null, 1000, out _);
			Equal(false, wait.IsOver(9999, 3499, false, out _), "too early");
			Equal(true, wait.IsOver(0, 3500, false, out string problem), "over");
			Equal(null, problem, "fine");
		}

		/// <summary>Returns at which update it was over, or the problem.</summary>
		private static string Play(GameWait wait, uint now, long ms, int updatesPerFrame, int msPerFrame)
		{
			for (int frame = 0; frame < 100_000; frame++) {
				if (wait.IsOver(now, ms, true, out string problem))
					return problem ?? now.ToString();
				now = unchecked(now + (uint)updatesPerFrame);
				ms += msPerFrame;
			}
			return "never";
		}

		private static void EverySpeed()
		{
			foreach (int ms in new[] { 4, 17, 50, 120 })
				Equal("1360", Play(GameWait.Parse("wait:1260u", 100, null, 5, out _), 100, 5, 1, ms), ms + " ms for an update");
			// Several updates in one frame: the first moment between two frames after that.
			Equal("1363", Play(GameWait.Parse("wait:1261u", 100, null, 5, out _), 100, 5, 3, 50), "three in a frame");
			Equal("4", Play(GameWait.Parse("wait:10u", uint.MaxValue - 5, null, 0, out _), uint.MaxValue - 5, 0, 1, 17), "the counter starts again at zero");
		}

		private static void FromMark()
		{
			Equal("1360", Play(GameWait.Parse("wait:@1260u", 700, 100, 0, out _), 700, 0, 1, 17), "what is left");
			Equal("1360", Play(GameWait.Parse("wait:@1260u", 1360, 100, 0, out _), 1360, 0, 1, 17), "just in time");
			Equal(null, GameWait.Parse("wait:@1260u", 1397, 100, 0, out string problem), "too late");
			Equal("too_late_by_37u", problem, "too late");
			Equal(null, GameWait.Parse("wait:@1260u", 1397, null, 0, out problem), "no mark");
			Equal("no_mark", problem, "no mark");
		}

		private static void AlwaysEnds()
		{
			GameWait wait = GameWait.Parse("wait:1260u", 100, null, 0, out _);
			Equal(true, wait.IsOver(200, 1000, false, out string problem), "in the menu");
			Equal("world_closed", problem, "in the menu");
			Equal("world_stands_still", Play(GameWait.Parse("wait:1260u", 100, null, 0, out _), 100, 0, 0, 17), "paused from the start");
			wait = GameWait.Parse("wait:1260u", 100, null, 0, out _);
			Equal(false, wait.IsOver(101, 9_000, true, out _), "it moves again");
			Equal(false, wait.IsOver(101, 18_999, true, out _), "a short pause");
			Equal(true, wait.IsOver(101, 19_000, true, out problem), "a long one");
			Equal("world_stands_still", problem, "a long one");
			Equal("timeout", Play(GameWait.Parse("wait:1260u", 100, null, 0, out _), 100, 0, 1, 200), "far too slow");
		}
	}
}
