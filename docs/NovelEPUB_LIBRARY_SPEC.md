# NovelEPUB — Library 확장 명세 (Codex 구현용)

- 작성일: 2026-12-08
- 대상: 기존 `NovelEPUB_SPEC.md`에 따라 구현된 C#/.NET 10 WinForms TXT→EPUB 변환기
- 상태: 설계안. 실제 저장소/현행 소스코드 및 실행 결과는 제공되지 않았으므로 Codex가 구현 전에 확인하고 현재 코드 구조를 우선한다.
- 목표: 도서를 영구 관리하고, 동일 원본의 변환 완료 여부와 재변환 필요 여부를 정확하게 구분한다. Calibre의 도서 관리 기능만 축소 구현하며 기존 변환 엔진과 출력 품질을 보존한다.

## 1. 범위 및 원칙

- 기존 Core의 인코딩/문단/빈 줄/챕터/분할/EPUB 생성과 검증 로직을 재사용한다. 불필요한 재작성 금지.
- 라이브러리가 메인 화면이다. 현재 변환 옵션 및 원문 미리보기는 별도 탭이나 대화상자로 재사용한다.
- 도서 등록과 변환은 별개. 등록만으로 변환하지 않는다. 재실행 후에도 목록, 상태, 메타데이터, 이력이 유지된다.
- 하나의 도서에 원본 TXT와 변환된 EPUB, 필요하면 이전 버전 EPUB을 연결한다. 동일 제목만으로 병합하지 않는다.
- 기본은 원본 참조 + 결과 EPUB 관리. 원본 삭제/수정/이동 금지. 사용자 명시 선택으로 원본도 라이브러리에 복사할 수 있다.
- SQLite DB에는 파일 경로, 해시, 메타데이터, 변환 기록만 보관. 본문이나 EPUB BLOB 저장 금지.
- 기존 독립 파일 변환 방식(사용자가 지정한 출력 폴더)도 유지한다. 라이브러리 모드와 독립 모드는 결과 저장 책임을 명확히 분리한다.
- 네트워크 연결, 인터넷 메타데이터 수집, 내장 EPUB 렌더러, 본문 편집, ORM, 웹 프레임워크, 서버 동기화는 초기 범위 제외.

## 2. GUI 및 사용 흐름

### 메인 화면

상단 도구 모음: 도서 추가 / 폴더 추가 / 변환 / 도서 정보 수정 / EPUB 열기 / 내보내기 / 설정.
검색: 제목, 저자, 시리즈, 태그, 파일명. WinForms DataGridView, SplitContainer, TreeView/ListView 등 기본 컨트롤 사용.
좌측 필터: 전체, 미변환, 완료, 재변환 필요(원본/설정 변경), 실패, EPUB 누락, 원본 누락, 확인 필요(기존 파일), EPUB 전용, 태그, 저자, 시리즈.
중앙 표: 제목, 저자, 시리즈/권수, 보유 형식(TXT/EPUB), 상태, 최근 변환일, 등록일, 크기. 상태/정렬 컬럼 지원.
하단 또는 우측 상세: 원본/결과 경로, 파일 크기, 등록 및 최근 변환 시각, 변환 프리셋, 인코딩, 경고, 변환 기록, 파일 열기/폴더 열기. 원문 미리보기는 기존 기능 이용.
하단 작업 영역: 파일별/전체 진행률, 취소, 성공/건너뜀/실패 개수, 오류 메시지.

### 도서 등록 및 변환

