# NovelEPUB

한국어 소설을 모아 읽는 Windows 앱입니다. **TXT와 EPUB을 서로 변환**하거나 두 형식 모두 내장 리더에서 바로 읽을 수 있습니다.

**[Windows 앱 다운로드 · v1.11.0 · x64](https://github.com/rudelkai/NovelEPUB/releases/download/v1.11.0/NovelEPUB-v1.11.0-win-x64.zip)**　·　[최신 릴리스와 CLI](https://github.com/rudelkai/NovelEPUB/releases/latest)

## 시작하기

1. Windows x64에서 [.NET 10 데스크톱 런타임(x64)](https://dotnet.microsoft.com/ko-kr/download/dotnet/10.0)을 설치합니다. 이미 설치했다면 건너뛰세요.
2. 내려받은 ZIP을 쓰기 가능한 폴더에 풀고 `NovelEPUB.exe`를 실행합니다.
3. TXT·EPUB 파일이나 폴더를 창에 끌어 놓습니다. **도서 추가**와 **폴더 추가**도 사용할 수 있습니다.
4. 책을 더블클릭하면 읽기가 시작됩니다. EPUB을 만들려면 TXT 도서를 선택하고 **선택 변환**을 누르세요.

## 라이브러리

검색창 오른쪽의 아이콘으로 목록과 표지 보기를 전환합니다. 아래는 예시 도서 10권을 등록하고 **『마지막 우편 열차』**를 선택한 화면입니다.

| 목록 보기 | 표지 보기 |
| :---: | :---: |
| [![제목, 저자, 시리즈, 파일 형식과 변환 상태를 보여 주는 도서 목록](docs/library-list.png)](docs/library-list.png) | [![같은 도서 10권을 표지와 함께 두 줄로 표시한 서재](docs/library-covers.png)](docs/library-covers.png) |

## 자주 쓰는 기능

| 하고 싶은 일 | 사용 방법 |
| --- | --- |
| 책 정리하기 | 목록·표지 보기에서 책을 찾고 **정보 수정**으로 제목, 저자, 시리즈, 태그를 편집합니다. |
| 여러 권을 EPUB으로 변환하기 | **설정 → 기본 변환 설정**에서 문단과 목차를 설정하고, 여러 권을 선택해 **선택 변환**을 누릅니다. |
| 빠진 회차 확인하기 | **원문 미리보기 → 목차 → 확인 필요만 보기**에서 번호 중복, 역순, 누락 의심 구간과 원문 줄을 확인합니다. |
| EPUB을 TXT로 저장하기 | **변환 ▾ → EPUB → TXT 변환**에서 저장할 폴더를 고릅니다. |
| 다른 기기로 옮기기 | **내보내기**로 원하는 폴더에 책을 복사합니다. |

## TXT와 EPUB 읽기

`F11`로 전체화면을 켜고 `1` 또는 `2`로 한 쪽·두 쪽 보기를 바꿉니다. `Ctrl+T`로 목차를 열고 **읽기 설정**에서 글꼴, 배경색, 페이지 넘김 효과를 조절하세요. 다시 열면 읽던 위치에서 이어집니다.

![내장 리더에서 『마지막 우편 열차』의 첫 두 쪽을 펼친 화면](docs/NovelEPUB_READER_READING.png)

[읽기 설정 화면 보기](docs/NovelEPUB_READER_PAPER.png)

> 기본 라이브러리는 실행 파일 옆의 `NovelEPUB Library` 폴더입니다. TXT는 기본적으로 원래 경로에서 읽으므로 원본 파일을 보관하세요. **설정 → 라이브러리 백업**에서 외부 TXT도 포함할 수 있습니다.

[상세 사용 설명서](docs/GUIDE.md) · [CLI 사용법](docs/GUIDE.md#cli) · [변경 기록](CHANGELOG.md)
