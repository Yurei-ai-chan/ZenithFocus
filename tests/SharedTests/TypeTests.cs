using System;
using System.Collections.Generic;
using System.IO;
using ZenithFocus.Shared;
using static SharedTests.Check;

namespace SharedTests
{
	internal static class TypeTests
	{
		public static void Run()
		{
			Check.Run("types: order by total per update", Order);
			Check.Run("types: totals per mod", ModTotals);
			Check.Run("types: the type is the one at the start", TypeChanges);
			Check.Run("types: nested calls", Nested);
			Check.Run("types: damage inside the AI is added up once", DamageInsideAi);
			Check.Run("types: one kind running the other", AcrossKinds);
			Check.Run("types: exceptions leave the books balanced", Exceptions);
			Check.Run("types: hook cost is subtracted like in the totals", HookCost);
			Check.Run("types: sums that disagree are reported", Disagreement);
			Check.Run("types: csv with special characters", SpecialNames);
			Check.Run("types: no entity at all", Nothing);
			Check.Run("types: numbers out of range", OutOfRange);
			Check.Run("types: booking allocates nothing", NoAllocation);
		}

		private sealed class Thing
		{
			public int Type;
		}

		/// <summary>
		/// Stands in for the hooks: one clock in microseconds, totals kept apart from the ledgers, and the same order of calls.
		/// </summary>
		private sealed class Rig
		{
			private sealed class Total
			{
				public DetailProbe Data;
				public int Depth;
			}

			private readonly Dictionary<(bool, TypePart), Total> _totals = new();
			private long _now;
			private long _hits;

			public readonly TypeLedger Npcs, Projectiles;
			public DetailCost Cost;
			public int Updates = 1, Draws = 1;

			public Rig()
			{
				var open = new TypeLedger.OpenCalls();
				Npcs = new TypeLedger(20, open);
				Projectiles = new TypeLedger(20, open);
			}

			public void Work(double ms) => _now += (long)Math.Round(ms * 1000);

			public void Npc(TypePart part, Thing thing, Action body) => Call(true, Npcs, part, thing, body);

			public void Projectile(TypePart part, Thing thing, Action body) => Call(false, Projectiles, part, thing, body);

			public void Hits(Thing thing, int count)
			{
				for (int i = 0; i < count; i++) {
					_hits++;
					Projectiles.CountHit(thing, thing.Type);
				}
			}

			private void Call(bool npc, TypeLedger ledger, TypePart part, Thing thing, Action body)
			{
				Total total = Get(npc, part);
				TypeLedger.Scope scope = ledger.Enter(part, thing, thing.Type);
				total.Data.Calls++;
				total.Depth++;
				long start = _now;
				try {
					body();
				}
				finally {
					long ticks = _now - start;
					if (--total.Depth == 0)
						total.Data.Ticks += ticks;
					ledger.Exit(scope, ticks);
				}
			}

			private Total Get(bool npc, TypePart part) => _totals.TryGetValue((npc, part), out Total t) ? t : _totals[(npc, part)] = new Total();

			public DetailResult Result(params (bool Npc, int Type, string Mod, string Name)[] names)
			{
				var d = new DetailResult { SampleEvery = 16, SampledUpdates = Updates, SampledDraws = Draws, Cost = Cost, CanHitCalls = _hits, Types = new List<TypeRow>() };
				d.Npcs.Outer = Get(true, TypePart.Ai).Data;
				d.Npcs.AI = Get(true, TypePart.ModAi).Data;
				d.NpcDraw = Get(true, TypePart.Draw).Data;
				d.Projectiles.Outer = Get(false, TypePart.Ai).Data;
				d.Projectiles.AI = Get(false, TypePart.ModAi).Data;
				d.ProjectileDamage = Get(false, TypePart.Damage).Data;
				d.ProjectileDraw = Get(false, TypePart.Draw).Data;
				foreach (bool npc in new[] { true, false }) {
					TypeLedger ledger = npc ? Npcs : Projectiles;
					for (int type = 0; type < ledger.TypeCount; type++) {
						if (ledger[type].IsEmpty)
							continue;
						var row = new TypeRow { IsNpc = npc, Type = type, Name = "T" + type, Cost = ledger[type] };
						foreach (var name in names)
							if (name.Npc == npc && name.Type == type)
								(row.Mod, row.Name) = (name.Mod, name.Name);
						d.Types.Add(row);
					}
				}
				return d;
			}
		}

		private static TypeFigures Figures(DetailResult d, bool npc, int type) =>
			TypeTable.Figures(d.Types.Find(r => r.IsNpc == npc && r.Type == type), d, Frames.Frequency);

