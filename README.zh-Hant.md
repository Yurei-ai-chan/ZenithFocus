<p align="center"><img src="src/ZenithFocus/icon_workshop.png" width="160" alt="Zenith Focus 圖示"></p>

# Zenith Focus

**讓 tModLoader 的 Boss 戰更順暢（測試版）。** Terraria、Calamity（災厄）和它最大的幾個附加模組，會做一些沒人看得到、也沒人需要的工作。Zenith Focus 把這些工作省掉，讓激烈的戰鬥保住更多幀數。

[English](README.md) · **繁體中文** · [简体中文](README.zh-Hans.md) · [日本語](README.ja.md) · [한국어](README.ko.md)

[Steam 工作坊](https://steamcommunity.com/sharedfiles/filedetails/?id=3863744083) · [回報問題](https://github.com/Yurei-ai-chan/ZenithFocus/issues) · [下載](https://github.com/Yurei-ai-chan/ZenithFocus/releases) · [更新紀錄](CHANGELOG.md)

## 快多少？

以下是 0.10.1 版在關閉和開啟 Zenith Focus 時的平均幀率，在特地安排的戰鬥中測得。測試用的是筆電（Ryzen 5 7535HS、RTX 4060 Laptop、1920×1200），裝了 70 個模組和 High FPS Support，共啟動遊戲四次：

| Boss | 關閉 | 開啟 | 變化 |
|---|---|---|---|
| 神明吞噬者 | 39.5 | 58.1 | +47% (+41%–+58%) |
| 至尊災厄 | 50.4 | 65.9 | +31% (+26%–+39%) |
| 世紀之花 | 47.4 | 58.6 | +24% (+10%–+42%) |
| 世界吞噬者 | 47.6 | 58.5 | +23% (+18%–+28%) |

每個數字都是四次啟動的平均，每次啟動、每種設定各錄約 10 秒。括號裡是四次之中提升最少和最多的那次。

你測到的數字會不一樣。模組、敵人和彈幕越多，能省下的就越多。沒有 Calamity 時，提升很小。

## 它做了什麼

每項功能都可以在模組設定裡單獨關閉。所有功能預設開啟，而且**只在單人模式**有作用。

**結果和原本相同**（18 項功能）

- **Terraria 和 tModLoader**：彈幕碰到敵人時，才去問其他模組「這個彈幕能不能打中？」。新的地形會在進入畫面之前，分成小段先準備好。
- **Calamity Mod**：Boss 音樂和 Boss 編號只查一次，不再為每個敵人各查一次。看不見的競技場粒子和核雨直接略過。
- **Infernum Mode（煉獄）**：縮短影子彈幕、流明晶、地圖圖示和衝刺冷卻的搜尋，也不畫神明吞噬者完全透明的那一層。
- **其他附加模組**：不可能改變任何結果的詢問和繪製，直接略過。支援的模組列在下方。

**畫面略有不同**（2 項功能）

- Wrath of the Gods 和 Hunt of the Old God 每一幀都會各自把每個玩家多畫一次，供平常很少看得到的特效使用。特效看不見時，Zenith Focus 就不多畫。減益粒子因此會從每幀出現兩次變成一次。

**結果和原本不同**（1 項功能）：**戰鬥優先模式**

- 打 Boss 時，或場上有 100 個以上的敵人時，植物生長和生態蔓延會先停下來，之後用最多兩倍的速度補回來。最多記一小時的份，離開世界時還沒補完的就不補了。部分音樂和任務的檢查改成每 6 次更新做一次。星星照樣會掉，城鎮 NPC 照樣會搬進來。

## 需求和支援的模組

**必要：** Terraria 1.4.4 的 tModLoader（2026.10 或更新的版本）。不需要其他模組。

**支援：** 針對其他模組的功能，只有在你裝了那個模組時才會執行。測試過的版本如下：

| 模組 | 版本 |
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

Zenith Focus 和 [Nitrate](https://steamcommunity.com/sharedfiles/filedetails/?id=3112814055)、[High FPS Support](https://steamcommunity.com/sharedfiles/filedetails/?id=3119712528) 一起測試過，但不能取代它們。

**這些模組更新時**，如果某項功能要處理的地方變了，那項功能會自動關閉，改走原本的程式碼。遊戲照常運作，只是在 Zenith Focus 更新之前，那個部分不會變快。

## 安裝

- **Steam 工作坊：** 訂閱 [Zenith Focus](https://steamcommunity.com/sharedfiles/filedetails/?id=3863744083)，再到模組選單啟用。Steam 會先審核新項目。如果頁面還看不到，請先用下面的下載。
- **手動安裝：** 從 [Releases](https://github.com/Yurei-ai-chan/ZenithFocus/releases) 下載 `ZenithFocus.tmod`，放進 `Documents/My Games/Terraria/tModLoader/Mods`，再啟用。

## 指令

| 指令 | 作用 |
|---|---|
| `/zenithfocus status` | 列出每項功能、有沒有在執行，以及沒有執行的原因 |
| `/zenithfocus off <id>` 和 `on <id>` | 關閉或開啟一項功能，效果到離開遊戲為止 |
| `/zenithfocus verify <id> on` | 拿省略後的做法和原本的做法比對，並計算不符的次數（只有部分功能可用） |

## 測試版的已知限制

- 只在特地安排的 Boss 戰和擠滿敵人的刷怪場測試過。還沒有人用它從頭到尾玩完一輪，所以**請備份你的世界和角色**。
- 多人連線時沒有任何作用。裝著它還是可以加入伺服器。
- Boss 死亡、掉落物和事件是讀程式碼檢查的，沒有每一場都實際打過。
- 畫面必須和原本相同的功能，測試過的場景都逐張比對過畫面。但不是每一場戰鬥、每一種模組組合都比對過。
- 測試時遊戲當掉過一次，發生在離開 Calamity Overhaul 的地牢世界時，當掉的位置在 Terraria 自己的地圖繪製程式碼裡。之後又試了 14 次都沒有再發生，原因不明。
- 遊戲內的文字有英文和簡體中文。Terraria 1.4.4 的 tModLoader 沒有其他幾種語言。日文、韓文和繁體中文已經為 1.4.5 準備好了。

## 遇到問題？

1. 輸入 `/zenithfocus status`，然後截圖。
2. 在模組設定裡開啟**安全模式**，重新載入，再試一次。如果問題還在，就不是 Zenith Focus 造成的。
3. [開一個 Issue](https://github.com/Yurei-ai-chan/ZenithFocus/issues/new/choose)，五種語言都可以。請附上 `tModLoader-Logs` 資料夾裡的 `client.log`。下次啟動遊戲時它會被覆寫，所以請先複製一份。

Zenith Focus 開著的時候，請不要向其他模組的作者回報問題。

## 給模組作者

其他模組可以用 `Mod.Call` 關閉某項功能。呼叫方式寫在 [ModCallApi.cs](src/ZenithFocus/Guard/ModCallApi.cs)。如果有功能妨礙到你的模組，請開一個 Issue。

## 建置

你需要 tModLoader 和 .NET 8 SDK。把 `TModLoaderDir` 設成 tModLoader 的資料夾，然後執行：

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1 -Mods ZenithFocus
```

打包好的檔案會放在 `dist`。`build.ps1 -Test` 還會執行測試，其中有些會讀取你工作坊資料夾裡的實際模組。`ZenithFocusBench`、`ZenithFocusLab` 和 `ZenithFocusLoad` 只用來量測和測試，不是拿來玩的。

## 授權

[MIT](LICENSE)。Zenith Focus 不含其他模組的程式碼或美術素材。它不是由 Re-Logic、tModLoader 團隊或這裡提到的模組作者製作，也沒有得到他們的背書。
