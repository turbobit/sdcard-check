# SD카드 점검·관리 도구 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** SD카드 여러 장의 속도·건강을 병렬 점검하고 포맷·복구까지 하는 Windows용 C# WPF 프로그램과 NSIS 설치 파일을 만든다.

**Architecture:** UI 없는 `SdCardCheck.Core`(모든 로직, xUnit으로 검증)와 얇은 WPF MVVM `SdCardCheck.App`. 원시 장치는 `IBlockDevice`로 추상화해 이미지 파일로 테스트한다. 모든 쓰기·파괴 작업은 `SafetyGuard`를 통과해야 한다.

**Tech Stack:** .NET 10 SDK(사용자 폴더 `%LOCALAPPDATA%\Microsoft\dotnet`), C#, WPF, xUnit, NSIS 3.

**Spec:** `docs/superpowers/specs/2026-12-15-sdcard-check-design.md`

## Global Constraints

- TargetFramework `net10.0-windows`, x64, 자체 포함(self-contained) 게시. 외부 NuGet 런타임 의존성 없음(테스트 패키지만).
- UI 문자열은 한국어.
- 앱 매니페스트 `requireAdministrator`.
- 파괴 작업(포맷, 파티션 재생성, 이미지 복원, 부트섹터/MBR 쓰기)은 `SafetyGuard.EnsureWritable` 통과 + 확인창 필수.
- 복구는 원본 읽기 전용, 출력 폴더가 원본 드라이브면 거부.
- 개발 중 실제 쓰기 테스트는 E:만. 포맷·파티션·복원은 실제 장치에 실행하지 않는다.
- 각 Task 끝에 커밋.

## Review Focus

1. 검사 중 카드가 뽑힘 → 해당 카드만 "오류: 장치 제거됨"으로 끝나고 나머지는 계속, 앱은 죽지 않음.
2. 빈 공간이 테스트 크기보다 작음 → 크기를 자동 축소하거나(최소 16MB) "공간 부족"으로 보고.
3. 취소·오류 시 임시 테스트 파일이 남음 → 항상 삭제, 다음 실행 시 잔여 파일 정리.
4. 손상된 부트섹터·잘린 파일을 파싱 → 예외 없이 "인식 불가"/부분 결과, 무한 루프 없음.
5. 고정 디스크·시스템 드라이브가 파괴 작업 대상으로 넘어옴 → `SafetyGuard`가 예외로 거부.

각 항목의 테스트는 Task 2(5), Task 3(2,3), Task 4(1), Task 7·8(4)에 둔다.

---

### Task 1: 뼈대 — SDK, 솔루션, build.ps1

**Files:** `global.json`, `SdCardCheck.sln`, `src/SdCardCheck.Core/SdCardCheck.Core.csproj`, `src/SdCardCheck.App/*`(빈 창), `tests/SdCardCheck.Tests/*`, `build.ps1`

- [ ] dotnet-install.ps1로 .NET 10 SDK를 `%LOCALAPPDATA%\Microsoft\dotnet`에 설치
- [ ] 솔루션·프로젝트 3개 생성, App에 `app.manifest`(requireAdministrator)
- [ ] `build.ps1 [-SkipTests] [-NoInstaller]`: dotnet 탐색(PATH → 사용자 폴더) → test → `publish/`에 self-contained win-x64 게시 → (Task 9) makensis
- [ ] `build.ps1 -NoInstaller` 성공 확인, 커밋

### Task 2: 드라이브 열거와 SafetyGuard

**Files:** `Core/Drives/CardDrive.cs`, `Core/Drives/DriveEnumerator.cs`, `Core/Native/NativeMethods.cs`, `Core/Safety/SafetyGuard.cs`, `Tests/SafetyGuardTests.cs`