		private static void Balanced(DetailResult d) => Equal("", string.Join("; ", TypeTable.Mismatches(d, Frames.Frequency)), "sums equal the totals");

		private static double TotalMs(DetailResult d)
		{
			double sum = 0;
			foreach (TypeRow row in d.Types)
				sum += TypeTable.Figures(row, d, Frames.Frequency).TotalMs;
			return sum;
		}

		private static string Csv(DetailResult d)
		{
			var writer = new StringWriter();
			CsvOutput.WriteTypes(writer, d, Frames.Frequency);
			return writer.ToString();
		}

		private static string Summary(DetailResult d) =>
			SummaryText.Write(new SessionInfo { Detailed = true, Detail = d }, new Frames(2).Add(npcs: 1).Analyze(), Frames.Phases, Frames.Frequency);

		private static DetailResult Fight()
		{
			var rig = new Rig { Updates = 2, Draws = 2 };
			Thing boss = new() { Type = 5 }, slime = new() { Type = 1 }, bolt = new() { Type = 7 }, arrow = new() { Type = 2 };
			for (int update = 0; update < 2; update++) {
				rig.Npcs.CountPresent(5);
				rig.Npcs.CountPresent(1);
				rig.Npcs.CountPresent(1);
				rig.Projectiles.CountPresent(7);
				rig.Npc(TypePart.Ai, boss, () => { rig.Work(1); rig.Npc(TypePart.ModAi, boss, () => rig.Work(3)); });
				rig.Npc(TypePart.Ai, slime, () => rig.Work(0.25));
				rig.Npc(TypePart.Ai, slime, () => rig.Work(0.25));
				rig.Projectile(TypePart.Ai, bolt, () => rig.Work(0.5));
				rig.Projectile(TypePart.Ai, bolt, () => rig.Work(0.5));
				rig.Projectile(TypePart.Damage, bolt, () => { rig.Work(4); rig.Hits(bolt, 3); });
				rig.Projectile(TypePart.Ai, arrow, () => rig.Work(0.1));
				rig.Npc(TypePart.Draw, boss, () => rig.Work(2));
				rig.Projectile(TypePart.Draw, bolt, () => rig.Work(0.5));
			}
			return rig.Result((true, 5, "BossMod", "Boss"), (false, 7, "BossMod", "Bolt"), (false, 2, "Terraria", "WoodenArrowFriendly"), (true, 1, "Terraria", "BlueSlime"));
		}

		private static void Order()
		{
			DetailResult d = Fight();
			Balanced(d);
			List<TypeRow> ranked = TypeTable.Rank(d, Frames.Frequency);
			Equal("BossMod/Boss,BossMod/Bolt,Terraria/BlueSlime,Terraria/WoodenArrowFriendly", string.Join(",", ranked.ConvertAll(r => r.FullName)), "order");
			TypeFigures boss = Figures(d, true, 5);
			Near(6, boss.TotalMs, "boss total");
			Near(4, boss.AiMs, "boss ai");
			Near(3, boss.ModAiMs, "boss mod ai");
			Near(1, boss.OtherAiMs, "boss other");
			Near(2, boss.DrawMs, "boss draw");
			Near(1, boss.Present, "boss present");
			Near(2, Figures(d, true, 1).Present, "slimes present");
			TypeFigures bolt = Figures(d, false, 7);
			Near(5.5, bolt.TotalMs, "bolt total");
			Near(4, bolt.DamageMs, "bolt damage");
			Equal(6L, d.Types.Find(r => !r.IsNpc && r.Type == 7).Cost.CanHitCalls, "bolt hit checks");
			string text = Summary(d);
			Contains(text, "| BossMod/Boss | NPC | 1.0 | **6.000** | 4.000 | 3.000 | 1.000 | — | 2.000 |", "boss row");
			Contains(text, "| BossMod/Bolt | 彈幕 | 1.0 | **5.500** | 1.000 | 0.000 | 1.000 | 4.000 | 0.500 |", "bolt row");

			// Equal cost: by name, whatever the order they were found in.
			var tie = new DetailResult { SampledUpdates = 1, Types = new List<TypeRow> { new() { Name = "B" }, new() { Name = "A" }, new() { Name = "A", IsNpc = true } } };
			Equal("A True,A False,B False", string.Join(",", TypeTable.Rank(tie, Frames.Frequency).ConvertAll(r => r.Name + " " + r.IsNpc)), "ties");

			var many = new Rig();
			for (int type = 1; type < 20; type++) {
				var thing = new Thing { Type = type };
				double ms = type;
				many.Npc(TypePart.Ai, thing, () => many.Work(ms));
			}
			string shown = Summary(many.Result());
			Contains(shown, "| Terraria/T5 |", "place 15");
			Lacks(shown, "| Terraria/T4 |", "place 16");
			Contains(shown, "共出現 19 種", "how many there were");
			Equal(20, Csv(many.Result()).Split('\n', StringSplitOptions.RemoveEmptyEntries).Length, "the csv has all of them");
		}

