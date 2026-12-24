# NovelEPUB — 한글 TXT 소설 전용 EPUB 변환기 설계 및 Codex 구현 명세

- 설계일: 2026-12-07
- 상태: 초기 설계안 (미구현)
- 목적: 개인 소장용 한국어 TXT 소설을 최소한의 조작으로 가볍고 읽기 좋은 EPUB으로 변환한다.
- 주요 대상: Windows 11 x64, Android 전자잉크 리더(예: Hisense A9), KOReader, XTEINK 등 EPUB 지원 기기. 기기별 호환성은 실물 테스트로 확인한다.

## 1. 제품 원칙

1. TXT 입력을 직접 읽고 EPUB을 직접 작성한다. Calibre, Pandoc, Python, Chromium, WebView2, Java 런타임을 프로그램 구동에 요구하지 않는다.
2. 기본 모드는 하나의 TXT 파일에서 하나의 EPUB을 만든다. 원본은 절대 수정하거나 삭제하지 않는다.
3. 줄바꿈, 공백 줄, 특수문자, 한자 및 한국어 본문을 가능한 한 보존한다. 문장 재구성, 맞춤법 교정, 휴리스틱 개행 제거, Unicode 정규화는 기본값으로 하지 않는다.
4. 빈 줄 문제를 CSS로 가리는 대신 파서와 XHTML 생성 규칙에서 해결한다.
5. 대용량 TXT도 처음부터 스트리밍으로 처리한다. 전체 파일 읽기/전체 XHTML DOM 구성/전체 EPUB 메모리 생성은 금지한다.
6. 글꼴 내장, 이미지, 커버, 추가 스타일, 목차 등은 사용자 선택에 따른다. 독서 앱의 글자 크기와 색상 설정을 최대한 존중한다.
7. EPUB 규격 준수, 원문 보존, 변환 재현성, 오류 가시성을 우선한다. 인터넷 연결과 서버가 필요 없어야 한다.

## 2. 기술 스택과 배포

| 항목 | 기본 결정 |
|---|---|
| 언어 | C# (.NET 10 SDK 기본 언어 버전) |
| GUI | Windows Forms, net10.0-windows |
| 변환 엔진 | net10.0 class library, WinForms 참조 금지 |
| 압축 | System.IO.Compression.ZipArchive |
| XML/XHTML | System.Xml.XmlWriter |
| 인코딩 | System.Text.Encoding, CodePagesEncodingProvider |
| 설정 | System.Text.Json |
| 병렬 처리 | Task, CancellationToken, IProgress<T> |
| 미리보기 | 제한 길이 RichTextBox; 실제 EPUB 렌더링과 동일하지 않은 구조 미리보기 |
| 배포 | win-x64 framework-dependent single file; .NET Desktop Runtime 10 필요 |
| 선택 배포 | self-contained single file (런타임 포함, 용량 큼) |
| 외부 라이브러리 | 런타임 NuGet 0개 목표. 테스트 의존성은 별도 허용 |
| 규격 | EPUB 3.3 호환 기본 기능, OPF version="3.0" |

WinForms 및 일반 .NET 배포로 시작한다. NativeAOT/트리밍은 초기 범위에서 제외한다. 프레임워크 포함 여부와 실제 메모리 및 파일 크기는 Release 빌드에서 측정한다. Windows 11에 포함된 .NET Framework와 현대 .NET Desktop Runtime은 서로 다른 런타임이다. 런타임 설치 자체가 허용되지 않는 요구가 생기면 별도 net48/net481 포팅을 검토한다.

```powershell
dotnet publish src/NovelEpub.WinForms/NovelEpub.WinForms.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true
```

자체 포함 배포가 필요하면 `--self-contained true -p:IncludeNativeLibrariesForSelfExtract=true`를 사용하고 실제 결과물 및 시작 동작을 확인한다. PDB는 배포물에서 제외하되 디버깅용으로 보관 가능하다.

## 3. 솔루션 구조

```text
NovelEpub/
  NovelEpub.sln
  README.md
  src/
    NovelEpub.Core/
      Models/
        ConversionOptions.cs
        BookMetadata.cs
        ConversionJob.cs
        ConversionResult.cs
        TextBlock.cs
        ContentPart.cs
        TocEntry.cs
      Input/
        EncodingDetector.cs
        TextSource.cs
      Parsing/
        TextParser.cs
        BlankLineNormalizer.cs
        ChapterDetector.cs
      Epub/
        EpubConverter.cs
        ContentSplitter.cs
        XhtmlWriter.cs
        CssBuilder.cs
        PackageWriter.cs
        NavigationWriter.cs
        ZipPackageWriter.cs
        PackageValidator.cs
    NovelEpub.WinForms/
      Program.cs
      MainForm.cs
      MainForm.Designer.cs
      SettingsForm.cs
      MetadataForm.cs
      PreviewService.cs
      ConversionQueue.cs
      SettingsStore.cs
    NovelEpub.Cli/           # 2차 개발 시 추가
  tests/
    NovelEpub.Core.Tests/
      EncodingTests.cs
      ParsingTests.cs
      ChapterTests.cs
      SplitTests.cs
      PackageTests.cs
      BatchTests.cs
      Fixtures/
  docs/
    FORMAT.md
```

