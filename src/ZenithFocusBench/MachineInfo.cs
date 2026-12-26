using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text;
using Microsoft.Win32;
using Microsoft.Xna.Framework;
using MonoMod.RuntimeDetour;
using SDL2;
using ZenithFocus.Shared;
using Terraria;
using Terraria.Enums;
using Terraria.Graphics.Light;
using Terraria.ModLoader;
using Terraria.ModLoader.Core;

namespace ZenithFocusBench
{
	/// <summary>Describes the machine, the settings and the mod list. Runs on the main thread shortly before a recording starts.</summary>
	internal static class MachineInfo
	{
		private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

		private const string LoadMod = "ZenithFocusLoad";

		public static double TimestampNs { get; set; }

		public static double PhasePairNs { get; set; }

		public static void Collect(SessionInfo s, Game game)
		{
			Try(s, "版本", () => {
				s.BenchVersion = ZenithFocusBench.Instance.Version.ToString();
				s.GameVersion = Main.versionNumber.TrimStart('v');
				s.LoaderVersion = BuildInfo.tMLVersion.ToString();
				s.LoaderBuild = ZenithFocusBench.Clean(BuildInfo.BuildIdentifier);
				s.Runtime = RuntimeInformation.FrameworkDescription;
				s.OperatingSystem = RuntimeInformation.OSDescription.Trim();
				s.ServerGc = GCSettings.IsServerGC;
				s.ConcurrentGc = GCSettings.LatencyMode != GCLatencyMode.Batch;
				s.Multiplayer = Main.netMode;
			});
			Try(s, "模組清單", () => {
				foreach (Mod mod in ModLoader.Mods) {
					// The loader lists itself as the first mod.
					if (mod.Name == "ModLoader")
						continue;
					s.Mods.Add(new ModEntry(mod.Name, mod.Version.ToString()));
					if (mod.Name.Contains("HighFPS", StringComparison.OrdinalIgnoreCase) || mod.DisplayName.Contains("High FPS", StringComparison.OrdinalIgnoreCase))
						s.FrameRateMods.Add(mod.Name);
				}
			});
			Try(s, "測試模組", () => s.TestMods = CountTestMods());
			Try(s, "處理器", () => {
				s.LogicalProcessors = Environment.ProcessorCount;
				s.Cpu = CpuName();
				s.MemoryBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
			});
			Try(s, "顯示卡", () => s.Gpu = GpuNames());
			Try(s, "畫面設定", () => {
				var parameters = game.GraphicsDevice.PresentationParameters;
				s.BackBufferWidth = parameters.BackBufferWidth;
				s.BackBufferHeight = parameters.BackBufferHeight;
				s.WindowMode = Main.graphics.IsFullScreen ? "fullscreen" : Main.screenBorderless ? "borderless" : "windowed";
				s.VSync = Main.graphics.SynchronizeWithVerticalRetrace;
				s.FrameSkip = Main.FrameSkipMode switch { FrameSkipMode.Off => "關", FrameSkipMode.On => "開", _ => "細微" };
				int display = Math.Max(0, SDL.SDL_GetWindowDisplayIndex(game.Window.Handle));
				if (SDL.SDL_GetCurrentDisplayMode(display, out SDL.SDL_DisplayMode mode) == 0)
					s.RefreshRate = mode.refresh_rate;
			});
			Try(s, "畫質設定", () => {
				s.QualityAuto = Main.qaStyle == 0;
				s.QualitySetting = Main.qaStyle switch { 0 => "自動", 1 => "高", 2 => "中", 3 => "低", _ => Main.qaStyle.ToString() };
				s.QualityNow = Main.gfxQuality;
				s.LightingMode = Lighting.Mode switch { LightMode.Color => "彩色", LightMode.White => "白色", LightMode.Retro => "復古", LightMode.Trippy => "迷幻", _ => Lighting.Mode.ToString() };
				s.BackgroundEnabled = Main.BackgroundEnabled;
				s.WaveQuality = Main.WaveQuality;
				s.HeatDistortion = Main.UseHeatDistortion;
				s.Zoom = Main.GameZoomTarget;
				s.UiScale = Main.UIScale;
			});
			s.TimestampNs = TimestampNs;
			s.PhasePairNs = PhasePairNs;
			Try(s, "函式修改者", () => CollectPatches(s));
			if (DetailSampling.Enabled)
				s.Notes.AddRange(DetailSampling.Problems);
		}

