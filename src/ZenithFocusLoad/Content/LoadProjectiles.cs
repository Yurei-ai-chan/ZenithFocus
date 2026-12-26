using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.GameContent;
using Terraria.Graphics;
using Terraria.Graphics.Shaders;
using Terraria.ID;
using Terraria.ModLoader;

namespace ZenithFocusLoad.Content;

/// <summary>Shared setup. PreAI is left alone, so every sub-update also passes through Projectile.VanillaAI.</summary>
public abstract class LoadProjectileBase : ModProjectile
{
	protected abstract int SpriteSource { get; }

	protected virtual int TrailLength => 8;

	public override string Texture => LoadContent.ProjectileTexture(SpriteSource);

	public override void SetStaticDefaults()
	{
		Main.projFrames[Type] = Main.projFrames[SpriteSource];
		ProjectileID.Sets.TrailCacheLength[Type] = TrailLength;
		ProjectileID.Sets.TrailingMode[Type] = 2;
	}

	public override void SetDefaults()
	{
		Projectile.width = Projectile.height = 20;
		Projectile.aiStyle = -1;
		Projectile.tileCollide = false;
		Projectile.ignoreWater = true;
		Projectile.penetrate = -1;
	}

	public override bool? CanCutTiles() => false;

	public override bool PreDraw(ref Color lightColor)
	{
		var texture = TextureAssets.Projectile[Type].Value;
		Rectangle frame = texture.Frame(1, Main.projFrames[Type], 0, Projectile.frame);
		DrawLoad.DrawAfterimages(Projectile, texture, frame, Projectile.oldPos, Projectile.rotation, Projectile.GetAlpha(Color.White), Projectile.scale, 0);
		return false;
	}
}

/// <summary>Bullet-hell ring shot. Hostile, yet still walks the NPC list for hit checks because the local player owns it.</summary>
public sealed class RingBullet : LoadProjectileBase
{
	protected override int SpriteSource => ProjectileID.DemonSickle;

	public override void SetDefaults()
	{
		base.SetDefaults();
		Projectile.hostile = true;
	}

	public override void AI()
	{
		Projectile.ai[0]++;
		if (Projectile.velocity.LengthSquared() < 7f * 7f)
			Projectile.velocity *= 1.01f;
		// A slight curve, as in most spiral patterns.
		Projectile.velocity = Projectile.velocity.RotatedBy(0.004f * MathF.Sin(Projectile.ai[0] * 0.05f));
		Projectile.rotation += 0.25f;
		Projectile.Opacity = Utils.GetLerpValue(0f, 12f, Projectile.ai[0], true) * Utils.GetLerpValue(0f, 20f, Projectile.timeLeft, true);
		Lighting.AddLight(Projectile.Center, 0.3f, 0.1f, 0.4f);
	}
}

/// <summary>Player weapon shot: scans all NPCs for the nearest target every sub-update and dies on hit.</summary>
public sealed class HomingBolt : LoadProjectileBase
{
	private const float Range = 900f;

	protected override int SpriteSource => ProjectileID.TerraBeam;

	public override void SetDefaults()
	{
		base.SetDefaults();
		Projectile.friendly = true;
		Projectile.penetrate = 1;
		Projectile.DamageType = DamageClass.Magic;
	}

	public override void AI()
	{
		NPC target = null;
		float best = Range * Range;
		for (int i = 0; i < Main.maxNPCs; i++) {
			NPC npc = Main.npc[i];
			if (!npc.CanBeChasedBy(Projectile))
				continue;
			float distance = Projectile.DistanceSQ(npc.Center);
			if (distance < best) {
				best = distance;
				target = npc;
			}
		}

		// Speed is per sub-update, so more of them means finer steps and not a faster bolt.
		float speed = 12f / Projectile.MaxUpdates;
		if (target != null)
			Projectile.velocity = Vector2.Lerp(Projectile.velocity, Projectile.DirectionTo(target.Center) * speed, 0.08f);
		Projectile.velocity = Projectile.velocity.SafeNormalize(Vector2.UnitX) * speed;
		Projectile.rotation = Projectile.velocity.ToRotation() + MathHelper.PiOver4;

		if (Projectile.timeLeft % 6 == 0) {
			Dust dust = Dust.NewDustPerfect(Projectile.Center, DustID.Vortex, Projectile.velocity * 0.2f, 100, default, 0.8f);
			dust.noGravity = true;
		}
	}
}

/// <summary>Piercing blade with a vertex strip trail built on the CPU every frame.</summary>
public sealed class TrailBlade : LoadProjectileBase
{
	private static readonly VertexStrip strip = new();

	protected override int SpriteSource => ProjectileID.LightBeam;

	protected override int TrailLength => 20;

	public override void SetDefaults()
	{
		base.SetDefaults();
		Projectile.friendly = true;
		Projectile.DamageType = DamageClass.Melee;
		Projectile.usesLocalNPCImmunity = true;
		Projectile.localNPCHitCooldown = 20;
	}

	public override void AI()
	{
		Player owner = Main.player[Projectile.owner];
		Projectile.ai[0] += 0.06f;
		float phase = Projectile.ai[0] + Projectile.identity * 0.61f;
		Vector2 goal = owner.Center + new Vector2(MathF.Cos(phase) * 480f, -230f + MathF.Sin(phase * 2f) * 150f);
		Projectile.velocity = (goal - Projectile.Center) * 0.2f;
		Projectile.rotation = Projectile.velocity.ToRotation();
		Lighting.AddLight(Projectile.Center, 0.5f, 0.5f, 0.2f);
	}

	public override bool PreDraw(ref Color lightColor)
	{
		// Same steps as vanilla's MagicMissileDrawer.
		MiscShaderData shader = GameShaders.Misc["MagicMissile"];
		shader.UseSaturation(-2.8f);
		shader.UseOpacity(2f);
		shader.Apply();
		strip.PrepareStripWithProceduralPadding(Projectile.oldPos, Projectile.oldRot, StripColor, StripWidth, Projectile.Size / 2f - Main.screenPosition);
		strip.DrawTrail();
		Main.pixelShader.CurrentTechnique.Passes[0].Apply();
		return base.PreDraw(ref lightColor);
	}

	private static Color StripColor(float progress) => Color.Lerp(Color.Gold, Color.OrangeRed, progress) * (1f - progress);

	private static float StripWidth(float progress) => MathHelper.Lerp(18f, 4f, progress);
}

/// <summary>Pure effect: no damage, additive glow with its own batch restart.</summary>
public sealed class GlowOrb : LoadProjectileBase
{
	protected override int SpriteSource => ProjectileID.TerraBeam;

	public override void AI()
	{
		Projectile.velocity *= 0.985f;
		Projectile.scale = 0.7f + 0.2f * MathF.Sin(Projectile.timeLeft * 0.1f + Projectile.identity);
		Lighting.AddLight(Projectile.Center, 0.2f, 0.4f, 0.4f);
	}

	public override bool? CanDamage() => false;

	public override bool PreDraw(ref Color lightColor)
	{
		DrawLoad.DrawGlow(Projectile.Center - Main.screenPosition, new Color(60, 140, 160), Projectile.scale);
		return false;
	}
}