Core에 설정·UI 저장 경로를 하드코딩하지 않는다. WinForms와 향후 CLI는 동일한 `EpubConverter`를 호출한다. DI 컨테이너, ORM, 별도 데이터베이스, 복잡한 MVVM 프레임워크는 사용하지 않는다. 작은 클래스 분리는 역할 기준이며, 구현이 단순하면 인접 클래스를 합쳐도 된다.

## 4. GUI 설계

단일 메인 폼 + 필요할 때만 모달 대화상자. 기본 해상도 약 1100×760 논리 픽셀, 최소 크기 850×600 목표. DPI 자동 스케일링, 키보드 탐색, 가변 크기 SplitContainer 적용.

- 상단: 파일 추가, 폴더 추가, 선택 삭제, 목록 초기화, 설정 저장.
- 파일 목록(DataGridView): 파일명, 인코딩/확신 상태, 크기, 제목, 저자, 상태, 경고/오류. 드래그 앤 드롭 지원. 입력은 TXT만 허용. 폴더 재귀 탐색은 별도 옵션(기본 끔).
- 하단 좌측: 인코딩, 문단/빈 줄, 챕터, 분할 크기, CSS, 저장 방식, 프리셋. 고급 설정은 별도 탭/접기 영역.
- 하단 우측: 원문/변환 구조 미리보기, 감지된 챕터 목록과 경고. 기본 첫 100~200줄, 최대 문자 제한(예: 32 Ki UTF-16 코드 단위). 미리보기에서 큰 파일 전체를 로드하지 않는다. 시작/끝 일부 또는 특정 위치 탐색은 후속 기능.
- 하단: 출력 폴더, 진행률(파일별/전체), 변환 시작, 취소, 출력 폴더 열기.
- 처리 로그: 성공/실패/건너뜀 사유, 인코딩 추정, 챕터 수, 분할 수, 원본/출력 크기. 본문 전문을 로그에 기록하지 않는다.

RichTextBox는 문단/빈 줄과 챕터 구조 확인용이다. CSS 완전 렌더러로 취급하지 않는다. 실제 EPUB을 기본 리더로 열어 확인할 수 있게 한다.

## 5. 기본 옵션

| 옵션 | 기본값 |
|---|---|
| 출력 | EPUB 3, 책별 개별 생성 |
| 인코딩 | Auto (BOM, 엄격한 UTF-8, CP949 후보, 필요시 사용자 선택) |
| 언어 | ko |
| 문단 | 비어 있지 않은 물리적 줄 하나 = p 하나 |
| 연속 빈 줄 | 한 줄로 제한 |
| 파일 시작/끝 빈 줄 | 유지 (제거는 별도 설정) |
| 일반 문단 간격 | 0 |
| 들여쓰기 | 0.5em |
| 줄 높이 | 1.25 (리더 설정 우선 프리셋에서는 미지정) |
| 글자 크기/글꼴/굵기/색 | 미지정 |
| 공백 | CSS normal; 연속/선행 공백 보존 프리셋 별도 |
| 챕터 감지 | 보수적 자동 규칙, 직접 수정/끔 지원 |
| XHTML 목표 크기 | 256 KiB(262144 bytes), UTF-8 직렬화 결과 기준 |
| XHTML 일반 상한 | 512 KiB(524288 bytes), 예외 시 경고/안전 분할 |
| 표지 | 없음 |
| NCX 호환 목차 | 기본 끔, 호환 모드에서 선택 |
| 덮어쓰기 | 금지, 파일명 충돌 시 자동 번호 추가 |
| 동시 변환 | 1, 사용자가 1~4로 조절 가능 |
| 검증 | 생성 직후 기본 구조 검사 |

프리셋: ① 리더 설정 우선(줄 높이/들여쓰기 등도 미지정 가능), ② 한글 소설 기본, ③ 원문 개행/공백 유지, ④ 전자잉크 사용자 CSS. 사용자 CSS의 실제 표시 결과는 리더별로 다를 수 있다.

## 6. 인코딩 감지 및 텍스트 입력

프로세스 시작 시 다음 호출을 한 번 수행한다.

```csharp
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
```

