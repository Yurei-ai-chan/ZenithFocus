using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using MonoMod.RuntimeDetour;
using ZenithFocus;
using Terraria;
using Terraria.ModLoader;
using Terraria.Utilities;

namespace ZenithFocusLab;

/// <summary>
/// Draws the same frame again and again, with one ZenithFocus patch off, off, on and off, and compares the finished
/// picture, the random numbers, the dust and the gore. See <see cref="PixelJudge"/> for what counts as proof.
/// </summary>
internal sealed class PixelCompare
{
	// The game redraws its layers of tiles, walls and water in turns, one per draw, and the light takes as many. Twice
	// around, so that what is compared does not contain anything from before the frame stood still.
	private const int Settle = 8;

	private const int UpdatesBetween = 5;

	private const int FramesBetweenCollections = 10;

	private static PixelCompare s_running;
	private static readonly List<string> s_lines = [];

	private readonly PatchSwitch patch;
	private Counterexample broken;
	private Steady steady;
	private readonly Feedback feedback;
	private readonly PixelScore score;
	private readonly GameState state = new();
	private readonly Stack<uint[]> buffers = new();
	private long skipped;
	private int updates;
	private string stop;
	private volatile bool ended;

	private PixelCompare(PatchSwitch patch, int frames, bool broken) => (this.patch, score, feedback) = (patch, new PixelScore(frames, broken), new Feedback(patch.Id));

	/// <summary>Only from an update: it adds a hook to the method that draws the frame.</summary>
	/// <param name="steady">See <see cref="Steady"/>.</param>
	public static string Start(string id, int frames, bool broken, bool steady)
	{
		if (s_running != null)
			return "a comparison is already running";
		if (!HookMoment.IsSafe)
			return LabCommand.NotNow;
		if (PatchSwitch.FindGuard() is not { } guard)
			return "ZenithFocus is not loaded";
		if (PatchSwitch.Find(guard, id) is not { } patch)
			return $"no patch with the id {id} that counts what it skips";
		if (!patch.IsInstalled)
			return $"{id} is not in place, turn it on in the settings and reload: {patch.Status}";
		// The counterexample is a hook. It comes last, so that nothing stays behind when the rest does not work.
		var run = new PixelCompare(patch, frames, broken);
		if (broken && (run.broken = Counterexample.For(patch)) == null)
			return $"no way to make {id} skip too much";
		if (steady && (run.steady = Steady.For(PatchSwitch.HookedMethods(guard).Where(hooked => hooked.Item1 == id).Select(hooked => hooked.Item2))) == null) {
			run.broken?.Dispose();
			return $"what {id} hooks takes or returns something, so it cannot be made steady";
		}
		s_running = run;
		On_Main.DoDraw += Draw;
		return $"comparing {frames} frames{(broken ? ", with a patch that skips too much" : "")}{(steady ? ", with steady random numbers, dust and gore" : "")}. The game will stutter until the result is here.";
	}

	public static bool IsRunning => s_running != null;

	internal static object Current => s_running;

	/// <summary>Only from an update, for the same reason.</summary>
	public static void Update()
	{
		foreach (string line in s_lines) {
			ModContent.GetInstance<ZenithFocusLab>().Logger.Info(line);
			Main.NewText(line);
		}
		s_lines.Clear();
		// After leaving a world this waits for the title screen.
		if (s_running is { ended: true } && HookMoment.IsSafe)
			Stop();
	}

	public static void CountUpdate()
	{
		if (s_running != null)
			s_running.updates++;
	}

	/// <summary>From any thread: the hooks go with the next <see cref="Update"/> that may move them.</summary>
	public static void Cancel()
	{
		if (s_running is { } running)
			running.ended = true;
	}

	/// <summary>Only where hooks may move.</summary>
	public static void Stop()
	{
		if (s_running == null)
			return;
		On_Main.DoDraw -= Draw;
		s_running.patch.Restore();
		s_running.broken?.Dispose();
		s_running.steady?.Dispose();
		s_running = null;
		GiveMemoryBack();
	}