		private static void ModTotals()
		{
			DetailResult d = Fight();
			List<ModTotal> mods = TypeTable.ByMod(d, Frames.Frequency);
			Equal(2, mods.Count, "rows");
			Equal("BossMod", mods[0].Mod, "most expensive first");
			Near(6, mods[0].NpcMs, "npcs");
			Near(5.5, mods[0].ProjectileMs, "projectiles");
			Near(11.5, mods[0].TotalMs, "sum");
			Equal(TypeRow.Vanilla, mods[1].Mod, "the game is last");
			Near(0.5, mods[1].NpcMs, "vanilla npcs");
			Near(0.1, mods[1].ProjectileMs, "vanilla projectiles");
			Near(TotalMs(d), mods[0].TotalMs + mods[1].TotalMs, "nothing lost");
			string text = Summary(d);
			Contains(text, "| BossMod | 6.000 | 5.500 | 11.500 |", "mod row");
			Contains(text, "| 原版 | 0.500 | 0.100 | 0.600 |", "vanilla row");

			var expensive = new Rig();
			var slime = new Thing { Type = 1 };
			var pet = new Thing { Type = 2 };
			expensive.Npc(TypePart.Ai, slime, () => expensive.Work(9));
			expensive.Npc(TypePart.Ai, pet, () => expensive.Work(1));
			mods = TypeTable.ByMod(expensive.Result((true, 2, "PetMod", "Pet")), Frames.Frequency);
			Equal("PetMod,Terraria", string.Join(",", mods.ConvertAll(m => m.Mod)), "the game stays last even when it costs the most");
		}

		private static void TypeChanges()
		{
			var rig = new Rig();
			var npc = new Thing { Type = 3 };
			rig.Npc(TypePart.Ai, npc, () => {
				// The game puts another type in while the vanilla function runs...
				npc.Type = 9;
				rig.Work(2);
				npc.Type = 3;
				// ...and this AI turns the entity into something else before its mod part ends.
				rig.Npc(TypePart.ModAi, npc, () => { npc.Type = 4; rig.Work(1); });
			});
			rig.Npc(TypePart.Ai, npc, () => rig.Work(0.5));
			var projectile = new Thing { Type = 3 };
			rig.Projectile(TypePart.Ai, projectile, () => {
				projectile.Type = 9;
				rig.Projectile(TypePart.Damage, projectile, () => { rig.Work(1); rig.Hits(projectile, 2); });
				rig.Projectiles.CountInner(projectile, projectile.Type);
				projectile.Type = 3;
			});
			Equal(1L, rig.Projectiles[3].InnerCalls, "inner hooks follow the type at the start");
			DetailResult d = rig.Result();
			Near(3, Figures(d, true, 3).AiMs, "all of the first call belongs to the old type");
			Near(1, Figures(d, true, 3).ModAiMs, "its mod part too");
			Near(0.5, Figures(d, true, 4).AiMs, "the next call belongs to the new type");
			True(rig.Npcs[9].IsEmpty && rig.Projectiles[9].IsEmpty, "the borrowed type never shows up");
			Near(1, Figures(d, false, 3).DamageMs, "damage during the swap");
			Equal(2L, rig.Projectiles[3].CanHitCalls, "hit checks during the swap");
		}

		private static void Nested()
		{
			var rig = new Rig();
			Thing head = new() { Type = 1 }, tail = new() { Type = 2 };
			rig.Npc(TypePart.Ai, head, () => {
				rig.Work(1);
				rig.Npc(TypePart.Ai, tail, () => { rig.Work(2); rig.Npc(TypePart.ModAi, tail, () => rig.Work(4)); });
				rig.Npc(TypePart.ModAi, head, () => rig.Work(8));
			});
			DetailResult d = rig.Result();
			Balanced(d);
			Near(15, Figures(d, true, 1).AiMs, "the outer entity pays");
			Near(12, Figures(d, true, 1).ModAiMs, "mod time lands on the same type");
			Near(3, Figures(d, true, 1).OtherAiMs, "so the remainder stays right");
			Near(0, Figures(d, true, 2).TotalMs, "the inner one is not counted again");
			Equal(1L, rig.Npcs[2].AiCalls, "but its call is");
			Near(15, TotalMs(d), "everything once");

			// Afterwards the same entity on its own is booked normally.
			rig.Npc(TypePart.Ai, tail, () => rig.Work(5));
			d = rig.Result();
			Balanced(d);
			Near(5, Figures(d, true, 2).AiMs, "no leftovers");
			Near(0, rig.Npcs[2].NestedTicks, "not nested");
		}

