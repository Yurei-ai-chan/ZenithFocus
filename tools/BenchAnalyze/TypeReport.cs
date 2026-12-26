using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using ZenithFocus.Shared;

namespace BenchAnalyze
{
	/// <summary>What the entity types cost in one detailed recording, read from its types.csv.</summary>
	internal sealed class TypeCosts
	{
		/// <summary>Milliseconds per game update, without the estimated cost of measuring.</summary>
		public sealed record Row(string Name, string Mod, double Total, double Ai, double Damage, double Draw, double RawDamageSum, long DamageCalls, long Checks);

		public string Title { get; private init; }
		public string Folder { get; private init; }
		public int Updates { get; private init; }
		/// <summary>The recording counted a frame with several updates as one, so its averages were too high; they are corrected here.</summary>
		public bool Recounted { get; private init; }
		public Row[] Rows { get; private init; }

		public double Total => Rows.Sum(r => r.Total);
		public double Damage => Rows.Sum(r => r.Damage);
		public long Checks => Rows.Sum(r => r.Checks);
		public long DamageCalls => Rows.Sum(r => r.DamageCalls);
		public double RawDamageSum => Rows.Sum(r => r.RawDamageSum);

		public static TypeCosts Load(Recording recording)
		{
			string file = Path.Combine(recording.Location, "types.csv");
			if (!recording.Detailed)
				throw new InputError(recording.Folder + "：不是「詳細取樣」錄製，沒有各類型的時間");
			if (!File.Exists(file))
				throw new InputError(recording.Folder + "：缺少 types.csv（舊版的詳細取樣沒有這個檔）");
			try {
				List<string[]> lines = Parse(File.ReadAllText(file));
				string[] header = lines[0];
				string Cell(string[] line, string name) => line[Array.IndexOf(header, name)];
				double Number(string[] line, string name) => double.Parse(Cell(line, name), CultureInfo.InvariantCulture);
				string[][] body = lines.Skip(1).ToArray();
				int counted = body.Length == 0 ? 0 : (int)Number(body[0], "sampled_updates");
				int updates = (int)Math.Max(counted, recording.SampledUpdates);
				// Drawing is averaged over draws, which were counted right.
				double scale = updates == 0 ? 1 : (double)counted / updates;
				return new TypeCosts {
					Folder = recording.Folder,
					Title = recording.Id + " " + PrivacyFilter.FileNamePart(recording.Label),
					Updates = updates,
					Recounted = updates != counted,
					Rows = body.Select(l => new Row(Plain(Cell(l, "name")) + (Cell(l, "kind") == "npc" ? "（NPC）" : "（彈幕）"), Plain(Cell(l, "mod")),
						Math.Max(0, Number(l, "total_ms_per_update") - Number(l, "draw_ms_per_draw")) * scale + Number(l, "draw_ms_per_draw"),
						Number(l, "ai_ms_per_update") * scale, Number(l, "damage_ms_per_update") * scale, Number(l, "draw_ms_per_draw"),
						Number(l, "damage_raw_ms"), (long)Number(l, "damage_calls"), (long)Number(l, "can_hit_calls"))).ToArray(),
				};
			}
			catch (Exception e) when (e is FormatException or IndexOutOfRangeException or ArgumentException) {
				throw new InputError(recording.Folder + "：types.csv 讀不懂（" + e.GetType().Name + "）");
			}
		}

		/// <summary>Names come from other mods, so a quoted cell may hold commas, quotes and line breaks.</summary>
		private static List<string[]> Parse(string text)
		{
			var lines = new List<string[]>();
			var cells = new List<string>();
			var cell = new StringBuilder();
			bool quoted = false;
			char previous = ',';
			foreach (char c in text) {
				if (c == '"') {
					// A doubled quote closes and opens again; the second one is the text.
					if (!quoted && previous == '"')
						cell.Append(c);
					quoted = !quoted;
				}
				else if (quoted || c != ',' && c != '\n')
					cell.Append(c);
				else {
					cells.Add(cell.ToString());
					cell.Clear();
					if (c == '\n') {
						lines.Add(cells.ToArray());
						cells.Clear();
					}
				}
				previous = c;
			}
			return lines;
		}

		private static string Plain(string name) => string.Concat(name.Where(c => c != '|' && !char.IsControl(c)));
	}