	/// <summary>
	/// Every frame leaves 100 MB of copies behind. They live long enough to end up where the runtime rarely cleans, and a
	/// computer with 16 GB and a big pack has no room for a few GB of them.
	/// </summary>
	private static void GiveMemoryBack() => GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);

	private static void Draw(On_Main.orig_DoDraw original, Main game, GameTime time)
	{
		var run = s_running;
		// Several updates apart, so that the frames differ from each other, and not at all while the game is paused.
		// Each comparison moves the hooks of the patch.
		if (run == null || run.ended || Main.gameMenu || run.updates < UpdatesBetween || !HookMoment.IsSafe) {
			original(game, time);
			return;
		}
		run.updates = 0;
		try {
			run.Test(() => original(game, time));
		}
		catch (Exception e) {
			run.End(LabCommand.Describe(e));
			// It may have been thrown in the middle of a batch or a render target.
			Try(() => Main.spriteBatch.End());
			Try(() => game.GraphicsDevice.SetRenderTarget(null));
		}

		static void Try(Action action)
		{
			try {
				action();
			}
			catch (Exception) {
			}
		}
	}

	private void Test(Action draw)
	{
		(Verdict verdict, string why) = Judge(draw);
		bool paused = false;
		if (verdict == Verdict.CannotJudge && stop == null) {
			// Water, particles and some effects move while drawing and keep their state on the graphics card, where it
			// cannot be put back. Most of them stand still while the game is paused.
			bool before = Main.gamePaused;
			Main.gamePaused = paused = true;
			try {
				(verdict, string whyPaused) = Judge(draw);
				if (whyPaused != "")
					why += "; while paused: " + whyPaused;
			}
			finally {
				Main.gamePaused = before;
			}
		}
		score.Add(verdict, why, paused);
		if (stop != null || score.Done)
			End(stop);
		else if (score.Tried % FramesBetweenCollections == 0)
			GiveMemoryBack();
	}

	private (Verdict, string) Judge(Action draw)
	{
		patch.Set(false);
		if (state.FindTables() is { } trouble) {
			stop = "STOPPED, this frame cannot be put back: " + trouble;
			return (Verdict.CannotJudge, "");
		}
		state.FindLights();
		for (int i = 0; i < Settle; i++) {
			state.KeepLights();
			draw();
		}
		// Taken after these draws, when what is remembered fits what is on the graphics card.
		state.KeepLights();
		if (state.Take() is { } problem) {
			// The game goes on from here. To put back a part would be worse than to put back nothing.
			stop = "STOPPED, this frame cannot be put back: " + problem;
			return (Verdict.CannotJudge, "");
		}
		feedback.Take();
		var shots = new List<Shot>();
		(Verdict Verdict, string Why) result;
		try {
			Shot first = Next(false), second = Next(false);
			long before = patch.Skipped;
			Shot on = Next(true);
			long now = patch.Skipped - before;
			skipped += now;
			// A patch that finds a mod it cannot work with turns itself off for the session.
			if (!patch.IsActive)
				stop = $"STOPPED, {patch.Id} does not run here: {patch.Status}";
			Shot last = Next(false);
			int width = Main.instance.GraphicsDevice.PresentationParameters.BackBufferWidth;
			result = PixelJudge.Decide(first, second, on, last, now, width, () => Next(false));
			if (result.Verdict is Verdict.Same or Verdict.Different) {
				var (only, restless) = state.Compare(first.State, second.State, on.State, last.State);
				score.AddDetails(PixelJudge.SamePicture(first, on, width), only, restless);
			}
		}
		finally {
			state.Restore();
			feedback.Restore();
			shots.ForEach(shot => buffers.Push(shot.Pixels));
		}
		return state.FindChangedTables() is { } changed ? (Verdict.CannotJudge, "drawing changed what was left out: " + changed) : result;

		Shot Next(bool on)
		{
			if (!state.Restore())
				throw new TimeoutException(GameState.StillAtWork);
			feedback.Restore();
			patch.Set(on);
			broken?.Prepare(on);
			try {
				draw();
			}
			finally {
				broken?.Reset();
			}
			var shot = new Shot(Pixels(), GameState.Describe(), state.Look());
			shots.Add(shot);
			return shot;
		}
	}

	private uint[] Pixels()
	{
		var device = Main.instance.GraphicsDevice;
		int size = device.PresentationParameters.BackBufferWidth * device.PresentationParameters.BackBufferHeight;
		if (!buffers.TryPop(out uint[] pixels) || pixels.Length != size)
			pixels = new uint[size];
		device.GetBackBufferData(pixels);
		return pixels;
	}

	private void End(string why)
	{
		ended = true;
		var screen = Main.instance.GraphicsDevice.PresentationParameters;
		s_lines.Add($"pixels {patch.Id}{(broken == null ? "" : ", made to skip too much")}{(steady == null ? "" : ", steady")}: {(why == null ? "" : why + ". The frames up to there: ")}{string.Join(" | ", score.Lines())}");
		if (score.Judged > 0)
			s_lines.Add(score.Details);
		s_lines.Add($"skipped {skipped} times, {state.Description}, screen {screen.BackBufferWidth}x{screen.BackBufferHeight}, zoom {Main.GameZoomTarget:0.00}, light {Lighting.Mode}");
		s_lines.Add("This holds for these mods only: " + string.Join(", ", ModLoader.Mods.Skip(1).Select(mod => $"{mod.Name} {mod.Version}")));
	}
}

