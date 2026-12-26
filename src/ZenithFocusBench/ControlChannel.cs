using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.Xna.Framework;
using ZenithFocus.Shared;
using Terraria;
using Terraria.ModLoader;

namespace ZenithFocusBench
{
	/// <summary>
	/// Development only, off unless STB_CONTROL names a folder. A thread watches that folder for cmd.txt, the main thread runs the
	/// commands between two frames, and the thread writes reply.json. Without a command the main thread does nothing at all.
	/// </summary>
	internal static class ControlChannel
	{
		private const int PollMs = 200;
		private const int ScreenshotTimeoutMs = 10000;

		private delegate bool CommandHandler(string input, CommandCaller caller);

		private static CommandHandler s_handleCommand;
		private static string s_folder;
		private static Thread s_thread;
		private static ManualResetEventSlim s_stop;
		private static volatile Batch s_batch;
		private static volatile bool s_exit;
		private static uint? s_mark;

		private sealed class Result
		{
			public string Command;
			public bool Ok = true;
			public string Error;
			public string File;
			public Status Status;
			public readonly List<string> Replies = new();
		}

		private sealed class Status
		{
			public string State;
			public bool Loading;
			public bool InWorld;
			public bool Paused;
			public bool Focused;
			public int MenuMode;
			public string World;
			public string Player;
			public int Npcs, Projectiles, Dusts, Gores, Items;
			public int Frames;
			public long Updates;
			public double UpdateMs, DrawMs, GameSpeed;
			public double RecordingSeconds;
			public int RecordedFrames;
			public bool Detailed;
			public string LastFolder;
		}

		private sealed class Batch
		{
			public Batch(string[] lines) => Lines = lines;

			public readonly string[] Lines;
			public readonly List<Result> Results = new();
			public readonly ManualResetEventSlim Done = new(false);
			public int Next;
			public bool Exit;
			// Main thread only.
			public Result Waiting;
			public long WaitUntil;
			public GameWait Wait;
		}

		private sealed class Caller : CommandCaller
		{
			private readonly Result _result;

			public Caller(Result result) => _result = result;

			public CommandType CommandType => CommandType.Chat;

			public Player Player => Main.LocalPlayer;

			public void Reply(string text, Color color = default)
			{
				foreach (string line in text.Split('\n'))
					_result.Replies.Add(ZenithFocusBench.Clean(line.TrimEnd('\r')));
			}
		}

		public static bool Enabled => s_folder != null;

		public static void Load(string folder)
		{
			try {
				Directory.CreateDirectory(folder);
			}
			catch (Exception e) {
				ZenithFocusBench.Warn("Control channel is off, its folder cannot be used: " + ZenithFocusBench.Describe(e));
				return;
			}
			// The same entry point the chat box uses; not public.
			MethodInfo handle = typeof(CommandLoader).GetMethod("HandleCommand", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
			s_handleCommand = handle == null ? null : (CommandHandler)Delegate.CreateDelegate(typeof(CommandHandler), handle, throwOnBindFailure: false);
			s_folder = folder;
			s_stop = new ManualResetEventSlim(false);
			s_thread = new Thread(Run) { IsBackground = true, Name = "ZenithFocusBench control" };
			s_thread.Start();
			ZenithFocusBench.Info("Control channel is on.");
		}

		public static void Unload()
		{
			s_stop?.Set();
			s_thread?.Join(TimeSpan.FromSeconds(5));
			s_thread = null;
			s_stop = null;
			s_handleCommand = null;
			s_folder = null;
			s_batch = null;
			s_exit = false;
			s_mark = null;
			Screenshot.Cancel();
		}

		// ---- Watcher thread ----

		private static void Run()
		{
			ManualResetEventSlim stop = s_stop;
			string folder = s_folder;
			string command = Path.Combine(folder, "cmd.txt"), reply = Path.Combine(folder, "reply.json"), temporary = Path.Combine(folder, "reply.tmp");
			DateTime handled = default;
			bool warned = false;
			while (!stop.Wait(PollMs)) {
				try {
					if (!File.Exists(command))
						continue;
					// Only matters when the file could not be deleted: never run the same commands twice.
					DateTime written = File.GetLastWriteTimeUtc(command);
					if (written == handled) {
						File.Delete(command);
						handled = default;
						continue;
					}
					string[] lines = ReadCommands(command);
					if (lines.Length == 0)
						continue;

					var batch = new Batch(lines);
					s_batch = batch;
					Recorder.Attention = true;
					while (!batch.Done.Wait(PollMs))
						if (stop.IsSet)
							return;

					using (FileStream stream = File.Create(temporary))
						WriteReply(stream, batch.Results);
					File.Move(temporary, reply, overwrite: true);
					handled = written;
					File.Delete(command);
					handled = default;
					if (batch.Exit) {
						s_exit = true;
						Recorder.Attention = true;
					}
				}
				catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
					// Usually the other side still has the file open; the next round tries again.
				}
				catch (Exception e) {
					if (!warned)
						ZenithFocusBench.Warn("Control channel problem: " + ZenithFocusBench.Describe(e));
					warned = true;
				}
			}
		}