**Produces:**
- `record CardDrive(string Letter, string Label, string FileSystem, long TotalBytes, long FreeBytes, bool IsRemovable, string Model, string BusType, int DiskNumber, uint VolumeSerial)` + `string Root`(`"E:\"`), `string CardId`
- `static IReadOnlyList<CardDrive> DriveEnumerator.GetCardDrives()` — 이동식만
- `static void SafetyGuard.EnsureWritable(CardDrive d)` — 이동식 아님/시스템 드라이브/DiskNumber<0이면 `InvalidOperationException`
- `static void SafetyGuard.EnsureOutputNotOnSource(string outputDir, CardDrive source)`

- [ ] 테스트: 고정 디스크 거부, 시스템 드라이브 문자 거부, 이동식 통과, 출력 폴더가 원본이면 거부
- [ ] 구현(DriveInfo + `IOCTL_STORAGE_GET_DEVICE_NUMBER`, `IOCTL_STORAGE_QUERY_PROPERTY`), 실제 PC에서 E/I/J 열거 확인, 커밋

### Task 3: 속도 측정

**Files:** `Core/IO/AlignedBuffer.cs`, `Core/IO/DirectFile.cs`, `Core/Benchmark/{BenchmarkOptions,BenchmarkResult,BenchmarkRunner,SpeedClass}.cs`, `Tests/{BenchmarkRunnerTests,SpeedClassTests}.cs`

**Produces:**
- `record BenchmarkOptions(long TestFileBytes = 1L<<30, int SeqBlockBytes = 1<<20, int RandBlockBytes = 4096, int RandSeconds = 10)`
- `record BenchmarkResult(double SeqWriteMBps, double SeqWriteMinMBps, double SeqReadMBps, double RandWriteIops, double RandReadIops, long TestBytes)`
- `record OpProgress(string Stage, double Fraction, double CurrentMBps)`
- `Task<BenchmarkResult> BenchmarkRunner.RunAsync(string root, BenchmarkOptions o, IProgress<OpProgress>? p, CancellationToken ct)`
- `static IReadOnlyList<string> SpeedClass.Classify(BenchmarkResult r)` — 최소 순차쓰기 ≥10: C10,U1,V10 / ≥30: U3,V30 / ≥60: V60 / ≥90: V90; 랜덤 R≥1500·W≥500(+순차≥10): A1; R≥4000·W≥2000: A2

- [ ] 테스트: 등급 경계값(9.9/10/30/60/90, A1/A2), 임시 폴더에서 16MB 실행 시 결과 >0·임시 파일 삭제됨, 취소 시 파일 삭제됨, 빈 공간 부족 시 크기 축소(`BenchmarkRunner.FitTestSize(free, requested)` — 빈 공간의 90% 이하, 16MB 미만이면 `IOException("공간 부족")`)
- [ ] 구현: `FILE_FLAG_NO_BUFFERING|WRITE_THROUGH`, 섹터 정렬 버퍼, 임시 파일명 `sdcheck_bench.tmp`
- [ ] E:에서 실측 확인, 커밋

### Task 4: WPF 셸 + 병렬 검사 + CSV

**Files:** `App/Mvvm/{ObservableObject,RelayCommand}.cs`, `App/ViewModels/{MainViewModel,DriveItemViewModel}.cs`, `App/MainWindow.xaml(.cs)`, `App/Theme.xaml`, `Core/Jobs/ParallelRunner.cs`, `Core/Report/CsvExporter.cs`, `Tests/{ParallelRunnerTests,CsvExporterTests}.cs`

**Produces:**
- `Task ParallelRunner.RunAsync<T>(IEnumerable<T> items, Func<T,int> groupKey, Func<T,CancellationToken,Task> work, CancellationToken ct)` — 같은 groupKey(물리 디스크)는 직렬, 다른 키는 병렬; 한 항목의 예외는 다른 항목을 멈추지 않음
- `string CsvExporter.ToCsv(IEnumerable<ResultRow> rows)` (UTF-8 BOM으로 저장)

- [ ] 테스트: 서로 다른 키는 동시에 실행됨, 같은 키는 겹치지 않음, 한 작업 예외 시 나머지 완료, CSV 이스케이프
- [ ] UI: 좌측 드라이브 목록(2초 폴링 갱신, 체크박스), 탭 [속도][건강][관리][복구][이력], 카드별 진행률·현재 속도·취소
- [ ] 앱 실행해 E: 속도 측정이 화면에 나오는지 확인, 커밋

