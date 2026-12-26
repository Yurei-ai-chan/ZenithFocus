<p align="center"><img src="src/ZenithFocus/icon_workshop.png" width="160" alt="Zenith Focus 图标"></p>

# Zenith Focus

**让 tModLoader 的 Boss 战更流畅（测试版）。** Terraria、Calamity（灾厄）和它最大的几个附属模组，会做一些没人看得到、也没人需要的工作。Zenith Focus 把这些工作省掉，让激烈的战斗保住更多帧数。

[English](README.md) · [繁體中文](README.zh-Hant.md) · **简体中文** · [日本語](README.ja.md) · [한국어](README.ko.md)

[Steam 创意工坊](https://steamcommunity.com/sharedfiles/filedetails/?id=3863744083) · [反馈问题](https://github.com/Yurei-ai-chan/ZenithFocus/issues) · [下载](https://github.com/Yurei-ai-chan/ZenithFocus/releases) · [更新日志](CHANGELOG.md)

## 快多少？

以下是 0.10.1 版在关闭和开启 Zenith Focus 时的平均帧率，在专门布置的战斗中测得。测试用的是笔记本电脑（Ryzen 5 7535HS、RTX 4060 Laptop、1920×1200），装了 70 个模组和 High FPS Support，共启动游戏四次：

| Boss | 关闭 | 开启 | 变化 |
|---|---|---|---|
| 神明吞噬者 | 39.5 | 58.1 | +47% (+41%–+58%) |
| 至尊灾厄 | 50.4 | 65.9 | +31% (+26%–+39%) |
| 世纪之花 | 47.4 | 58.6 | +24% (+10%–+42%) |
| 世界吞噬怪 | 47.6 | 58.5 | +23% (+18%–+28%) |

每个数字都是四次启动的平均，每次启动、每种设置各录约 10 秒。括号里是四次之中提升最少和最多的那次。

你测到的数字会不一样。模组、敌人和弹幕越多，能省下的就越多。没有 Calamity 时，提升很小。

## 它做了什么

每项功能都可以在模组设置里单独关闭。所有功能默认开启，而且**只在单人模式**下生效。

**结果和原本相同**（18 项功能）

- **Terraria 和 tModLoader**：弹幕碰到敌人时，才去问其他模组“这个弹幕能不能打中？”。新的地形会在进入屏幕之前，分成小段提前准备好。
- **Calamity Mod**：Boss 音乐和 Boss 编号只查一次，不再为每个敌人各查一次。看不见的竞技场粒子和核雨直接跳过。
- **Infernum Mode（炼狱）**：缩短影子弹幕、流明晶、地图图标和冲刺冷却的搜索，也不画神明吞噬者完全透明的那一层。
- **其他附属模组**：不可能改变任何结果的询问和绘制，直接跳过。支持的模组列在下方。

**画面略有不同**（2 项功能）

- Wrath of the Gods 和 Hunt of the Old God 每一帧都会各自把每个玩家多画一次，供平时很少看得到的特效使用。特效看不见时，Zenith Focus 就不多画。减益粒子因此会从每帧出现两次变成一次。

**结果和原本不同**（1 项功能）：**战斗优先模式**

- 打 Boss 时，或场上有 100 个或更多敌人时，植物生长和生物群落蔓延会先停下来，之后以最多两倍的速度补回来。最多记一小时的量，离开世界时还没补完的就不补了。部分音乐和任务的检查改成每 6 次更新做一次。星星照样会掉，城镇 NPC 照样会搬进来。

## 需求和支持的模组

**必需：** Terraria 1.4.4 的 tModLoader（2026.10 或更新的版本）。不需要其他模组。

**支持：** 针对其他模组的功能，只有在你装了那个模组时才会运行。测试过的版本如下：

| 模组 | 版本 |
|---|---|
| [Calamity Mod](https://steamcommunity.com/sharedfiles/filedetails/?id=2824688072) | 2.2.4 |
| [Calamity Mod Infernum Mode](https://steamcommunity.com/sharedfiles/filedetails/?id=3459129920) | 2.0.1.35 |
| [Calamity: Wrath of the Gods](https://steamcommunity.com/sharedfiles/filedetails/?id=2995193002)（NoxusBoss） | 1.2.31 |
| [Calamity: Hunt of the Old God](https://steamcommunity.com/sharedfiles/filedetails/?id=3241967932) | 1.2.3 |
| [Call of Void](https://steamcommunity.com/sharedfiles/filedetails/?id=3316697363)（CalamityEntropy） | 4.3 |
| [Calamity Overhaul](https://steamcommunity.com/sharedfiles/filedetails/?id=3161388997) | 0.9209 |
| [Catalyst Mod](https://steamcommunity.com/sharedfiles/filedetails/?id=2838015851) | 1.1.8 |
| [Vanilla Calamity Mod Music](https://steamcommunity.com/sharedfiles/filedetails/?id=2816188633)（UnCalamityModMusic） | 2.1.3 |
| [Calamity Touhou Music](https://steamcommunity.com/sharedfiles/filedetails/?id=3124095360) | 0.3.0 |

Zenith Focus 和 [Nitrate](https://steamcommunity.com/sharedfiles/filedetails/?id=3112814055)、[High FPS Support](https://steamcommunity.com/sharedfiles/filedetails/?id=3119712528) 一起测试过，但不能取代它们。

**这些模组更新时**，如果某项功能要处理的地方变了，那项功能会自动关闭，改为运行原本的代码。游戏照常运行，只是在 Zenith Focus 更新之前，那个部分不会变快。

## 安装

- **Steam 创意工坊：** 订阅 [Zenith Focus](https://steamcommunity.com/sharedfiles/filedetails/?id=3863744083)，再到模组菜单启用。Steam 会先审核新项目。如果页面还看不到，请先用下面的下载。
- **手动安装：** 从 [Releases](https://github.com/Yurei-ai-chan/ZenithFocus/releases) 下载 `ZenithFocus.tmod`，放进 `Documents/My Games/Terraria/tModLoader/Mods`，再启用。

## 命令

| 命令 | 作用 |
|---|---|
| `/zenithfocus status` | 列出每项功能、有没有在运行，以及没有运行的原因 |
| `/zenithfocus off <id>` 和 `on <id>` | 关闭或开启一项功能，效果到退出游戏为止 |
| `/zenithfocus verify <id> on` | 拿省略后的做法和原本的做法比对，并统计不符的次数（只有部分功能可用） |

## 测试版的已知限制

- 只在专门布置的 Boss 战和挤满敌人的刷怪场测试过。还没有人用它从头到尾玩完一轮，所以**请备份你的世界和角色**。
- 多人模式下没有任何作用。装着它仍然可以加入服务器。
- Boss 死亡、掉落物和事件是通过阅读代码检查的，没有每一场都实际打过。
- 画面必须和原本相同的功能，测试过的场景都逐张比对过画面。但不是每一场战斗、每一种模组组合都比对过。
- 测试时游戏崩溃过一次，发生在离开 Calamity Overhaul 的地牢世界时，崩溃的位置在 Terraria 自己的地图绘制代码里。之后又试了 14 次都没有再发生，原因不明。
- 游戏内的文字有英文和简体中文。Terraria 1.4.4 的 tModLoader 没有其他几种语言。日文、韩文和繁体中文已经为 1.4.5 准备好了。

## 遇到问题？

1. 输入 `/zenithfocus status`，然后截图。
2. 在模组设置里开启**安全模式**，重新加载，再试一次。如果问题还在，就不是 Zenith Focus 造成的。
3. [提交一个 Issue](https://github.com/Yurei-ai-chan/ZenithFocus/issues/new/choose)，五种语言都可以。请附上 `tModLoader-Logs` 文件夹里的 `client.log`。下次启动游戏时它会被覆盖，所以请先复制一份。

Zenith Focus 开着的时候，请不要向其他模组的作者反馈问题。

## 给模组作者

其他模组可以用 `Mod.Call` 关闭某项功能。调用方式写在 [ModCallApi.cs](src/ZenithFocus/Guard/ModCallApi.cs)。如果有功能妨碍到你的模组，请提交一个 Issue。

## 构建

你需要 tModLoader 和 .NET 8 SDK。把 `TModLoaderDir` 设为 tModLoader 的文件夹，然后运行：

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1 -Mods ZenithFocus
```

打包好的文件会放在 `dist`。`build.ps1 -Test` 还会运行测试，其中有些会读取你创意工坊文件夹里的实际模组。`ZenithFocusBench`、`ZenithFocusLab` 和 `ZenithFocusLoad` 只用来测量和测试，不是拿来玩的。

## 许可证

[MIT](LICENSE)。Zenith Focus 不含其他模组的代码或美术素材。它不是由 Re-Logic、tModLoader 团队或这里提到的模组作者制作，也没有得到他们的认可。
