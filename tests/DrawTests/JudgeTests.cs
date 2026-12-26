using System;
using System.Linq;
using ZenithFocusLab;

namespace DrawTests;

/// <summary>Letters stand for what a draw came out as: off, off, on, off, and off once more if it comes to that.</summary>
static class JudgeTests
{
    const int Width = 4;

    public static void Only_a_frame_that_repeats_is_judged()
    {
        Expect(Verdict.Same, "aaaa");
        Expect(Verdict.Different, "aabaa");
        // Changes by itself, whatever the patch does.
        Expect(Verdict.CannotJudge, "abaa");
        Expect(Verdict.CannotJudge, "abab");
        Expect(Verdict.CannotJudge, "aabab");
        Expect(Verdict.CannotJudge, "aaabc");
        Expect(Verdict.CannotJudge, "aabcd");
    }

    public static void What_stays_changed_after_the_patch_was_on_is_neither_same_nor_different()
    {
        Expect(Verdict.Changed, "aaabb");
        Expect(Verdict.Changed, "aabbb");
    }

    public static void An_equal_frame_without_a_skip_does_not_count()
    {
        Expect(Verdict.NotUsed, "aaaa", skipped: 0);
        Expect(Verdict.Different, "aabaa", skipped: 0);
    }

    public static void Random_numbers_and_dust_count_like_pixels()
    {
        var picture = new uint[8];
        Shot plain = new(picture, "random 1"), other = new(picture, "random 2");
        var (verdict, why) = PixelJudge.Decide(plain, plain, other, plain, 1, Width, () => plain);
        Check.Equal(Verdict.Different, verdict, "verdict");
        Check.Equal("random 1 became random 2", why, "why");
    }

    public static void Differences_are_measured_without_alpha()
    {
        uint[] a = new uint[12], b = new uint[12];
        b[0] = 0xFF000000;
        Check.Equal(null, PixelJudge.Difference(new(a, ""), new(b, ""), Width), "only alpha");
        a[5] = 0x00102030;
        b[5] = 0x00112C30;
        b[10] = 0x00000003;
        Check.Equal("2 pixels, by up to 12, in x 1-2, y 1-2", PixelJudge.Difference(new(a, ""), new(b, ""), Width), "two pixels");
        Check.Equal("another screen size", PixelJudge.Difference(new(a, ""), new(new uint[4], ""), Width), "size");
    }

    public static void The_result_is_only_same_when_enough_frames_are()
    {
        Check.Equal("SAME", Score(5, false, "sssss").Result, "enough");
        Check.True(Score(5, false, "ssss").Result.StartsWith("CANNOT JUDGE"), "too few");
        Check.True(Score(5, false, "uuuuuuuuuuuuuuuuuuuu").Result.StartsWith("CANNOT JUDGE"), "never used");
        Check.True(Score(5, false, "ccccccccccccccccssss").Result.StartsWith("CANNOT JUDGE"), "hardly ever judged");
        Check.Equal("DIFFERENT", Score(5, false, "sssssd").Result, "one is enough");
        Check.True(Score(5, false, "sssssh").Result.StartsWith("CANNOT JUDGE"), "something stays");
    }

    public static void Details_say_what_else_the_patch_changes()
    {
        uint[] a = [1, 2], b = [1, 2 | 0xFF000000], c = [1, 3];
        Check.Equal((true, true, false, false), (PixelJudge.SamePicture(new(a, "x"), new(a, "y"), 2), PixelJudge.SamePicture(new(a, ""), new(b, ""), 2),
            PixelJudge.SamePicture(new(a, ""), new(c, ""), 2), PixelJudge.SamePicture(new(a, ""), new([1], ""), 2)), "pictures");
        var score = Score(3, false, "dsd");
        score.AddDetails(true, ["Dust.scale", "Player.timer"], ["Clock.now"]);
        score.AddDetails(false, ["Dust.scale"], ["Clock.now"]);
        score.AddDetails(true, [], []);
        Check.Equal("The PICTURE was the same in 2 of 3 judged frames. Fields that came out otherwise only with the patch: Dust.scale 2x, Player.timer 1x. "
            + "Fields that come out otherwise with every draw, so that nobody can tell: 1, as Clock.now", score.Details, "details");
    }

    public static void A_test_ends()
    {
        Check.True(!Score(5, false, "ssss").Done, "not yet");
        Check.True(Score(5, false, "sscsss").Done, "enough judged");
        Check.True(!Score(5, false, new string('c', 19)).Done, "still trying");
        Check.True(Score(5, false, new string('c', 20)).Done, "given up");
    }

    public static void A_counterexample_has_to_be_noticed()
    {
        Check.True(Score(5, true, "sssds").Result.StartsWith("NOTICED"), "noticed");
        Check.True(Score(5, true, "sssss").Result.StartsWith("NOT NOTICED"), "missed");
        Check.True(Score(5, true, "ccccc").Result.StartsWith("CANNOT JUDGE"), "nothing judged");
    }

    static PixelScore Score(int wanted, bool broken, string frames)
    {
        var score = new PixelScore(wanted, broken);
        foreach (char frame in frames)
        {
            score.Add(frame switch { 's' => Verdict.Same, 'd' => Verdict.Different, 'c' => Verdict.CannotJudge, 'h' => Verdict.Changed, _ => Verdict.NotUsed },
                "why", whilePaused: false);
        }
        Check.True(score.Lines().Count() is > 1 and < 14, "a few lines");
        return score;
    }

    static void Expect(Verdict expected, string draws, long skipped = 1)
    {
        var shots = draws.Select(letter => new Shot(Enumerable.Repeat((uint)letter, 8).ToArray(), "")).ToArray();
        Func<Shot> again = () => shots.Length > 4 ? shots[4] : throw new Exception("drawn a fifth time for nothing");
        Check.Equal(expected, PixelJudge.Decide(shots[0], shots[1], shots[2], shots[3], skipped, Width, again).Verdict, draws);
    }
}
