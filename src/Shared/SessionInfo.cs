using System;
using System.Collections.Generic;

namespace ZenithFocus.Shared
{
	/// <summary>Everything about a recording that is not per frame. Plain data; must never hold user names or local paths.</summary>
	public sealed class SessionInfo
	{
		public string BenchVersion = "";
		public string Scene = "";
		public string Label = "";
		public DateTime StartedAt;
		public string EndReason = "";
		/// <summary>Stopped by the row or time limit rather than by request.</summary>
		public bool Truncated;
		/// <summary>How many updates of the world it was meant to have. 0 when it was stopped by hand.</summary>
		public int RequestedUpdates;
		public bool Detailed;
		public int Multiplayer;

		/// <summary>Random; the same for all recordings of one game launch, also across mod reloads.</summary>
		public string LaunchId = "";
		/// <summary>1 for the first recording started in that launch. A gap means one was started but not written.</summary>
		public int RecordingNumber;
		/// <summary>Commands from the control channel that ran during the recording. "/stb stop" is not among them: the last row is already written by then.</summary>
		public int ExternalCommands;

		public string GameVersion = "";
		public string LoaderVersion = "";
		public string LoaderBuild = "";
		public string Runtime = "";
		public string OperatingSystem = "";
		public List<ModEntry> Mods = new();
		/// <summary>Loaded mods known to change how frames are produced.</summary>
		public List<string> FrameRateMods = new();
		/// <summary>Null when it could not be found out.</summary>
		public TestModCounts TestMods;
		/// <summary>Null when it could not be found out.</summary>
		public ComputerLoad ComputerLoad;

		public string Cpu = "";
		public int LogicalProcessors;
		public string Gpu = "";
		public long MemoryBytes;
		public int BackBufferWidth;
		public int BackBufferHeight;
		public string WindowMode = "";
		public int RefreshRate;
		public string FrameSkip = "";
		public bool VSync;
		public bool QualityAuto;
		public string QualitySetting = "";
		public double QualityNow;
		public string LightingMode = "";
		public bool BackgroundEnabled;
		public int WaveQuality;
		public bool HeatDistortion;
		public double Zoom;
		public double UiScale;
		public bool ServerGc;
		public bool ConcurrentGc;

		/// <summary>How the main thread's CPU time was found: "main_thread", "busiest_thread" or "unavailable".</summary>
		public string MainThreadSource = "unavailable";

		public double TimestampNs;
		public double PhasePairNs;
		/// <summary>Bytes the recorder itself allocated on the main thread while recording. Expected to be 0.</summary>
		public long RecorderAllocatedBytes;

		public List<HookStatus> Hooks = new();
		public List<PatchOwners> Patches = new();
		public DetailResult Detail;

		/// <summary>Problems met while collecting this information, already free of private data.</summary>
		public List<string> Notes = new();
	}

	public sealed class ModEntry
	{
		public ModEntry(string name, string version)
		{
			Name = name;
			Version = version;
		}

		public string Name { get; }

		public string Version { get; }
	}

	/// <summary>
	/// What the test mods of this project add to the game, which nobody has when playing. Counted in tModLoader's own lists
	/// and not taken from any setting: that these were there was overlooked once, and made hit-filter look better than it is.
	/// </summary>
	public sealed class TestModCounts
	{
		/// <summary>One for each of our test mods that is loaded.</summary>
		public List<GlobalTypeCount> Own = new();
		/// <summary>All other mods together.</summary>
		public GlobalTypeCount Others = new("", 0, 0);
		/// <summary>How many of ours are the empty ones of ZenithFocusLoad. Some of them run in every hit check.</summary>
		public int LoadGlobals;
		/// <summary>Hooks of ZenithFocusLoad on methods of the game that run often. Null when that mod is too old to say.</summary>
		public int? HotHooks;
	}

	/// <summary>How many types of GlobalNPC and GlobalProjectile are registered.</summary>
	public sealed record GlobalTypeCount(string Mod, int Npc, int Projectile);

	/// <summary>
	/// What else the computer did during the recording, from one look right before the first frame and one after the last.
	/// The loads are in processor cores: 2 means that two of them did nothing else. Names of the user's programs are left
	/// out on purpose.
	/// </summary>
	public sealed class ComputerLoad
	{
		public double Seconds;
		/// <summary>What the processor can always keep up. Below that it is held back, for example by a power saving mode. 0 when not known.</summary>
		public double ClockBaseMhz;
		/// <summary>The clock at these two moments, of one core. 0 when it is not known.</summary>
		public double ClockStartMhz;
		public double ClockEndMhz;
		public double AllCores;
		public double GameCores;
		/// <summary>Only the one that comes with Windows.</summary>
		public double AntivirusCores;
		/// <summary>Everything else, also programs that ended meanwhile and Windows itself.</summary>
		public double OtherCores;
	}

	public sealed class HookStatus
	{
		public string Target = "";
		public string Phase = "";
		public bool Installed;
		public string Error = "";
		/// <summary>Calls seen during the recording.</summary>
		public long Hits;
		/// <summary>Runs every frame in a world, so zero hits means it was missed, for example because a caller had already inlined it.</summary>
		public bool ExpectedInWorld;
	}

	public sealed class PatchOwners
	{
		public string Function = "";
		public bool Found;
		/// <summary>Mods with a detour, one entry per detour.</summary>
		public List<string> Detours = new();
		/// <summary>Mods that edited the IL, one entry per edit.</summary>
		public List<string> IlEdits = new();
	}
}
