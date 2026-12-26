using System;
using System.Collections.Generic;
using ZenithFocus.Shared;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace ZenithFocusBench
{
	/// <summary>Turns the numbers the ledgers are indexed by into names. Runs on the main thread after a recording has ended.</summary>
	internal static class TypeNames
	{
		public static List<TypeRow> Collect(TypeLedger npcs, TypeLedger projectiles)
		{
			var rows = new List<TypeRow>();
			Collect(rows, npcs, isNpc: true);
			Collect(rows, projectiles, isNpc: false);
			return rows;
		}

		private static void Collect(List<TypeRow> rows, TypeLedger ledger, bool isNpc)
		{
			for (int type = 0; type < ledger.TypeCount; type++) {
				if (ledger[type].IsEmpty)
					continue;
				var row = new TypeRow { IsNpc = isNpc, Type = type, Cost = ledger[type] };
				rows.Add(row);
				ModType owner = isNpc ? NPCLoader.GetNPC(type) : ProjectileLoader.GetProjectile(type);
				if (owner != null) {
					row.Mod = owner.Mod.Name;
					row.Name = owner.Name;
				}
				else {
					row.Name = (isNpc ? NPCID.Search : ProjectileID.Search).TryGetName(type, out string name) ? name : "Unknown" + type;
				}
				try {
					row.DisplayName = isNpc ? Lang.GetNPCNameValue(type) : Lang.GetProjectileName(type).Value;
				}
				catch (Exception) {
					// Only decoration; the internal name identifies the type.
				}
			}
		}
	}
}