		private static TestModCounts CountTestMods()
		{
			GlobalNPC[] npcs = GlobalList<GlobalNPC>.Globals;
			GlobalProjectile[] projectiles = GlobalList<GlobalProjectile>.Globals;
			var counts = new TestModCounts {
				// It only registers these when asked to, and they are all named like that.
				LoadGlobals = npcs.Count(global => global.Mod.Name == LoadMod && global.Name.StartsWith("LoadNpc")) + projectiles.Count(global => global.Mod.Name == LoadMod && global.Name.StartsWith("LoadProjectile")),
				HotHooks = ModLoader.TryGetMod(LoadMod, out Mod load) ? (int?)load.Call("hot hooks") : 0,
			};
			string[] own = { LoadMod, "ZenithFocusLab", nameof(ZenithFocusBench) };
			foreach (string name in own)
				if (ModLoader.HasMod(name))
					counts.Own.Add(new GlobalTypeCount(name, npcs.Count(global => global.Mod.Name == name), projectiles.Count(global => global.Mod.Name == name)));
			// The loader itself has some too, and is no mod.
			counts.Others = new GlobalTypeCount("", npcs.Count(IsOther), projectiles.Count(IsOther));
			return counts;

			bool IsOther(ModType global) => global.Mod.Name != "ModLoader" && Array.IndexOf(own, global.Mod.Name) < 0;
		}

		private static void Try(SessionInfo s, string what, Action action)
		{
			try {
				action();
			}
			catch (Exception e) {
				s.Notes.Add("讀不到「" + what + "」（" + ZenithFocusBench.Describe(e) + "）。");
			}
		}

		private static string CpuName()
		{
			if (X86Base.IsSupported && unchecked((uint)X86Base.CpuId(unchecked((int)0x80000000), 0).Eax) >= 0x80000004) {
				var bytes = new byte[48];
				for (int i = 0; i < 3; i++) {
					var (a, b, c, d) = X86Base.CpuId(unchecked((int)0x80000002) + i, 0);
					BitConverter.TryWriteBytes(bytes.AsSpan(i * 16), a);
					BitConverter.TryWriteBytes(bytes.AsSpan(i * 16 + 4), b);
					BitConverter.TryWriteBytes(bytes.AsSpan(i * 16 + 8), c);
					BitConverter.TryWriteBytes(bytes.AsSpan(i * 16 + 12), d);
				}
				string name = Encoding.ASCII.GetString(bytes).Trim('\0', ' ');
				if (name.Length > 0)
					return name;
			}
			return RuntimeInformation.ProcessArchitecture.ToString();
		}

		/// <summary>FNA only knows the monitor's name, so ask Windows which display adapters are installed.</summary>
		private static string GpuNames()
		{
			if (!OperatingSystem.IsWindows())
				return "unknown";
			var names = new List<string>();
			using RegistryKey adapters = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
			if (adapters != null) {
				foreach (string sub in adapters.GetSubKeyNames()) {
					if (sub.Length != 4 || !char.IsAsciiDigit(sub[0]))
						continue;
					using RegistryKey adapter = adapters.OpenSubKey(sub);
					if (adapter?.GetValue("DriverDesc") is string name && !names.Contains(name))
						names.Add(name);
				}
			}
			return names.Count == 0 ? "unknown" : string.Join(" + ", names);
		}

		private static void CollectPatches(SessionInfo s)
		{
			Dictionary<Assembly, string> owners = ModAssemblies();
			AddPatch(s, owners, "NPC.VanillaAI", typeof(NPC), "VanillaAI");
			AddPatch(s, owners, "NPC.VanillaAI_Inner", typeof(NPC), "VanillaAI_Inner");
			AddPatch(s, owners, "Projectile.VanillaAI", typeof(Projectile), "VanillaAI");
			AddPatch(s, owners, "NPCLoader.NPCAI", typeof(NPCLoader), "NPCAI");
			AddPatch(s, owners, "ProjectileLoader.ProjectileAI", typeof(ProjectileLoader), "ProjectileAI");
		}

		private static Dictionary<Assembly, string> ModAssemblies()
		{
			var owners = new Dictionary<Assembly, string>();
			foreach (Mod mod in ModLoader.Mods) {
				if (mod.Code != null)
					owners[mod.Code] = mod.Name;
				// Also covers libraries packed inside a mod.
				if (mod.Name != "ModLoader")
					foreach (Assembly assembly in AssemblyManager.GetModAssemblies(mod.Name))
						owners.TryAdd(assembly, mod.Name);
			}
			owners[typeof(Main).Assembly] = "tModLoader";
			return owners;
		}

		private static void AddPatch(SessionInfo s, Dictionary<Assembly, string> owners, string label, Type type, string name)
		{
			var patch = new PatchOwners { Function = label };
			s.Patches.Add(patch);
			MethodInfo method = type.GetMethod(name, Any);
			if (method == null)
				return;
			patch.Found = true;
			MethodDetourInfo info = DetourManager.GetDetourInfo(method);
			using (info.WithLock()) {
				foreach (DetourInfo detour in info.Detours)
					patch.Detours.Add(Owner(owners, detour.Entry));
				foreach (ILHookInfo edit in info.ILHooks)
					patch.IlEdits.Add(Owner(owners, edit.ManipulatorMethod));
			}
		}

		private static string Owner(Dictionary<Assembly, string> owners, MethodBase method)
		{
			Assembly assembly = method?.DeclaringType?.Assembly;
			if (assembly == null)
				return "unknown";
			return owners.TryGetValue(assembly, out string name) ? name : assembly.GetName().Name;
		}
	}
}
