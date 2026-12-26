using System;
using Microsoft.Xna.Framework;
using ZenithFocusLab;

namespace DrawTests;

static class ArenaTests
{
    static readonly Vector2 Half = new(10, 10);

    public static void Only_what_misses_the_picture_completely_is_outside()
    {
        Expect(false, new(50, 50), 0, Matrix.Identity);
        Expect(false, new(-9, 50), 0, Matrix.Identity);
        Expect(false, new(-11.9f, 50), 0, Matrix.Identity);
        Expect(true, new(-12.1f, 50), 0, Matrix.Identity);
        Expect(true, new(50, 112.1f), 0, Matrix.Identity);
        Expect(false, new(50, 111.9f), 0, Matrix.Identity);
    }

    public static void Rotation_and_zoom_count()
    {
        // On its corner, the square reaches 14.1 pixels far.
        Expect(false, new(-16, 50), MathF.PI / 4, Matrix.Identity);
        Expect(true, new(-16.2f, 50), MathF.PI / 4, Matrix.Identity);
        var zoom = Matrix.CreateTranslation(-50, -50, 0) * Matrix.CreateScale(2) * Matrix.CreateTranslation(50, 50, 0);
        Expect(false, new(14.1f, 50), 0, zoom);
        Expect(true, new(13.9f, 50), 0, zoom);
    }

    static void Expect(bool outside, Vector2 middle, float rotation, Matrix matrix) =>
        Check.Equal(outside, ArenaMath.IsOutside(middle, Half, rotation, matrix, 100, 100, 2), $"at {middle}");
}
