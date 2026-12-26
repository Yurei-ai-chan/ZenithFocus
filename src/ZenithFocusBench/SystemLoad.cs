using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using Microsoft.Win32;
using ZenithFocus.Shared;

namespace ZenithFocusBench
{
	/// <summary>
	/// What the rest of the computer is doing at one moment. Windows answers for all processes in one call and none of them
	/// is opened, so those of the system are in it too. Takes some milliseconds: only right before
	/// and after a recording.
	/// </summary>
	/// <remarks>
	/// Recordings are passed on, and it is nobody's business what else was running. So the names are only compared with the
	/// ones below and never kept.
	/// </remarks>
	internal sealed class SystemLoad
	{
		/// <summary>The one that is part of Windows. Any other counts as one of the other programs.</summary>
		private static readonly string[] s_antivirus = { "MsMpEng.exe", "MpDefenderCoreService.exe", "NisSrv.exe" };

		private const int ProcessInformation = 5;
		private const int BufferTooSmall = unchecked((int)0xC0000004);

		// In the 64 bit version of SYSTEM_PROCESS_INFORMATION.
		private const int NextOffset = 0, UserOffset = 40, KernelOffset = 48, NameLengthOffset = 56, NameOffset = 64, IdOffset = 80;

		private static ulong s_sink;

		private readonly long _time = Stopwatch.GetTimestamp();
		// Processor time so far, in 100 ns.
		private long _nothing, _game, _antivirus;
		private double _clockMhz;

		/// <summary>Returns null where this is not possible.</summary>
		public static SystemLoad Look()
		{
			if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
				return null;
			var load = new SystemLoad();
			int length = 1 << 20;
			IntPtr buffer = Marshal.AllocHGlobal(length);
			try {
				int status;
				while ((status = NtQuerySystemInformation(ProcessInformation, buffer, length, out _)) == BufferTooSmall) {
					Marshal.FreeHGlobal(buffer);
					buffer = IntPtr.Zero;
					buffer = Marshal.AllocHGlobal(length *= 2);
				}
				if (status != 0)
					return null;
				for (IntPtr at = buffer; ; at += Marshal.ReadInt32(at, NextOffset)) {
					load.Add(at);
					if (Marshal.ReadInt32(at, NextOffset) == 0)
						break;
				}
			}
			finally {
				Marshal.FreeHGlobal(buffer);
			}
			load._clockMhz = ClockMhz();
			return load;
		}

		private void Add(IntPtr process)
		{
			long id = Marshal.ReadInt64(process, IdOffset), busy = Marshal.ReadInt64(process, UserOffset) + Marshal.ReadInt64(process, KernelOffset);
			IntPtr name = Marshal.ReadIntPtr(process, NameOffset);
			// Windows lists the time in which a core had nothing to do as a process too, with the number 0.
			if (id == 0)
				_nothing += busy;
			else if (id == Environment.ProcessId)
				_game += busy;
			else if (name != IntPtr.Zero && IsAntivirus(Marshal.PtrToStringUni(name, Marshal.ReadInt16(process, NameLengthOffset) / 2)))
				_antivirus += busy;
		}

		internal static bool IsAntivirus(string name) => Array.Exists(s_antivirus, each => each.Equals(name, StringComparison.OrdinalIgnoreCase));

		/// <summary>What happened between two looks. Null when one of them is missing.</summary>
		public static ComputerLoad Between(SystemLoad first, SystemLoad last)
		{
			if (first == null || last == null)
				return null;
			double seconds = Stopwatch.GetElapsedTime(first._time, last._time).TotalSeconds;
			var load = new ComputerLoad {
				Seconds = seconds, ClockBaseMhz = BaseMhz(), ClockStartMhz = first._clockMhz, ClockEndMhz = last._clockMhz,
				AllCores = Math.Max(0, Environment.ProcessorCount - Cores(first._nothing, last._nothing)), GameCores = Cores(first._game, last._game), AntivirusCores = Cores(first._antivirus, last._antivirus),
			};
			load.OtherCores = Math.Max(0, load.AllCores - load.GameCores - load.AntivirusCores);
			return load;

			// Less than before when one of the processes has ended.
			double Cores(long before, long after) => Math.Max(0, after - before) / 1e7 / seconds;
		}

		/// <summary>What the maker promises for all cores under load. The clock is only lower than that when something holds it back.</summary>
		private static double BaseMhz() => OperatingSystem.IsWindows() && Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "~MHz", 0) is int mhz ? mhz : 0;

		/// <summary>
		/// Every step needs the result of the one before and takes one cycle on all x64 processors. This is about the core it
		/// runs on. That one may have been asleep, so it gets some milliseconds to wake up, and the best round counts.
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
		private static double ClockMhz()
		{
			if (!X86Base.IsSupported)
				return 0;
			const int turns = 10_000, steps = 8;
			// Not known to the compiler, or it would do several steps in one.
			ulong number = s_sink, a = (ulong)Environment.TickCount64 | 1, b = a << 7;
			long best = long.MaxValue, begin = Stopwatch.GetTimestamp();
			do {
				long start = Stopwatch.GetTimestamp();
				for (int i = 0; i < turns; i++) {
					number += a;
					number ^= b;
					number += a;
					number ^= b;
					number += a;
					number ^= b;
					number += a;
					number ^= b;
				}
				best = Math.Min(best, Stopwatch.GetTimestamp() - start);
			} while (Stopwatch.GetElapsedTime(begin).TotalMilliseconds < 10);
			s_sink = number;
			return best <= 0 ? 0 : (double)turns * steps * Stopwatch.Frequency / best / 1e6;
		}

		[DllImport("ntdll.dll")]
		private static extern int NtQuerySystemInformation(int what, IntPtr buffer, int length, out int needed);
	}
}
