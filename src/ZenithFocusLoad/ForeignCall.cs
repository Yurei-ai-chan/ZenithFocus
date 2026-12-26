using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Terraria.ModLoader;

namespace ZenithFocusLoad;

/// <summary>A word of a command line. Quoted words stay text even when they look like a number.</summary>
internal readonly record struct Token(string Text, bool Quoted)
{
	public static List<Token> Split(string line)
	{
		var tokens = new List<Token>();
		var word = new StringBuilder();
		bool inside = false, quoted = false;
		foreach (char c in line) {
			if (c == '"') {
				inside = !inside;
				quoted = true;
			}
			else if (char.IsWhiteSpace(c) && !inside) {
				Flush();
			}
			else {
				word.Append(c);
			}
		}
		Flush();
		return tokens;

		void Flush()
		{
			if (word.Length > 0 || quoted)
				tokens.Add(new Token(word.ToString(), quoted));
			word.Clear();
			quoted = false;
		}
	}

	/// <summary>bool, int, float (or double with a trailing d), else string. Mods unbox without converting, so the exact type matters.</summary>
	public object ToValue()
	{
		if (Quoted)
			return Text;
		if (bool.TryParse(Text, out bool flag))
			return flag;
		if (int.TryParse(Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int whole))
			return whole;
		// Without a digit it could still parse, as NaN or Infinity.
		if (!Text.Any(char.IsAsciiDigit))
			return Text;
		if (Text.EndsWith('d') && double.TryParse(Text[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out double wide))
			return wide;
		return float.TryParse(Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float number) ? number : Text;
	}
}

/// <summary>Runs another mod's Mod.Call. Mods are looked up by name while running, so none is a dependency.</summary>
internal static class ForeignCall
{
	private const int MaxReply = 300;

	public static string Run(string modName, IEnumerable<Token> tokens)
	{
		Mod mod = ModLoader.Mods.FirstOrDefault(m => m.Name.Equals(modName, StringComparison.OrdinalIgnoreCase));
		if (mod == null)
			return StlCommand.Text("ModMissing", modName);
		try {
			object result = mod.Call(tokens.Select(token => token.ToValue()).ToArray());
			// Calamity and others hand the exception back as the result.
			if (result is Exception returned)
				return Failure(returned);
			string text = result?.ToString() ?? "null";
			return StlCommand.Text("CallResult", mod.Name, text.Length > MaxReply ? text[..MaxReply] + "…" : text);
		}
		catch (Exception thrown) {
			return Failure(thrown);
		}
	}

	private static string Failure(Exception e) => StlCommand.Text("CallFailed", e.GetType().Name, e.Message);
}
