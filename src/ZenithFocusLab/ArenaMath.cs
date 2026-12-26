using System;
using Microsoft.Xna.Framework;

namespace ZenithFocusLab;

internal static class ArenaMath
{
	/// <summary>Whether a rotated rectangle, drawn with this matrix, misses the picture completely and by at least the margin.</summary>
	public static bool IsOutside(Vector2 middle, Vector2 half, float rotation, Matrix matrix, int width, int height, float margin)
	{
		(float sin, float cos) = MathF.SinCos(rotation);
		Vector2 least = new(float.MaxValue), most = new(float.MinValue);
		for (int corner = 0; corner < 4; corner++) {
			float x = (corner & 1) == 0 ? -half.X : half.X, y = (corner & 2) == 0 ? -half.Y : half.Y;
			Vector2 point = Vector2.Transform(middle + new Vector2(x * cos - y * sin, x * sin + y * cos), matrix);
			least = Vector2.Min(least, point);
			most = Vector2.Max(most, point);
		}
		return most.X < -margin || most.Y < -margin || least.X > width + margin || least.Y > height + margin;
	}
}
