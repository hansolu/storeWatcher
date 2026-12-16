# StoreWatcher

Google Play / App Store에 앱이 **잘 올라갔는지(등록·업데이트)**, **심사 상태가 바뀌었는지**를 확인해서 알려주는 데스크톱 상주 앱입니다.
Windows · macOS 지원 (C# .NET 8 + Avalonia).

![platform](https://img.shields.io/badge/platform-Windows%20%7C%20macOS-blue)

## 주요 기능

| 기능 | 설명 |
|---|---|
| 화면 고양이 | 화면에 고양이가 상주. 변경이 생기면 머리 위에 **!** → 클릭하면 말풍선으로 알려줌. 드래그로 위치 이동, 우클릭 메뉴(지금 확인·설정 열기·종료) |
| 자동 확인 | 컴퓨터를 켜고 로그인하면 확인, 켜둔 채 날짜가 바뀌면 다시 확인 (선택: N시간마다) |
| 수동 확인 | 메뉴바/트레이 아이콘 → **지금 확인** |
| 계정 연동 | 내 **Google Play Console**·**App Store Connect** 계정을 연결하면 앱 목록을 자동으로 불러옴 (누구나 자기 계정으로 사용 가능) |
| 알림 내용 | 종류(신규 등록/업데이트/심사 중/승인/거절), 플랫폼, 날짜, 버전, 빌드 번호 |
| 메시지 예약 | "이 앱 1.2.3이 올라가면 알려줘" + 작업 메모 → 알림에 메모가 함께 표시 |
| 보고 양식 | 회사 보고 양식을 여러 개 저장 → 예약에 여러 개 지정하면 알림 때 자동으로 채워져 복사만 하면 됨 |
| Slack 전달 | (선택) Incoming Webhook으로 같은 내용을 채널에 전송. 설정 탭의 *연결 도우미*가 웹훅 만들기부터 테스트까지 안내 |
| 공개 스토어 모드 | 계정 없이도 패키지명/번들 ID로 공개 스토어 정보 확인 (빌드·심사 상태는 제외) |

### 알림 예시
```
[업데이트] 내 게임 · Google Play
종류: 업데이트 (1.2.2 → 1.2.3)
플랫폼: Google Play (production)
날짜: 2026-12-09 11:30
버전: 1.2.3
빌드: 123
📝 신규 스테이지 추가, 결제 버그 수정
📋 보고문 2개 준비됨: 업데이트 완료 보고, 심사 진행 공유
```

## 설치

### 릴리스에서 받기
[Releases](../../releases)에서 OS에 맞는 파일을 받으세요.

- **Windows**: `StoreWatcher-windows-x64.zip` 압축 해제 → `StoreWatcher.exe` 실행
  - SmartScreen 경고가 뜨면 *추가 정보 → 실행* (코드 서명되지 않은 앱)
- **macOS**: `StoreWatcher-macos-apple-silicon.zip` (M1 이상) / `-intel.zip` → `StoreWatcher.app`을 응용 프로그램 폴더로
  - 처음 실행 시 "확인되지 않은 개발자" 경고가 뜨면 *우클릭 → 열기*, 또는 `xattr -dr com.apple.quarantine /Applications/StoreWatcher.app`

실행 후 **설정 → 로그인 시 자동 실행**을 켜두세요.

### 직접 빌드 (.NET 8 SDK 필요)
```bash
# macOS
./scripts/build_mac_app.sh --install

# Windows (PowerShell)
.\scripts\build_windows.ps1 -Install

# 개발 중 실행 / 창 없이 1회 확인
dotnet run --project src/StoreWatcher
dotnet run --project src/StoreWatcher -- --check-once

# 고양이 말풍선 확인 (예시 소식 2개, 설치된 앱과 설정 분리)
STOREWATCHER_DIR=/tmp/sw-test dotnet run --project src/StoreWatcher -- --cat-demo
```

고양이 그림은 `scripts/cat_sprites.py`로 만든 픽셀아트(`src/StoreWatcher/Assets/Cat/*.png`)예요.
다른 그림으로 바꾸려면 같은 이름·크기(136x96, 배경 투명)의 PNG로 교체하면 됩니다.

## 계정 연결
앱의 **계정·앱** 탭에서 추가합니다. 처음이면 **연결 도우미**(현황 탭 또는 계정 추가 칸의 버튼)를 따라 하세요. 필요한 페이지를 바로 열어 주고, 복사·파일 선택·연결 확인까지 앱 안에서 한 단계씩 안내해요. 같은 내용을 글로 보려면 [docs/ACCOUNT_SETUP.md](docs/ACCOUNT_SETUP.md).

| 스토어 | 필요한 것 | 알 수 있는 것 |
|---|---|---|
| Google Play | 서비스 계정 JSON 키 | 트랙별 공개/심사 중/승인/거절, 버전명, versionCode |
| App Store | App Store Connect API 키 (Issuer ID, Key ID, .p8) | 버전, 빌드 번호, 심사 상태, (선택) TestFlight 새 빌드·베타 심사 |

키는 PC 밖으로 나가지 않습니다. macOS는 **키체인**, Windows는 **DPAPI**(현재 사용자 계정 암호화)로 저장돼요.

### 팀에 미리 연결된 버전 나눠 주기 (선택)
팀원마다 키를 등록하기 번거로우면, 한 사람이 연결한 설정을 넣은 팀용 zip을 만들 수 있어요.
1. 계정을 연결하고 **감시할 앱 고르기**로 앱을 고른 뒤, **설정 → 팀 설정 파일 내보내기**로 `team.storewatcher` 저장
2. `./scripts/make_team_zip.sh ~/Desktop/team.storewatcher` → `dist/team/`에 Mac(Apple Silicon·Intel)·Windows zip 생성
3. 팀원은 zip을 풀어 실행만 하면 첫 실행 때 계정·앱·보고 양식이 자동으로 들어와요. (Slack 주소·메시지 예약은 각자)

> ⚠ `team.storewatcher`와 팀용 zip에는 계정 키가 **암호화 없이** 들어 있어요. 팀 안에서만 전달하고, GitHub·공개 채널에 올리지 마세요. (`*.storewatcher`는 `.gitignore`에 등록돼 있어요)

## 메시지 예약 + 보고 양식

1. **메시지 예약** 탭에서 기다리는 앱·스토어를 고르고(여러 앱·스토어 동시 가능) 변경사항을 적습니다.
   스토어별로 내용이 다르면 *AOS / iOS 변경사항*을 따로 적을 수 있어요.
2. 사용할 **보고 양식**을 하나 이상 체크합니다.
3. 내부 테스트·TestFlight·정식 출시 알림마다 변경사항이 같이 오고, **모두 정식 출시되면 보고문이 완성**됩니다.
   정식 출시된 스토어는 예약이 끝나요. (심사 상태 변경에도 메모를 받으려면 '심사 단계 포함 모든 변경'을 고르세요)
   예약 카드나 최근 알림에서 버튼 한 번으로 복사하세요. (다 올라가기 전에도 지금까지 결과로 복사 가능)

### 양식 문법
| 구문 | 뜻 |
|---|---|
| `{앱목록}` … `{/앱목록}` | 앱마다 반복 |
| `{플랫폼목록}` … `{/플랫폼목록}` | 그 앱의 스토어마다 반복 (AOS → iOS) |
| `{앱}` `{OS}` `{플랫폼}` | 앱 이름, AOS/iOS, Google Play/App Store |
| `{버전}` `{빌드}` `{날짜}` `{일시}` | 1.2.3, 123, 2026-12-09, 2026-12-09 11:30 |
| `{메모}` `{플랫폼메모}` | 공통 변경사항, 스토어별 변경사항(없으면 공통) |
| `{종류}` `{이전버전}` `{트랙}` `{링크}` `{오늘}` | 기타 |

기본으로 들어 있는 양식:
```
기본 형식                     스토어별 변경사항 다름              여러 앱 일괄
{앱목록}[{앱}]                {앱목록}[{앱}]                      * {메모}
{플랫폼목록}{OS} : {버전}     {플랫폼목록}{OS} : {버전}
 ({빌드}) / {날짜}             ({빌드}) / {날짜}                  {앱목록}[{앱}]
{/플랫폼목록}{/앱목록}                                            {플랫폼목록}{OS} : {버전}
* {메모}                      * {플랫폼메모}                       ({빌드}) / {날짜}
                              {/플랫폼목록}{/앱목록}              {/플랫폼목록}{/앱목록}
```
결과 예 (여러 앱 일괄, iOS만 예약):
```
* ATT 정책 대응 일괄 업데이트(iOS)

[앱1]
iOS : 2.0.1 (22) / 2026-12-09
[앱2]
iOS : 3.0.1 (32) / 2026-12-09
```

## 저장 위치
- macOS: `~/Library/Application Support/StoreWatcher/`
- Windows: `%APPDATA%\StoreWatcher\`

`config.json`(계정·앱·예약·양식), `state.json`(마지막 상태·알림 기록)

## 한계
- **날짜**: 기본은 *감지 시각*입니다. 공개 스토어의 업데이트 시각(Google Play 페이지 / App Store `currentVersionReleaseDate`)이 감지 시각과 **12시간 이내**로 차이 나면 그 공개 시각을 씁니다. (`config.json`의 `StoreDateToleranceHours`로 조정)
- **공개 스토어 모드**: Google Play는 공개 웹페이지를 해석하므로 페이지 구조가 바뀌면 `Services/PublicStores.cs` 수정이 필요할 수 있습니다. App Store 공개 정보는 몇 시간 늦게 반영될 수 있습니다.
- 앱이 켜져 있어야 확인합니다 (서버 없음).

## 개발
```
src/StoreWatcher/
  Services/GooglePlayApi.cs        Google Play Developer API (서비스 계정)
  Services/AppStoreConnectApi.cs   App Store Connect API (ES256 JWT)
  Services/PublicStores.cs         계정 없는 공개 스토어 조회
  Services/ChangeDetector.cs       이전/현재 비교 → 이벤트
  Services/Watcher.cs              전체 흐름, 메시지 예약 적용
  Services/Messages.cs             알림 문구, 보고 양식, Slack
  Services/OsIntegration.cs        OS별 알림·자동 실행
  Services/SecretStore.cs          키체인 / DPAPI
  Views/MainWindow.axaml           UI
tests/StoreWatcher.Tests/          단위 테스트 (dotnet test)
```

릴리스 (자동): `StoreWatcher.csproj`의 `<Version>`을 올리고 [CHANGELOG.md](CHANGELOG.md)에 `## v버전` 항목을 쓴 뒤 `main`에 푸시하면, GitHub Actions가 태그·Windows/macOS 빌드·Release를 만듭니다. 이미 있는 버전이면 건너뜁니다.
