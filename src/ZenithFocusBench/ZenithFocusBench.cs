using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using ZenithFocus.Shared;
using Terraria;
using Terraria.Localization;
using Terraria.ModLoader;

namespace ZenithFocusBench
{
	public sealed class ZenithFocusBench : Mod
	{
		public const string ManualScene = "manual";

		private static PrivacyFilter s_privacy;

		internal static ZenithFocusBench Instance { get; private set; }

		public override void Load()
		{
			Instance = this;
			s_privacy = new PrivacyFilter(Environment.UserName, Main.SavePath, Environment.GetEnvironmentVariable("STB_CONTROL"),
				AppContext.BaseDirectory, Environment.CurrentDirectory, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

			string control = Environment.GetEnvironmentVariable("STB_CONTROL");
			string autoRun = Environment.GetEnvironmentVariable("STB_AUTORUN");
			bool hasControl = !string.IsNullOrWhiteSpace(control);

			MachineInfo.TimestampNs = ClockCalibration.TimestampNs();
			MachineInfo.PhasePairNs = ClockCalibration.PhasePairNs();
			Recorder.Load(monitor: hasControl);
			bool detailed = ModContent.GetInstance<BenchConfig>().DetailedSampling;
			if (detailed) {
				DetailSampling.Install();
				Info("Detailed sampling is on. Its recordings cannot be compared with normal ones.");
			}
			PhaseHooks.Install();
			if (detailed)
				DetailSampling.InstallDrawRoot();
			CompileAhead(typeof(PhaseHooks), typeof(Recorder), typeof(DetailSampling), typeof(LiveWindow), typeof(PhaseTimer), typeof(FrameBuffer), typeof(TypeLedger), typeof(BenchSystem));
			if (hasControl)
				ControlChannel.Load(control);
			if (!string.IsNullOrWhiteSpace(autoRun))
				AutoRun.Load(autoRun.Trim());
		}

		public override void Unload()
		{
			// Hooks first, so the main thread is out of everything below.
			PhaseHooks.Uninstall();
			DetailSampling.Uninstall();
			AutoRun.Unload();
			GameExit.Reset();
			ControlChannel.Unload();
			Recorder.Unload();
			s_privacy = null;
			Instance = null;
		}

		/// <summary>Otherwise the first recorded frames would show this mod being compiled.</summary>
		private static void CompileAhead(params Type[] types)
		{
			const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
			foreach (Type type in types)
				foreach (MethodInfo method in type.GetMethods(all))
					if (!method.IsAbstract && !method.ContainsGenericParameters)
						try {
							RuntimeHelpers.PrepareMethod(method.MethodHandle);
						}
						catch (Exception e) {
							Warn("Could not compile " + method.Name + " ahead of time: " + Describe(e));
						}
		}

		internal static void Toggle()
		{
			bool active = Recorder.State is RecorderState.Armed or RecorderState.Recording;
			string problem = active ? Recorder.TryStop(StopReason.Request) : Recorder.TryStart(ManualScene, "");
			// Pressing the key in the menu does nothing; there is no chat to answer in.
			if (Main.gameMenu)
				return;
			Say(problem ?? (active ? "Stopping" : "Started"));
		}

		internal static string Text(string key, params object[] args) => Language.GetTextValue("Mods." + nameof(ZenithFocusBench) + ".Messages." + key, args);

		/// <summary>Shows a chat line when there is a chat, always on the main thread.</summary>
		internal static void Say(string key, params object[] args)
		{
			if (!Main.gameMenu)
				Main.NewText("[ZenithFocusBench] " + Text(key, args), Color.LightGreen);
		}

		internal static string Clean(string text) => s_privacy?.Clean(text) ?? "";

		internal static string Describe(Exception e) => s_privacy?.Describe(e) ?? e.GetType().Name;

		internal static void Info(string message) => Instance?.Logger.Info(message);

		internal static void Warn(string message) => Instance?.Logger.Warn(message);
	}
}
