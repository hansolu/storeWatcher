# 변경 내역

새 버전을 낼 때:
1. `src/StoreWatcher/StoreWatcher.csproj`의 `<Version>`을 올리고
2. 아래에 `## v버전` 항목을 쓰고
3. `main`에 푸시하면 GitHub Actions가 태그·빌드·릴리스를 자동으로 만들어요. (이 항목이 릴리스 설명이 됩니다)

## v1.0.1

### 🕒 날짜 표시 개선
- 기본은 **감지 시각**을 쓰고, 공개 스토어의 업데이트 시각이 감지 시각과 **12시간 이내**면 그 공개 시각을 써요.
  - Google Play: 공개 페이지의 업데이트 시각 / App Store: `currentVersionReleaseDate`
  - 기준 시간은 `config.json`의 `StoreDateToleranceHours`로 바꿀 수 있어요.

### 🔧 기타
- 이제 버전만 올려서 `main`에 푸시하면 릴리스가 자동으로 만들어져요.

## v1.0.0

첫 릴리스 🎉
- 로그인 시·날짜 변경 시·수동 확인 (Windows 트레이 / Mac 메뉴바)
- Google Play Console / App Store Connect 계정 연동 (누구나 자기 계정으로 사용)
- 알림: 종류(신규 등록/업데이트/심사 중/승인/거절), 플랫폼, 날짜, 버전, 빌드
- 메시지 예약: 여러 앱·스토어 묶음, 공통/스토어별 변경사항 메모
- 보고 양식: 여러 개 저장·지정, 모두 올라가면 보고문 자동 완성
- Slack 전달(선택), 계정 없는 공개 스토어 모드