	internal static class TypeReport
	{
		public static string Write(TypeCosts[] all)
		{
			var s = new StringBuilder("# 各類型的時間（詳細取樣）\n\n## 結論\n\n");
			foreach (TypeCosts t in all) {
				s.Append("- **").Append(t.Title).Append("**：");
				if (t.Rows.Length == 0) {
					s.Append("沒有取樣到任何實體。\n");
					continue;
				}
				TypeCosts.Row top = t.Rows.MaxBy(r => r.Total);
				var mod = t.Rows.GroupBy(r => r.Mod).MaxBy(g => g.Sum(r => r.Total));
				s.Append("最貴的類型是 ").Append(top.Name).Append("，每次更新 ").Append(Ms(top.Total)).Append(" ms；最貴的模組是 ").Append(mod.Key).Append("，").Append(Ms(mod.Sum(r => r.Total)))
					.Append(" ms。傷害判定 ").Append(Ms(t.Damage)).Append(" ms，占 ").Append(Report.Share(t.Damage, t.Total)).Append("。\n");
			}
			s.Append("\n時間是每次更新的平均，單位 ms，已扣除估計的量測成本。每個錄製只有一輪，**不是統計比較，小差異不要當真**。\n");
			if (all.Any(t => t.Recounted))
				s.Append("\n有「一幀補跑多次更新」的舊版錄製（").Append(string.Join("、", all.Where(t => t.Recounted).Select(t => t.Title))).Append("）：它的檔案把一幀算成一次更新，數字偏高。這裡已照 frames.csv 的實際更新次數更正，會和它自己的摘要不同。\n");

			Table(s, "彈幕傷害判定與命中檢查", "項目", all, new (string, Func<TypeCosts, string>)[] {
				("取樣的更新數", t => t.Updates.ToString()),
				("傷害判定總時間（取樣期間，ms）", t => (t.Damage * t.Updates).ToString("0.00")),
				("同上，扣除量測成本之前（ms）", t => t.RawDamageSum.ToString("0.00")),
				("命中檢查總次數（取樣期間）", t => t.Checks.ToString()),
				("命中檢查（每次更新）", t => t.Updates == 0 ? "—" : ((double)t.Checks / t.Updates).ToString("0.0")),
				("每次傷害判定做幾次檢查", t => t.DamageCalls == 0 ? "—" : ((double)t.Checks / t.DamageCalls).ToString("0.0")),
				("**平均每次檢查（奈秒）**", t => t.Checks == 0 ? "—" : (t.Damage * t.Updates * 1e6 / t.Checks).ToString("0")),
			});
			s.Append("\n平均每次檢查＝傷害判定總時間 ÷ 檢查次數，包含判定裡的其他工作，所以是上限。每次判定做的檢查越少，這個數字越被固定成本拉高，不能直接互比。\n");

			var types = all.SelectMany(t => t.Rows).GroupBy(r => (r.Name, r.Mod)).OrderByDescending(g => g.Max(r => r.Total)).ToArray();
			Table(s, "最貴的類型（前 " + Math.Min(Limits.TopTypes, types.Length) + " 名，共 " + types.Length + " 種）", "類型 | 模組", all, types.Take(Limits.TopTypes).Select(g =>
				(g.Key.Name + " | " + g.Key.Mod, (Func<TypeCosts, string>)(t => Cell(t.Rows.Where(r => (r.Name, r.Mod) == g.Key))))));
			s.Append("\n括號裡依序是 AI／傷害判定／繪製。依各錄製中最貴的一次排序。\n");

			var mods = all.SelectMany(t => t.Rows.GroupBy(r => r.Mod).Select(g => (g.Key, Total: g.Sum(r => r.Total)))).GroupBy(m => m.Key).OrderByDescending(g => g.Max(m => m.Total));
			Table(s, "依模組合計", "模組", all, mods.Select(g => (g.Key, (Func<TypeCosts, string>)(t => Cell(t.Rows.Where(r => r.Mod == g.Key)))))
				.Append(("**合計**", t => Ms(t.Total))));
			s.Append("\n`Terraria` 是原版的類型。時間算在實體所屬的模組，其他模組掛在它身上的程式也算在裡面。\n\n## 錄製\n\n");
			foreach (TypeCosts t in all)
				s.Append("- ").Append(t.Title).Append("：").Append(t.Folder).Append('\n');
			return s.ToString();
		}

		private static void Table(StringBuilder s, string title, string first, TypeCosts[] all, IEnumerable<(string Name, Func<TypeCosts, string> Cell)> rows)
		{
			s.Append("\n## ").Append(title).Append("\n\n| ").Append(first).Append(" |").Append(string.Concat(all.Select(t => " " + t.Title + " |"))).Append("\n|")
				.Append(string.Concat(first.Split('|').Select(_ => "---|"))).Append(string.Concat(all.Select(_ => "---:|"))).Append('\n');
			foreach ((string name, var cell) in rows)
				s.Append("| ").Append(name).Append(" |").Append(string.Concat(all.Select(t => " " + cell(t) + " |"))).Append('\n');
		}

		private static string Cell(IEnumerable<TypeCosts.Row> rows)
		{
			var found = rows.ToArray();
			return found.Length == 0 ? "—" : "**" + Ms(found.Sum(r => r.Total)) + "**（" + Ms(found.Sum(r => r.Ai)) + "／" + Ms(found.Sum(r => r.Damage)) + "／" + Ms(found.Sum(r => r.Draw)) + "）";
		}

		private static string Ms(double value) => value.ToString("0.000");
	}
}
