using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.Xna.Framework;
using ReLogic.Content;
using ZenithFocus.Shared;
using Terraria;
using Terraria.ModLoader;

namespace ZenithFocusBench
{
	internal enum RecorderState
	{
		Idle,
		Armed,
		Recording,
		Writing,
	}

	internal enum StopReason
	{
		Request,
		TimeLimit,
		BufferFull,
		Menu,
		AutoRun,
		Length,
	}

	/// <summary>
	/// Owns the clock, the buffers and the start/stop state. Everything here runs on the main thread, between or inside frames;
	/// other threads only read <see cref="State"/> or raise <see cref="Attention"/>.
	/// </summary>
	internal static class Recorder
	{
		/// <summary>Ten minutes at 165 frames per second.</summary>
		public const int FrameCapacity = 100_000;
		public const int MaxSeconds = 600;
		/// <summary>Frames between collecting the machine information and the first row, so that hitch is not recorded.</summary>
		private const int ArmFrames = 3;

		// Volatile is not needed for these two: the main thread reads and writes them, and unloading waits until it has left the hooks.
		/// <summary>Phases are being timed, for a recording or for the live numbers of the control channel.</summary>
		public static bool Hot;
		private static bool s_recording;

		/// <summary>Something wants to run between two frames.</summary>
		public static volatile bool Attention;

		private static volatile int s_state;
		private static volatile string s_finishedFolder;
		private static volatile string s_finishError;

		private static PhaseTimer s_timer;
		private static FrameBuffer s_frames;
		private static SecondsBuffer s_seconds;
		private static long[] s_hits;
		private static Sampler s_sampler;
		private static SystemLoad s_before;
		private static Thread s_writer;
		private static SessionInfo s_session;
		private static AssetRepository[] s_repositories;

		private static bool s_initialized;
		private static int s_mainThread;
		private static bool s_monitor;
		private static int s_armFrames;
		private static bool s_stopRequested;
		private static StopReason s_stopReason;

		private static long s_recordingStart;
		private static long s_timeLimit;
		private static long s_updatesLeft;
		private static long s_frameStart;
		private static long s_previousStart;
		private static bool s_fixedStep;
		private static uint s_lastUpdateCount;
		private static int s_loadedBefore;
		private static int s_loadedAtDraw;
		private static long s_blockingSpan;
		private static long s_ownAllocated;
		private static int s_disturbances;
		private static Counters s_last;

		private static int s_npcs;
		private static int s_projectiles;
		private static int s_dusts;
		private static int s_gores;
		private static int s_items;
		private static int s_aiCalls;

		public static LiveWindow Live { get; private set; }

		public static RecorderState State => (RecorderState)s_state;

		/// <summary>Name of the last folder written, without its location.</summary>
		public static string LastFolder { get; private set; }

		public static long OsMainThreadId { get; private set; }

		public static double RecordingSeconds => s_recording ? (Stopwatch.GetTimestamp() - s_recordingStart) / (double)Stopwatch.Frequency : 0;

		public static int RecordedFrames => s_recording ? s_frames.Count : 0;

		private struct Counters
		{
			public long GcPause;
			public int Gc0;
			public int Gc1;
			public int Gc2;
			public long AllocMain;
			public long AllocAll;
			public int JitMethods;
			public long JitTime;
			public long JitMainTime;
			public long Contentions;
		}

		public static void Load(bool monitor)
		{
			s_timer = new PhaseTimer(BenchPhases.Count, BenchPhases.RootCount);
			s_frames = new FrameBuffer(FrameCapacity, BenchPhases.Count);
			s_seconds = new SecondsBuffer(MaxSeconds + 10);
			s_hits = new long[HookId.Count];
			s_monitor = monitor;
			Live = new LiveWindow();
			AssetRepository.OnBlockingLoadCompleted += OnBlockingLoad;
			// The first frame after loading identifies the main thread.
			Attention = true;
		}

		public static void Unload()
		{
			AssetRepository.OnBlockingLoadCompleted -= OnBlockingLoad;
			Hot = false;
			s_recording = false;
			Attention = false;
			s_sampler?.Stop();
			s_sampler = null;
			// The hooks are gone by now, so only the writer can still be using the buffers.
			s_writer?.Join(TimeSpan.FromSeconds(20));
			s_writer = null;
			s_state = (int)RecorderState.Idle;
			s_finishedFolder = null;
			s_finishError = null;
			s_timer = null;
			s_frames = null;
			s_seconds = null;
			s_hits = null;
			s_session = null;
			s_repositories = null;
			s_initialized = false;
			s_monitor = false;
			s_stopRequested = false;
			Live = null;
			LastFolder = null;
		}

