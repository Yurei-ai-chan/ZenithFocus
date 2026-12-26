using System;
using System.Collections.Generic;
using System.Globalization;

namespace ZenithFocus.Shared
{
	/// <summary>One entity type that showed up in a detailed recording.</summary>
	public sealed class TypeRow
	{
		public const string Vanilla = "Terraria";

		public bool IsNpc;
		public int Type;
		public string Mod = Vanilla;
		/// <summary>Internal name, the same in every language.</summary>
		public string Name = "";
		public string DisplayName = "";
		public TypeCost Cost;

		public string FullName => Mod + "/" + Name;
	}

	/// <summary>Averages of one type with the cost of the measuring removed: update parts per sampled update, drawing per sampled draw.</summary>
	public struct TypeFigures
	{
		public double Present;
		public double AiMs;
		public double ModAiMs;
		/// <summary>The vanilla function and the hooks before and after it.</summary>
		public double OtherAiMs;
		public double DamageMs;
		public double DrawMs;
		/// <summary>Everything together, with time that ran inside another measured call counted there only.</summary>
		public double TotalMs;
	}

	public sealed class ModTotal
	{
		public string Mod = "";
		public double NpcMs;
		public double ProjectileMs;

		public double TotalMs => NpcMs + ProjectileMs;
	}

	public static class TypeTable
	{
		public static TypeFigures Figures(TypeRow row, DetailResult d, double frequency)
		{
			TypeCost c = row.Cost;
			double updates = Math.Max(1, d.SampledUpdates), draws = Math.Max(1, d.SampledDraws);
			double toMs = 1000.0 / frequency;
			var f = new TypeFigures {
				Present = c.Present / updates,
				AiMs = DetailResult.CorrectedMs(new DetailProbe { Calls = c.AiCalls, Ticks = c.AiTicks }, c.InnerCalls, 0, d.Cost, frequency) / updates,
				ModAiMs = DetailResult.CorrectedMs(new DetailProbe { Calls = c.ModAiCalls, Ticks = c.ModAiTicks }, 0, 0, d.Cost, frequency) / updates,
				DamageMs = DetailResult.CorrectedMs(new DetailProbe { Calls = c.DamageCalls, Ticks = c.DamageTicks }, 0, c.CanHitCalls, d.Cost, frequency) / updates,
				DrawMs = DetailResult.CorrectedMs(new DetailProbe { Calls = c.DrawCalls, Ticks = c.DrawTicks }, 0, 0, d.Cost, frequency) / draws,
			};
			f.OtherAiMs = Math.Max(0, f.AiMs - f.ModAiMs);
			f.TotalMs = Math.Max(0, f.AiMs + f.DamageMs - c.NestedTicks * toMs / updates) + Math.Max(0, f.DrawMs - c.NestedDrawTicks * toMs / draws);
			return f;
		}

		/// <summary>Most expensive first; equal ones by name, so the order never depends on chance.</summary>
		public static List<TypeRow> Rank(DetailResult d, double frequency)
		{
			var keyed = new List<(double Total, TypeRow Row)>(d.Types.Count);
			foreach (TypeRow row in d.Types)
				keyed.Add((Figures(row, d, frequency).TotalMs, row));
			keyed.Sort((a, b) => {
				int order = b.Total.CompareTo(a.Total);
				if (order == 0)
					order = string.CompareOrdinal(a.Row.FullName, b.Row.FullName);
				if (order == 0)
					order = b.Row.IsNpc.CompareTo(a.Row.IsNpc);
				return order != 0 ? order : a.Row.Type.CompareTo(b.Row.Type);
			});
			return keyed.ConvertAll(k => k.Row);
		}