1. TXT/EPUB 파일 또는 폴더 드래그 앤 드롭. 폴더 재귀 옵션 및 reparse point 제외. 읽기 권한/잠김 오류는 파일별 표시. 스캔 및 해시는 UI 스레드 밖에서 수행한다.
2. 확장자, 크기, 수정일, 원본 SHA-256 등 조사. 정확한 바이트 중복은 기존 레코드와 연결하며 별도 행 생성하지 않는다. 메타데이터 후보만 제시하고 기존 사용자 편집값을 덮어쓰지 않는다.
3. 같은 파일명/제목에 다른 해시: 별도 도서, 동일 도서의 원본 교체, 건너뜀 중 사용자가 결정. 일괄 작업 시 안전한 기본값은 별도 등록이다.
4. 변환 전 실제 적용 옵션과 원본을 확인한다. 선택한 미변환/재변환 도서만 큐에 넣는다. 동일 변환 키에 검증된 결과가 존재하면 기본 건너뜀. 명시적인 강제 재변환 가능.
5. 등록된 도서 행에 실시간 작업 상태를 반영한다. 작업 완료 후 DB에 결과 기록, 목록 갱신. 원본은 건드리지 않는다.
6. 도서 선택/검색 결과 전체/미변환 전체 변환 지원. 기존 EPUB만 있는 도서는 TXT→EPUB 큐에서 제외.
7. 등록/출력 폴더 스캔 결과 요약: 신규, 이미 등록, 원본 변경 후보, 연결 후보, 오류. 같은 폴더를 다시 추가해도 중복 및 재변환이 발생하지 않도록 한다.

## 3. 저장 구조 및 설정

기본 DB: `%LOCALAPPDATA%\NovelEpub\library.db`. 기존 `settings.json` 유지, schemaVersion 및 libraryRoot, sourceStorageMode 등만 추가.
기본 관리 폴더: `%USERPROFILE%\Documents\NovelEPUB Library` 또는 첫 실행 시 사용자가 지정한 폴더. DB와 파일 위치는 별도 설정. 라이브러리 루트 내 경로는 상대 경로로 저장해 이동 가능하게 한다.

```text
NovelEPUB Library/
  Books/
    8c/8c..book-guid../
      Sources/                      # 원본 복사 모드에서만
        source-<revision-id>.txt
      Editions/
        <edition-id>.epub
  .staging/                        # 자체 작업 식별 및 복구용
```

내부 파일명은 GUID 등 안정적인 ID 사용. 제목/저자 변경 시 경로 이동 불필요. 사용자가 읽을 파일을 내보낼 때 `저자/제목.epub`, `시리즈/권수 - 제목.epub`, 또는 기존 이름을 선택한다. Windows 금지 문자, 예약명, 길이, 경로 이탈, 파일명 충돌을 검사한다. 임의 덮어쓰기 금지.

원본 보관 정책:
- 기본 Reference: 외부 TXT 절대경로를 기록하고 복사하지 않는다. 원본 이동/수정/삭제를 검사할 수 있다. 누락된 원본은 경로 재연결 기능으로 복구.
- 선택 ManagedCopy: TXT를 라이브러리로 안전하게 복사하고 해시를 검증한 뒤 등록. 외부 원본은 유지한다. 이후 외부 파일 수정은 관리 복사본을 자동 교체하지 않는다. 다시 가져오기/원본 새 버전 추가를 명시적으로 실행한다.
- 기존 EPUB은 기본 관리 폴더로 복사, 원본 유지. 선택 참조 방식은 후속 기능으로 가능. 생성 EPUB은 관리 폴더 안에서 버전별로 저장.
- 이전 EPUB 보관은 기본 최근 정상 결과 유지. 재변환 성공 전 기존 결과 삭제 금지. 이전 버전 정리 기능은 명시적인 확인 후에만 실행하며 DB의 이력은 남긴다.
- 라이브러리 DB는 로컬 디스크 사용. 결과 EPUB 내보내기 대상은 Samba/외장 저장소 허용. SQLite DB를 SMB/NFS에서 여러 PC가 동시에 열거나 파일 동기화 프로그램으로 실시간 동기화하지 않는다.

## 4. 기술 및 프로젝트 분리

기존 Core와 WinForms 유지. 저장 계층만 `NovelEpub.Library`(net10.0) 프로젝트 또는 기존 구조에 맞는 독립 네임스페이스로 추가.

