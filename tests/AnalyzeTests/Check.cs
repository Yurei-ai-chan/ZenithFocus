using System;
using System.Collections.Generic;

namespace AnalyzeTests
{
	internal static class Check
	{
		public static int Passed;
		public static readonly List<string> Failures = new();
		private static string s_current = "";

		public static void Run(string name, Action test)
		{
			s_current = name;
			int before = Failures.Count;
			try {
				test();
			}
			catch (Exception e) {
				Failures.Add(name + ": threw " + e);
			}
			Console.WriteLine((Failures.Count == before ? "ok    " : "FAIL  ") + name);
		}

		public static void True(bool condition, string what)
		{
			if (condition)
				Passed++;
			else
				Failures.Add(s_current + ": " + what);
		}

		public static void Equal<T>(T expected, T actual, string what) =>
			True(EqualityComparer<T>.Default.Equals(expected, actual), what + ": expected <" + expected + "> but got <" + actual + ">");

		public static void Near(double expected, double actual, string what, double tolerance = 1e-9) =>
			True(Math.Abs(expected - actual) <= tolerance, what + ": expected " + expected + " but got " + actual);

		public static void Contains(string text, string part, string what) =>
			True(text.Contains(part, StringComparison.Ordinal), what + ": missing <" + part + ">");

		public static void Lacks(string text, string part, string what) =>
			True(!text.Contains(part, StringComparison.OrdinalIgnoreCase), what + ": must not contain <" + part + ">");
	}
}