1. 수동 인코딩 지정이 최우선이다. 인코딩과 일치하는 선두 BOM만 제거한다. 명시 설정과 BOM이 다르면 경고/실패 정책을 적용한다.
2. BOM은 UTF-32 LE/BE를 먼저, 그 다음 UTF-8, UTF-16 LE/BE 순서로 확인한다. UTF-32 BOM 지원은 추가 비용이 작아 포함한다.
3. BOM이 없으면 UTF-8 엄격 디코더(예: `new UTF8Encoding(false, true)`)로 후보를 검증한다. 전체 스트림 검증 시 고정 크기 버퍼와 상태 있는 Decoder 사용, 최종 flush 필수. 탐지 단계 후 스트림을 다시 열어 변환한다.
4. 실패 시 CP949(949)를 엄격한 fallback으로 검사한다. EUC-KR(51949)는 수동 선택 및 후보로 지원한다. CP949와 EUC-KR의 공통 영역은 정확한 구분이 불가능하므로 자동 감지에서 CP949 호환 추정으로 표기한다.
5. BOM 없는 UTF-16은 NUL 분포, 문자 유효성 등을 이용해 후보를 제시하되 확정하지 않는다. 미확정 또는 바이너리 의심 시 경고하고 사용자 선택 요구.
6. CP949와 다른 인코딩도 우연히 유효한 바이트를 구성할 수 있다. 유효성 검사가 인코딩 확정의 증거는 아니다. 후보, BOM 여부, 미리보기 및 수동 변경을 제공한다. ASCII는 UTF-8 호환으로 처리.
7. 모든 입력 디코더는 기본적으로 예외 fallback을 사용한다. 임의 U+FFFD 치환 금지. 변환 도중 잘못된 바이트 발견 시 해당 작업 실패, 임시 출력 삭제, 인코딩 변경 안내. 선택적으로 손실 허용 모드를 후속 지원할 수 있다.
8. CRLF, LF, CR은 모두 논리적 줄 구분으로 해석. 파일 끝의 줄 종료 문자가 추가 빈 줄을 생성하지 않도록 한다. XML 1.0 금지 문자는 기본 실패 및 위치 기록; 명시적으로 제거를 허용하는 옵션을 나중에 추가할 수 있다.

일반 파일은 StreamReader를 사용한다. 극단적으로 긴 물리적 줄에 대비해 최대 버퍼 크기를 제한하는 조각 읽기 방식 또는 길이 상한 초과 시 명시적 실패 정책을 구현한다. `ReadLine()`은 그 줄 전체를 메모리에 올리므로 비정상 단일 행에 대한 제한을 무시하지 않는다. 파일 전체를 ReadAllText/ReadAllLines로 읽지 않는다.

## 7. 문단 및 빈 줄 처리 (핵심 요구)

중간 모델 `TextBlock`: Paragraph, BlankLine, Heading (추가 옵션으로 Separator). Text, SourceLineNumber, IsContinuation 등 필요한 정보만 포함한다. 원문 줄을 읽어 한 번만 분류한다. 챕터 제목도 원문에 한 번만 출력한다.

원본 `A\r\n\r\nB` -> Paragraph("A"), BlankLine, Paragraph("B").

- 빈 문자열 또는 공백만 있는 줄(일반 스페이스, 탭 등 Unicode whitespace 기준)을 BlankLine으로 분류한다. U+200B 등 의미가 모호한 보이지 않는 문자까지 임의 삭제하지 않는다.
- `A\nB`: 빈 줄 0개. `A\n\nB`: 1개. `A\n\n\nB`: 2개(원본 유지), 1개(한 줄 제한), 0개(제거).
- `A\n` 자체는 빈 줄 0개. `A\n\n`은 끝 빈 줄 1개.
- 들여쓰기용 공백을 본문에서 삭제하지 않는다. CSS `white-space: normal`에서는 HTML 공백 규칙에 의해 시각적으로 합쳐질 수 있으므로, 원문 가로 공백 보존 옵션에서만 `pre-wrap` 또는 별도 텍스트 노드 처리 사용. `pre-wrap` 사용 시 p 내부에 들여쓰기용 소스 개행/공백을 삽입하지 않는다. CSS 들여쓰기와 원문 공백이 중첩될 수 있음을 표시한다.
- 빈 줄 정책은 파일 전체에 대해 파트 분할 전에 적용한다. 챕터/분할 시 상태를 초기화하지 않아 연속 빈 줄이 다시 생성되는 문제를 방지한다.
- 빈 줄용 p에 NBSP 하나를 기록한다. `br`, 실제 줄바꿈 텍스트, 별도 height/margin을 동시에 넣지 않는다. XHTML에서 `&nbsp;` named entity는 외부 DTD 없이 정의되지 않으므로 실제 U+00A0 또는 `&#160;`을 사용한다.
- 챕터 제목 주변에 자동 빈 줄을 넣지 않는다. 제목의 margin도 기본 0. 선택적으로 별도 스타일에서만 추가한다.

기본 출력:

```xml
<p>십육주, 위국.</p>
<p class="blank-line">&#160;</p>
<p>화은산맥 근처의 한 시장 안, 거리에는 행인들이 분주히 오가며 시끄럽고 어수선했다.</p>
```

