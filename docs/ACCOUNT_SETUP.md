# 계정 키 발급 방법

StoreWatcher는 **읽기 권한만** 사용합니다. 키는 내 PC(키체인/DPAPI)에만 저장됩니다.

> 앱 안의 **연결 도우미**(현황 탭 또는 계정·앱 탭의 버튼)가 아래 과정을 한 단계씩 안내해요. 이 문서는 같은 내용을 글로 정리한 것이에요.

## Google Play — 서비스 계정 JSON 키

1. [Google Cloud Console](https://console.cloud.google.com/)에서 프로젝트를 하나 고르거나 만듭니다.
2. **API 및 서비스 → 라이브러리**에서 아래 두 API를 **사용 설정**합니다.
   - Google Play Android Developer API
   - Google Play Developer Reporting API (앱 목록 자동 불러오기용)
3. **IAM 및 관리자 → 서비스 계정 → 서비스 계정 만들기** (역할은 지정하지 않아도 됩니다)
4. 만든 서비스 계정 → **키 → 키 추가 → 새 키 만들기 → JSON** → 파일이 다운로드됩니다.
5. [Play Console](https://play.google.com/console) → **사용자 및 권한 → 새 사용자 초대**
   - 이메일: 서비스 계정 이메일 (`…@….iam.gserviceaccount.com`)
   - 권한: 감시할 앱에 **앱 정보 보기 및 일괄 보고서 다운로드(읽기 전용)** 부여
   - Play Console에는 출시 전용 '보기' 권한이 따로 없어요. 출시 상태 조회에서 권한 오류(403)가 나면
     **출시 → 앱을 테스트 트랙으로 출시** 권한을 추가하세요. (StoreWatcher는 읽기만 해요)
6. StoreWatcher → **계정·앱 → Google Play 계정 추가** → JSON 파일 선택
   - 감시할 트랙: 기본 `production`. 테스트 트랙도 보려면 `production,beta,alpha,internal` 처럼 입력

> 권한이 반영되기까지 몇 분~최대 하루가 걸릴 수 있습니다.

## App Store — App Store Connect API 키

1. [App Store Connect](https://appstoreconnect.apple.com/) → **사용자 및 액세스 → 통합 → App Store Connect API**
2. **팀 키** 탭에서 키 생성 (역할: 앱 정보·버전을 볼 수 있는 역할. 개발자로 조회가 안 되면 앱 관리로)
3. 페이지 상단의 **Issuer ID**, 키 목록의 **Key ID**를 복사
4. **API 키 다운로드**로 `.p8` 파일 저장 (한 번만 받을 수 있으니 잘 보관)
5. StoreWatcher → **계정·앱 → App Store Connect 계정 추가** → Issuer ID, Key ID, .p8 파일 입력
   - **TestFlight 빌드도 확인**을 켜 두면 새 빌드 업로드(처리 완료 시)와 외부 테스트 베타 심사(심사 중/승인/거절)도 알려줘요.
     이미 추가한 계정은 계정 목록의 **TestFlight** 체크로 켜고 끌 수 있어요.
   - TestFlight 알림은 스토어 공개가 아니라서 '스토어에 공개되면' 예약은 발동하지 않아요 ('모든 변경' 예약은 메모가 붙어요).

## 계정 없이 쓰기

**계정·앱 → 계정 없이 공개 스토어로 감시할 앱 추가**에 패키지명/번들 ID만 넣으면 공개 스토어 정보로 확인합니다.
(다른 회사 앱도 가능. 단, 빌드 번호와 심사 상태는 알 수 없음)