		/// <summary>Most expensive mod first. The game itself is always there and always last.</summary>
		public static List<ModTotal> ByMod(DetailResult d, double frequency)
		{
			var vanilla = new ModTotal { Mod = TypeRow.Vanilla };
			var byName = new Dictionary<string, ModTotal>(StringComparer.Ordinal);
			foreach (TypeRow row in d.Types) {
				ModTotal total = vanilla;
				if (row.Mod != TypeRow.Vanilla && !byName.TryGetValue(row.Mod, out total))
					byName[row.Mod] = total = new ModTotal { Mod = row.Mod };
				double ms = Figures(row, d, frequency).TotalMs;
				if (row.IsNpc)
					total.NpcMs += ms;
				else
					total.ProjectileMs += ms;
			}
			var list = new List<ModTotal>(byName.Values);
			list.Sort((a, b) => {
				int order = b.TotalMs.CompareTo(a.TotalMs);
				return order != 0 ? order : string.CompareOrdinal(a.Mod, b.Mod);
			});
			list.Add(vanilla);
			return list;
		}

		/// <summary>Compares the raw sums over all types with the totals measured independently of them. Empty when everything agrees.</summary>
		public static List<string> Mismatches(DetailResult d, double frequency)
		{
			var problems = new List<string>();
			if (d.Types == null)
				return problems;
			TypeCost npc = Sum(d.Types, npcs: true), projectile = Sum(d.Types, npcs: false);
			Time("NPC AI", npc.AiTicks, d.Npcs.Outer.Ticks);
			Time("NPC 模組 AI", npc.ModAiTicks, d.Npcs.AI.Ticks);
			Time("NPC 繪製", npc.DrawTicks, d.NpcDraw.Ticks);
			Time("彈幕 AI", projectile.AiTicks, d.Projectiles.Outer.Ticks);
			Time("彈幕模組 AI", projectile.ModAiTicks, d.Projectiles.AI.Ticks);
			Time("彈幕傷害判定", projectile.DamageTicks, d.ProjectileDamage.Ticks);
			Time("彈幕繪製", projectile.DrawTicks, d.ProjectileDraw.Ticks);
			Calls("NPC AI", npc.AiCalls, d.Npcs.Outer.Calls);
			Calls("NPC 內層掛鉤", npc.InnerCalls, d.Npcs.PreAI.Calls + d.Npcs.AI.Calls + d.Npcs.PostAI.Calls);
			Calls("NPC 繪製", npc.DrawCalls, d.NpcDraw.Calls);
			Calls("彈幕 AI", projectile.AiCalls, d.Projectiles.Outer.Calls);
			Calls("彈幕內層掛鉤", projectile.InnerCalls, d.Projectiles.PreAI.Calls + d.Projectiles.AI.Calls + d.Projectiles.PostAI.Calls);
			Calls("彈幕傷害判定", projectile.DamageCalls, d.ProjectileDamage.Calls);
			Calls("能不能打中檢查", projectile.CanHitCalls, d.CanHitCalls);
			Calls("彈幕繪製", projectile.DrawCalls, d.ProjectileDraw.Calls);
			return problems;

			void Time(string what, long sum, long total)
			{
				if (sum != total)
					problems.Add(what + "：時間加總 " + Ms(sum) + " ms，總計 " + Ms(total) + " ms");
			}

			void Calls(string what, long sum, long total)
			{
				if (sum != total)
					problems.Add(what + "：次數加總 " + sum + "，總計 " + total);
			}

			string Ms(long ticks) => (ticks * 1000.0 / frequency).ToString("0.0000", CultureInfo.InvariantCulture);
		}

		public static TypeCost Sum(List<TypeRow> rows, bool npcs)
		{
			var s = new TypeCost();
			foreach (TypeRow row in rows) {
				if (row.IsNpc != npcs)
					continue;
				TypeCost c = row.Cost;
				s.Present += c.Present;
				s.AiCalls += c.AiCalls;
				s.AiTicks += c.AiTicks;
				s.InnerCalls += c.InnerCalls;
				s.ModAiCalls += c.ModAiCalls;
				s.ModAiTicks += c.ModAiTicks;
				s.DamageCalls += c.DamageCalls;
				s.DamageTicks += c.DamageTicks;
				s.CanHitCalls += c.CanHitCalls;
				s.DrawCalls += c.DrawCalls;
				s.DrawTicks += c.DrawTicks;
				s.NestedTicks += c.NestedTicks;
				s.NestedDrawTicks += c.NestedDrawTicks;
			}
			return s;
		}
	}
}