		private static string[] ReadCommands(string path)
		{
			// Refusing to share makes this fail while the writer is not finished yet.
			using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
			using var reader = new StreamReader(stream, Encoding.UTF8);
			return reader.ReadToEnd().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
		}

		private static void WriteReply(Stream stream, List<Result> results)
		{
			using var w = new Utf8JsonWriter(stream, MetaJson.WriterOptions);
			w.WriteStartObject();
			w.WriteString("time", DateTime.Now.ToString("yyyy-MM-dd'T'HH:mm:ss.fff", CultureInfo.InvariantCulture));
			w.WriteStartArray("results");
			foreach (Result result in results) {
				w.WriteStartObject();
				w.WriteString("command", result.Command);
				w.WriteBoolean("ok", result.Ok);
				if (result.Error != null)
					w.WriteString("error", result.Error);
				if (result.File != null)
					w.WriteString("file", result.File);
				if (result.Status != null)
					WriteStatus(w, result.Status);
				w.WriteStartArray("replies");
				foreach (string reply in result.Replies)
					w.WriteStringValue(reply);
				w.WriteEndArray();
				w.WriteEndObject();
			}
			w.WriteEndArray();
			w.WriteEndObject();
		}

		private static void WriteStatus(Utf8JsonWriter w, Status s)
		{
			w.WriteStartObject("status");
			w.WriteString("state", s.State);
			w.WriteBoolean("recording", s.State == "recording");
			w.WriteNumber("recording_seconds", Math.Round(s.RecordingSeconds, 1));
			w.WriteNumber("recorded_frames", s.RecordedFrames);
			w.WriteBoolean("detailed_sampling", s.Detailed);
			if (s.LastFolder != null)
				w.WriteString("last_recording", s.LastFolder);
			w.WriteBoolean("loading", s.Loading);
			w.WriteBoolean("in_world", s.InWorld);
			w.WriteBoolean("paused", s.Paused);
			w.WriteBoolean("focused", s.Focused);
			w.WriteNumber("menu_mode", s.MenuMode);
			if (s.InWorld) {
				w.WriteString("world", s.World);
				w.WriteString("player", s.Player);
			}
			w.WriteNumber("npcs", s.Npcs);
			w.WriteNumber("projectiles", s.Projectiles);
			w.WriteNumber("dusts", s.Dusts);
			w.WriteNumber("gores", s.Gores);
			w.WriteNumber("items", s.Items);
			w.WriteStartObject("last_second");
			w.WriteNumber("frames", s.Frames);
			w.WriteNumber("updates", s.Updates);
			w.WriteNumber("update_ms", Math.Round(s.UpdateMs, 3));
			w.WriteNumber("draw_ms", Math.Round(s.DrawMs, 3));
			w.WriteNumber("game_speed", Math.Round(s.GameSpeed, 3));
			w.WriteEndObject();
			w.WriteEndObject();
		}

		// ---- Main thread ----

		public static void OnFrameBoundary()
		{
			if (s_exit) {
				s_exit = false;
				GameExit.Request();
			}
			GameExit.OnFrameBoundary();

			Batch batch = s_batch;
			if (batch == null)
				return;
			while (true) {
				if (batch.Wait != null) {
					if (!batch.Wait.IsOver(Main.GameUpdateCount, Environment.TickCount64, !Main.gameMenu, out string problem)) {
						Recorder.Attention = true;
						return;
					}
					batch.Wait = null;
					if (problem != null)
						SkipRest(batch, problem);
				}
				if (batch.Waiting != null) {
					if (Environment.TickCount64 < batch.WaitUntil) {
						Recorder.Attention = true;
						return;
					}
					Screenshot.Cancel();
					Fail(batch.Waiting, "timeout");
					batch.Waiting = null;
				}
				if (batch.Next >= batch.Lines.Length)
					break;
				Execute(batch, batch.Lines[batch.Next++]);
			}
			s_batch = null;
			batch.Done.Set();
		}

