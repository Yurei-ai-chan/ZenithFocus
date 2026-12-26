using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Content;
using Terraria;
using Terraria.ModLoader;
using Terraria.ModLoader.Core;
using Terraria.Utilities;

namespace ZenithFocusLab;

/// <summary>What drawing a frame can change in the game and in its mods, for <see cref="Checkpoint"/>.</summary>
internal sealed class GameState
{
	// Loaded once and then only read, on other threads, or far too big.
	private static readonly string[] LeftOut = [
		"Terraria.Achievements", "Terraria.Audio", "Terraria.Chat", "Terraria.Cinematics", "Terraria.Enums", "Terraria.GameContent.Achievements",
		"Terraria.GameContent.Bestiary", "Terraria.GameContent.Biomes", "Terraria.GameContent.Creative", "Terraria.GameContent.Generation",
		"Terraria.GameContent.ItemDropRules", "Terraria.GameContent.LootSimulation", "Terraria.GameContent.NetModules", "Terraria.ID", "Terraria.Initializers",
		"Terraria.IO", "Terraria.Localization", "Terraria.Map", "Terraria.ModLoader", "Terraria.Modules", "Terraria.Net", "Terraria.ObjectData",
		"Terraria.Server", "Terraria.Social", "Terraria.Testing", "Terraria.WorldBuilding",
	];

	private static readonly HashSet<string> LeftOutClasses = [
		"Terraria.Chest", "Terraria.Lang", "Terraria.Liquid", "Terraria.LiquidBuffer", "Terraria.MessageBuffer", "Terraria.NetMessage", "Terraria.Netplay", "Terraria.Program", "Terraria.Recipe",
		"Terraria.RecipeGroup", "Terraria.RemoteClient", "Terraria.RemoteServer",
	];

	private static readonly FieldInfo Engine = typeof(Lighting).GetField("_activeEngine", BindingFlags.Static | BindingFlags.NonPublic);

	private readonly HashSet<Assembly> followed;
	private readonly FieldInfo[] statics;
	private readonly Checkpoint checkpoint;
	private readonly (Entity[] Slots, bool[] Active)[] slots;
	private IList lights;
	private object[] lightsAtStart;

	public GameState()
	{
		// The switch for the patch and the counters must survive going back.
		Assembly[] mods = ModLoader.Mods.Where(mod => mod.Name is not ("ModLoader" or "ZenithFocus" or "ZenithFocusLab" or "ZenithFocusBench")).Select(mod => mod.Code).ToArray();
		followed = [typeof(Main).Assembly, .. mods];
		checkpoint = new Checkpoint(Follows, Leaves);
		statics = checkpoint.StaticFields(followed.SelectMany(AssemblyManager.GetLoadableTypes).Where(Follows));
		slots = [Slots(Main.npc), Slots(Main.projectile), Slots(Main.item), Slots(Main.player)];

		static (Entity[], bool[]) Slots(Entity[] entities) => (entities, new bool[entities.Length]);
	}

	public string Description => $"{checkpoint.Objects} objects ({checkpoint.Bytes / 1_000_000} MB) and {statics.Count(field => field != null)} static fields remembered, {checkpoint.Unreadable} not readable{Missing}{checkpoint.Tables}";

	private string Missing => checkpoint.Unloadable.Count == 0 ? "" : ", left out " + string.Join(", ", checkpoint.Unloadable.OrderBy(mod => mod.Key)
		.Select(mod => $"{mod.Value.Fields} fields of {mod.Key} whose types are not there (from {string.Join(", ", mod.Value.Missing)})"));

