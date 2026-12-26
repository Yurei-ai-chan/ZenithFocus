using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using ZenithFocus.Shared;

namespace BenchAnalyze
{
	internal static class Cli
	{
		public const int Ok = 0;
		public const int BadInput = 1;
		public const int Refused = 2;

		private const string Usage =
			"用法：\n" +
			"  BenchAnalyze aa \"<資料夾樣式>\"                看重複錄製的雜訊有多大\n" +
			"  BenchAnalyze ab \"<A 樣式>\" \"<B 樣式>\"         比較 B 和 A\n" +
			"  BenchAnalyze types \"<錄製>\" [\"<錄製>\" …]     詳細取樣錄製裡，哪些類型和模組最花時間\n" +
			"  加上 --out <檔案> 會寫成 Markdown 檔，不印到畫面\n" +
			"樣式可以用 * 和 ?，多個樣式用分號隔開，例如 \"rec\\*A-1;rec\\*A-4\"。請加引號。\n";

		public static int Run(string[] args, TextWriter output, TextWriter error)
		{
			// Every number in the report must look the same whatever the region settings are.
			CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
			var filter = new PrivacyFilter(Environment.UserName, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.CurrentDirectory);
			try {
				var rest = args.ToList();
				string file = null;
				int option = rest.IndexOf("--out");
				if (option >= 0 && option + 1 < rest.Count) {
					file = rest[option + 1];
					rest.RemoveRange(option, 2);
				}
				string text;
				switch (rest.FirstOrDefault()) {
					case "aa" when rest.Count == 2:
						Recording[] runs = Load(rest[1], "R");
						RefuseDetailed(runs);
						text = Report.Repeat(runs, Leaf(rest[1]));
						break;
					case "ab" when rest.Count == 3:
						Recording[] a = Load(rest[1], "A"), b = Load(rest[2], "B");
						string both = a.Select(r => r.Location).Intersect(b.Select(r => r.Location), StringComparer.OrdinalIgnoreCase).FirstOrDefault();
						if (both != null)
							throw new InputError(Path.GetFileName(both) + " 同時在 A 和 B 裡");
						RefuseDetailed(a.Concat(b));
						text = Report.Compare(a, b, Leaf(rest[1]), Leaf(rest[2]));
						break;
					case "types" when rest.Count >= 2:
						text = TypeReport.Write(Load(string.Join(';', rest.Skip(1)), "D").Select(TypeCosts.Load).ToArray());
						break;
					default:
						error.Write(Usage);
						return BadInput;
				}
				text = filter.Clean(text);
				if (file == null)
					output.Write(text);
				else {
					File.WriteAllText(file, text);
					output.WriteLine(filter.Clean("已寫入 " + Path.GetFileName(file)));
				}
				return Ok;
			}
			catch (RefusedError e) {
				error.WriteLine(filter.Clean(e.Message));
				return Refused;
			}
			catch (Exception e) when (e is InputError or IOException or UnauthorizedAccessException) {
				error.WriteLine(e is InputError ? filter.Clean(e.Message) : filter.Describe(e));
				return BadInput;
			}
		}

		private sealed class RefusedError(string message) : Exception(message);

		private static void RefuseDetailed(IEnumerable<Recording> runs)
		{
			string[] detailed = runs.Where(r => r.Detailed).Select(r => r.Folder).ToArray();
			if (detailed.Length > 0)
				throw new RefusedError("拒絕比較：" + string.Join("、", detailed) + " 是「詳細取樣」錄製，量測本身就有負擔。請拿掉再比，或改用 types 指令看各類型的時間。");
		}

		private static string[] Find(string patterns)
		{
			var found = new List<string>();
			foreach (string pattern in Split(patterns)) {
				string parent = Path.GetDirectoryName(pattern);
				parent = Path.GetFullPath(string.IsNullOrEmpty(parent) ? "." : parent);
				string[] folders = Directory.Exists(parent) ? Directory.GetDirectories(parent, Path.GetFileName(pattern)) : Array.Empty<string>();
				if (folders.Length == 0)
					throw new InputError("找不到符合「" + Path.GetFileName(pattern) + "」的錄製資料夾");
				found.AddRange(folders);
			}
			if (found.Count == 0)
				throw new InputError("樣式是空的");
			return found.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
		}

		private static Recording[] Load(string patterns, string prefix)
		{
			Recording[] runs = Find(patterns).Select(Recording.Load).OrderBy(r => r.StartedAt).ThenBy(r => r.Folder, StringComparer.Ordinal).ToArray();
			for (int i = 0; i < runs.Length; i++)
				runs[i].Id = prefix + (i + 1);
			return runs;
		}

		private static string Leaf(string patterns) => string.Join("、", Split(patterns).Select(Path.GetFileName));

		private static IEnumerable<string> Split(string patterns) =>
			patterns.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Path.TrimEndingDirectorySeparator);
	}
}
