# NovelEPUB

한국어 TXT 소설을 EPUB으로 일괄 변환하는 Windows 데스크톱 앱입니다. CLI도 같은 변환 엔진을 사용합니다. 기능은 [구현 명세](docs/NovelEPUB_SPEC.md) §15를, 메인 화면은 [EPUB CSS 확인 채팅의 시안](https://chatgpt.com/c/6b16be48-2654-83ee-9e41-d668847ea75a)을 따릅니다.

## 사용 방법

1. TXT 파일과 폴더를 추가하거나 창으로 끌어 놓습니다. 하위 폴더 탐색은 고급 설정에서 켤 수 있습니다.
2. 행을 선택해 원문, 변환 구조, 감지 목차를 확인합니다. 파일 설정에서 인코딩, 제목, 저자, 언어를 지정할 수 있고, 목차 탭에서는 원문 줄 번호를 직접 포함하거나 제외할 수 있습니다.
3. 변환 설정에서 연속 빈 줄, 들여쓰기, 줄 간격, 분할 크기, 스타일을 확인합니다. 고급 설정에서는 원본 폴더 사용, 파일명 충돌 방식, 동시 변환 수를 지정할 수 있습니다.
4. 저장 위치를 지정하고 **일괄 변환 시작**을 누릅니다. 처리 로그에서 결과를 확인하고 **EPUB 열기**로 Windows 기본 리더를 실행할 수 있습니다.

**설정 저장**은 `%LOCALAPPDATA%\NovelEpub\settings.json`에 공통 설정을 저장합니다. 손상된 설정은 백업한 뒤 기본값으로 시작합니다. 저장 위치에서 오래된 변환 임시 파일을 발견하면 정리 버튼을 표시하며, 정리는 확인 후 실행합니다.

### 추가 기능

- **TXT 병합**은 여러 파일을 선택했으면 선택분을, 그 외에는 전체 목록을 엽니다. 기본 순서는 자연 정렬이며 위·아래 버튼으로 바꿀 수 있습니다. 각 TXT의 인코딩을 개별 확인하고 파일마다 새 본문 파트를 시작합니다. 파일 제목을 목차에 추가하거나 원문의 감지된 챕터만 사용할 수 있습니다.
- **파일명 메타데이터 추출**은 선택한 행의 파일명에 정규식을 적용합니다. `title`, `author`, `series`, `volume` 그룹을 사용할 수 있습니다. 예를 들어 `\[(?<author>[^\]]+)\]\s*(?<title>.+)`는 `[작가] 소설.txt`에서 작가와 제목을 채웁니다.
- **표지**는 파일 설정 또는 병합 대화상자에서 PNG/JPEG를 고릅니다. 표지 이미지만 등록하거나 맨 앞에 표지 페이지를 추가할 수 있습니다. **NCX 목차**는 고급 설정에서 켭니다.
- **기존 EPUB 정리**는 정리할 EPUB을 직접 선택하고, 단순 빈 문단을 줄이거나 현재 변환 스타일을 추가해 새 사본을 만듭니다. 지원 범위와 보존 규칙을 확인할 수 있습니다. [기존 EPUB 정리 설계](docs/EPUB_EDITING.md)

### TXT 원문 정리

TXT를 선택하고 **변환 설정 → 원문 정리**에서 원하는 규칙을 켭니다. **정리 비교** 탭에서 파일 전체의 원문과 정리 결과를 같은 줄에 맞춰 확인합니다. 양쪽은 함께 스크롤되며, 바뀐 줄은 색상으로 표시합니다. **이전 변경**과 **다음 변경**으로 변경 구간을 이동합니다. 같은 설정이 EPUB 변환과 병합에 적용됩니다. **추가 기능 → 정리한 TXT 저장**은 UTF-8 정리본을 `원본 - 정리.txt`로 저장하며, 출력 폴더를 지정하지 않으면 원본 폴더에 사본을 만듭니다.

| 옵션 | 처리 방식 |
| --- | --- |
| 인용부호를 곡선 따옴표로 통일 | 직선·전각·동아시아 인용부호를 `“…”`와 `‘…’` 형태로 바꿉니다. 이미 이 형태인 따옴표와 영어 아포스트로피, 숫자 단위 표기를 보존합니다. |
| 잘린 문장 연결 | 문장 중간에서 끊긴 것으로 보이는 인접 줄을 연결합니다. 빈 줄, 회차 제목, 장면 구분선, 들여쓰기에서 연결을 멈춥니다. |
| 대화문 분리 | 문단 앞뒤의 대사와 이어 붙은 대화를 나눕니다. 문장 안의 인용이나 `라고 말했다`처럼 발화 설명이 붙은 대사는 묶어서 유지합니다. |
| 문단 앞 공백 정리 | 일반 본문 앞쪽의 스페이스, 탭, 전각 공백을 정리합니다. |
| 문단 사이 빈 줄을 한 줄로 | 일반 본문 문단 사이의 빈 줄을 하나로 통일합니다. 회차 경계와 파일 처음·끝에는 기존 빈 줄 설정을 적용합니다. |
| 긴 문단 분리 | 지정한 길이를 넘는 문단을 문장 경계에서 나눕니다. 기본 기준은 240자이며 분리 위치에 따라 결과 문단이 기준보다 길 수 있습니다. |

새 정리 규칙은 기본적으로 꺼져 있으며, 원본 파일은 변환과 저장 과정에서 보존됩니다. 규칙은 [WebNovelStudio의 정리 페이지](https://webnovelstudio.github.io/cleanup/)에서 확인한 기능을 바탕으로 NovelEPUB에 맞춰 구현했습니다.

## 개발 환경

- Windows 11 x64 및 .NET 10 SDK를 사용합니다. `global.json`은 설치된 안정판 .NET 10 SDK 중 가장 최신 기능 밴드를 선택합니다.
- Core는 `net10.0`, WinForms와 WinForms 테스트는 `net10.0-windows`를 대상으로 합니다. 테스트 프로젝트는 첫 복원 시 xUnit 테스트 패키지를 내려받습니다.
- 프레임워크 종속 배포본을 실행하는 PC에는 .NET Desktop Runtime 10 x64가 필요합니다.

## 빌드와 실행

프로젝트 루트에서 실행합니다.

```powershell
dotnet --version
dotnet build NovelEpub.sln
dotnet test NovelEpub.sln --no-build
dotnet run --project src/NovelEpub.WinForms/NovelEpub.WinForms.csproj
```

Windows x64용 프레임워크 종속 단일 파일 배포 명령입니다.

```powershell
dotnet publish src/NovelEpub.WinForms/NovelEpub.WinForms.csproj -c Release -p:PublishProfile=WinX64 -o dist/win-x64
```

배포 폴더의 `NovelEPUB.exe` 하나를 사용합니다.

## CLI

Windows용 명령줄 배포본은 `dist/cli-win-x64/NovelEPUB.Cli.exe`이며 .NET Runtime 10 x64가 필요합니다. 개발 환경에서는 해당 명령을 `dotnet run --project src/NovelEpub.Cli --` 다음에 실행할 수 있습니다.

```powershell
dotnet publish src/NovelEpub.Cli/NovelEpub.Cli.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -o dist/cli-win-x64
& '.\dist\cli-win-x64\NovelEPUB.Cli.exe' convert --ncx --cover '표지.jpg' -o '완성본' '소설.txt'
& '.\dist\cli-win-x64\NovelEPUB.Cli.exe' merge --name '합본' -o '완성본' '10화.txt' '2화.txt'
& '.\dist\cli-win-x64\NovelEPUB.Cli.exe' edit --blank collapse --style reader '기존.epub'
& '.\dist\cli-win-x64\NovelEPUB.Cli.exe' cleanup --cleanup quotes,join,dialogue,spacing -o '정리본' '소설.txt'
& '.\dist\cli-win-x64\NovelEPUB.Cli.exe' convert --cleanup all --paragraph-length 240 -o '완성본' '소설.txt'
```

병합은 기본적으로 `2화.txt`를 `10화.txt`보다 먼저 사용합니다. 인자 순서를 유지하려면 `--keep-order`를 지정합니다. `--help`에서 개별 파일 인코딩, 메타데이터 정규식 등의 옵션을 확인할 수 있습니다. 종료 코드는 성공 0, 처리 실패 1, 명령이나 옵션 오류 2, 취소 130입니다.

## Core 사용 예

`NovelEpub.Core`를 프로젝트 참조에 추가한 뒤 입력 TXT와 출력 폴더를 전달합니다.

```csharp
using NovelEpub.Core.Epub;
using NovelEpub.Core.Models;

var result = await new EpubConverter().ConvertAsync(
    new ConversionJob(@"D:\소설\작품.txt", @"D:\소설\변환"));

if (result.Status == ConversionStatus.Succeeded)
    Console.WriteLine(result.OutputPath);
else
    Console.Error.WriteLine(result.Error);
```

기본 변환은 인코딩을 자동 감지하고 연속 빈 줄을 한 줄로 줄입니다. `ConversionOptions`로 인코딩, 빈 줄, 챕터 감지, 스타일 및 분할 크기를 조절할 수 있습니다. `EncodingDetector.Detect`로 후보를 미리 조회할 수 있으며, `ConversionResult`에서 실제 감지 결과, 경고, 파트 수, 챕터 수를 확인할 수 있습니다. 본문 처리와 파일 형식은 [FORMAT.md](docs/FORMAT.md)에 정리했습니다.

## EPUBCheck 재현

[공식 EPUBCheck 5.3.0](https://github.com/w3c/epubcheck/releases/tag/v5.3.0)의 ZIP을 풀고 Java를 사용할 수 있는 개발 환경에서 실행합니다. 샘플 경로는 새 폴더를 지정합니다. Java와 EPUBCheck는 개발 검증용입니다.

```powershell
dotnet run --file tools/GenerateEpubCheckSamples.cs -c Release -- "$PWD/.dotnet-local/epubcheck-samples"
java -jar '경로/epubcheck.jar' '.dotnet-local/epubcheck-samples/minimal.epub' --failonwarnings
java -jar '경로/epubcheck.jar' '.dotnet-local/epubcheck-samples/large-20MiB.epub' --failonwarnings
```

## 검증 결과

### TXT 원문 정리

Release 빌드는 경고와 오류 없이 완료했고, 자동 테스트 96개(Core 87개, WinForms 9개)가 통과했습니다. 배포된 CLI로 같은 합성 TXT를 정리본과 EPUB에 저장해 본문이 일치하고 원본의 SHA-256이 유지됨을 확인했습니다. 정리 옵션 여섯 개를 모두 켠 소형 샘플과 20 MiB 샘플은 공식 EPUBCheck 5.3.0에서 오류와 경고가 0개였습니다.

### 3단계 추가 기능

Windows x64와 .NET SDK 10.0.403에서 Release 빌드가 경고 0개와 오류 0개로 완료됐습니다. Core 79개와 WinForms 9개를 포함해 자동 테스트 88개가 통과했습니다. Windows x64 단일 EXE의 크기는 데스크톱 434,781바이트, CLI 352,373바이트입니다.

배포된 CLI로 JPEG 표지·NCX 변환, PNG 표지와 UTF-8·CP949가 혼합된 TXT 병합, 기존 EPUB의 빈 줄·스타일 정리를 실행했습니다. 세 EPUB 모두 공식 EPUBCheck 5.3.0에서 EPUB 3.3 검사 오류와 경고가 0개였고, 정리 작업 전후 원본 EPUB의 SHA-256도 일치했습니다.

### 2단계 성능 측정

2026-12-08, Windows x64와 .NET SDK 10.0.403에서 측정했습니다. 측정 당시 단일 GUI EXE의 크기는 359,517바이트였습니다.

공식 EPUBCheck 5.3.0에서 최소 샘플과 20 MiB 샘플은 EPUB 3.3 검사 오류와 경고가 0개였습니다. 메인 창과 파일 선택 대화상자는 시안 반영 전 빌드에서 직접 확인했습니다. 최종 시안의 창 구성은 자동 테스트에서 확인했으며 전체 화면 조작을 다시 검증하거나 시작 시간을 측정하지는 못했습니다.

다음 값은 샘플마다 별도의 Release Core 프로세스에서 한 번 측정했습니다. 변환 시간은 인코딩 감지와 내부 검증을 포함하고, 작업 집합은 프로세스 전체의 최대값입니다.

| 입력 | EPUB | 파트 | 변환 시간 | CPU 시간 | 최대 작업 집합 | GC 할당 |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 96 B | 2,022 B | 1 | 0.057초 | 0.047초 | 33.8 MiB | 0.6 MiB |
| 20,971,660 B | 283,654 B | 92 | 0.432초 | 0.438초 | 53.5 MiB | 24.6 MiB |
| 104,858,300 B | 1,412,303 B | 460 | 1.627초 | 1.859초 | 60.3 MiB | 120.5 MiB |

100 MiB 입력은 20 MiB 합성 본문을 다섯 번 이어서 만들었습니다. 측정을 재현하려면 다음처럼 입력 경로와 출력 폴더를 전달합니다.

```powershell
dotnet run --file tools/GenerateEpubCheckSamples.cs -c Release -- --measure '경로/large-20MiB.txt' '경로/측정결과'
```

## 실물 리더 확인 방법

합성 샘플과 평소 사용하는 한글 TXT를 EPUB으로 변환한 뒤 KOReader(Android 포함), Moon+ Reader, XTEINK의 실제 펌웨어, Windows EPUB 리더에서 열어 봅니다.

- 한글·한자·조합 문자 표시와 한 줄짜리 빈 문단이 의도대로 보이는지 확인합니다.
- 목차 항목을 눌러 정확한 회차로 이동하고, 큰 파일에서 다음 XHTML 파트와 페이지 경계를 넘겨 봅니다.
- 리더의 글꼴, 글자 크기, 줄 간격, 색상 설정을 바꿔 표시를 확인합니다.

기기 또는 앱 이름, 버전, 적용한 프리셋, 결과와 재현 위치를 기록합니다. 이 작업에서 KOReader, Moon+ Reader, XTEINK 등 실물 리더의 화면은 검증하지 못했습니다.
