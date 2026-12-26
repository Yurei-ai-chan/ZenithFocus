using System.ComponentModel;
using ZenithFocus.Adapters.Calamity;
using ZenithFocus.Adapters.V144;
using ZenithFocus.Guard;
using ZenithFocus.Sections;
using Terraria.ModLoader.Config;

namespace ZenithFocus.Config;

public sealed class ZenithFocusConfig : ModConfig
{
    public override ConfigScope Mode => ConfigScope.ClientSide;

    [DefaultValue(true)]
    public bool Enabled;

    [DefaultValue(false)]
    public bool NullProbeEnabled;

    [DefaultValue(true)]
    public bool HitFilterEnabled;

    [DefaultValue(true)]
    public bool HitJumpEnabled;

    [DefaultValue(true)]
    public bool SectionSpreadEnabled;

    [DefaultValue(true)]
    public bool IdleOutlineEnabled;

    [DefaultValue(true)]
    public bool ArenaCullEnabled;

    [DefaultValue(true)]
    public bool ShadowScanEnabled;

    [DefaultValue(true)]
    public bool MusicScanEnabled;

    [DefaultValue(true)]
    public bool LumenylScanEnabled;

    [DefaultValue(true)]
    public bool GoozmaCheckEnabled;

    [DefaultValue(true)]
    public bool OldDukeCheckEnabled;

    [DefaultValue(true)]
    public bool BossNumbersEnabled;

    [DefaultValue(true)]
    public bool MapIconsEnabled;

    [DefaultValue(true)]
    public bool DashCooldownsEnabled;

    [DefaultValue(true)]
    public bool ColosseumCheckEnabled;

    [DefaultValue(true)]
    public bool EntropyShotsEnabled;

    [DefaultValue(true)]
    public bool SegmentSpritesEnabled;

    [DefaultValue(true)]
    public bool ClearRainEnabled;

    [DefaultValue(true)]
    public bool NoBuffsEnabled;

    // These change something: see FightFirst. On by default.
    [DefaultValue(true)]
    public bool FightFirstEnabled;

    [DefaultValue(true)]
    public bool FightFirstCrowdsEnabled;

    // These two as well: see HiddenPlayer. On by default as well since 0.9.0.
    [DefaultValue(true)]
    public bool HiddenPlayerEnabled;

    [DefaultValue(true)]
    public bool HiddenPlayerHuntEnabled;

    [DefaultValue(false)]
    [ReloadRequired]
    public bool SafeMode;

    [DefaultValue(false)]
    [ReloadRequired]
    public bool AllowUnverifiedVersions;

    internal bool IsEnabled(string patchId) => Enabled && patchId switch
    {
        NullProbe.Id => NullProbeEnabled,
        HitFilter.Id or OptInTest.Id => HitFilterEnabled,
        HitJump.Id => HitJumpEnabled,
        SectionSpread.Id => SectionSpreadEnabled,
        IdleOutline.Id => IdleOutlineEnabled,
        ArenaCull.Id => ArenaCullEnabled,
        ShadowScan.Id => ShadowScanEnabled,
        MusicScan.Id => MusicScanEnabled,
        LumenylScan.Id => LumenylScanEnabled,
        TypeFirst.GoozmaId => GoozmaCheckEnabled,
        TypeFirst.OldDukeId => OldDukeCheckEnabled,
        LookupOnce.BossId => BossNumbersEnabled,
        LookupOnce.IconId => MapIconsEnabled,
        DashCooldowns.Id => DashCooldownsEnabled,
        ColosseumCheck.Id => ColosseumCheckEnabled,
        EntropyShots.Id => EntropyShotsEnabled,
        SegmentSprites.Id => SegmentSpritesEnabled,
        ClearRain.Id => ClearRainEnabled,
        NoBuffs.Id => NoBuffsEnabled,
        FightFirst.Id => FightFirstEnabled,
        HiddenPlayer.Id => HiddenPlayerEnabled,
        HiddenPlayerHunt.Id => HiddenPlayerHuntEnabled,
        _ => false,
    };

    // A patch that was installed at load can be turned off and on again at any time.
    public override bool NeedsReload(ModConfig pendingConfig)
    {
        var pending = (ZenithFocusConfig)pendingConfig;
        return base.NeedsReload(pendingConfig)
            || NeedsReloadFor(NullProbe.Id)
            || NeedsReloadFor(HitFilter.Id)
            || NeedsReloadFor(HitJump.Id)
            || NeedsReloadFor(SectionSpread.Id)
            || NeedsReloadFor(IdleOutline.Id)
            || NeedsReloadFor(ArenaCull.Id)
            || NeedsReloadFor(ShadowScan.Id)
            || NeedsReloadFor(MusicScan.Id)
            || NeedsReloadFor(LumenylScan.Id)
            || NeedsReloadFor(TypeFirst.GoozmaId)
            || NeedsReloadFor(TypeFirst.OldDukeId)
            || NeedsReloadFor(LookupOnce.BossId)
            || NeedsReloadFor(LookupOnce.IconId)
            || NeedsReloadFor(DashCooldowns.Id)
            || NeedsReloadFor(ColosseumCheck.Id)
            || NeedsReloadFor(EntropyShots.Id)
            || NeedsReloadFor(SegmentSprites.Id)
            || NeedsReloadFor(ClearRain.Id)
            || NeedsReloadFor(NoBuffs.Id)
            || NeedsReloadFor(FightFirst.Id)
            || NeedsReloadFor(HiddenPlayer.Id)
            || NeedsReloadFor(HiddenPlayerHunt.Id);

        bool NeedsReloadFor(string patchId) => pending.IsEnabled(patchId) && Guard.NeedsReloadToEnable(patchId);
    }

    public override void OnChanged() => Guard.ApplySettings(IsEnabled);

    PatchManager Guard => ((ZenithFocusMod)Mod).Guard;
}
