using System;
using System.Collections.Generic;
using System.Linq;

namespace ZenithFocusLab;

/// <summary>One draw of a frame: the finished picture, and the random numbers, dust and gore after it.</summary>
/// <param name="State">Everything else that is remembered, see <see cref="Checkpoint.Look()"/>.</param>
internal sealed record Shot(uint[] Pixels, string Rest, ulong[][] State = null);

internal enum Verdict
{
	/// <summary>The frame does not even repeat without the patch, so it says nothing about the patch.</summary>
	CannotJudge,
	/// <summary>The patch had nothing to skip, so an equal picture says nothing about it either.</summary>
	NotUsed,
	/// <summary>The frame repeated until the patch was on, and then came out otherwise with it off as well. Chance or not, this is no proof.</summary>
	Changed,
	Same,
	Different,
}

/// <summary>
/// Decides what the draws of one frame prove. Only a frame that comes out the same three times without the patch counts,
/// the third time after the patch was on: then it left nothing behind that changes a later draw.
/// </summary>
internal static class PixelJudge
{
	// The game leaves any alpha behind, and nobody sees it.
	private const uint Color = 0x00FFFFFF;

	/// <param name="skipped">How often the patch left something out during the draw with it.</param>
	/// <param name="again">Draws the frame once more without the patch. Only used when something differs.</param>
	public static (Verdict Verdict, string Why) Decide(Shot first, Shot second, Shot on, Shot last, long skipped, int width, Func<Shot> again)
	{
		if (Difference(first, second, width) is { } unstable)
			return (Verdict.CannotJudge, unstable);
		string with = Difference(first, on, width), after = Difference(first, last, width);
		if (with == null && after == null)
			return (skipped > 0 ? Verdict.Same : Verdict.NotUsed, "");
		// Once more, to tell a frame that changes by itself from one that the patch changed.
		if (Difference(last, again(), width) is { } changing)
			return (Verdict.CannotJudge, changing);
		return after == null ? (Verdict.Different, with) : (Verdict.Changed, after);
	}

	/// <summary>Whatever else differs.</summary>
	public static bool SamePicture(Shot a, Shot b, int width) =>
		a.Pixels.Length == b.Pixels.Length && (a.Pixels.AsSpan().SequenceEqual(b.Pixels) || DescribePixels(a.Pixels, b.Pixels, width) == null);

	/// <summary>Null when there is none.</summary>
	public static string Difference(Shot a, Shot b, int width)
	{
		var parts = new List<string>();
		if (a.Pixels.Length != b.Pixels.Length)
			parts.Add("another screen size");
		else if (!a.Pixels.AsSpan().SequenceEqual(b.Pixels))
			parts.Add(DescribePixels(a.Pixels, b.Pixels, width));
		if (a.Rest != b.Rest)
			parts.Add($"{a.Rest} became {b.Rest}");
		string text = string.Join("; ", parts.Where(part => part != null));
		return text == "" ? null : text;
	}

	private static string DescribePixels(uint[] a, uint[] b, int width)
	{
		int count = 0, most = 0, left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
		for (int i = 0; i < a.Length; i++) {
			if (((a[i] ^ b[i]) & Color) == 0)
				continue;
			count++;
			for (int shift = 0; shift < 24; shift += 8)
				most = Math.Max(most, Math.Abs((int)(a[i] >> shift & 255) - (int)(b[i] >> shift & 255)));
			(int x, int y) = (i % width, i / width);
			(left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
		}
		return count == 0 ? null : $"{count} pixels, by up to {most}, in x {left}-{right}, y {top}-{bottom}";
	}
}

/// <summary>Adds up the frames of one test.</summary>
internal sealed class PixelScore(int wanted, bool broken)
{
	private const int Examples = 3;

	private readonly Dictionary<Verdict, int> frames = [];
	private readonly Dictionary<Verdict, List<string>> examples = [];
	private readonly Dictionary<string, int> only = [];
	private readonly HashSet<string> restless = [];
	private int paused, samePicture;

	public int Judged => Of(Verdict.Same) + Of(Verdict.Different);

	public int Tried => frames.Values.Sum();

	/// <summary>Frames that can never be judged must not keep the test running forever.</summary>
	public bool Done => Judged >= wanted || Tried >= wanted * 4;

	private int Of(Verdict verdict) => frames.GetValueOrDefault(verdict);

	public void Add(Verdict verdict, string why, bool whilePaused)
	{
		frames[verdict] = Of(verdict) + 1;
		if (whilePaused && verdict is (Verdict.Same or Verdict.Different))
			paused++;
		if (!examples.TryGetValue(verdict, out List<string> texts))
			examples[verdict] = texts = [];
		if (why != "" && texts.Count < Examples)
			texts.Add(why);
	}

	/// <summary>For every frame that was judged.</summary>
	/// <param name="picture">Whether the picture was the same with the patch.</param>
	/// <param name="onlyWithPatch">Fields that came out otherwise with the patch, and always the same without it.</param>
	/// <param name="always">Fields that come out otherwise every time.</param>
	public void AddDetails(bool picture, string[] onlyWithPatch, string[] always)
	{
		samePicture += picture ? 1 : 0;
		foreach (string field in onlyWithPatch)
			only[field] = only.GetValueOrDefault(field) + 1;
		restless.UnionWith(always);
	}

	/// <summary>
	/// What the patch changes besides the picture. This does not count for the result: a patch may say that it leaves
	/// something out, and then somebody has to read whether it is only that.
	/// </summary>
	public string Details => $"The PICTURE was the same in {samePicture} of {Judged} judged frames. Fields that came out otherwise only with the patch: "
		+ (only.Count == 0 ? "none" : string.Join(", ", only.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key).Take(60).Select(pair => $"{pair.Key} {pair.Value}x")) + (only.Count > 60 ? $" and {only.Count - 60} more" : ""))
		+ $". Fields that come out otherwise with every draw, so that nobody can tell: {restless.Count}{(restless.Count == 0 ? "" : ", as " + string.Join(", ", restless.Order().Take(30)))}";

	public string Result
	{
		get {
			if (broken) {
				return Of(Verdict.Different) > 0 ? $"NOTICED: skipping too much was reported in {Of(Verdict.Different)} of {Judged} judged frames"
					: Judged > 0 ? "NOT NOTICED: skipping too much changed nothing here, so an equal result in this scene proves nothing"
					: "CANNOT JUDGE the comparison here";
			}
			return Of(Verdict.Different) > 0 ? "DIFFERENT"
				: Of(Verdict.Changed) > 0 ? "CANNOT JUDGE: the patch may leave something behind"
				: Judged >= wanted ? "SAME"
				: "CANNOT JUDGE: too few frames where it is possible to tell";
		}
	}

	public IEnumerable<string> Lines()
	{
		yield return $"{Result}. {Tried} frames: {Of(Verdict.Same)} the same, {Of(Verdict.Different)} different, {Of(Verdict.CannotJudge)} cannot be judged, "
			+ $"{Of(Verdict.Changed)} changed after the patch was on, {Of(Verdict.NotUsed)} where it had nothing to skip. {paused} of the judged ones only repeat while the game is paused.";
		foreach ((Verdict verdict, List<string> texts) in examples.OrderByDescending(pair => pair.Key)) {
			foreach (string text in texts)
				yield return $"{verdict}: {text}";
		}
	}
}