```text
src/NovelEpub.Core/                 # 기존 변환기
src/NovelEpub.Library/
  Models/
  Data/LibraryDatabase.cs
  Data/SchemaMigrator.cs
  Data/BookRepository.cs
  Data/ConversionRepository.cs
  Services/BookImportService.cs
  Services/FileFingerprintService.cs
  Services/ConversionFingerprintService.cs
  Services/LibraryConversionService.cs
  Services/BookStatusService.cs
  Services/EpubMetadataReader.cs
  Services/LibraryReconcileService.cs
  Services/ExportService.cs
  Services/BackupService.cs
src/NovelEpub.WinForms/
  MainForm.cs                      # 도서 목록
  LibrarySettingsForm.cs
  BookDetailsForm.cs
  ConversionSettingsForm.cs         # 기존 화면 재사용
  ImportReviewForm.cs
  ConversionHistoryForm.cs
  ConversionQueue.cs               # 기존 큐에 연결
  ...
tests/NovelEpub.Library.Tests/
```

`Microsoft.Data.Sqlite` 안정 버전 하나를 직접 의존성으로 추가하고 ADO.NET으로 접근한다. EF Core/Dapper 등 불필요한 패키지 금지. 이 선택은 이전 명세의 런타임 NuGet 0개 목표에 대한 예외이며 변환 Core에는 SQLite 참조를 추가하지 않는다. 기본 패키지의 네이티브 SQLite 포함 및 전이 의존성 고려. .NET 10 WinForms 단일 EXE 배포는 기존 방식 유지하되 네이티브 라이브러리 포함/추출 여부를 확인한다.