```css
body {
  margin: 0;
  line-height: 1.25;
}
p {
  margin: 0;
  padding: 0;
  text-indent: 0.5em;
  white-space: normal;
  word-break: normal;
  overflow-wrap: break-word;
}
p.blank-line {
  margin: 0;
  padding: 0;
  text-indent: 0;
  white-space: normal;
}
h1, h2 {
  margin: 0;
  padding: 0;
  text-indent: 0;
  font-size: 1em;
  line-height: inherit;
}
p.continuation { text-indent: 0; }
```

빈 문단이 실제 line box 한 개를 갖도록 하는 방식이다. CSS가 적용되는 표준적인 렌더러에서 본문과 동일한 line-height이면 빈 줄 한 줄을 의도한다. 일부 리더의 사용자 문단 간격/줄간격/스타일 무시 옵션 때문에 결과는 달라질 수 있다. CSS를 강제하거나 `height`로 본문을 자르지 않는다.

## 8. 챕터 및 목차

후보는 줄 전체를 대상으로 하고 원본 줄을 변경하지 않는다. 검사에는 별도의 trim한 값을 사용한다. 최대 검사 길이(예: 100 UTF-16 코드 단위), Regex timeout(예: 100ms)을 지정한다. 기본 규칙은 보수적으로 적용한다.

- 자동 감지는 제1장, 002화, 3회, 4권, 제십이장, 第十二章, Chapter 3과 프롤로그·에필로그·외전을 지원한다. 부·권·시즌과 회차를 함께 쓴 제목, 괄호, 장식 기호, 전각 숫자, 부제 구분자는 판정에만 사용하고 제목의 원문을 유지한다.
- 같은 작품명이 붙고 단위가 같은 아라비아 숫자 회차가 두 줄에서 연이어 1씩 증가하면 첫 회부터 판정한다. 파일별 시작 구간에서 최대 4,096줄 또는 누적 98,304자에 도달하는 줄까지 조사하고 이후는 순서대로 처리한다. 미리보기는 제공된 완전한 줄만 조사한다.
- 단위 뒤에 조사가 붙은 문장, 수량, 회차 종료 표시는 기본적으로 제외한다. 사용자가 직접 지정한 원문 줄의 포함·제외 여부가 자동 판정보다 우선한다.
- 시작 구간에서 제목 사이가 6줄 이상 떨어지고 중간에 120자 이상 있는 경우 `1. 제목`과 `001 제목`은 4회, `작품명 (1)`과 `1====`은 3회 이상 같은 형식의 번호가 1씩 증가할 때 인식한다. 숫자 단독이나 짧은 번호 목록은 근거로 쓰지 않는다.
- 같은 구간·단위에서 양쪽 회차 차가 2이고 사이에 해당 번호의 후보가 하나뿐이면 앞뒤 본문이 각각 120자 이상인지 확인해 보완한다. 후보부터 최대 2,048줄·65,536자까지만 보관한다. 없는 제목을 생성하지 않는다.
- 같은 번호의 작품명 표시와 부제 또는 장식이 다른 동일한 제목이 붙어 있으면 하나만 목차에 넣는다. 사이에 빈 줄이나 작가 표시가 5줄 이내인 경우도 포함한다. 본문 없이 연속된 제목이 4개 이상이고 첫 제목이 바로 반복되는 원문 목차도 구별한다. 제외한 줄은 본문으로 보존한다.
- 자동 감지, 사용자 정규식, 비활성화를 지원한다. 같은 제목도 각기 고유한 ID를 갖는다. 수동 지정 후 실제 포함된 제목의 번호를 검사하며 경고만으로 삭제·재정렬하지 않는다.
- 라이브러리 원문 미리보기의 목차 탭에서만 TXT 전체를 별도로 검사한다. 활성 구간과 단위별 원문 순서를 유지하고 번호 집합을 대조해 뒤에 등장하는 번호와 감지되지 않은 번호를 구분한다. 첫 번호 이전과 마지막 번호 이후는 추정하지 않는다.
- 원문 줄, 제목, 이전 줄과 번호, 중복된 줄과 미감지 범위를 표시한다. 부·권·외전과 분할 회차를 구별하고, 구간 표시 없이 3 이상에서 1·2·3으로 돌아가면 재시작 여부를 확인하도록 표시한다.
- 목차 검사에서 다음 제목 전까지 빈 줄과 줄 양끝의 공백을 제외한 본문으로 SHA-256을 계산한다. 같은 번호의 첫 구간과 비교해 본문 일치·다름·빈 구간을 구분한다. 해시는 검사 중에만 보관한다.
- 전체 목차 검사에서 해시를 계산할 때 줄바꿈을 제외한 본문 글자 수(UTF-16 코드 단위)를 함께 센다. 번호가 건너뛴 두 제목 사이의 글자 수를 같은 구간·단위의 주변 회차 중앙값과 비교한다. 해당 구간을 제외하고 앞뒤 각 9개 이내에서 연속된 번호로 경계가 확인되는 본문을 각 2~5개씩 사용한다.
- 중복·역순·분할 등으로 구간 경계가 불명확하거나 양측 표본이 부족하면 판단을 보류한다. 중앙값이 200자 미만이거나 중앙 절대 편차가 중앙값의 20%를 넘거나 앞뒤 중앙값 차이가 전체 중앙값의 35%를 넘는 경우도 보류한다.
- 중앙값 대비 0.65~1.35배는 본문 누락 의심으로 표시하며 번호 오기 가능성을 안내한다. 미감지 번호 수에 1을 더한 예상 분량과의 차이가 예상 분량의 20% 이내이면서 0.45회분 이하이면 제목 누락으로 추정한다. 그 외에는 판단을 보류한다. 판정은 원문, 경고, 변환 설정이나 목차를 변경하지 않는다.
- 1차 판단 보류에만 추가 검사를 적용한다. 다른 단위로 모든 번호가 이어지거나 괄호 속 통산 번호가 연속인 경우, 수량·행사명 등이 정상 번호 사이에 낀 경우, 번호 하나가 비고 연달아 중복된 번호에 서로 다른 정상 분량의 본문이 있는 경우는 번호·인식 의심으로 구분한다.
- 원문 한 구간에 제목으로 보이는 단서를 최대 64개까지 대조한다. 수동 제외 줄은 무시하고 미감지 번호가 모두 순서대로 나오며 앞뒤와 사이에 200자 이상씩 있을 때 제목 누락을 추정한다. 실제 목차에는 추가하지 않는다.
- 추가 분량 비교는 양쪽 각 30개 이내에서 최대 12개씩 추출한다. 양쪽에서 합계 8개 이상, 중앙 절대 편차 16% 이내, 앞뒤 중앙값 차이 25% 이내이며 표본의 75% 이상이 중앙값에서 35% 이내인 경우를 사용한다. 글자 수만으로 애매한 긴 구간은 양쪽 각 2개 이상, 합계 12개 이상인 경우 빈 줄을 제외한 본문 줄 수도 비교한다.
- 최종 판정과 그 근거를 목차에 표시하고 해당 도서의 판단 보류 사유별 필터를 제공한다.
- 제목은 `h1` 또는 `h2`로 생성하며 같은 제목을 별도 p로 중복 출력하지 않는다. 논리 챕터와 물리 XHTML 파트는 별개다. 챕터 시작에서 물리 파트 분할을 우선 시도하되 수많은 작은 파트가 생기면 크기 기반 합치기 가능(앵커 보존).
- 목차는 EPUB nav.xhtml의 `nav epub:type="toc"`로 작성한다. `Text/part-000001.xhtml#chapter-0001` 등 실제 파트 위치와 ID를 기록한다. 본문 이전 서문이 있으면 '본문' 또는 '서문' 항목을 생성한다.
- 챕터 미감지 시 목차 1개(본문). 기계적 용량 분할을 챕터로 표시하지 않는다. 선택적으로 NCX를 작성하고 OPF에 연결해 구형 리더 호환 모드를 제공한다.

