using System;
using System.Globalization;
using Microsoft.Xna.Framework;
using Terraria.ModLoader;

namespace ZenithFocusBench
{
	internal sealed class BenchCommand : ModCommand
	{
		public override string Command => "stb";

		public override CommandType Type => CommandType.Chat;

		public override string Usage => "/stb start [label] [420u] | stop | status";

		public override string Description => ZenithFocusBench.Text("CommandDescription");

		// Labels keep their upper case letters.
		public override bool IsCaseSensitive => true;

		public override void Action(CommandCaller caller, string input, string[] args)
		{
			switch (args.Length == 0 ? "" : args[0].ToLowerInvariant()) {
				case "start":
					// The last word may be the length, in updates of the world.
					bool limited = GameWait.TryParseUpdates(args[^1], out int updates);
					string problem = Recorder.TryStart(ZenithFocusBench.ManualScene, string.Join(' ', args, 1, args.Length - (limited ? 2 : 1)), updates);
					if (problem == null && limited)
						caller.Reply(ZenithFocusBench.Text("StartedForUpdates", updates), Color.LightGreen);
					else
						Report(caller, problem, "Started");
					break;
				case "stop":
					Report(caller, Recorder.TryStop(StopReason.Request), "Stopping");
					break;
				case "status":
					Status(caller);
					break;
				default:
					throw new UsageException(ZenithFocusBench.Text("Usage"), Color.Yellow);
			}
		}

		private static void Report(CommandCaller caller, string problem, string success)
		{
			if (problem == null)
				caller.Reply(ZenithFocusBench.Text(success), Color.LightGreen);
			else
				caller.Reply(ZenithFocusBench.Text(problem), Color.Orange);
		}

		private static void Status(CommandCaller caller)
		{
			string state = ZenithFocusBench.Text("State" + Recorder.State);
			if (Recorder.State == RecorderState.Recording)
				state = ZenithFocusBench.Text("RecordingFor", Recorder.RecordingSeconds.ToString("0", CultureInfo.InvariantCulture), Recorder.RecordedFrames);
			caller.Reply(state);
			int installed = 0;
			foreach (var hook in PhaseHooks.Table)
				if (hook.Installed)
					installed++;
			caller.Reply(ZenithFocusBench.Text("HookCount", installed, PhaseHooks.Table.Count));
			caller.Reply(ZenithFocusBench.Text(DetailSampling.Enabled ? "DetailOn" : "DetailOff"));
			if (Recorder.LastFolder != null)
				caller.Reply(ZenithFocusBench.Text("LastRecording", Recorder.LastFolder));
		}
	}
}