		/// <summary>Returns null on success, otherwise the localization key of the reason. Main thread only.</summary>
		/// <param name="updates">After how many updates of the world it stops by itself. 0 for not at all.</param>
		public static string TryStart(string scene, string label, int updates = 0)
		{
			if (!PhaseHooks.TickInstalled)
				return "NotInstalled";
			switch (State) {
				case RecorderState.Writing:
					return "StillWriting";
				case RecorderState.Armed:
				case RecorderState.Recording:
					return "AlreadyRecording";
			}
			if (Main.gameMenu)
				return "NotInWorld";
			s_session = new SessionInfo { Scene = scene, Label = ZenithFocusBench.Clean(label?.Trim()), RequestedUpdates = updates };
			s_armFrames = ArmFrames;
			s_stopRequested = false;
			s_state = (int)RecorderState.Armed;
			Attention = true;
			return null;
		}

		/// <summary>Returns null on success, otherwise the localization key of the reason. Main thread only.</summary>
		public static string TryStop(StopReason reason)
		{
			if (State != RecorderState.Recording && State != RecorderState.Armed)
				return State == RecorderState.Writing ? "StillWriting" : "NotRecording";
			RequestStop(reason);
			return null;
		}

		/// <summary>The control channel ran a command. Called afterwards, so the command that ends a recording does not count against it.</summary>
		public static void NoteDisturbance()
		{
			if (s_recording)
				s_disturbances++;
		}

		private static void RequestStop(StopReason reason)
		{
			if (s_stopRequested)
				return;
			// The frame in progress is dropped: it already contains the key press or command that asked for the stop.
			s_recording = false;
			s_stopRequested = true;
			s_stopReason = reason;
			Attention = true;
		}

		/// <summary>Runs between two frames, never inside a measured one.</summary>
		public static void OnFrameBoundary(Game game)
		{
			// Cleared first: anything raised while this runs is seen on the next frame.
			Attention = false;
			if (!s_initialized)
				Initialize();
			try {
				if (s_stopRequested && State is RecorderState.Recording or RecorderState.Armed)
					Finish();
				if (State == RecorderState.Armed)
					AdvanceArming(game);
				if (s_finishedFolder != null || s_finishError != null)
					Announce();
			}
			catch (Exception e) {
				// A failed measurement must not take the game down with it.
				Abandon(e);
			}
			ControlChannel.OnFrameBoundary();
			AutoRun.OnFrameBoundary();
		}

		private static void Abandon(Exception e)
		{
			ZenithFocusBench.Warn("Recording abandoned: " + ZenithFocusBench.Describe(e));
			s_recording = false;
			s_stopRequested = false;
			Hot = s_monitor;
			s_sampler?.Stop();
			s_sampler = null;
			s_session = null;
			// With a writer running, the buffers are its own until it hands them back.
			if (s_writer == null || !s_writer.IsAlive)
				s_state = (int)RecorderState.Idle;
		}

