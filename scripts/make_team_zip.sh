#!/bin/bash
# 팀 배포용 zip 만들기 (macOS에서 실행, .NET 8 SDK 필요)
#
#   ./scripts/make_team_zip.sh ~/Desktop/team.storewatcher
#
# 1) StoreWatcher → 설정 → '팀 설정 파일 내보내기'로 team.storewatcher 를 만들고
# 2) 이 스크립트에 그 파일을 넘기면
# 3) dist/team/ 에 Mac(Apple Silicon·Intel)·Windows 용 zip 이 만들어져요.
#    팀원은 zip 을 풀어서 실행만 하면 계정·앱이 바로 연결돼 있어요.
#
# ⚠ zip 안에 계정 키가 그대로 들어 있어요. 팀 밖으로 공유하지 마세요. (GitHub 에 올리면 안 됨)
set -euo pipefail
cd "$(dirname "$0")/.."

TEAM_FILE="${1:-}"
if [ -z "$TEAM_FILE" ] || [ ! -f "$TEAM_FILE" ]; then
  echo "사용법: $0 <team.storewatcher 경로>" >&2
  exit 1
fi
grep -q '"storewatcher-team"' "$TEAM_FILE" || { echo "StoreWatcher 팀 설정 파일이 아니에요: $TEAM_FILE" >&2; exit 1; }

PROJ="src/StoreWatcher/StoreWatcher.csproj"
VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$PROJ")"
OUT="dist/team"
WORK="dist/team-work"
rm -rf "${WORK:?}"
mkdir -p "$OUT" "$WORK"

README_TEXT="StoreWatcher (팀용) v$VERSION

압축을 풀고 StoreWatcher 를 실행하면 팀 계정과 감시 앱이 바로 연결돼 있어요.
화면 구석의 고양이가 스토어 변경을 알려줘요. 원하지 않는 앱은 계정·앱 탭 → '감시할 앱 고르기'에서 끄세요.

처음 실행 시 경고가 뜨면
- Mac: StoreWatcher 를 우클릭 → 열기 (또는 시스템 설정 → 개인정보 보호 및 보안 → '그래도 열기')
- Windows: '추가 정보' → '실행'

이 zip 에는 회사 개발자 계정 키가 들어 있어요. 팀 밖으로 공유하지 마세요."

# ── Mac (Apple Silicon / Intel) ──
for RID in osx-x64 osx-arm64; do  # arm64 를 마지막에: dist/StoreWatcher.app 이 이 Mac 용으로 남게
  [ "$RID" = "osx-arm64" ] && NAME="mac-apple-silicon" || NAME="mac-intel"
  echo "▶ $NAME 빌드"
  RID=$RID ./scripts/build_mac_app.sh >/dev/null
  DIR="$WORK/$NAME"
  mkdir -p "$DIR"
  cp -R dist/StoreWatcher.app "$DIR/"
  # 앱 안에 넣어야 Applications 로 옮겨도 같이 따라감 → 넣은 뒤 다시 서명
  cp "$TEAM_FILE" "$DIR/StoreWatcher.app/Contents/MacOS/team.storewatcher"
  codesign --force --deep --sign - "$DIR/StoreWatcher.app" 2>/dev/null
  printf '%s\n' "$README_TEXT" > "$DIR/README.txt"
  rm -f "$OUT/StoreWatcher-team-$NAME.zip"
  (cd "$DIR" && ditto -c -k --sequesterRsrc . "../../team/StoreWatcher-team-$NAME.zip")
done

# ── Windows ──
echo "▶ windows 빌드"
DIR="$WORK/windows"
dotnet publish "$PROJ" -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true \
  -o "$WORK/win-publish" >/dev/null
mkdir -p "$DIR"
cp "$WORK/win-publish/StoreWatcher.exe" "$DIR/"
cp "$TEAM_FILE" "$DIR/team.storewatcher"
printf '%s\n' "$README_TEXT" > "$DIR/README.txt"
rm -f "$OUT/StoreWatcher-team-windows-x64.zip"
(cd "$DIR" && zip -qr "../../team/StoreWatcher-team-windows-x64.zip" .)

rm -rf "${WORK:?}"
echo "✅ 완료 (v$VERSION):"
ls -lh "$OUT"/*.zip
echo "⚠ 이 zip 들에는 계정 키가 들어 있어요. 팀 안에서만 전달하세요."