/// <summary>
/// A picture that is drawn into itself again and again, like Infernum's fading shadows, is the only place where its past is
/// kept. Without putting it back no frame with such a shadow would repeat.
/// </summary>
internal sealed class Feedback
{
	private readonly Func<RenderTarget2D> find;

	/// <summary>Used again for every frame, because it is as large as the screen.</summary>
	private byte[] pixels = [];

	/// <param name="id">The patch. Only what it has to do with is looked for.</param>
	public Feedback(string id)
	{
		if (id != "shadow-scan" || !ModLoader.TryGetMod("InfernumMode", out Mod mod))
			return;
		Type system = mod.Code.GetType("InfernumMode.Common.Graphics.ScreenEffects.ShadowIllusionDrawSystem", true);
		PropertyInfo wisps = system.GetProperty("ShadowWispTarget", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
		PropertyInfo target = wisps.PropertyType.GetProperty("Target");
		find = () => (RenderTarget2D)target.GetValue(wisps.GetValue(null));
	}

	public void Take()
	{
		if (find == null)
			return;
		RenderTarget2D target = find();
		// Four bytes for each pixel is what this picture has.
		if (pixels.Length != target.Width * target.Height * 4)
			pixels = new byte[target.Width * target.Height * 4];
		target.GetData(pixels);
	}

	public void Restore()
	{
		find?.Invoke().SetData(pixels);
	}
}

/// <summary>
/// After what the patch hooks, the random numbers, the dust and the gore are again as before it, with the patch and without.
/// So what still differs is not only a different order of random numbers.
/// </summary>
internal sealed class Steady : IDisposable
{
	private readonly Checkpoint checkpoint = new(type => type == typeof(Dust) || type == typeof(Gore) || type == typeof(UnifiedRandom), _ => false);
	private readonly List<Hook> hooks = [];

	/// <summary>Null when that is not possible.</summary>
	public static Steady For(IEnumerable<MethodInfo> methods)
	{
		MethodInfo[] all = [.. methods.Distinct()];
		if (all.Length == 0 || all.Any(method => !method.IsStatic || method.ReturnType != typeof(void) || method.GetParameters().Length > 0))
			return null;
		var steady = new Steady();
		foreach (MethodInfo method in all)
			steady.hooks.Add(new Hook(method, steady.Run));
		return steady;
	}

	private void Run(Action original)
	{
		checkpoint.Clear();
		checkpoint.Add(Main.dust);
		checkpoint.Add(Main.gore);
		checkpoint.Add(Main.rand);
		if (checkpoint.Take() is { } problem)
			throw new InvalidOperationException(problem);
		original();
		checkpoint.Restore();
	}

	public void Dispose() => hooks.ForEach(hook => hook.Dispose());
}

/// <summary>Gives the comparison its turns outside of drawing.</summary>
public sealed class PixelSystem : ModSystem
{
	// Not called while the game is paused: the picture would stay the same.
	public override void PostUpdateEverything() => PixelCompare.CountUpdate();

	public override void PostUpdateInput() => PixelCompare.Update();

	// This is the thread that saves the world, while the main thread draws.
	public override void OnWorldUnload() => PixelCompare.Cancel();
}
