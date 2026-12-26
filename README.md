<p align="center"><img src="src/ZenithFocus/icon_workshop.png" width="160" alt="Zenith Focus icon"></p>

# Zenith Focus

**Smoother boss fights for tModLoader (beta).** Zenith Focus removes work that nobody sees or needs from Terraria, Calamity and Calamity's biggest addons, so that heavy fights keep more frames.

**English** · [繁體中文](README.zh-Hant.md) · [简体中文](README.zh-Hans.md) · [日本語](README.ja.md) · [한국어](README.ko.md)

[Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3863744083) · [Report a problem](https://github.com/Yurei-ai-chan/ZenithFocus/issues) · [Download](https://github.com/Yurei-ai-chan/ZenithFocus/releases) · [Change log](CHANGELOG.md)

## How much faster?

Average frame rate with Zenith Focus off and on, version 0.10.1, in staged fights. Measured on a laptop (Ryzen 5 7535HS, RTX 4060 Laptop, 1920×1200) with 70 mods and High FPS Support, in four game starts:

| Boss | Off | On | Change |
|---|---|---|---|
| Devourer of Gods | 39.5 | 58.1 | +47% (+41% to +58%) |
| Supreme Calamitas | 50.4 | 65.9 | +31% (+26% to +39%) |
| Plantera | 47.4 | 58.6 | +24% (+10% to +42%) |
| Eater of Worlds | 47.6 | 58.5 | +23% (+18% to +28%) |

Each number is the average of four game launches with about 10 seconds per launch and setting. In brackets: the launch with the smallest and the one with the largest gain.

Your numbers will differ. The more mods, enemies and projectiles there are, the more there is to save. Without Calamity the gain is small.

## What it does

Every feature can be turned off by itself in the mod settings. All are on by default and work in **single player only**.

**Same result as before** (18 features)

- **Terraria and tModLoader**: asks other mods "can this projectile hit?" only when it touches an enemy, and prepares new terrain in small steps before it comes into view.
- **Calamity Mod**: looks up boss music and boss numbers once instead of once per enemy, and leaves out arena particles and nuclear rain that are not visible.
- **Infernum Mode**: shortens its searches for shadow projectiles, Lumenyl crystals, map icons and dash cooldowns, and does not draw the fully transparent form of the Devourer of Gods.
- **Other addons**: skips questions and drawings that cannot change anything. The supported mods are listed below.

**Looks slightly different** (2 features)

- Wrath of the Gods and Hunt of the Old God each draw every player a second time in every frame, for effects that are rarely visible. Zenith Focus leaves that out while the effect is invisible. Dust from debuffs then appears once per frame instead of twice.

**Changes the result** (1 feature): **Fight-first mode**

- During a boss fight, or with 100 enemies or more, plants and biome spread wait and catch up afterwards at up to twice the speed. At most one hour is remembered, and what is left is dropped when you leave the world. Some music and quest checks run in every sixth update. Falling stars and town NPCs moving in are not affected.

## Requirements and supported mods

**Required:** tModLoader for Terraria 1.4.4 (2026.10 or newer). No other mod is required.

**Supported:** every feature for another mod only runs if you have that mod. Tested with these versions:

| Mod | Version |
|---|---|
| [Calamity Mod](https://steamcommunity.com/sharedfiles/filedetails/?id=2824688072) | 2.2.4 |
| [Calamity Mod Infernum Mode](https://steamcommunity.com/sharedfiles/filedetails/?id=3459129920) | 2.0.1.35 |
| [Calamity: Wrath of the Gods](https://steamcommunity.com/sharedfiles/filedetails/?id=2995193002) (NoxusBoss) | 1.2.31 |
| [Calamity: Hunt of the Old God](https://steamcommunity.com/sharedfiles/filedetails/?id=3241967932) | 1.2.3 |
| [Call of Void](https://steamcommunity.com/sharedfiles/filedetails/?id=3316697363) (CalamityEntropy) | 4.3 |
| [Calamity Overhaul](https://steamcommunity.com/sharedfiles/filedetails/?id=3161388997) | 0.9209 |
| [Catalyst Mod](https://steamcommunity.com/sharedfiles/filedetails/?id=2838015851) | 1.1.8 |
| [Vanilla Calamity Mod Music](https://steamcommunity.com/sharedfiles/filedetails/?id=2816188633) (UnCalamityModMusic) | 2.1.3 |
| [Calamity Touhou Music](https://steamcommunity.com/sharedfiles/filedetails/?id=3124095360) | 0.3.0 |

It was tested together with [Nitrate](https://steamcommunity.com/sharedfiles/filedetails/?id=3112814055) and [High FPS Support](https://steamcommunity.com/sharedfiles/filedetails/?id=3119712528), and does not replace them.

**When one of these mods updates**, a feature whose target has changed turns itself off and the original code runs. The game keeps working, only that part is no longer faster until Zenith Focus is updated.

## Install

- **Steam Workshop:** subscribe to [Zenith Focus](https://steamcommunity.com/sharedfiles/filedetails/?id=3863744083) and enable it in the Mods menu. Steam checks new items first. If the page is not visible yet, use the download below.
- **By hand:** download `ZenithFocus.tmod` from [Releases](https://github.com/Yurei-ai-chan/ZenithFocus/releases) into `Documents/My Games/Terraria/tModLoader/Mods`, then enable it.

## Commands

| Command | What it does |
|---|---|
| `/zenithfocus status` | Shows every feature, whether it runs, and why not |
| `/zenithfocus off <id>` and `on <id>` | Turns one feature off or on until you leave the game |
| `/zenithfocus verify <id> on` | Compares the short way with the original and counts differences (only for some features) |

## Known limits of the beta

- Tested with staged boss fights and a crowded farm. Nobody has played through a whole game with it yet, so **back up your worlds and characters**.
- In multiplayer it does nothing. You can still join servers with it.
- Boss deaths, drops and events were checked by reading the code, not by playing every fight.
- In the features that must look the same, tested scenes were compared picture by picture. Not every fight and not every mod combination was.
- The game crashed once in our tests while leaving Calamity Overhaul's dungeon world, in Terraria's own map drawing. It did not happen again in 14 more tries, and the cause is unknown.
- In-game texts are in English and Simplified Chinese. Japanese, Korean and Traditional Chinese are ready, but tModLoader only knows these languages from Terraria 1.4.5 on.

## Something is wrong?

1. Type `/zenithfocus status` and take a screenshot.
2. Turn on **Safe mode** in the mod settings, reload, and try again. If the problem is still there, it is not caused by Zenith Focus.
3. [Open an issue](https://github.com/Yurei-ai-chan/ZenithFocus/issues/new/choose) in any of the five languages. Attach `client.log` from the `tModLoader-Logs` folder. The game overwrites it at the next start, so copy it first.

Please do not report problems to the authors of the other mods while Zenith Focus is on.

## For mod authors

Another mod can turn a feature off with `Mod.Call`. The calls are described in [ModCallApi.cs](src/ZenithFocus/Guard/ModCallApi.cs). If a feature gets in your way, open an issue.

## Build

You need tModLoader and the .NET 8 SDK. Set `TModLoaderDir` to the tModLoader folder, then run:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1 -Mods ZenithFocus
```

The package ends up in `dist`. `build.ps1 -Test` also runs the tests. Some of them read the real mods from your Workshop folder. `ZenithFocusBench`, `ZenithFocusLab` and `ZenithFocusLoad` only measure and test, and are not for playing.

## License

[MIT](LICENSE). Zenith Focus contains no code or art of other mods. It is not made or endorsed by Re-Logic, the tModLoader team, or the authors of the mods named here.
