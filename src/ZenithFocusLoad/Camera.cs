using System;
using Terraria;

namespace ZenithFocusLoad;

/// <summary>Constant-speed side to side pan. Steps once per game update, so the speed does not depend on the frame rate.</summary>
internal static class Camera
{
	private const float Reach = 3000f;
	private const float WorldEdge = 700f;

	private static float offset;
	private static int direction = 1;

	public static void Step()
	{
		int speed = Knobs.Get(Knob.Pan);
		if (speed == 0) {
			offset = 0f;
			return;
		}
		// Turn before the edge of the world, where the game would clamp the camera and stop the motion.
		float home = Main.LocalPlayer.Center.X - Main.screenWidth / 2f;
		float left = -Math.Clamp(home - WorldEdge, 0f, Reach);
		float right = Math.Clamp(Main.maxTilesX * 16f - WorldEdge - Main.screenWidth - home, 0f, Reach);
		offset += direction * speed;
		if (offset >= right)
			direction = -1;
		else if (offset <= left)
			direction = 1;
	}

	public static void Apply()
	{
		if (Session.Active && offset != 0f)
			Main.screenPosition.X += offset;
	}

	public static void Reset()
	{
		offset = 0f;
		direction = 1;
	}
}