## 9. 대용량 XHTML 분할

19MB 이상 TXT 변환 실패 사례를 막기 위해 모든 경로에 분할을 적용한다.

- 256 KiB 목표, 512 KiB 일반 상한. 이는 EPUB 표준의 의무 제한이 아니라 호환성과 메모리를 위한 앱 정책이다. 크기는 TXT 문자 수/압축 크기가 아닌 UTF-8 XHTML 실제 바이트(태그, XML 이스케이프, 헤더/푸터 포함)를 기준으로 한다.
- 직렬화한 블록을 작은 버퍼에 담거나 같은 XmlWriter 설정의 바이트 카운팅을 사용해 예상 크기를 정확히 계산한다. 이중 인코딩/이스케이프 금지. 실제 파트 바이트 길이도 검사한다.
- 문단 경계 우선. 다음 블록을 추가하면 목표 초과 시 현재 파트를 마감하고 다음 파트 작성. 챕터 제목과 직후 첫 본문은 가능한 같은 파트에 유지한다. 공백만으로 구성된 별도 파트는 가급적 피한다.
- 하나의 물리적 문단이 상한을 초과하면 문장/공백/Unicode grapheme 경계 순으로 분할하여 continuation 문단으로 표시한다. 인위적인 문단 분할은 읽기 화면에서 페이지/줄 경계를 만들 수 있으므로 경고를 남긴다. 단일 grapheme 등으로 안전 분할이 불가능하거나 입력 제한을 넘으면 손실 없이 실패한다.
- 파트 경계의 빈 줄은 가능한 한 인접 본문 파트에 배치하여 원본 순서와 개수를 유지한다. 리더는 파트 경계에서 강제 페이지 나눔 또는 앞뒤 공백 무시를 할 수 있다.
- 모든 본문이 빈 줄만 있는 경우는 빈 책 경고 후 실패를 기본값으로 한다.
- 파트 이름은 고정 ASCII 숫자 규칙(예: part-000001.xhtml). OPF spine은 생성 순서와 동일해야 한다. 표지/목차/스타일을 제외한 모든 본문 파트 등록.

