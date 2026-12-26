using System.Collections.Generic;
using Microsoft.Xna.Framework.Input;
using Terraria;
using Terraria.GameInput;
using Terraria.ModLoader;

namespace ZenithFocusBench
{
	/// <summary>
	/// Marks where each kind of entity starts and ends. tModLoader calls these in mod order, so the same callbacks of mods sorted before
	/// and after this one land in the neighbouring phase.
	/// </summary>
	internal sealed class BenchSystem : ModSystem
	{
		private const string ToggleKey = "ToggleRecording";
		private const Keys DefaultKey = Keys.F6;

		private static ModKeybind s_toggle;
		private static string s_toggleName;
		private static bool s_defaultKeyWasDown;

		public override void Load()
		{
			s_toggle = KeybindLoader.RegisterKeybind(Mod, ToggleKey, DefaultKey);
			// The key the loader files the binding under. ModKeybind.JustPressed builds this string on every call, which would allocate in every frame.
			s_toggleName = Mod.Name + "/" + ToggleKey;
		}

		public override void Unload()
		{
			s_toggle = null;
			s_toggleName = null;
		}

		/// <summary>Right after the game read its input, also while paused.</summary>
		public override void PostUpdateInput()
		{
			if (s_toggleName == null)
				return;
			bool pressed = PlayerInput.Triggers.JustPressed.KeyStatus.TryGetValue(s_toggleName, out bool now) && now;
			// tModLoader leaves the keys of a new mod unbound. Until the player picks one, the default key works by itself.
			bool down = Main.keyState.IsKeyDown(DefaultKey);
			pressed |= down && !s_defaultKeyWasDown && IsUnbound();
			s_defaultKeyWasDown = down;
			if (pressed)
				ZenithFocusBench.Toggle();
		}

		private static bool IsUnbound()
		{
			Dictionary<string, List<string>> keys = PlayerInput.CurrentProfile.InputModes[InputMode.Keyboard].KeyStatus;
			return !keys.TryGetValue(s_toggleName, out List<string> bound) || bound.Count == 0;
		}

		public override void PreUpdatePlayers() => Recorder.EnterPhase(BenchPhases.Players);

		public override void PostUpdatePlayers() => Recorder.ExitPhase(BenchPhases.Players);

		public override void PreUpdateNPCs()
		{
			DetailSampling.BeforeNpcs();
			Recorder.EnterPhase(BenchPhases.Npcs);
		}

		public override void PostUpdateNPCs() => Recorder.ExitPhase(BenchPhases.Npcs);

		public override void PreUpdateGores() => Recorder.EnterPhase(BenchPhases.Gores);

		public override void PostUpdateGores() => Recorder.ExitPhase(BenchPhases.Gores);

		public override void PreUpdateProjectiles()
		{
			DetailSampling.BeforeProjectiles();
			Recorder.EnterPhase(BenchPhases.Projectiles);
		}

		public override void PostUpdateProjectiles() => Recorder.ExitPhase(BenchPhases.Projectiles);

		public override void PreUpdateItems() => Recorder.EnterPhase(BenchPhases.Items);

		public override void PostUpdateItems() => Recorder.ExitPhase(BenchPhases.Items);

		public override void PreUpdateDusts() => Recorder.EnterPhase(BenchPhases.Dusts);

		public override void PostUpdateDusts() => Recorder.ExitPhase(BenchPhases.Dusts);

		public override void PreUpdateTime() => Recorder.EnterPhase(BenchPhases.Time);

		public override void PostUpdateTime() => Recorder.ExitPhase(BenchPhases.Time);

		public override void PreUpdateWorld() => Recorder.EnterPhase(BenchPhases.World);

		public override void PostUpdateWorld() => Recorder.ExitPhase(BenchPhases.World);

		public override void PreUpdateInvasions() => Recorder.EnterPhase(BenchPhases.Invasions);

		public override void PostUpdateInvasions() => Recorder.ExitPhase(BenchPhases.Invasions);
	}
}
