using System;
using System.Collections;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.ModLoader;

namespace ZenithFocusLab;

/// <summary>
/// Counts how many particles of the arena around Supreme Calamitas are drawn completely outside the picture they are drawn
/// into. Leaving those out is only worth it when they are most of them.
/// </summary>
public sealed class ArenaCount : ModSystem
{
	/// <summary>How far a particle has to be outside to count, in pixels.</summary>
	private const float Margin = 2;

	private const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

	private static bool s_on;
	private static long s_frames, s_empty, s_all, s_outside;
	private static int s_most;
	private static string s_target = "", s_failed;

	private Func<IList> particles;
	private Func<Texture2D> usualTexture;
	private object metaball;
	private FieldInfo texture, center, scale, size, rotation, frames, targets;

	internal static string Take()
	{
		s_on = true;
		string text = s_failed ?? (s_frames == 0 ? "counting from now on" : $"{s_frames} frames with particles, {s_empty} without: {(double)s_all / s_frames:0} particles per frame, at most {s_most}, "
			+ $"{100.0 * s_outside / s_all:0.0} % of them outside the {s_target} picture");
		(s_frames, s_empty, s_all, s_outside, s_most) = (0, 0, 0, 0, 0);
		return text;
	}

	public override void Unload() => s_on = false;

	// The arena is drawn into its picture earlier in the same frame, with the same camera and matrix.
	public override void PostDrawTiles()
	{
		if (!s_on || s_failed != null)
			return;
		try {
			if (particles == null && !Find()) {
				s_failed = "CalamityMod is not loaded";
				return;
			}
			Count();
		}
		catch (Exception e) {
			s_failed = LabCommand.Describe(e);
		}
	}

	private bool Find()
	{
		if (!ModLoader.TryGetMod("CalamityMod", out Mod calamity))
			return false;
		Type arena = calamity.Code.GetType("CalamityMod.Graphics.Metaballs.ScalArenaMetaball", throwOnError: true);
		MethodInfo list = arena.GetProperty("Particles", Any).GetMethod;
		Type particle = list.ReturnType.GenericTypeArguments[0];
		(texture, center, scale) = (particle.GetField("TextureToUse", Any), particle.GetField("Center", Any), particle.GetField("Scale", Any));
		(size, rotation, frames) = (particle.GetField("Size", Any), particle.GetField("rotation", Any), particle.GetField("MaxFrames", Any));
		targets = arena.GetField("LayerTargets", Any);
		foreach (object ball in (IEnumerable)calamity.Code.GetType("CalamityMod.Graphics.Metaballs.MetaballManager", throwOnError: true).GetField("metaballs", Any).GetValue(null)) {
			if (ball.GetType() == arena)
				metaball = ball;
		}
		usualTexture = () => ModContent.Request<Texture2D>("CalamityMod/ExtraTextures/BasicCircle").Value;
		particles = () => (IList)list.Invoke(null, null);
		return true;
	}

	private void Count()
	{
		IList all = particles();
		if (all.Count == 0) {
			s_empty++;
			return;
		}
		var layers = (IList)targets.GetValue(metaball);
		var target = (Texture2D)layers[0].GetType().GetProperty("Target", Any).GetValue(layers[0]);
		s_target = $"{target.Width}x{target.Height}";
		int outside = 0;
		foreach (object particle in all) {
			var image = (Texture2D)texture.GetValue(particle) ?? usualTexture();
			Vector2 source = new(image.Width, image.Height / (int)frames.GetValue(particle));
			Vector2 half = source * (Vector2)scale.GetValue(particle) * (float)size.GetValue(particle) / image.Width / 2;
			// Calamity moves the camera by two pixels meanwhile, because the picture is larger than the screen.
			Vector2 middle = (Vector2)center.GetValue(particle) - Main.screenPosition + new Vector2(2);
			if (ArenaMath.IsOutside(middle, half, (float)rotation.GetValue(particle), Main.GameViewMatrix.TransformationMatrix, target.Width, target.Height, Margin))
				outside++;
		}
		s_frames++;
		s_all += all.Count;
		s_outside += outside;
		s_most = Math.Max(s_most, all.Count);
	}
}