### Task 5: 수명·건강 진단 + 이력

**Files:** `Core/Health/{PatternGenerator,CapacityVerifier,SurfaceScanner,HistoryStore,HealthGrader}.cs`, `Core/IO/{IBlockDevice,ImageFileDevice,RawDevice}.cs`, 테스트 각각

**Produces:**
- `interface IBlockDevice : IDisposable { long Length; int SectorSize; int Read(long offset, Span<byte> buf); void Write(long offset, ReadOnlySpan<byte> buf); }`
- `ImageFileDevice(string path, bool writable)`, `RawDevice.OpenVolume(string letter, bool write)`, `RawDevice.OpenDisk(int n, bool write)`
- `record VerifyResult(long BytesWritten, long BytesVerified, long MismatchBytes, long FirstErrorOffset, double WriteMBps, double ReadMBps)`
- `CapacityVerifier.RunAsync(string root, long maxBytes, bool keepFiles, IProgress<OpProgress>?, CancellationToken)` — `sdcheck_NNNN.h2w` 1GB 단위, 블록마다 (seed, 절대오프셋) 기반 패턴
- `record ScanResult(long BytesScanned, int ErrorBlocks, int SlowBlocks, IReadOnlyList<long> ErrorOffsets)`; `SurfaceScanner.RunAsync(IBlockDevice, …)` — 1MB 블록, 오류 블록은 건너뛰고 계속, 평균의 1/5 미만 속도면 느린 블록
- `HistoryStore(string path)`: `Add(HistoryEntry)`, `IReadOnlyList<HistoryEntry> For(string cardId)`
- `enum HealthGrade { 양호, 주의, 교체, 정보없음 }`; `HealthGrader.Grade(IReadOnlyList<HistoryEntry>)` — 오류>0: 교체, 최초 대비 순차쓰기 ≥30% 저하: 주의

- [ ] 테스트: 패턴은 오프셋마다 다르고 재현 가능, 정상 폴더 검증 불일치 0, 파일을 변조하면 불일치·오프셋 보고, 읽기 오류를 내는 가짜 장치에서 스캔이 끝까지 진행, 이력 저장/로드, 등급 규칙 3가지
- [ ] UI [건강] 탭·[이력] 탭 연결, E:에서 512MB 제한 검증 실행 확인, 커밋

### Task 6: 관리 — 포맷, chkdsk, 파티션

**Files:** `Core/Manage/{Fat32Formatter,FormatService,ChkdskService,DiskpartScript,ProcessRunner}.cs`, 테스트

**Produces:**
- `Fat32Formatter.Format(IBlockDevice dev, long partitionOffset, long partitionBytes, string label)` — 클러스터 크기 표준 표, FSInfo, 백업 부트섹터(섹터 6)
- `FormatService.FormatAsync(CardDrive d, string fs, string label, bool quick, …)` — exFAT/NTFS/FAT32(≤32GB)는 `format.com`, FAT32(>32GB)는 `Fat32Formatter`
- `ChkdskService.RunAsync(CardDrive d, bool fix, IProgress<string> log, ct)`
- `string DiskpartScript.BuildRecreate(int diskNumber, string fs, string label)` — diskNumber ≤ 0이면 예외(0번은 보통 시스템)

- [ ] 테스트: 64MB·40GB(희소) 이미지 FAT32 포맷 후 Task 7의 파서 없이 BPB 필드·시그니처·FAT 첫 엔트리 검증, diskpart 스크립트 문자열, 가드 거부
- [ ] UI [관리] 탭 + 확인창(드라이브 문자·이름·용량 표기, "포맷" 입력 요구), 커밋. 실제 장치 포맷은 실행하지 않음.

### Task 7: 복구 1 — 이미지 백업·복원, 부트섹터, 파티션 탐색

**Files:** `Core/Recovery/{ImageBackup,BootSectorRepair,PartitionFinder,MbrWriter}.cs`, 테스트