		private static void DamageInsideAi()
		{
			var rig = new Rig();
			var bomb = new Thing { Type = 6 };
			rig.Projectile(TypePart.Ai, bomb, () => { rig.Work(1); rig.Projectile(TypePart.Damage, bomb, () => rig.Work(4)); });
			rig.Projectile(TypePart.Damage, bomb, () => rig.Work(2));
			DetailResult d = rig.Result();
			Balanced(d);
			TypeFigures f = Figures(d, false, 6);
			Near(5, f.AiMs, "ai shows it");
			Near(6, f.DamageMs, "damage shows it");
			Near(7, f.TotalMs, "the total has it once");
			// A nested damage call inside another damage call is one piece of time.
			rig.Projectile(TypePart.Damage, bomb, () => rig.Projectile(TypePart.Damage, new Thing { Type = 7 }, () => rig.Work(1)));
			d = rig.Result();
			Balanced(d);
			Near(8, Figures(d, false, 6).TotalMs, "outer damage");
			Near(0, Figures(d, false, 7).TotalMs, "inner damage");
		}

		private static void AcrossKinds()
		{
			var rig = new Rig();
			Thing npc = new() { Type = 1 }, projectile = new() { Type = 1 };
			rig.Npc(TypePart.Ai, npc, () => { rig.Work(1); rig.Projectile(TypePart.Ai, projectile, () => rig.Work(2)); });
			rig.Projectile(TypePart.Draw, projectile, () => { rig.Work(1); rig.Npc(TypePart.Draw, npc, () => rig.Work(3)); });
			DetailResult d = rig.Result();
			Balanced(d);
			Near(3, Figures(d, true, 1).TotalMs, "npc runs a projectile: npc pays, its draw is inside the projectile's");
			Near(4, Figures(d, false, 1).TotalMs, "projectile draws an npc: projectile pays");
			Near(7, TotalMs(d), "everything once");
		}

		private static void Exceptions()
		{
			var rig = new Rig();
			var npc = new Thing { Type = 1 };
			for (int i = 0; i < 3; i++) {
				try {
					rig.Npc(TypePart.Ai, npc, () => rig.Npc(TypePart.ModAi, npc, () => { rig.Work(1); throw new InvalidOperationException(); }));
				}
				catch (InvalidOperationException) {
				}
			}
			rig.Projectile(TypePart.Damage, npc, () => rig.Work(1));
			DetailResult d = rig.Result();
			Balanced(d);
			Near(3, Figures(d, true, 1).ModAiMs, "time before the throw counts");
			Equal(0L, rig.Projectiles[1].NestedTicks, "nothing left open");
		}

		private static void HookCost()
		{
			var rig = new Rig { Cost = new DetailCost { Full = 100_000, Inside = 40_000, Pass = 10_000, Count = 20_000 } };
			var bolt = new Thing { Type = 7 };
			rig.Projectile(TypePart.Ai, bolt, () => { rig.Work(2); rig.Projectile(TypePart.ModAi, bolt, () => rig.Work(1)); });
			rig.Projectile(TypePart.Damage, bolt, () => { rig.Work(1); rig.Hits(bolt, 5); });
			rig.Projectile(TypePart.Draw, bolt, () => rig.Work(1));
			DetailResult d = rig.Result();
			TypeFigures f = Figures(d, false, 7);
			Near(3 - 0.04 - 0.1, f.AiMs, "ai");
			Near(DetailResult.OuterMs(d.Projectiles, d.Cost, Frames.Frequency), f.AiMs, "same as the total");
			Near(1 - 0.04, f.ModAiMs, "mod ai");
			Near(1 - 0.04 - 0.1, f.DamageMs, "damage with hit checks");
			Near(DetailResult.CorrectedMs(d.ProjectileDamage, 0, d.CanHitCalls, d.Cost, Frames.Frequency), f.DamageMs, "same as the total");
			Near(1 - 0.04, f.DrawMs, "draw");
			Near(f.AiMs + f.DamageMs + f.DrawMs, f.TotalMs, "total");
			Balanced(d);
		}