```powershell
dotnet publish src/NovelEpub.WinForms/NovelEpub.WinForms.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

실제 csproj 이름 및 플랫폼은 현행 프로젝트에 맞춘다. .NET Desktop Runtime 설치 필요. 단일 EXE의 크기 증가 및 실행 시 임시 추출은 명시하고 실제 빌드로 검증한다. 새 기능으로 인해 기존 5 MB 목표가 달라질 수 있으므로 측정값을 기록한다. Windows 전용 시스템 SQLite 사용은 추후 배포 크기가 중요한 경우 기능/호환성을 확인한 후 별도 검토한다.

## 5. DB 논리 모델

실제 DDL은 현행 모델과 맞춰 작성한다. GUID TEXT(또는 일관된 BLOB), UTC timestamp, SHA-256 32바이트 BLOB(또는 소문자 64자 hex) 중 일관된 표현을 선택한다. 외래키와 인덱스 필수, nullable 의미 명확화. 경로 및 제목은 해시/ID와 별개이다.

| 테이블 | 주요 필드 및 용도 |
|---|---|
| books | id, title, author, series, series_index(nullable), language, description, created_utc, updated_utc, current_source_id(nullable), preferred_edition_id(nullable) |
| sources | id, book_id, source_sha256, byte_length, detected_encoding, created_utc, predecessor_id(nullable). 원본 바이트의 불변 버전. |
| source_locations | id, source_id, storage_kind(reference/managed), path, path_key, byte_length, last_write_utc, last_verified_utc, availability. 동일 원본의 복수 경로 허용. |
| editions | id, book_id, source_id(nullable), provenance(generated/imported/manual_link), conversion_key(nullable), settings_hash(nullable), options_json(nullable), engine_compat_version(nullable), output_sha256, path, byte_length, last_write_utc, created_utc, availability, validation_status. 성공한 정상 결과만 등록; 기존 외부 EPUB은 provenance 구분. |
| conversion_jobs | id, book_id, source_id, conversion_key, requested_options_json, state, started_utc, finished_utc, edition_id(nullable), error_code, error_message, staging_path(nullable), final_path(nullable), expected_output_sha256(nullable). 실패/취소 포함 기록. |
| tags | id, name, normalized_name |
| book_tags | book_id, tag_id, composite primary key |
| schema_info | schema_version 또는 PRAGMA user_version 사용(한 방식 선택) |

필수 인덱스: sources(source_sha256), source_locations(path_key), editions(book_id, conversion_key), editions(output_sha256), conversion_jobs(book_id, started_utc), books(title), books(author), books(series), book_tags(tag_id, book_id), tags(normalized_name unique). 생성 결과/작업 예약의 동시 중복 방지는 DB 트랜잭션과 활성 작업 키 unique partial index 또는 동등한 제약을 이용한다. 과거 버전과 강제 재변환은 동일 conversion_key를 가질 수 있으므로 editions의 해당 키를 무조건 unique로 만들지 않는다.

- 연결마다 foreign_keys=ON, 합리적 busy_timeout. 로컬 DB WAL 권장. 짧은 쓰기 트랜잭션, 단일 쓰기 큐 또는 명시적인 직렬화. SQLite 연결/명령 객체를 스레드 간 공유 금지.
- DB 스키마 변경은 마이그레이션, 시작 전 백업, 실패 시 원복/오류 안내. 기존 DB를 삭제해 재생성하지 않는다.
- SQL 파라미터 바인딩. 사용자 검색어에서 LIKE wildcard escape. 한글 검색은 제목/저자/태그 부분 문자열을 기본으로 하며 FTS, 형태소 분석은 초기 제외. 대형 라이브러리는 검색 디바운스, DB 페이지 조회 또는 DataGridView VirtualMode 이용. 컬럼 정렬 SQL은 허용 목록으로 구성.
- `books`의 current_source_id/preferred_edition_id가 같은 도서 소속인지 서비스/제약으로 확인한다. 삭제/이동의 cascade 정책을 명확히 하며 실제 파일 삭제는 SQL cascade로 수행하지 않는다.

## 6. 해시와 변환 키

### 원본 및 출력 해시

원본 TXT의 원본 바이트에 대해 SHA-256을 스트리밍 계산 (`SHA256.HashDataAsync` 또는 동등 구현). 인코딩 변환, 개행 정규화, 파일명, 제목은 원본 해시에 포함하지 않는다. 동일 SHA-256이면 바이트 동일한 원본으로 취급한다. CP949↔UTF-8 또는 CRLF↔LF 변환은 다른 원본으로 판단한다. 자동 의미 중복 판정은 하지 않는다.

원본 경로가 바뀌면 해시로 위치를 연결한다. 동일 경로에 다른 해시가 나타나면 과거 source 레코드를 수정하지 않고 신규 원본 revision 후보를 만든다. 명시적인 교체 확인 이후 current_source_id를 전환하고 예전 결과와 이력을 유지한다. 스캔은 수정 후보만 표시하고 같은 도서로 자동 확정하지 않는다. 누락/접근 불가 시 상태를 표시하고 사용자가 재연결할 수 있다.

파일 크기+수정시각은 캐시/빠른 변경 확인용이다. 새 파일 등록, 변환 시작, 경로 재연결, 강제 검사, 변경 의심 시 실제 SHA-256을 확인한다. 크기/시각만으로 동일 파일을 확정하지 않는다. 시작 시 전체 파일 해시를 읽지 않는다. 필요하면 사용자가 전체 무결성 검사 실행. EPUB 변조 의심 시 기록된 해시와 비교. 접근 오류를 삭제로 오인하지 않는다.

### Calibre 독서 기록 변경 처리 (v1.6.1)

- 등록 당시의 `editions.output_sha256`은 그대로 두고 판본과 독서 위치의 식별에 사용한다. 스키마 v6의 `epub_integrity`에는 판본별로 최근 검증한 파일 전체 SHA-256, 책갈피 파일의 SHA-256과 그 밖의 구성 내용에 대한 SHA-256을 저장한다.
- 파일 전체 해시가 달라지면 정확히 `META-INF/calibre_bookmarks.txt` 경로에서 Calibre의 Base64 JSON 배열을 확인한다. 책갈피와 마지막 읽은 위치만 비교 대상에서 제외한다. 다른 주석과 모든 다른 항목의 경로·압축 해제 크기·CRC·내용을 비교한다. 중복 경로, 형식 오류, 검사 한도 초과 시 새 해시를 승인하지 않는다.
- 기존 DB의 정상 파일은 최초 검증 시 비교 기준을 저장한다. 이전에 손상으로 표시된 책은 시작 시 재검사한다. 기존 기준이 없는 경우 Calibre가 덧붙인 마지막 ZIP 항목과 기존 항목에 바꾼 플래그를 제외한 이전 ZIP의 바이트를 스트리밍으로 재구성할 수 있고, 등록 당시 SHA-256까지 일치할 때만 예외를 적용한다. 이 과정에서 EPUB을 수정하지 않는다.
- 파일 내보내기, 백업·복구와 삭제 작업 기록에는 실제로 검증된 전체 파일의 해시를 쓴다. 책갈피 위치는 NovelEPUB의 독서 위치와 동기화하지 않는다.

### SettingsHash 및 ConversionKey

출력에 영향을 주는 실제 옵션의 불변 스냅샷을 명시적인 canonical JSON으로 직렬화한다(필드 순서 고정, 기본값 명시, UTF-8, 문화권 독립, 버전 포함). 포함: 인코딩 정책, 빈 줄/문단/챕터 규칙, 분할/목차 설정, 실제 CSS 내용, EPUB 내 메타데이터, 표지 파일 내용 해시 등. 제외: UI 언어, 창 크기, 출력 경로, 프리셋 이름 자체, 마지막 실행일, 로그 수준, 태그 등 EPUB에 포함되지 않는 정보. 자동 인코딩의 실제 선택은 기록에 추가하며 동일 원본+동일 옵션+동일 호환 버전에서 결과가 결정되는 구조로 유지한다. 프리셋 이름이 같아도 내용이 바뀌면 다른 해시. 프리셋 이름만 바뀌면 동일 해시.

`SettingsHash = SHA256(canonical_options_utf8)`
`ConversionKey = SHA256(canonical_json({sourceSha256, settingsHash, engineCompatibilityVersion}))`

호환 버전은 파서/직렬화 등 출력에 의미 있는 동작 변경 시에만 증가한다. 앱 빌드 번호가 바뀌었다는 이유만으로 전체 재변환 요구하지 않는다. 타임스탬프/UUID 등 생성 시각 의존 데이터가 결과 바이트를 다르게 할 수 있으므로 ConversionKey는 출력물의 바이트 해시와 구분한다.

도서별 변환 설정은 기본 프리셋 상속 또는 명시적 override. 현재 원하는 설정과 저장된 마지막 변환 스냅샷 비교. 설정 변경 시 기존 EPUB은 계속 읽을 수 있다. 메타데이터 편집 시 DB만 수정하고 EPUB 내 메타데이터도 업데이트하려면 재변환/명시적 갱신 작업 사용. 초기에는 재변환만 지원. EPUB에 쓰이지 않는 태그 변경은 재변환하지 않는다.

## 7. 상태 판정 및 UI 표시

영구 상태를 단일 `is_converted` 불리언으로 저장하지 않는다. 도서의 현재 원본/원하는 옵션/edition 상태로 계산한 상태와 작업의 queued/running/failed/cancelled 상태를 구분한다. UI는 주 상태+보조 상태를 표시할 수 있다.

| 상태 | 조건 |
|---|---|
| 미변환 | 현재 TXT 존재, 검증된 생성 결과 없음, 기존 연결 후보 없음 |
| 변환 완료 | 현재 원본+설정+엔진 호환 키 일치하는 정상 결과 존재, 파일 확인 가능 |
| 원본 변경 | 최신 원본 revision과 결과의 source hash 불일치 또는 외부 변경 감지(미확정 후보 표시) |
| 설정 변경 | 원본 일치, 원하는 변환 키 불일치 |
| EPUB 누락/손상 | 이전 결과 기록 있지만 해당 파일 없음/구조 또는 해시 검증 실패 |
| 원본 누락/접근 불가 | 현재 원본 위치가 없거나 접근 실패. EPUB이 있으면 읽기 가능 표시 |
| 기존 EPUB | 가져온 EPUB만 있거나 출처/설정 미확인. 변환 완료와 구분 |
| 연결 확인 필요 | 기존 TXT와 EPUB 제목/파일명 일치 후보, 원본 증명 없음 |
| 변환 중/대기 | 활성 작업 상태. 기존 판정은 보조 표시 |
| 변환 실패/취소 | 최근 작업 결과. 기존 정상 EPUB이 있으면 유지하며 읽기 가능 표시 |

우선순위: 작업 중 표시 > 접근/누락/손상 경고 > 정상 일치 여부 및 stale 사유 > 미변환/기존 EPUB. 복합 상태는 보조 컬럼/상세창으로 표현한다. 기존 유효 결과가 있는 책의 재변환 실패는 `완료` 또는 `재변환 필요`와 `최근 작업 실패`를 함께 표시한다. 현재 키가 같은 정상 결과가 있으면 기본 건너뛰며, 강제 재변환 기능은 예외.

## 8. 기존 EPUB 및 과거 변환 결과 가져오기

- 이전 버전 앱의 실제 결과 기록/로그/설정 구조를 검사한다. 해시와 옵션 및 결과가 신뢰할 수준으로 저장되어 있는 경우에만 검증 후 생성 결과 이관. 과거 설정 파일의 현재 값만으로 과거 변환 설정을 추정해 확정하지 않는다.
- 기존 출력 디렉토리를 선택해 EPUB을 스캔할 수 있게 한다. TXT 이름과 EPUB stem, OPF dc:title, dc:creator 등으로 연결 후보 생성. 1:1이라도 자동으로 동일 원본임을 단정하지 않는다. 동일 제목 후보 여러 개면 사용자 선택. EPUB 파일 자체 중복은 output hash로 감지한다.
- `META-INF/container.xml`과 OPF에서 제목, 저자, 언어, 식별자 등을 읽는다. EPUB2/3 지원. ZIP 전체 압축 해제 금지. 경로 탈출/중복 엔트리/비정상 압축 크기/DTD·외부 엔티티/과대 XML 검사, 크기 제한. 비정상 파일은 오류 표시. DRM 제거/복호화는 범위 밖.
- 사용자가 기존 EPUB을 특정 TXT에 수동 연결한 경우 `provenance=manual_link`, conversion_key 및 실제 과거 옵션은 모르면 NULL, `기존 EPUB 연결`으로 표시. 명시적 '기존 EPUB 사용' 선택으로 일반 미변환 일괄 작업에서 제외할 수 있도록 별도 사용자 정책 저장(예: accepted_existing). 확인된 정확한 변환 이력으로 가장하지 않는다. 새 설정으로 변환할 경우 명시적으로 선택.
- EPUB 전용 도서는 읽기/검색/분류/내보내기 가능. TXT 추가 후 변환 가능. 초기에는 EPUB에서 TXT 역변환하지 않는다.

## 9. 변환 성공 기록과 장애 복구

기존 `EpubConverter.ConvertAsync` 및 `ConversionQueue`를 재사용. LibraryConversionService는 원본/옵션 확인, 큐 등록, 결과 파일 이동, DB 기록을 담당. 메타데이터/옵션을 enqueue 시점에 불변 복사한다.

1. 대상 원본 해시 확인. 변환에 사용되는 실제 바이트가 해시와 일치하도록 읽기 전용 안정적 파일 핸들을 사용하거나 작업용 snapshot을 스트리밍 복사해 해시 검증한다. 기존 엔진이 여러 번 파일을 여는 경우 그 파일이 변환 사이에 변경되지 않도록 보장할 수 있는 방식을 선택한다. 변경 감지 시 결과 채택 금지. 스냅샷은 메모리가 아닌 디스크이며 작업 종료 시 정리.
2. DB에서 queued/running 작업 예약. 검증된 동일 키 결과 있으면 건너뜀. 작업마다 고유 ID, 예정 최종 상대경로 및 staging 경로 기록.
3. 동일 볼륨 내 staging 경로에 기존 엔진으로 변환. 엔진이 출력 충돌 이름을 변경하면 실제 결과 경로를 수신한다. 변환 성공 후 구조 검증 및 output hash 계산. 아직 기존 결과를 덮어쓰거나 성공으로 표시하지 않는다.
4. DB에 commit_pending 및 expected_output_sha256, 실제 staging/최종 경로 기록 후 커밋. 최종 파일 이동(기존 파일 덮어쓰지 않음). 같은 볼륨 내 rename 사용.
5. DB 트랜잭션에서 edition 생성, 필요한 preferred_edition 갱신, 작업 성공 처리. 커밋 후 UI 갱신. 변환 도중 desired 설정/원본이 바뀌었으면 기록 자체는 남기되 현재 상태는 재계산한다.
6. 실패/취소: 해당 작업의 임시 파일만 정리. 오류 기록. 이전 정상 결과는 유지. commit_pending 단계의 취소/장애는 복구 대상으로 두고 함부로 파일을 삭제하지 않는다.
7. 재실행 복구: running은 interrupted 처리; commit_pending의 최종 파일이 있고 해시 일치하면 등록 마무리, staging만 있고 일치하면 이동 후 등록, 둘 다 없거나 불일치하면 실패/복구 필요 표시. 예상 경로 외의 파일을 건드리지 않는다. 파일시스템과 SQLite 트랜잭션은 하나의 원자적 트랜잭션이 아니므로 이 단계가 필요하다.

여러 앱 인스턴스는 같은 라이브러리를 동시에 쓰지 않도록 단일 인스턴스 잠금(라이브러리별 named mutex 또는 동등 방식)을 사용한다. 서로 다른 라이브러리는 별도 동작 가능. 잠금은 안전한 읽기 전용 모드를 선택할 수 있다.

## 10. 파일 관리와 백업

- EPUB 열기는 OS 기본 연결 앱 사용. 뷰어 내장하지 않는다. 기본 연결 없음은 오류 안내. 원본/결과 폴더 열기 지원.
- 선택 도서 내보내기, 미내보낸 최신 버전 추적은 후속 옵션. 기존 Calibre/OPDS용 디렉토리 또는 Samba 공유 경로에 EPUB 복사 지원. 복사 후 필요 시 해시 검사. 원본/관리 라이브러리 파일 이동 또는 삭제 금지. 파일 충돌 시 건너뜀/번호 추가/명시 덮어쓰기 선택.
- 라이브러리에서 제거(목록만)와 관리 EPUB 삭제를 분리. 참조 중인 외부 TXT/EPUB는 삭제하지 않는다. 관리 파일 삭제는 경로 containment 검증, 사용자 확인, 다른 도서 참조 확인 후 수행. DB 작업과 실패 복구 고려. 목록 삭제 시 변환 이력을 계속 유지할지 명시하고 기본은 soft-delete(보관함/숨김). 완전 삭제는 별도 기능.
- DB 백업은 앱의 SQLite Backup API 또는 안전하게 닫은 뒤 복사. WAL DB 파일만 복사하지 않는다. 전체 백업은 변환/파일 작업을 정지한 안정된 상태에서 DB 스냅샷+관리 파일+설정+매니페스트(해시)를 하나의 백업 폴더로 저장. 외부 참조 원본은 기본 백업에 포함되지 않음을 명시; 전체 백업 시 포함 옵션. 복구는 기존 파일을 덮기 전에 검증 및 별도 경로에서 복구. 라이브러리 루트 변경 시 상대경로 확인. DB 손상 시 빈 DB로 조용히 시작하지 않는다.

## 11. 성능 및 검증

- 전체 목록 로드에 본문 I/O 금지. 시작 시 DB 조회 후 필요한 경로/크기/시각만 백그라운드 검사; 네트워크 경로 타임아웃/실패를 처리. 모든 해시 재계산은 명시 검사 또는 신규/변경 항목에 한정.
- 대량 등록은 스트리밍 해시 및 제한된 병렬도(기본 1~2); 쓰기 배치 트랜잭션. UI 갱신 제한. SQL 페이지 조회/필터링, 검색 debounce 200~300ms 목표. 표지 썸네일은 후속 기능, 전 도서 메모리 적재 금지.
- 가상 도서 메타데이터 10,000개 이상으로 검색/필터/정렬, 시작 시간, 메모리 측정. 실제 20/100 MiB TXT의 기존 스트리밍 회귀 테스트. 해시/스냅샷 I/O 추가 비용을 기존 변환기와 비교. 성능 수치는 목표이지 측정 결과 아님.

필수 자동 테스트:
1. 동일 파일 재등록, 파일명 변경, 이동, 복사본, 같은 제목 다른 바이트, 다른 인코딩/개행.
2. 크기/수정시각이 동일한 다른 내용(강제 검증), 원본 누락 및 해시 기반 재연결, 변환 도중 원본 변경, 관리 복사본과 외부 원본 분리.
3. 동일 프리셋 내용, 이름만 변경, CSS 변경, 사용자 설정 변경, 메타데이터 변경/태그만 변경, 호환 버전 변경, 강제 재변환.
4. EPUB 누락/손상/접근 불가, 이전 결과 보존, 재변환 실패/취소, 동일 키 중복 큐 등록, 파일/DB 충돌 및 디스크 부족.
5. 앱 재시작, 강제 종료(staging 생성 후, commit_pending 기록 후, 파일 이동 후 DB 커밋 전), 복구의 멱등성, DB 마이그레이션/백업/복구.
6. 기존 EPUB 가져오기, EPUB2/3 메타데이터, 잘못된 XML/ZIP 및 경로 공격, 동일 이름 여러 후보, 수동 연결의 미검증 상태 유지.
7. 원본 참조 삭제 금지, 관리 파일 삭제 확인, 파일 내보내기 이름 충돌 및 Samba 실패, 한글 경로, 장문 파일명.
8. 기존 Core 테스트 모두 통과, 새 생성 EPUB의 내부 검증 및 EPUBCheck 개발 테스트.

## 12. 구현 순서 (Codex)

0. 현재 저장소를 조사한다. 실제 구현된 기능, 파일 구조, 런타임/패키지, 기존 큐/설정/출력 흐름, 과거 이력 저장 여부를 확인하고 수정 계획을 정리한다. 현재 코드 기준으로 클래스명 등을 조정하되 기존 기능은 삭제하지 않는다.
1. SQLite 스키마/마이그레이션, 저장소, 파일 해시, 등록/중복 감지, 상태 판정 구현 및 테스트.
2. 기존 변환 큐를 LibraryConversionService에 연동. settings fingerprint, 원본 스냅샷, 출력 파일/DB 복구, 재변환 및 건너뜀 테스트.
3. 메인 라이브러리 GUI, 등록/검색/필터/도서 정보/기록, 기존 변환 설정 및 미리보기 연결. 기존 독립 변환 모드 유지.
4. 기존 EPUB/출력 폴더 가져오기, 후보 수동 연결, EPUB 전용 도서, 파일 열기/내보내기, 백업/재연결. 실제 이전 앱 데이터 형식에 맞춘 마이그레이션.
5. Release 빌드/테스트 및 단일 EXE publish, 이전 버전 설정 파일과 기존 변환 결과로 회귀 검증. 실행하지 못한 테스트 명시. README에 데이터 경로, 백업, 원본 보관 정책, 상태 표시, 배포 크기와 성능 측정 기록.

후속 기능: 표지/썸네일, 스마트 컬렉션, 감시 폴더(자동 등록만 기본, 자동 변환은 별도 선택), 다중 라이브러리 GUI, 최근 내보내기 기록, CLI, 기존 OPDS 서버 연동 또는 선택형 자체 OPDS. 처음부터 서버나 Calibre 전체 기능을 구현하지 않는다.

참고:
- Microsoft.Data.Sqlite: https://learn.microsoft.com/ko-kr/dotnet/standard/data/sqlite/
- SQLite 네이티브 번들: https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/custom-versions
- SQLite WAL: https://sqlite.org/wal.html
- .NET 단일 파일 배포: https://learn.microsoft.com/en-us/dotnet/core/deploying/single-file/
- 기존 NovelEPUB_SPEC.md의 EPUB 생성 및 원문 보존 규칙은 그대로 적용한다.