		private static void Initialize()
		{
			s_initialized = true;
			s_mainThread = Environment.CurrentManagedThreadId;
			try {
				// There is no public way to get this number without a native call of our own.
				PropertyInfo property = typeof(Thread).GetProperty("CurrentOSThreadId", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
				OsMainThreadId = property == null ? 0 : Convert.ToInt64(property.GetValue(null));
			}
			catch (Exception) {
				OsMainThreadId = 0;
			}
			if (s_monitor)
				GoHot();
		}

		private static void AdvanceArming(Game game)
		{
			if (Main.gameMenu) {
				s_session = null;
				s_state = (int)RecorderState.Idle;
				return;
			}
			if (s_armFrames == ArmFrames) {
				MachineInfo.Collect(s_session, game);
				// Here and not on the thread of the sampler: this has to be over before the first frame that counts.
				s_before = Sampler.LookAround();
				s_frames.Reset();
				s_seconds.Reset();
			}
			if (--s_armFrames <= 0)
				Begin();
			else
				Attention = true;
		}

		private static void Begin()
		{
			s_repositories = CollectRepositories();
			Array.Clear(s_hits, 0, s_hits.Length);
			DetailSampling.Reset();
			CountEntities();
			s_ownAllocated = 0;
			s_disturbances = 0;
			s_session.StartedAt = DateTime.Now;
			s_session.LaunchId = LaunchInfo.Id;
			s_session.RecordingNumber = LaunchInfo.NextRecordingNumber();
			s_sampler = new Sampler(s_seconds, OsMainThreadId, s_before);
			s_state = (int)RecorderState.Recording;
			s_recordingStart = Stopwatch.GetTimestamp();
			s_timeLimit = s_recordingStart + MaxSeconds * Stopwatch.Frequency;
			s_updatesLeft = s_session.RequestedUpdates > 0 ? s_session.RequestedUpdates : long.MaxValue;
			s_sampler.Start(s_recordingStart);
			s_recording = true;
			GoHot();
		}

		private static void GoHot()
		{
			s_previousStart = 0;
			s_blockingSpan = 0;
			s_lastUpdateCount = Main.GameUpdateCount;
			s_loadedBefore = LoadedAssets();
			ReadCounters(ref s_last);
			Hot = true;
		}

		private static AssetRepository[] CollectRepositories()
		{
			Mod[] mods = ModLoader.Mods;
			var list = new AssetRepository[mods.Length + 1];
			int n = 0;
			if (Main.Assets is AssetRepository main)
				list[n++] = main;
			foreach (Mod mod in mods)
				if (mod.Assets != null)
					list[n++] = mod.Assets;
			Array.Resize(ref list, n);
			return list;
		}

		private static void Finish()
		{
			s_recording = false;
			Hot = s_monitor;
			s_stopRequested = false;
			Sampler sampler = s_sampler;
			s_sampler = null;
			// While armed the buffer still holds the previous recording.
			if (State == RecorderState.Armed || s_frames.Count == 0) {
				sampler?.Stop();
				s_session = null;
				s_state = (int)RecorderState.Idle;
				ZenithFocusBench.Say("NothingRecorded");
				return;
			}
			s_state = (int)RecorderState.Writing;

			SessionInfo session = s_session;
			s_session = null;
			session.EndReason = ReasonText(s_stopReason);
			session.Truncated = s_stopReason is StopReason.TimeLimit or StopReason.BufferFull;
			session.RecorderAllocatedBytes = s_ownAllocated;
			session.Detailed = DetailSampling.Enabled;
			session.Detail = DetailSampling.TakeResult();
			session.ExternalCommands = s_disturbances;
			if (s_disturbances > 0)
				session.Notes.Add("錄製期間執行了 " + s_disturbances + " 個外部控制指令（包含截圖），執行時的那幾幀會變慢。");
			foreach (HookStatus status in PhaseHooks.Table) {
				int id = session.Hooks.Count;
				session.Hooks.Add(new HookStatus {
					Target = status.Target, Phase = status.Phase, Installed = status.Installed, Error = status.Error, ExpectedInWorld = status.ExpectedInWorld,
					Hits = id == HookId.Tick ? s_frames.Count : s_hits[id],
				});
			}

			var output = new OutputWriter(session, s_frames, s_seconds, sampler);
			s_writer = new Thread(() => WriteAndRelease(output)) { IsBackground = true, Name = "ZenithFocusBench writer" };
			s_writer.Start();
		}

		private static void WriteAndRelease(OutputWriter output)
		{
			try {
				s_finishedFolder = output.Write();
			}
			catch (Exception e) {
				s_finishError = ZenithFocusBench.Describe(e);
			}
			finally {
				// Last use of the buffers was above; from here on a new recording may start.
				s_state = (int)RecorderState.Idle;
				Attention = true;
			}
		}

		private static void Announce()
		{
			string folder = s_finishedFolder, error = s_finishError;
			s_finishedFolder = null;
			s_finishError = null;
			if (folder != null) {
				LastFolder = folder;
				ZenithFocusBench.Info("Recording written: " + folder);
				ZenithFocusBench.Say("Written", folder);
			}
			if (error != null) {
				ZenithFocusBench.Warn("Recording could not be written: " + error);
				ZenithFocusBench.Say("WriteFailed", error);
			}
		}

		private static string ReasonText(StopReason reason) => reason switch {
			StopReason.TimeLimit => "錄滿 10 分鐘自動停止",
			StopReason.BufferFull => "幀數超過緩衝上限自動停止",
			StopReason.Menu => "回到主選單",
			StopReason.AutoRun => "自動錄製結束",
			StopReason.Length => "錄滿指定的更新次數自動停止",
			_ => "手動停止",
		};

		// ---- Hot path. No allocation below this line. Compiled fully optimized at once, so a recording does not start with slow
		// first-tier code that is replaced while it runs. ----

		private static bool OnMainThread {
			[MethodImpl(MethodImplOptions.AggressiveInlining)]
			get => Environment.CurrentManagedThreadId == s_mainThread;
		}

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		public static void BeginFrame(Game game)
		{
			s_fixedStep = game.IsFixedTimeStep;
			s_loadedAtDraw = -1;
			DetailSampling.SampledThisFrame = false;
			s_frameStart = Stopwatch.GetTimestamp();
			// With a fixed step, Game.Tick sleeps before the first update; that must not look like work.
			s_timer.BeginFrame(s_frameStart, s_fixedStep ? BenchPhases.Wait : BenchPhases.Outside);
		}

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		public static void StopClock() => s_timer?.EndFrame(Stopwatch.GetTimestamp());

		/// <summary>Returns -1 off the main thread, which <see cref="Exit"/> ignores.</summary>
		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		public static int Enter(int phase, int hook)
		{
			if (!OnMainThread)
				return -1;
			s_hits[hook]++;
			return s_timer.Enter(phase, Stopwatch.GetTimestamp());
		}

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		public static void Exit(int mark)
		{
			if (mark >= 0)
				s_timer.Exit(mark, Stopwatch.GetTimestamp());
		}

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		public static void EnterPhase(int phase)
		{
			if (Hot && OnMainThread)
				s_timer.Enter(phase, Stopwatch.GetTimestamp());
		}

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		public static void ExitPhase(int phase)
		{
			if (Hot && OnMainThread)
				s_timer.ExitPhase(phase, Stopwatch.GetTimestamp());
		}

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		public static int EnterUpdate()
		{
			if (!OnMainThread)
				return -1;
			s_hits[HookId.DoUpdate]++;
			if (s_recording)
				DetailSampling.BeginUpdate();
			long now = Stopwatch.GetTimestamp();
			s_timer.SetBase(BenchPhases.Outside, now);
			return s_timer.EnterRoot(BenchPhases.UpdateOther, BenchPhases.UpdateRoot, now);
		}

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		public static void ExitUpdate(int mark)
		{
			if (mark < 0)
				return;
			s_timer.ExitRoot(mark, BenchPhases.UpdateRoot, Stopwatch.GetTimestamp());
			DetailSampling.EndUpdate();
		}

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		public static int EnterDraw()
		{
			if (!OnMainThread)
				return -1;
			s_hits[HookId.DoDraw]++;
			return s_timer.EnterRoot(BenchPhases.DrawOther, BenchPhases.DrawRoot, Stopwatch.GetTimestamp());
		}

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		public static void ExitDraw(int mark)
		{
			if (mark < 0)
				return;
			s_timer.ExitRoot(mark, BenchPhases.DrawRoot, Stopwatch.GetTimestamp());
			// Finished background loads are only handed over after DoDraw, so every asset that became ready
			// before this point was loaded by the main thread itself while the frame waited.
			s_loadedAtDraw = LoadedAssets();
		}

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		public static void EndFrame(Game game)
		{
			// Unloaded during this very frame.
			if (!Hot)
				return;
			long end = s_timer.LastTime;
			var now = default(Counters);
			ReadCounters(ref now);

			uint updateCount = Main.GameUpdateCount;
			long updates = unchecked(updateCount - s_lastUpdateCount);
			// Entering a world resets the count.
			if (updates > 1000)
				updates = 0;
			s_lastUpdateCount = updateCount;
			long interval = s_previousStart == 0 ? 0 : s_frameStart - s_previousStart;
			s_previousStart = s_frameStart;
			int loaded = LoadedAssets();
			int blocking = (s_loadedAtDraw >= 0 ? s_loadedAtDraw : loaded) - s_loadedBefore;
			s_loadedBefore = loaded;
			long blockingSpan = s_blockingSpan;
			s_blockingSpan = 0;
			long update = s_timer.RootTicks(BenchPhases.UpdateRoot), draw = s_timer.RootTicks(BenchPhases.DrawRoot);

			if (s_monitor)
				Live.Add(interval, update, draw, updates);

			if (s_recording) {
				if (updates > 0)
					CountEntities();
				long[] row = s_frames.Row;
				row[FrameCol.StartTicks] = s_frameStart - s_recordingStart;
				row[FrameCol.IntervalTicks] = interval;
				row[FrameCol.TotalTicks] = end - s_frameStart;
				row[FrameCol.UpdateTicks] = update;
				row[FrameCol.DrawTicks] = draw;
				row[FrameCol.Updates] = updates;
				row[FrameCol.Flags] = (Main.gameMenu ? FrameFlag.Menu : 0) | (Main.gamePaused ? FrameFlag.Paused : 0) | (game.IsActive ? 0 : FrameFlag.Unfocused)
					| (s_fixedStep ? FrameFlag.FixedStep : 0) | (DetailSampling.SampledThisFrame ? FrameFlag.DetailSampled : 0);
				row[FrameCol.Mismatches] = s_timer.Mismatches;
				row[FrameCol.GcPauseSpan] = now.GcPause - s_last.GcPause;
				row[FrameCol.Gc0] = now.Gc0 - s_last.Gc0;
				row[FrameCol.Gc1] = now.Gc1 - s_last.Gc1;
				row[FrameCol.Gc2] = now.Gc2 - s_last.Gc2;
				row[FrameCol.AllocMain] = now.AllocMain - s_last.AllocMain;
				row[FrameCol.AllocAll] = now.AllocAll - s_last.AllocAll;
				row[FrameCol.JitMethods] = now.JitMethods - s_last.JitMethods;
				row[FrameCol.JitSpan] = now.JitTime - s_last.JitTime;
				row[FrameCol.JitMainSpan] = now.JitMainTime - s_last.JitMainTime;
				row[FrameCol.LockContentions] = now.Contentions - s_last.Contentions;
				row[FrameCol.BlockingLoads] = Math.Max(0, blocking);
				row[FrameCol.BlockingLoadSpan] = blockingSpan;
				row[FrameCol.Npcs] = s_npcs;
				row[FrameCol.Projectiles] = s_projectiles;
				row[FrameCol.Dusts] = s_dusts;
				row[FrameCol.Gores] = s_gores;
				row[FrameCol.Items] = s_items;
				row[FrameCol.AiCalls] = s_aiCalls;
				row[FrameCol.RecorderTicks] = Stopwatch.GetTimestamp() - end;
				s_frames.Commit(s_timer);

				if (Main.gameMenu)
					RequestStop(StopReason.Menu);
				else if (s_frames.IsFull)
					RequestStop(StopReason.BufferFull);
				else if (end >= s_timeLimit)
					RequestStop(StopReason.TimeLimit);
				else if ((s_updatesLeft -= updates) <= 0)
					RequestStop(StopReason.Length);
				s_ownAllocated += GC.GetAllocatedBytesForCurrentThread() - now.AllocMain;
			}
			s_last = now;
		}

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		private static void ReadCounters(ref Counters c)
		{
			c.AllocMain = GC.GetAllocatedBytesForCurrentThread();
			c.AllocAll = GC.GetTotalAllocatedBytes(false);
			c.GcPause = GC.GetTotalPauseDuration().Ticks;
			c.Gc0 = GC.CollectionCount(0);
			c.Gc1 = GC.CollectionCount(1);
			c.Gc2 = GC.CollectionCount(2);
			c.JitMethods = (int)JitInfo.GetCompiledMethodCount(false);
			c.JitTime = JitInfo.GetCompilationTime(false).Ticks;
			c.JitMainTime = JitInfo.GetCompilationTime(true).Ticks;
			c.Contentions = Monitor.LockContentionCount;
		}

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		private static int LoadedAssets()
		{
			AssetRepository[] list = s_repositories;
			if (list == null)
				return 0;
			int sum = 0;
			for (int i = 0; i < list.Length; i++)
				sum += list[i].LoadedAssets;
			return sum;
		}

		private static void OnBlockingLoad(TimeSpan time)
		{
			if (Hot && OnMainThread)
				s_blockingSpan += time.Ticks;
		}

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		private static void CountEntities()
		{
			int npcs = 0, projectiles = 0, dusts = 0, gores = 0, items = 0, subUpdates = 0;
			// The last slot of each array is a dummy.
			NPC[] npc = Main.npc;
			for (int i = 0; i < npc.Length - 1; i++)
				if (npc[i].active)
					npcs++;
			Projectile[] projectile = Main.projectile;
			for (int i = 0; i < projectile.Length - 1; i++) {
				Projectile p = projectile[i];
				if (p.active) {
					projectiles++;
					subUpdates += p.extraUpdates + 1;
				}
			}
			Dust[] dust = Main.dust;
			for (int i = 0; i < dust.Length - 1; i++)
				if (dust[i].active)
					dusts++;
			Gore[] gore = Main.gore;
			for (int i = 0; i < gore.Length - 1; i++)
				if (gore[i].active)
					gores++;
			Item[] item = Main.item;
			for (int i = 0; i < item.Length - 1; i++)
				if (item[i].active)
					items++;
			s_npcs = npcs;
			s_projectiles = projectiles;
			s_dusts = dusts;
			s_gores = gores;
			s_items = items;
			s_aiCalls = npcs + subUpdates;
		}

		public static void CountEntitiesNow(out int npcs, out int projectiles, out int dusts, out int gores, out int items)
		{
			CountEntities();
			npcs = s_npcs;
			projectiles = s_projectiles;
			dusts = s_dusts;
			gores = s_gores;
			items = s_items;
		}
	}
}