## 10. EPUB 컨테이너 생성

```text
book.epub
  mimetype
  META-INF/
    container.xml
  EPUB/
    content.opf
    nav.xhtml
    Styles/
      book.css
    Text/
      part-000001.xhtml
      part-000002.xhtml
    Images/            # 표지 지정한 경우만
      cover.jpg
    toc.ncx            # 구형 호환 선택 시만
```

ZIP 패키징은 seek 가능한 임시 파일의 `ZipArchiveMode.Create`에서 생성한다.

- ZIP 첫 로컬 엔트리: `mimetype`, Stored(압축 방식 0), extra field 길이 0. 내용은 정확히 ASCII `application/epub+zip` 20 bytes, BOM/개행/공백 없음. 암호화 금지.
- .NET 10 `CreateEntry("mimetype", CompressionLevel.NoCompression)` 사용 후 실제 ZIP 로컬 헤더 테스트로 Stored/extra field/순서 준수 확인. `ZipArchive` 기본 동작을 무검증 가정하지 않는다.
- 나머지는 Deflate `Optimal` 기본값. 모든 엔트리 경로 구분자는 `/`; 경로는 내부 생성 규칙으로 제한한다. ZIP64/호환성 문제는 비정상적 초대용량 입력 경고로 처리한다.
- `container.xml`은 OCF namespace와 `EPUB/content.opf` rootfile 경로를 포함한다.
- OPF namespace `http://www.idpf.org/2007/opf`, `version="3.0"`, `unique-identifier="bookid"`. `dc:identifier`(urn:uuid), `dc:title`, `dc:language`(ko), `dcterms:modified` UTC ISO 8601 초 단위; 저자 선택 시 `dc:creator`. 모든 파일의 manifest 등록, nav properties="nav", XHTML spine 작성. 사용자가 덮어쓰거나 다시 변환할 때 기존 책과 동일한 ID 유지 옵션은 2차.
- nav.xhtml은 XHTML namespace 및 `xmlns:epub="http://www.idpf.org/2007/ops"`; `lang="ko" xml:lang="ko"`. 본문 XHTML은 XHTML namespace, title, UTF-8, body, CSS 링크를 갖는다. 모든 href/ID 참조를 검증한다.
- XHTML/XML은 `XmlWriter`로 UTF-8 BOM 없이 생성한다. 원문·메타데이터·제목은 `WriteString`으로 기록한다. 입력 원문을 HTML/XML raw로 기록하지 않는다. XML 유효하지 않은 문자는 기본 실패 처리. DTD 외부 로딩 금지.
- 표지는 2차: JPEG/PNG 검증, MIME 일치, OPF `cover-image`, 표지 XHTML 선택. 내장 폰트는 초기 범위 밖. 사용자 CSS는 외부 네트워크 URL/@import를 금지 또는 명시 경고/차단하며 기본 프리셋은 오프라인 완결형이다.

## 11. 변환 엔진 인터페이스 및 파이프라인

예시 모델(구체적 필드는 구현하면서 필요 최소한으로 확장):

```csharp
public enum BlankLineMode { Preserve, Collapse, Remove }
public enum TextBlockKind { Paragraph, BlankLine, Heading }
public enum ChapterMode { Auto, Regex, Disabled }
public sealed record TextBlock(TextBlockKind Kind, string Text, long SourceLine, bool IsContinuation = false);
public sealed record ConversionOptions(
    string EncodingName = "auto",
    BlankLineMode BlankLines = BlankLineMode.Collapse,
    ChapterMode Chapters = ChapterMode.Auto,
    int TargetXhtmlBytes = 256 * 1024,
    int MaxXhtmlBytes = 512 * 1024);
```

```csharp
public Task<ConversionResult> ConvertAsync(
    ConversionJob job,
    IProgress<ConversionProgress>? progress,
    CancellationToken cancellationToken);
```

입력 검증 -> 인코딩 결정 -> 줄 읽기 -> 문단/빈 줄 정규화 -> 챕터 감지 -> XHTML 파트 생성 -> ZIP 작성 -> nav/OPF 작성 -> ZIP 닫기 -> 구조 검증 -> 최종 파일명으로 이동.

