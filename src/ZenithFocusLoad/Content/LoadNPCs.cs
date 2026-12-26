using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.ModLoader;

namespace ZenithFocusLoad.Content;

/// <summary>Shared setup. PreAI is left alone, so like most modded NPCs these also pass through the vanilla AI function.</summary>
public abstract class LoadNpcBase : ModNPC
{
	protected abstract int SpriteSource { get; }

	public override string Texture => LoadContent.NpcTexture(SpriteSource);

	public override void SetStaticDefaults()
	{
		Main.npcFrameCount[Type] = Main.npcFrameCount[SpriteSource];
		NPCID.Sets.TrailCacheLength[Type] = 8;
		NPCID.Sets.TrailingMode[Type] = 3;
		NPCID.Sets.NPCBestiaryDrawOffset[Type] = new NPCID.Sets.NPCBestiaryDrawModifiers { Hide = true };
	}

	public override void SetDefaults()
	{
		NPC.width = NPC.height = 34;
		NPC.damage = 40;
		NPC.defense = 10;
		NPC.lifeMax = 20_000_000;
		NPC.knockBackResist = 0.1f;
		NPC.aiStyle = -1;
		NPC.noGravity = true;
		NPC.noTileCollide = true;
		NPC.HitSound = SoundID.NPCHit4;
		NPC.npcSlots = 0f;
	}

	public override void FindFrame(int frameHeight)
	{
		if (++NPC.frameCounter < 6)
			return;
		NPC.frameCounter = 0;
		NPC.frame.Y = (NPC.frame.Y + frameHeight) % (frameHeight * Main.npcFrameCount[Type]);
	}

	public override bool PreDraw(SpriteBatch spriteBatch, Vector2 screenPos, Color drawColor)
	{
		// The bestiary draws with its own batch state; restarting it there would break the UI.
		if (NPC.IsABestiaryIconDummy)
			return true;
		SpriteEffects effects = NPC.spriteDirection == 1 ? SpriteEffects.FlipHorizontally : SpriteEffects.None;
		DrawLoad.DrawGlow(NPC.Center - screenPos, new Color(120, 60, 160), 0.6f);
		DrawLoad.DrawAfterimages(NPC, TextureAssets.Npc[Type].Value, NPC.frame, NPC.oldPos, NPC.rotation, NPC.GetAlpha(drawColor), NPC.scale, effects);
		return false;
	}
}

/// <summary>Boss-style state machine: hover, then dash. Keeps apart from others with a full NPC scan.</summary>
public sealed class Hunter : LoadNpcBase
{
	private readonly record struct Phase(int Length, float Speed, float Turn);

	// Mods commonly keep per-phase tuning in dictionaries and look it up every update.
	private static readonly Dictionary<int, Phase> phases = new() {
		[0] = new(90, 9f, 0.06f),
		[1] = new(35, 16f, 0.01f),
		[2] = new(60, 6f, 0.10f),
	};

	protected override int SpriteSource => NPCID.Probe;

	public override void AI()
	{
		NPC.TargetClosest();
		Player player = Main.player[NPC.target];
		Phase phase = phases[(int)NPC.ai[0]];
		if (++NPC.ai[1] >= phase.Length) {
			NPC.ai[1] = 0f;
			NPC.ai[0] = (NPC.ai[0] + 1f) % phases.Count;
		}

		Vector2 goal = player.Center + new Vector2(0f, -260f) + (NPC.whoAmI * 0.7f + NPC.ai[1] * 0.02f).ToRotationVector2() * 320f;
		if (NPC.ai[0] == 1f)
			goal = player.Center;
		NPC.velocity = Vector2.Lerp(NPC.velocity, (goal - NPC.Center).SafeNormalize(Vector2.Zero) * phase.Speed, phase.Turn);

		Vector2 push = Vector2.Zero;
		for (int i = 0; i < Main.maxNPCs; i++) {
			NPC other = Main.npc[i];
			if (i == NPC.whoAmI || !other.active || other.type != Type)
				continue;
			Vector2 away = NPC.Center - other.Center;
			float distance = away.LengthSquared();
			if (distance > 1f && distance < 60f * 60f)
				push += away / distance;
		}
		NPC.velocity += push * 6f;

		NPC.rotation = NPC.velocity.X * 0.04f;
		NPC.spriteDirection = Math.Sign(NPC.velocity.X);
		Lighting.AddLight(NPC.Center, 0.4f, 0.1f, 0.5f);
	}
}

