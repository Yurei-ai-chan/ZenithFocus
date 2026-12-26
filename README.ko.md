<p align="center"><img src="src/ZenithFocus/icon_workshop.png" width="160" alt="Zenith Focus 아이콘"></p>

# Zenith Focus

**tModLoader 보스전을 더 부드럽게 (베타).** Zenith Focus는 테라리아, Calamity, 그리고 Calamity의 대형 애드온에서 보이지도 않고 필요하지도 않은 작업을 덜어 냅니다. 그래서 무거운 전투에서도 프레임이 덜 떨어집니다.

[English](README.md) · [繁體中文](README.zh-Hant.md) · [简体中文](README.zh-Hans.md) · [日本語](README.ja.md) · **한국어**

[Steam 창작마당](https://steamcommunity.com/sharedfiles/filedetails/?id=3863744083) · [문제 신고](https://github.com/Yurei-ai-chan/ZenithFocus/issues) · [다운로드](https://github.com/Yurei-ai-chan/ZenithFocus/releases) · [변경 기록](CHANGELOG.md)

## 얼마나 빨라지나요?

버전 0.10.1에서 Zenith Focus를 껐을 때와 켰을 때의 평균 프레임입니다. 모드 70개와 High FPS Support를 켠 노트북(Ryzen 5 7535HS, RTX 4060 Laptop, 1920×1200)에서 게임을 네 번 실행하며, 테스트용으로 재현한 전투로 측정했습니다.

| 보스 | 끔 | 켬 | 변화 |
|---|---|---|---|
| Devourer of Gods | 39.5 | 58.1 | +47% (+41%–+58%) |
| Supreme Calamitas | 50.4 | 65.9 | +31% (+26%–+39%) |
| 플랜테라 | 47.4 | 58.6 | +24% (+10%–+42%) |
| Eater of Worlds | 47.6 | 58.5 | +23% (+18%–+28%) |

모든 수치는 게임을 네 번 실행한 평균이며, 실행마다 끔과 켬을 각각 약 10초씩 측정했습니다. 괄호 안은 네 번 가운데 효과가 가장 작았던 실행과 가장 컸던 실행의 값입니다.

수치는 환경에 따라 다릅니다. 모드, 적, 투사체가 많을수록 줄일 수 있는 작업도 많아집니다. Calamity가 없으면 효과가 작습니다.

## 어떤 일을 하나요?

모든 기능은 모드 설정에서 하나씩 끌 수 있습니다. 기본값은 모두 켜짐이고, **싱글플레이에서만** 작동합니다.

**결과가 이전과 같음** (기능 18개)

- **테라리아와 tModLoader**: 투사체가 적에게 닿았을 때만 다른 모드에 "이 투사체가 적중할 수 있나?"를 묻고, 새로운 지형은 화면에 들어오기 전에 조금씩 나눠서 준비합니다.
- **Calamity Mod**: 보스 음악과 보스 번호를 적마다 찾지 않고 한 번만 찾습니다. 보이지 않는 아레나 파티클과 핵 비는 생략합니다.
- **Infernum Mode**: 그림자 투사체, Lumenyl 수정, 지도 아이콘, 대시 쿨다운을 찾는 과정을 줄이고, Devourer of Gods의 완전히 투명한 형태는 그리지 않습니다.
- **그 밖의 애드온**: 해도 달라질 것이 없는 질문과 그리기를 건너뜁니다. 지원하는 모드는 아래 표에 있습니다.

**겉모습이 조금 다름** (기능 2개)

- Wrath of the Gods와 Hunt of the Old God은 거의 보이지 않는 효과를 위해 각각 매 프레임 모든 플레이어를 한 번 더 그립니다. Zenith Focus는 그 효과가 보이지 않는 동안 이 그리기를 생략합니다. 그러면 디버프 먼지 효과가 프레임당 두 번이 아니라 한 번 나옵니다.

**결과가 달라짐** (기능 1개): **전투 우선 모드**

- 보스전 중이거나 적이 100마리 이상이면 식물의 성장과 바이옴 확산이 멈췄다가, 나중에 최대 2배 속도로 따라잡습니다. 최대 1시간분까지만 기억하고, 남은 분량은 월드를 나가면 사라집니다. 일부 음악과 퀘스트 확인은 6틱에 한 번만 실행됩니다. 별똥별과 마을 NPC 입주에는 영향이 없습니다.

## 요구 사항과 지원 모드

**필수:** 테라리아 1.4.4용 tModLoader(2026.10 이상). 다른 모드는 필요 없습니다.

**지원:** 다른 모드를 위한 기능은 모두 그 모드가 있을 때만 작동합니다. 아래 버전으로 테스트했습니다.

| 모드 | 버전 |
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

[Nitrate](https://steamcommunity.com/sharedfiles/filedetails/?id=3112814055), [High FPS Support](https://steamcommunity.com/sharedfiles/filedetails/?id=3119712528)와 함께 테스트했으며, 이 두 모드를 대체하지는 않습니다.

**지원 모드 중 하나가 업데이트되어** 대상 코드가 바뀌면, 해당 기능은 스스로 꺼지고 원래 코드가 실행됩니다. 게임은 계속 작동합니다. Zenith Focus가 업데이트될 때까지 그 부분만 빨라지지 않을 뿐입니다.

## 설치

- **스팀 창작마당:** [Zenith Focus](https://steamcommunity.com/sharedfiles/filedetails/?id=3863744083)를 구독하고 모드 메뉴에서 활성화하세요. 새 항목은 Steam의 심사를 먼저 거칩니다. 페이지가 아직 보이지 않으면 아래 다운로드를 이용하세요.
- **직접 설치:** [Releases](https://github.com/Yurei-ai-chan/ZenithFocus/releases)에서 `ZenithFocus.tmod`를 받아 `Documents/My Games/Terraria/tModLoader/Mods`에 넣고 활성화하세요.

## 명령어

| 명령어 | 하는 일 |
|---|---|
| `/zenithfocus status` | 모든 기능과 작동 여부, 작동하지 않는 이유를 보여 줍니다 |
| `/zenithfocus off <id>`, `on <id>` | 게임을 종료할 때까지 기능 하나를 끄거나 켭니다 |
| `/zenithfocus verify <id> on` | 단축한 방식을 원래 방식과 비교해 차이를 셉니다(일부 기능만 가능) |

## 베타에서 알려진 한계

- 테스트용으로 재현한 보스전과 적이 몰리는 파밍장에서 테스트했습니다. 이 모드를 켜고 게임을 처음부터 끝까지 플레이해 본 사람은 아직 없으니 **월드와 캐릭터를 백업하세요**.
- 멀티플레이에서는 아무 일도 하지 않습니다. 켜 둔 채로 서버에 접속할 수는 있습니다.
- 보스 처치, 드롭, 이벤트는 모든 전투를 직접 플레이한 것이 아니라 코드를 읽어서 확인했습니다.
- 겉모습이 같아야 하는 기능은 테스트한 장면을 한 장씩 비교했습니다. 모든 전투와 모든 모드 조합을 비교한 것은 아닙니다.
- 테스트 중 Calamity Overhaul의 던전 월드에서 나가다가 게임이 한 번 튕겼습니다. 테라리아 자체의 지도 그리기에서 일어난 일입니다. 14번 더 시도했지만 다시 일어나지 않았고, 원인은 알 수 없습니다.
- 게임 내 텍스트는 영어와 중국어 간체로 나옵니다. 테라리아 1.4.4용 tModLoader에는 나머지 언어가 없습니다. 일본어, 한국어, 중국어 번체는 1.4.5용으로 준비되어 있습니다.

## 문제가 생겼나요?

1. `/zenithfocus status`를 입력하고 스크린샷을 찍으세요.
2. 모드 설정에서 **안전 모드**를 켜고 리로드한 뒤 다시 해 보세요. 그래도 문제가 남아 있으면 Zenith Focus 때문이 아닙니다.
3. [이슈를 등록](https://github.com/Yurei-ai-chan/ZenithFocus/issues/new/choose)하세요. 다섯 언어 중 어느 것으로 써도 됩니다. `tModLoader-Logs` 폴더의 `client.log`를 첨부해 주세요. 다음에 게임을 켜면 덮어써지므로 먼저 복사해 두세요.

Zenith Focus를 켠 상태에서 생긴 문제는 다른 모드의 제작자에게 신고하지 말아 주세요.

## 모드 제작자에게

다른 모드에서 `Mod.Call`로 기능을 끌 수 있습니다. 호출 방법은 [ModCallApi.cs](src/ZenithFocus/Guard/ModCallApi.cs)에 설명되어 있습니다. 방해가 되는 기능이 있으면 이슈를 등록해 주세요.

## 빌드

tModLoader와 .NET 8 SDK가 필요합니다. `TModLoaderDir`을 tModLoader 폴더로 설정한 다음 실행하세요.

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1 -Mods ZenithFocus
```

패키지는 `dist`에 만들어집니다. `build.ps1 -Test`는 테스트도 실행합니다. 일부 테스트는 창작마당 폴더에 있는 실제 모드를 읽습니다. `ZenithFocusBench`, `ZenithFocusLab`, `ZenithFocusLoad`는 측정과 테스트만 하며, 플레이용이 아닙니다.

## 라이선스

[MIT](LICENSE). Zenith Focus에는 다른 모드의 코드나 아트가 들어 있지 않습니다. Re-Logic, tModLoader 팀, 여기에 나온 모드의 제작자가 만들거나 보증한 모드가 아닙니다.
