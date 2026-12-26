using System;
using Microsoft.Xna.Framework;
using Terraria;

namespace ZenithFocusLoad;

/// <summary>
/// Moves the player along a fixed path that depends only on the number of updates: a flat figure eight above the start point,
/// or a long zigzag (up and to the left into space, then down and to the left) that keeps entering terrain that was not on the screen yet.
/// </summary>
internal static class Flight
{
	private const float HalfWidth = 600f;
	private const float HalfHeight = 120f;
	public const float Rise = 200f;
	private const float WorldEdge = 700f;
	// How far past the lower edge of space the zigzag goes.
	private const float IntoSpace = 1000f;
	private const float DashRise = 300f;

	private static double angle;
	private static double distance;

	/// <summary>True once the player was moved, so the end of the scene has to bring them back.</summary>
	public static bool Used { get; private set; }

	/// <summary>Runs at the end of the player update, so NPCs see a position and a velocity that match.</summary>
	public static void Step(Player player)
	{
		int speed = Knobs.Get(Knob.Fly), dash = Knobs.Get(Knob.Dash);
		if (dash > 0) {
			double move = dash * 0.2;
			distance += move;
			Vector2 here = DashPoint(player, distance);
			Place(player, here, DashPoint(player, distance + move) - here);
			Used = true;
			return;
		}
		if (speed == 0) {
			if (Used) {
				Place(player, Spot.Origin, Vector2.Zero);
				Reset();
			}
			return;
		}
		// 100 is a top speed of 20 pixels per update, about what late game wings reach in a dash.
		double step = speed * 0.2 / HalfWidth;
		angle += step;
		Vector2 now = PathPoint(player, angle);
		Place(player, now, PathPoint(player, angle + step) - now);
		Used = true;
	}

	private static Vector2 PathPoint(Player player, double at)
	{
		Vector2 point = Spot.Origin + new Vector2((float)Math.Sin(at) * HalfWidth, (float)Math.Sin(at * 2) * HalfHeight - Rise);
		return Vector2.Clamp(point,
			new Vector2(Main.leftWorld + WorldEdge, Main.topWorld + WorldEdge),
			new Vector2(Main.rightWorld - WorldEdge - player.width, Main.bottomWorld - WorldEdge - player.height));
	}

	private static Vector2 DashPoint(Player player, double travelled)
	{
		double sideways = travelled / Math.Sqrt(2), left = Main.leftWorld + WorldEdge, right = Main.rightWorld - WorldEdge - player.width;
		// To the left edge first, then back and forth across the whole world.
		double x = Spot.Origin.X - sideways;
		if (x < left) {
			double back = (left - x) % (2 * (right - left));
			x = left + Math.Min(back, 2 * (right - left) - back);
		}
		// Space starts at 35 % of the surface depth. Every leg goes as far sideways as it goes up or down.
		double low = Spot.Origin.Y - DashRise, high = Math.Max(Main.topWorld + WorldEdge, Main.worldSurface * 16 * 0.35 - IntoSpace);
		double height = Math.Max(1, low - high), leg = sideways % (2 * height);
		return new Vector2((float)x, (float)(low - Math.Min(leg, 2 * height - leg)));
	}

	public static void Place(Player player, Vector2 position, Vector2 velocity)
	{
		player.position = position;
		player.velocity = velocity;
		player.fallStart = (int)(position.Y / 16f);
	}

	/// <summary>Starts the path again from its first point.</summary>
	public static void Rewind() => angle = distance = 0;

	public static void Reset()
	{
		Rewind();
		Used = false;
	}
}
