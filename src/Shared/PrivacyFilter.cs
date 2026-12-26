using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace ZenithFocus.Shared
{
	/// <summary>Keeps user names and local paths out of everything that is written or logged.</summary>
	public sealed class PrivacyFilter
	{
		public const string Placeholder = "<path>";

		private static readonly Regex QuotedPath = new(@"(['""])(?:[A-Za-z]:[\\/]|\\\\|/(?:home|Users|mnt|var|tmp|opt)/)[^'""\r\n]*\1", RegexOptions.CultureInvariant);
		private static readonly Regex BarePath = new(@"(?:[A-Za-z]:[\\/]|\\\\[^\\\s]+\\|/(?:home|Users)/)[^\s'"",;<>|]*", RegexOptions.CultureInvariant);

		private readonly List<string> _paths = new();
		private readonly string _userName;

		public PrivacyFilter(string userName, params string[] paths)
		{
			_userName = userName != null && userName.Length >= 3 ? userName : null;
			foreach (string path in paths) {
				string trimmed = path?.TrimEnd('\\', '/');
				if (string.IsNullOrEmpty(trimmed) || trimmed.Length < 4)
					continue;
				_paths.Add(trimmed);
				_paths.Add(trimmed.Replace('\\', '/'));
			}
			// Longest first, or a parent folder would be replaced and leave the rest of the path behind.
			_paths.Sort((a, b) => b.Length.CompareTo(a.Length));
		}

		public string Clean(string text)
		{
			if (string.IsNullOrEmpty(text))
				return "";
			text = QuotedPath.Replace(text, Placeholder);
			foreach (string path in _paths)
				text = text.Replace(path, Placeholder, StringComparison.OrdinalIgnoreCase);
			text = BarePath.Replace(text, Placeholder);
			if (_userName != null)
				text = text.Replace(_userName, "<user>", StringComparison.OrdinalIgnoreCase);
			return text;
		}

		/// <summary>Type and message only: a stack trace can carry source paths.</summary>
		public string Describe(Exception e) => e.GetType().Name + ": " + Clean(e.Message);

		/// <summary>Makes free text safe as part of a folder name on any system; empty input stays empty.</summary>
		public static string FileNamePart(string text, int maxLength = 40)
		{
			if (string.IsNullOrWhiteSpace(text))
				return "";
			var result = new StringBuilder(maxLength);
			foreach (char c in text.Trim()) {
				if (result.Length >= maxLength)
					break;
				bool allowed = char.IsLetterOrDigit(c) || c == '_' || c == '-';
				if (allowed)
					result.Append(c);
				else if (result.Length > 0 && result[^1] != '_')
					result.Append('_');
			}
			// A cut surrogate pair is not a letter by itself, so it was already dropped above.
			return result.ToString().Trim('_');
		}

		/// <summary>Adds a number when the folder already exists.</summary>
		public static string UniqueDirectory(string parent, string name)
		{
			string path = Path.Combine(parent, name);
			for (int i = 2; Directory.Exists(path); i++)
				path = Path.Combine(parent, name + "-" + i);
			return path;
		}
	}
}
