# 3D 프린팅 맞춤 제작소 · 작업 규칙

- 공개 저장소: christian289-playground/dotnetwasm-maker. GitHub CLI와 원격 git 작업 전에 환경 변수 GH_TOKEN/GITHUB_TOKEN을 해제하고 gh api user --jq .login으로 christian289 확인, 다르면 gh auth switch -u christian289. 한국어로 결과를 보고한다.
- 커밋은 관례형 접두사와 한글 요약으로 쓴다. 요청한 배포 범위에서 검증 후 master로 한 번만 푸시한다. 강제 푸시, 검사 우회, 브랜치 보호 완화 금지.

## 사용 기술과 역할

- .NET 11(net11.0) WebAssembly로 C# 계산을 실행한다. Blazor 없이 Microsoft.NET.Sdk.WebAssembly와 JSExport로 연결한다. Three.js가 화면과 입출력, Sculta WASM이 실제 형상 생성, NVIDIA SimReady GLB가 대상 물체를 담당한다.
- 독립 앱이며 목록은 https://christian289-playground.github.io/dotnetwasm-toy/ 이다. 이 저장소만 빌드·배포한다.

## 구현 방식

- src/는 .NET 프로젝트, web/는 esbuild 브라우저 모듈, src/wwwroot/는 정적 화면·모형이다. npm ci --ignore-scripts → npm run build → npm test 후 필요시 npm start 로 /dotnetwasm-maker/를 확인한다. GitHub Actions는 검사된 artifacts/site/를 Jekyll 없이 Pages에 직접 게시한다. _framework 누락 금지.
- 자산과 WASM은 상대 경로, 대량 자료는 픽셀별 호출 대신 버퍼로 일괄 전달한다. SimReady 원저작자 NVIDIA, codepawl 변환 출처, CC BY 4.0 링크 및 변경 내역을 유지한다.

- C# 구성: Shape.cs가 GLB 삼각형에서 치수·단면·걸리는 목을 재고, Layout.cs가 서랍 배치와 간격을, Design.cs가 세 제품의 치수·검사·Sculta 코드와 예상 부피를, Audit.cs가 생성된 형상의 삽입 검사와 내보낸 STL·3MF 재판독을 맡는다. web/app.js는 화면과 조작만 다룬다.
- 설계 좌표는 mm, Z축 위, 벽면은 y=0이고 앞은 -y다. 물건 치수를 코드에 적지 말고 항상 GLB에서 잰다. 원형 구멍은 외접 다각형으로 만들어 요청한 반지름을 침범하지 않는다. 겹치는 면이 생기지 않게 절단체를 하나로 합치거나 바깥으로 넘긴다(Sculta strict 유지).
- 새 제품이나 치수를 바꾸면 C# 예상 부피와 Sculta 실제 부피의 차이가 0.5% 안인지 smoke 검사로 확인한다. 오류가 하나라도 있으면 내보내기를 막는다.

## 기술적 한계

- 삽입 검사는 모형 표면의 표본점으로 하며 재질의 변형, 하중, 나사 지지력, 출력 수축은 계산하지 않는다. 필라멘트 양은 외벽 1.2 mm와 채움률로 어림한 값이다. STL에는 단위가 없어 mm로 불러와야 하고 3MF에는 millimeter가 기록된다.
- GitHub Pages는 정적 호스팅이다. 서버, 교차 출처 격리 헤더, 공유 메모리에 의존하지 않는다. .NET은 단일 스레드로 실행하고 별도 Worker는 메시지로 통신한다. 사용자 자료는 브라우저 안에서만 처리한다.
- WebGL 2 지원 브라우저가 필요하다. 변환된 모형과 단순화된 시뮬레이션은 실제 물체의 정밀 측정·판정을 대신하지 않는다.
