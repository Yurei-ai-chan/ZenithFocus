<p align="center"><img src="src/ZenithFocus/icon_workshop.png" width="160" alt="Zenith Focusのアイコン"></p>

# Zenith Focus

**tModLoaderのボス戦をもっと滑らかに（ベータ版）。** Zenith Focusは、Terraria、Calamity、Calamityの大型アドオンから、誰にも見えない処理や必要のない処理を省き、重い戦闘でのフレームレートの低下を抑えます。

[English](README.md) · [繁體中文](README.zh-Hant.md) · [简体中文](README.zh-Hans.md) · **日本語** · [한국어](README.ko.md)

[Steamワークショップ](https://steamcommunity.com/sharedfiles/filedetails/?id=3863744083) · [問題を報告](https://github.com/Yurei-ai-chan/ZenithFocus/issues) · [ダウンロード](https://github.com/Yurei-ai-chan/ZenithFocus/releases) · [変更履歴](CHANGELOG.md)

## どのくらい速くなる？

バージョン0.10.1で、テスト用に再現したボス戦の平均フレームレートを、Zenith Focusのオフとオンで比べた結果です。ノートPC（Ryzen 5 7535HS、RTX 4060 Laptop、1920×1200）にMOD 70個とHigh FPS Supportを入れ、ゲームを4回起動して計測しました。

| ボス | オフ | オン | 変化 |
|---|---|---|---|
| Devourer of Gods | 39.5 | 58.1 | +47% (+41%–+58%) |
| Supreme Calamitas | 50.4 | 65.9 | +31% (+26%–+39%) |
| プランテラ | 47.4 | 58.6 | +24% (+10%–+42%) |
| Eater of Worlds | 47.6 | 58.5 | +23% (+18%–+28%) |

どの数値も4回の起動の平均で、1回の起動につき、オフとオンをそれぞれ約10秒ずつ計測しました。かっこ内は、4回のうち効果が最も小さかった回と最も大きかった回の値です。

数値は環境によって変わります。MOD、敵、発射体が多いほど、省ける処理も多くなります。Calamityなしでは、効果は小さいです。

## 機能

どの機能も、MODの設定で個別にオフにできます。初期設定ではすべてオンで、動作するのは**シングルプレイのみ**です。

**結果はこれまでと同じ**（18機能）

- **TerrariaとtModLoader**：他のMODへの「この発射体は当たるか？」という問い合わせを、敵に触れたときだけ行います。また、新しい地形を、画面に入る前に少しずつ準備します。
- **Calamity Mod**：ボス曲とボスのIDを、敵ごとに毎回ではなく1回だけ調べます。見えていないアリーナのパーティクルと核の雨は省きます。
- **Infernum Mode**：影の発射体、Lumenylクリスタル、マップアイコン、ダッシュのクールダウンを探す処理を短縮します。Devourer of Godsの完全に透明な形態は描画しません。
- **その他のアドオン**：何の影響もない問い合わせや描画を省きます。対応MODは下の表にあります。

**見た目が少し変わる**（2機能）

- Wrath of the GodsとHunt of the Old Godは、めったに見えないエフェクトのために、それぞれ毎フレームすべてのプレイヤーをもう一度描画しています。Zenith Focusは、エフェクトが見えない間この描画を省きます。そのとき、デバフのダストが出る回数は1フレームに2回ではなく1回になります。

**結果が変わる**（1機能）：**戦闘優先モード**

- ボス戦の間、または敵が100体以上いる間は、植物の成長とバイオームの侵食を止め、あとから最大2倍の速さで取り戻します。繰り越せるのは最大1時間分で、残りはワールドを出ると消えます。一部の音楽とクエストの判定は、更新6回につき1回になります。流れ星とタウンNPCの入居には影響しません。

## 必要なものと対応MOD

**必須：** Terraria 1.4.4版のtModLoader（2026.10以降）。他のMODは必要ありません。

**対応：** 他のMOD向けの機能は、そのMODを入れている場合だけ動作します。テストしたバージョンは次のとおりです。

| MOD | バージョン |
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

[Nitrate](https://steamcommunity.com/sharedfiles/filedetails/?id=3112814055)と[High FPS Support](https://steamcommunity.com/sharedfiles/filedetails/?id=3119712528)を一緒に入れた状態でテストしています。これらの代わりになるものではありません。

**これらのMODが更新されると**、対象の処理が変わった機能は自動でオフになり、元のコードが動きます。ゲームはそのまま動作し、Zenith Focusが更新されるまでその部分が速くならないだけです。

## 導入方法

- **Steamワークショップ：** [Zenith Focus](https://steamcommunity.com/sharedfiles/filedetails/?id=3863744083)をサブスクライブし、Modsメニューで有効にします。新しいアイテムはSteamの審査を受けます。ページがまだ表示されない場合は、下のダウンロードをご利用ください。
- **手動：** [Releases](https://github.com/Yurei-ai-chan/ZenithFocus/releases)から `ZenithFocus.tmod` をダウンロードして `Documents/My Games/Terraria/tModLoader/Mods` に入れ、有効にします。

## コマンド

| コマンド | 内容 |
|---|---|
| `/zenithfocus status` | すべての機能について、動作中かどうかと、動作していない理由を表示します |
| `/zenithfocus off <id>` と `on <id>` | ゲームを終了するまで、機能を1つオフまたはオンにします |
| `/zenithfocus verify <id> on` | 短縮した処理を元の処理と比べ、違いを数えます（一部の機能のみ） |

## ベータ版で分かっている制限

- テストしたのは、再現したボス戦と、敵が密集したファームです。最初から最後まで通してプレイした人はまだいないので、**ワールドとキャラクターのバックアップを取ってください**。
- マルチプレイでは何もしません。入れたままサーバーに参加することはできます。
- ボスの撃破、ドロップ、イベントはコードを読んで確認したもので、すべての戦闘を実際にプレイして確かめたわけではありません。
- 見た目が変わらないはずの機能は、テストした場面の画像を1枚ずつ比べて確認しました。すべての戦闘、すべてのMODの組み合わせを確認したわけではありません。
- テスト中に一度、Calamity Overhaulのダンジョンのワールドから出るときに、Terraria本体のマップ描画でゲームがクラッシュしました。その後14回試しても再発せず、原因は分かっていません。
- ゲーム内のテキストは英語と簡体字中国語です。日本語、韓国語、繁体字中国語は、Terraria 1.4.4版のtModLoaderでは使えないため、1.4.5向けに用意してあります。

## 問題が起きたら

1. `/zenithfocus status` と入力し、スクリーンショットを撮ります。
2. MODの設定で**セーフモード**をオンにし、再読み込みしてもう一度試します。それでも問題が起きる場合、原因はZenith Focusではありません。
3. [Issueを作成](https://github.com/Yurei-ai-chan/ZenithFocus/issues/new/choose)してください。5つの言語のどれでも構いません。`tModLoader-Logs` フォルダーの `client.log` を添付してください。次にゲームを起動すると上書きされるので、先にコピーしておいてください。

Zenith Focusがオンの状態で起きた問題を、他のMODの作者に報告しないでください。

## MOD作者の方へ

他のMODから `Mod.Call` で機能をオフにできます。呼び出し方は[ModCallApi.cs](src/ZenithFocus/Guard/ModCallApi.cs)に書いてあります。邪魔になる機能があれば、Issueを作成してください。

## ビルド

tModLoaderと.NET 8 SDKが必要です。`TModLoaderDir` にtModLoaderのフォルダーを設定し、次を実行します。

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1 -Mods ZenithFocus
```

パッケージは `dist` に出力されます。`build.ps1 -Test` ではテストも実行します。一部のテストは、ワークショップのフォルダーにある実際のMODを読み込みます。`ZenithFocusBench`、`ZenithFocusLab`、`ZenithFocusLoad` は計測とテスト専用で、プレイ用ではありません。

## ライセンス

[MIT](LICENSE)。Zenith Focusには、他のMODのコードやアートは含まれていません。Re-Logic、tModLoaderチーム、ここに挙げたMODの作者が制作したものでも、公認したものでもありません。
