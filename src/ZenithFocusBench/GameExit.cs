using System.Reflection;
using Terraria;

namespace ZenithFocusBench
{
	/// <summary>Leaves the way the menu buttons do: finish the recording, save and quit the world, then close the game.</summary>
	internal static class GameExit
	{
		// What the menu's own exit button sets; not public.
		private static readonly FieldInfo s_quit = typeof(Main).GetField("GameAskedToQuit", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);

		private static bool s_requested;

		public static void Request()
		{
			s_requested = true;
			Recorder.Attention = true;
		}

		public static void Reset() => s_requested = false;

		public static void OnFrameBoundary()
		{
			if (!s_requested)
				return;
			Recorder.Attention = true;
			if (Recorder.State != RecorderState.Idle) {
				Recorder.TryStop(StopReason.Request);
				return;
			}
			s_requested = false;
			if (Main.gameMenu)
				Quit();
			else
				WorldGen.SaveAndQuit(Quit);
		}

		private static void Quit()
		{
			if (s_quit != null)
				s_quit.SetValue(null, true);
			else
				Main.instance.Exit();
		}
	}
}