		private static void Execute(Batch batch, string line)
		{
			var result = new Result { Command = line };
			batch.Results.Add(result);
			// These only look at a number, so they do not disturb a recording.
			if (line.StartsWith(GameWait.Prefix, StringComparison.OrdinalIgnoreCase)) {
				batch.Wait = GameWait.Parse(line, Main.GameUpdateCount, s_mark, Environment.TickCount64, out string problem);
				if (problem != null)
					SkipRest(batch, problem);
				return;
			}
			if (line.Equals("mark", StringComparison.OrdinalIgnoreCase)) {
				if (Main.gameMenu)
					SkipRest(batch, "not_in_world");
				else
					s_mark = Main.GameUpdateCount;
				return;
			}
			try {
				if (line.StartsWith('/')) {
					if (Main.gameMenu)
						Fail(result, "not_in_world");
					else if (s_handleCommand == null)
						Fail(result, "chat_commands_unavailable");
					else if (!s_handleCommand(line, new Caller(result)))
						Fail(result, "unknown_command");
					// Commands cannot return anything. Those of ZenithFocusLab begin their answer like this when they do nothing.
					else if (result.Replies.Find(reply => reply.StartsWith("failed: ")) is { } failed)
						Fail(result, failed);
					return;
				}
				switch (line.ToLowerInvariant()) {
					case "status":
						result.Status = ReadStatus();
						break;
					case "screenshot":
						TakeScreenshot(batch, result);
						break;
					case "exit":
						batch.Exit = true;
						break;
					case "menu":
						if (Main.gameMenu)
							Fail(result, "not_in_world");
						else
							WorldGen.SaveAndQuit();
						break;
					case "reload":
						// The menu page that reloads all mods.
						if (Main.gameMenu)
							Main.menuMode = 10002;
						else
							Fail(result, "not_in_menu");
						break;
					default:
						Fail(result, "unknown_command");
						break;
				}
			}
			catch (Exception e) {
				Fail(result, ZenithFocusBench.Describe(e));
			}
			finally {
				Recorder.NoteDisturbance();
			}
		}

		private static void Fail(Result result, string error)
		{
			result.Ok = false;
			result.Error = error;
		}

		/// <summary>The last command was to wait for the right moment for the others. Now they would do harm.</summary>
		private static void SkipRest(Batch batch, string error)
		{
			Fail(batch.Results[^1], error);
			while (batch.Next < batch.Lines.Length) {
				var skipped = new Result { Command = batch.Lines[batch.Next++] };
				Fail(skipped, "skipped");
				batch.Results.Add(skipped);
			}
		}

		private static void TakeScreenshot(Batch batch, Result result)
		{
			string name = "screenshot-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + ".png";
			batch.Waiting = result;
			batch.WaitUntil = Environment.TickCount64 + ScreenshotTimeoutMs;
			Screenshot.Request(Path.Combine(s_folder, name), error => {
				if (error == null)
					result.File = name;
				else
					Fail(result, ZenithFocusBench.Describe(error));
				batch.Waiting = null;
			});
		}

		private static Status ReadStatus()
		{
			var s = new Status {
				State = Recorder.State.ToString().ToLowerInvariant(),
				Loading = AutoRun.ModsAreLoading,
				InWorld = !Main.gameMenu,
				Paused = Main.gamePaused,
				Focused = Main.instance.IsActive,
				MenuMode = Main.menuMode,
				RecordingSeconds = Recorder.RecordingSeconds,
				RecordedFrames = Recorder.RecordedFrames,
				Detailed = DetailSampling.Enabled,
				LastFolder = Recorder.LastFolder,
				Frames = Recorder.Live.Frames,
				Updates = Recorder.Live.Updates,
				UpdateMs = Recorder.Live.UpdateMs,
				DrawMs = Recorder.Live.DrawMs,
				GameSpeed = Recorder.Live.GameSpeed,
			};
			if (s.InWorld) {
				s.World = ZenithFocusBench.Clean(Main.worldName);
				s.Player = ZenithFocusBench.Clean(Main.LocalPlayer?.name);
				Recorder.CountEntitiesNow(out s.Npcs, out s.Projectiles, out s.Dusts, out s.Gores, out s.Items);
			}
			return s;
		}
	}
}