/// <summary>Collides with tiles and plans a burst each second. The spawner fires the shots so the projectile count stays fixed.</summary>
public sealed class Caster : LoadNpcBase
{
	private Vector2 aim;

	protected override int SpriteSource => NPCID.GiantCursedSkull;

	public override void SetDefaults()
	{
		base.SetDefaults();
		NPC.noTileCollide = false;
	}

	public override void AI()
	{
		NPC.TargetClosest();
		Player player = Main.player[NPC.target];
		if (++NPC.ai[0] >= 60f) {
			NPC.ai[0] = 0f;
			var directions = new Vector2[12];
			float best = float.MaxValue;
			Vector2 toPlayer = (player.Center + player.velocity * 20f - NPC.Center).SafeNormalize(Vector2.UnitY);
			for (int i = 0; i < directions.Length; i++) {
				directions[i] = (MathHelper.TwoPi / directions.Length * i).ToRotationVector2();
				float off = Vector2.DistanceSquared(directions[i], toPlayer);
				if (off < best) {
					best = off;
					aim = directions[i];
				}
			}
		}

		bool sees = Collision.CanHitLine(NPC.position, NPC.width, NPC.height, player.position, player.width, player.height);
		float angle = NPC.whoAmI * 1.3f + (float)Main.GameUpdateCount * 0.01f;
		Vector2 goal = player.Center + new Vector2(MathF.Cos(angle) * (sees ? 520f : 380f), -240f + MathF.Sin(angle * 2f) * 90f);
		NPC.velocity = Vector2.Lerp(NPC.velocity, (goal - NPC.Center) * 0.03f + aim, 0.08f);
		NPC.spriteDirection = Math.Sign(player.Center.X - NPC.Center.X);
		Lighting.AddLight(NPC.Center, 0.1f, 0.3f, 0.6f);
	}
}

/// <summary>Escort that circles a leader and looks for a new one when it is gone, like minions tied to a boss.</summary>
public sealed class Orbiter : LoadNpcBase
{
	protected override int SpriteSource => NPCID.DungeonSpirit;

	public override void AI()
	{
		NPC.TargetClosest(false);
		int leader = (int)NPC.ai[0] - 1;
		int hunter = ModContent.NPCType<Hunter>();
		if ((uint)leader >= Main.maxNPCs || !Main.npc[leader].active || Main.npc[leader].type != hunter) {
			NPC.ai[0] = 0f;
			float best = float.MaxValue;
			for (int i = 0; i < Main.maxNPCs; i++) {
				NPC other = Main.npc[i];
				if (!other.active || other.type != hunter)
					continue;
				float distance = NPC.DistanceSQ(other.Center);
				if (distance < best) {
					best = distance;
					NPC.ai[0] = i + 1;
				}
			}
			leader = (int)NPC.ai[0] - 1;
		}

		Vector2 center = leader >= 0 ? Main.npc[leader].Center : Main.player[NPC.target].Center + new Vector2(0f, -300f);
		NPC.ai[1] += 0.05f;
		Vector2 goal = center + (NPC.ai[1] + NPC.whoAmI).ToRotationVector2() * (90f + 30f * MathF.Sin(NPC.ai[1] * 3f));
		NPC.velocity = (goal - NPC.Center) * 0.12f;
		NPC.rotation = NPC.velocity.ToRotation();
	}
}

/// <summary>Stands still and soaks up hits.</summary>
public sealed class LifeTarget : LoadNpcBase
{
	protected override int SpriteSource => NPCID.IceGolem;

	public override void SetDefaults()
	{
		base.SetDefaults();
		NPC.width = NPC.height = 60;
		NPC.damage = 0;
		NPC.knockBackResist = 0f;
	}

	public override void AI() => NPC.velocity = Vector2.Zero;
}