		private static void Disagreement()
		{
			DetailResult d = Fight();
			Equal(0, SummaryText.BuildTypeWarnings(d, Frames.Frequency).Count, "quiet when all is well");
			d.Projectiles.Outer.Ticks += 1;
			d.CanHitCalls += 2;
			string all = string.Join("\n", SummaryText.BuildTypeWarnings(d, Frames.Frequency));
			Contains(all, "彈幕 AI：時間加總 2.2000 ms，總計 2.2010 ms", "a single tick is enough");
			Contains(all, "能不能打中檢查：次數加總 6，總計 8", "counts");
			Contains(Summary(d), "依類型的數字不可信", "shown in the summary");

			d = Fight();
			d.NpcDraw = default;
			foreach (TypeRow row in d.Types)
				if (row.IsNpc)
					row.Cost.DrawCalls = row.Cost.DrawTicks = 0;
			Contains(string.Join("\n", SummaryText.BuildTypeWarnings(d, Frames.Frequency)), "沒有量到任何 NPC 的繪製", "silent draw hook");
		}

		private static void SpecialNames()
		{
			var rig = new Rig();
			var odd = new Thing { Type = 1 };
			rig.Npc(TypePart.Ai, odd, () => rig.Work(1));
			DetailResult d = rig.Result((true, 1, "Mod|X", "Big, \"Bad\" | Boss"));
			d.Types[0].DisplayName = "月亮\r\n領主, 二階";
			string csv = Csv(d);
			Contains(csv, "npc,1,Mod|X,\"Big, \"\"Bad\"\" | Boss\",\"月亮\r\n領主, 二階\",0,1,1,0,1,0,0,1,0,0,0,0,1,0,0,0,0,0,1,1\n", "quoted cells");
			Equal(Cells(csv.Split('\n')[0]), Cells(csv.Substring(csv.IndexOf('\n') + 1).TrimEnd('\n')), "as many cells as the header");
			Contains(Summary(d), "| Mod\\|X/Big, \"Bad\" \\| Boss | NPC |", "table stays intact");
		}

		private static int Cells(string line)
		{
			int cells = 1;
			bool quoted = false;
			foreach (char c in line) {
				if (c == '"')
					quoted = !quoted;
				else if (c == ',' && !quoted)
					cells++;
			}
			return cells;
		}

		private static void Nothing()
		{
			DetailResult d = new Rig().Result();
			Balanced(d);
			Equal(0, d.Types.Count, "no rows");
			Equal(1, Csv(d).Split('\n', StringSplitOptions.RemoveEmptyEntries).Length, "header only");
			Equal(1, TypeTable.ByMod(d, Frames.Frequency).Count, "only the game's own row");
			Contains(Summary(d), "取樣期間沒有任何 NPC 或彈幕", "said in the summary");
			Equal(0, SummaryText.BuildTypeWarnings(d, Frames.Frequency).Count, "no warnings");

			// Alive, but the recording ended before the first draw and nothing ran.
			var idle = new Rig { Draws = 0 };
			idle.Npcs.CountPresent(4);
			d = idle.Result();
			Near(0, Figures(d, true, 4).TotalMs, "no division by zero");
			Lacks(Summary(d), "NaN", "summary without draws");
			Equal(0, SummaryText.BuildTypeWarnings(d, Frames.Frequency).Count, "no draw warning without draws");
			Equal(0, SummaryText.BuildTypeWarnings(null, Frames.Frequency).Count, "normal recording");
		}

		private static void OutOfRange()
		{
			var rig = new Rig();
			rig.Npc(TypePart.Ai, new Thing { Type = 500 }, () => rig.Work(1));
			rig.Npc(TypePart.Ai, new Thing { Type = -3 }, () => rig.Work(1));
			rig.Npcs.CountPresent(int.MinValue);
			Equal(2L, rig.Npcs[0].AiCalls, "kept under 0");
			Balanced(rig.Result());
		}

		private static void NoAllocation()
		{
			var open = new TypeLedger.OpenCalls();
			var ledger = new TypeLedger(10, open);
			var thing = new Thing { Type = 3 };
			Book(ledger, thing);
			long before = GC.GetAllocatedBytesForCurrentThread();
			for (int i = 0; i < 1000; i++)
				Book(ledger, thing);
			Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before, "bytes");
		}

		private static void Book(TypeLedger ledger, Thing thing)
		{
			ledger.CountPresent(thing.Type);
			TypeLedger.Scope ai = ledger.Enter(TypePart.Ai, thing, thing.Type);
			ledger.CountInner(thing, thing.Type);
			TypeLedger.Scope damage = ledger.Enter(TypePart.Damage, thing, thing.Type);
			ledger.CountHit(thing, thing.Type);
			ledger.Exit(damage, 1);
			ledger.Exit(ai, 2);
		}
	}
}