ZIP을 처음부터 임시 파일에 작성하고 XHTML 파트는 하나씩 엔트리로 출력한다. 현재 파트의 크기 제한 버퍼와 파트/목차 인덱스만 메모리에 유지한다. ZIP에는 여러 엔트리를 동시에 열지 않는다. `nav.xhtml`과 `content.opf`는 파트 목록이 확정된 후 생성한다. 비동기 UI에서 CPU/동기 ZIP 작업은 백그라운드 Task로 실행하고 UI 컨트롤에 직접 접근하지 않는다. 취소 확인은 파일 읽기/문단 처리/파트 작성/검증 경계에 둔다. UI 갱신은 초당 5~10회 이내로 제한한다.

## 12. 파일명, 배치 및 오류 정책

- 기본 제목: 원본 파일명(확장자 제외). 저자 자동 추측은 기본 끔. 필요시 파일명 패턴을 사용자 지정.
- 결과 기본 `<원본명>.epub`. 금지 문자, Windows 예약명, 후행 점/공백, 길이, Unicode 경로를 처리한다. 기본 결과는 지정 출력 폴더. 별도 선택으로 원본 폴더.
- 출력 폴더에서 고유 임시 이름 `.novel-<guid>.tmp`로 생성하고 완료/검증 후 같은 폴더에서 이동한다. 기존 파일에는 덮어쓰지 않는다. 경합 시 번호를 재할당한다. 사용자가 명시적으로 덮어쓰기 옵션을 선택한 경우에만 검증 후 안전한 파일 교체.
- 취소/실패 시 자신의 임시 파일 삭제. 강제 종료 후 남은 임시 파일은 다음 실행에서 해당 앱이 만든 것만 식별해 정리 여부를 표시한다. 실패한 소설은 다음 항목 변환을 방해하지 않는다.
- 배치 큐는 처리 순서 유지. 기본 병렬 1, 최대 4. 출력 이름 예약/충돌은 동기화한다. 실행 중 옵션을 변경해도 해당 작업에는 생성 당시 snapshot 적용. 인코딩 오류, 디스크 부족, 권한, 경로 길이, 잠긴 파일, 원본 변경, 정규식 timeout, 빈 파일 등을 명확한 메시지로 보고.
- 폴더 재귀는 reparse point/symlink 순환을 방지한다. 같은 입력 경로 중복 등록 방지. 병합 모드는 2차: 자연 정렬 및 수동 재정렬, 각 파일의 인코딩 개별 판단, 경계/챕터 규칙 명시. 임의 순서 병합 금지.

설정은 `%LOCALAPPDATA%\NovelEpub\settings.json`에 schemaVersion 포함 저장. 설정 파일 손상 시 백업 및 기본값 복구 안내. JSON은 임시 파일에서 교체하고 본문은 저장하지 않는다. Portable 모드(실행 파일 옆 설정)는 2차.

## 13. 검증 및 테스트

### 필수 자동 테스트

- 인코딩: UTF-8 BOM/무BOM, CP949 확장 한글, EUC-KR, UTF-16 LE/BE, UTF-32 BOM, 잘못된 바이트/경계에서 분리된 멀티바이트, 모호한 후보.
- 개행/빈 줄: CRLF/LF/CR 혼합, `A\nB`, `A\n\nB`, `A\n\n\nB`, `A\n`, `A\n\n`, 선두 빈 줄, 스페이스/탭 빈 줄, 모든 빈 줄, 3개 정책 모두. 분할 경계에서 중복/누락 없는지 확인.
- XML: `<`, `>`, `&`, 따옴표, 한자, 조합 문자, 이모지, U+00A0, 잘못된 XML 문자, 제목/저자 특수문자. 원문 텍스트 블록을 재추출하여 선택한 변환 정책과 비교한다.
- 챕터: 정상 회차, 프롤로그/외전, 중복 회차, 본문 오탐, 비활성, 사용자 정규식 timeout, 챕터 시작/분할 ID.
- 분할: 1 MiB/20 MiB/100 MiB 입력, UTF-8 바이트와 태그/이스케이프 오버헤드, 비정상 단일 행, 문단 분할/continuation, grapheme 경계, 빈 파트 방지.
- ZIP: 첫 로컬 헤더 순서, compression method=0, extra length=0, 정확한 mimetype 내용; ZIP 엔트리 중복 없음, container.xml 유효, OPF manifest/spine/nav 연결, CSS 링크, XML 파싱, 누락 리소스 없음.
- 배치: 파일명 충돌, 권한 오류, 취소, 실패 후 다음 파일, 임시 파일 정리, 원본 보존, 다중 실행, 설정 파일 손상.

### 규격 검사

내부 검증은 필수 구조와 참조 검증으로 제한하며 완전한 EPUBCheck 대체로 표현하지 않는다. 개발/CI에서는 공식 EPUBCheck를 별도로 실행한다. Java는 개발 검증 환경에만 필요할 수 있고, 최종 앱 런타임 의존성으로 포함하지 않는다.