	/// <summary>Call before the first draw of a frame that is drawn again and again.</summary>
	public void FindLights()
	{
		object engine = Engine?.GetValue(null);
		lights = engine?.GetType().GetField("_perFrameLights", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(engine) as IList;
		lightsAtStart = lights?.Cast<object>().ToArray();
	}

	/// <summary>
	/// Updates add the light of torches, projectiles and so on, and drawing uses it up. Without this, drawing again without
	/// an update in between would show a dark world, where hardly anything can look different.
	/// </summary>
	public void KeepLights()
	{
		if (lights is { Count: 0 }) {
			foreach (object light in lightsAtStart)
				lights.Add(light);
		}
	}

	/// <summary>
	/// Call before the first draw of a frame and again when it was drawn a few times. A table that these draws change is found
	/// out in time: after one was put back only in part, whoever uses it next could bring the game down.
	/// </summary>
	/// <returns>Null, or why that is not possible.</returns>
	public string FindTables()
	{
		if (!WorkersAreDone())
			return StillAtWork;
		return checkpoint.TablesAreCurrent ? null : checkpoint.FindTables(AddWorld, AddRest);
	}

	/// <summary>After the last draw, when everything else is as it was. Null, or which tables the draws changed.</summary>
	public string FindChangedTables() => checkpoint.FindChangedTables();

	/// <summary>To compare what draws leave behind, see <see cref="Checkpoint.Look()"/>.</summary>
	public ulong[][] Look() => checkpoint.Look();

	public (string[] Only, string[] Restless) Compare(ulong[][] first, ulong[][] second, ulong[][] with, ulong[][] last) => checkpoint.Compare(first, second, with, last);

	/// <returns>Null, or why nothing is remembered. Then the frame must not be drawn again and again.</returns>
	public string Take()
	{
		if (FindTables() is { } problem)
			return problem;
		checkpoint.Clear();
		AddWorld();
		AddRest();
		return checkpoint.Take();
	}

	/// <summary>What is in the world, and the lists of items that are open.</summary>
	private void AddWorld()
	{
		checkpoint.Root = "the world";
		foreach ((Entity[] entities, bool[] active) in slots) {
			for (int i = 0; i < entities.Length; i++) {
				// Most slots are empty, but there is a whole player with a full bag of nothing in each. Something may appear in
				// one while drawing, and then it is enough to remove it.
				active[i] = entities[i]?.active == true;
				if (!active[i] && entities[i] != null)
					checkpoint.LeaveOut(entities[i]);
			}
		}
		foreach ((Entity[] entities, bool[] active) in slots) {
			for (int i = 0; i < entities.Length; i++) {
				if (active[i])
					checkpoint.Add(entities[i]);
			}
		}
		foreach (Dust dust in Main.dust)
			checkpoint.Add(dust);
		foreach (Gore gore in Main.gore)
			checkpoint.Add(gore);
		checkpoint.Add(Engine?.GetValue(null));
		Player player = Main.LocalPlayer;
		checkpoint.Add(player.chest switch {
			>= 0 => Main.chest[player.chest]?.item,
			-2 => player.bank.item,
			-3 => player.bank2.item,
			-4 => player.bank3.item,
			-5 => player.bank4.item,
			_ => null,
		});
		if (Main.npcShop > 0)
			checkpoint.Add(Main.instance.shop[Main.npcShop].item);
	}

	private void AddRest()
	{
		foreach (Mod mod in ModLoader.Mods.Where(mod => followed.Contains(mod.Code))) {
			// Not the templates of items, tiles and so on: there are thousands, and what is in the world was added above.
			foreach (ILoadable content in mod.GetContent().Where(content => content is ModSystem or ModPlayer or GlobalNPC or GlobalProjectile or GlobalItem or GlobalTile or GlobalWall)) {
				checkpoint.Root = content;
				checkpoint.Add(content);
			}
		}
		checkpoint.AddStatics(statics);
	}

	/// <summary>False, and nothing is changed, when other threads do not finish.</summary>
	public bool Restore()
	{
		if (!WorkersAreDone())
			return false;
		checkpoint.Restore();
		foreach ((Entity[] entities, bool[] active) in slots) {
			for (int i = 0; i < entities.Length; i++) {
				if (!active[i] && entities[i] is { active: true } appeared)
					appeared.active = false;
			}
		}
		return true;
	}

	public const string StillAtWork = "other threads do not finish their work";

	/// <summary>
	/// Updates and draws leave work to the thread pool, for example Calamity to find a path. A thread in the middle of a list
	/// must not find another list there. This does not see threads that a mod started for itself.
	/// </summary>
	private static bool WorkersAreDone()
	{
		ThreadPool.GetMaxThreads(out int all, out _);
		return SpinWait.SpinUntil(() => {
			ThreadPool.GetAvailableThreads(out int free, out _);
			return free == all && ThreadPool.PendingWorkItemCount == 0;
		}, 2000);
	}

	private bool Follows(Type type)
	{
		if (!followed.Contains(type.Assembly) || typeof(Mod).IsAssignableFrom(type))
			return false;
		if (type.Assembly != typeof(Main).Assembly)
			return true;
		while (type.DeclaringType != null)
			type = type.DeclaringType;
		return !LeftOutClasses.Contains(type.FullName) && !LeftOut.Any(space => type.Namespace == space || type.Namespace?.StartsWith(space + ".") == true);
	}

	private static bool Leaves(Type type) => typeof(GraphicsResource).IsAssignableFrom(type) || typeof(IAsset).IsAssignableFrom(type) || type == typeof(GraphicsDevice);

	// ---- What a draw must not change ----

	/// <summary>Everything about the random numbers, the dust and the gore, short enough to print.</summary>
	public static string Describe()
	{
		(int dusts, int dust) = Hash(Main.dust, dust => dust.active, dust => HashCode.Combine(
			HashCode.Combine(dust.dustIndex, dust.type, dust.position, dust.velocity, dust.scale, dust.rotation, dust.fadeIn, dust.alpha),
			dust.color, dust.frame, dust.noGravity, dust.noLight, dust.noLightEmittence, dust.customData == null, dust.shader == null));
		(int gores, int gore) = Hash(Main.gore, gore => gore.active, gore => HashCode.Combine(
			HashCode.Combine(gore.type, gore.position, gore.velocity, gore.scale, gore.rotation, gore.alpha, gore.timeLeft, gore.light),
			gore.sticky, gore.behindTiles, gore.frameCounter, gore.Frame.CurrentRow, gore.Frame.CurrentColumn, gore.drawOffset));
		return $"random {Random(Main.rand):X8} and {Random(WorldGen.genRand):X8}, {dusts} dust ({dust:X8}), {gores} gore ({gore:X8})";
	}

	private static (int, int) Hash<T>(T[] all, Func<T, bool> active, Func<T, int> hash)
	{
		int count = 0;
		var total = new HashCode();
		for (int i = 0; i < all.Length; i++) {
			if (all[i] == null || !active(all[i]))
				continue;
			count++;
			total.Add(i);
			total.Add(hash(all[i]));
		}
		return (count, total.ToHashCode());
	}

	private static readonly FieldInfo[] RandomFields = typeof(UnifiedRandom).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

	private static int Random(UnifiedRandom random)
	{
		var hash = new HashCode();
		foreach (FieldInfo field in RandomFields) {
			if (field.GetValue(random) is int[] numbers) {
				foreach (int number in numbers)
					hash.Add(number);
			}
			else {
				hash.Add(field.GetValue(random));
			}
		}
		return hash.ToHashCode();
	}
}