**Produces:**
- `ImageBackup.BackupAsync(IBlockDevice src, string imgPath, …) → (long bytes, int badBlocks)` — 읽기 실패 블록은 0으로 채우고 계속
- `ImageBackup.RestoreAsync(string imgPath, IBlockDevice dst, …)`
- `enum BootState { 정상, 손상_백업있음, 손상_복구불가, 알수없음 }`; `BootSectorRepair.Inspect(dev, partOffset)`, `Repair(dev, partOffset)` — FAT32: 섹터 6→0(6,7,8 → 0,1,2), exFAT: 12–23 → 0–11(체크섬 검증)
- `record FoundPartition(long OffsetBytes, long SizeBytes, string FileSystem)`; `PartitionFinder.Scan(dev, maxScanBytes, …)`; `MbrWriter.Build(IReadOnlyList<FoundPartition>, long diskBytes) → byte[512]`

- [ ] 테스트: 백업=원본 바이트 일치, 오류 블록 0 채움, 부트섹터를 지운 FAT32 이미지 복구 후 원본과 동일, 백업도 깨진 경우 `손상_복구불가`, 오프셋 1MiB에 둔 파티션 발견, MBR 엔트리 필드, 0바이트/잘린 이미지에서 예외 없음
- [ ] 커밋

### Task 8: 복구 2 — 삭제 파일 복구, 시그니처 카빙

**Files:** `Core/Recovery/Fat/{FatVolume,FatDeletedScanner}.cs`, `Core/Recovery/ExFat/ExFatDeletedScanner.cs`, `Core/Recovery/Carving/{FileCarver,ICarveFormat,Formats/*.cs}`, `Core/Recovery/RecoveryWriter.cs`, 테스트 + `Tests/Helpers/FatImageBuilder.cs`

**Produces:**
- `record DeletedFile(string Name, string Path, long Size, long StartOffset, DateTime? Modified, bool LikelyRecoverable)`
- `FatDeletedScanner.Scan(dev, partOffset, …)`, `ExFatDeletedScanner.Scan(dev, partOffset, …)`
- `RecoveryWriter.Save(dev, DeletedFile f, string outDir)` — 연속 클러스터 가정, 이름 충돌 시 번호 부여
- `interface ICarveFormat { string Ext; bool Match(ReadOnlySpan<byte> head); long? MeasureLength(IBlockDevice dev, long start, long maxLen); }`
- 형식: JPG, PNG, GIF, BMP, MP4/MOV, RIFF(AVI/WAV/WEBP), MP3(ID3), PDF, ZIP, TIFF 계열 RAW
- `FileCarver.ScanAsync(dev, IReadOnlyList<ICarveFormat>, …) → IAsyncEnumerable<CarvedFile(long Offset, long Length, string Ext)>` — 섹터 경계에서만 헤더 검사, 찾은 파일 범위는 건너뜀

- [ ] 테스트: 형식별 최소 유효 파일을 잡음 속에 심어 오프셋·길이 정확히 복원, 잘린 파일은 건너뛰거나 상한에서 종료, 길이 필드가 0/거대값이어도 무한 루프 없음; FAT32 이미지에 파일 생성→삭제 후 이름(LFN 포함)·내용 복구; exFAT 삭제 엔트리 복구
- [ ] UI [복구] 탭: 원본(카드/이미지 파일) 선택, [이미지 백업][삭제 파일 찾기][시그니처 검색][부트섹터 점검·복구][파티션 찾기], 결과 목록 체크 후 저장 폴더로 복구
- [ ] 커밋

### Task 9: NSIS 설치 파일

**Files:** `installer/SdCardCheck.nsi`, `build.ps1`(수정), `README.md`

- [ ] 설치 위치 `$PROGRAMFILES64\SdCardCheck`, 시작 메뉴·바탕화면 바로가기, 제거 프로그램 등록(프로그램 추가/제거), 한국어 UI, 버전은 build.ps1이 `/DVERSION`으로 전달
- [ ] `build.ps1` 전체 실행 → `dist/SdCardCheck-Setup-<ver>.exe` 생성 확인, 커밋