### 호환성 수동 테스트

KOReader(Android 포함), Moon+ Reader, XTEINK 사용 펌웨어, Windows EPUB 리더에서 다음을 확인: 한글/한자 깨짐, 문단 간격, 빈 줄 수, 목차 이동, 긴 파트/다음 파트 로딩, 글꼴 및 크기 변경, 페이지 경계, 큰 파일 읽기. EPUB 생성 성공과 실물 기기에서의 호환성은 별개로 기록한다.

## 14. 성능 목표 (측정 전 가설)

Windows 11 x64 SSD, Release, .NET Desktop Runtime 설치된 환경에서 측정한다. 프로세스 cold start(첫 실행/웜 실행 별도), private working set과 peak working set, 입력/출력 크기, CPU, 경과 시간, GC 할당량을 기록한다.

- 단일 EXE framework-dependent 배포물: 5 MB 이하 목표(런타임 제외, 실제 빌드 결과 측정).
- 초기 GUI 표시: 웜 실행 1초 이내 목표.
- 20 MiB TXT: 5초 이내 목표(인코딩 사전 검증+변환+내부 검증 포함, 외부 EPUBCheck 제외).
- 단일 작업 peak working set: 128 MiB 이하 목표. UI 기반 메모리와 변환 추가 메모리 분리 측정.
- 100 MiB 입력에서도 파일 크기에 비례하는 전체 본문 메모리 적재 없음.
- 취소는 정상 파일에서 빠르게 반응(1초 목표, OS I/O 및 ZIP 처리 구간 예외).

이 값은 측정된 성능이 아니며, 하드웨어/원문/압축률/런타임에 따라 변경될 수 있다. 우선 정확성 및 데이터 보존을 만족한 후 최적화한다.

## 15. 개발 순서 / Codex 작업 지시

### 단계 1 — Core MVP

1. 솔루션과 Core/WinForms/Tests 프로젝트 생성. .NET 10 SDK 여부 확인 및 README에 빌드 방법 기록.
2. 엄격한 인코딩 감지, 스트리밍 파싱, 빈 줄 정책 구현 및 테스트.
3. 기본 CSS, XHTML 직렬화, 바이트 제한 분할, nav/OPF/ZIP 작성 구현.
4. 패키지 구조 검사, 원문 비교 테스트, 공식 EPUBCheck로 최소/대용량 샘플 검사.

### 단계 2 — WinForms MVP

5. 파일 목록, 파일/폴더 추가, 드래그 앤 드롭, 출력 위치 및 변환 큐 구현.
6. 인코딩 수동 변경, 본문/목차 미리보기, 메타데이터, 스타일 및 프리셋 구현.
7. 진행률/취소, 에러 로그, 충돌 처리, 설정 복구, 단일 EXE publish 구현.
8. Release 빌드 및 성능 측정; 실패 테스트 수정; 실제 장치 검증 안내 작성.

### 단계 3 — 필요에 따라 확장

9. 파일 병합, 파일명 기반 메타데이터 추출, 표지, NCX 호환 목차.
10. CLI(동일 Core), 기존 EPUB 스타일/공백 재정리. 기존 EPUB 수정은 ZIP 경로 안전성, 기존 콘텐츠 보존, ID/href 참조, 암호화 및 DRM 미지원 등 별도 설계와 테스트 후 구현한다.

Codex 지시: 이 명세를 기준으로 단계별 구현하며, 각 단계에서 `dotnet build`와 `dotnet test`를 실행한다. 테스트 실패 및 실제로 실행하지 못한 검증은 숨기지 말고 기록한다. 외부 런타임 의존성을 추가하려면 이유와 용량 영향을 먼저 명시한다. 샘플은 합성 소설 텍스트를 생성하여 사용한다. 성능 측정 결과와 기기별 실제 테스트 결과를 README에 별도로 기록한다. 명세에 없는 기능을 우선 추가하거나 모든 기능을 하나의 거대한 Form 클래스에 구현하지 않는다.

## 16. 참고 규격 및 자료

- W3C EPUB 3.3: https://www.w3.org/TR/epub-33/
- Microsoft .NET single-file deployment: https://learn.microsoft.com/en-us/dotnet/core/deploying/single-file/
- Microsoft CodePagesEncodingProvider: https://learn.microsoft.com/en-us/dotnet/api/system.text.codepagesencodingprovider
- Microsoft ZIP compression level behavior: https://learn.microsoft.com/en-us/dotnet/core/compatibility/core-libraries/9.0/compressionlevel-bits
- 공식 EPUBCheck: https://github.com/w3c/epubcheck

본 문서는 구현 및 검증이 완료된 소프트웨어가 아니라 초기 개발 명세다. 선택한 런타임/기본값/챕터 정규식/분할 크기/성능 수치는 사용자 목적에 따라 조정할 수 있다.
