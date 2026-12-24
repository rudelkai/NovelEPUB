using System.Collections.Concurrent;
using System.Text.Json;
using System.Windows.Forms;
using NovelEpub.Core.Input;
using NovelEpub.Core.Models;

namespace NovelEpub.WinForms.Tests;

public sealed class DesktopServicesTests
{
    [Fact]
    public async Task MainWindowConstructsBothPanelsAndTheBatchAction()
    {
        using var workspace = new Workspace();
        var outcome = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ui = new Thread(() =>
        {
            try
            {
                using var window = new MainForm(new SettingsStore(workspace.Path));
                var controls = Descendants(window).ToArray();
                Assert.Contains(controls.OfType<Label>(), label => label.Text == "변환 설정");
                Assert.Contains(controls.OfType<Label>(), label => label.Text == "본문 미리보기");
                Assert.Contains(controls.OfType<Button>(), button => button.Text.StartsWith("일괄 변환 시작", StringComparison.Ordinal));
                Assert.Contains(controls.OfType<Button>(), button => button.Text.StartsWith("추가 기능", StringComparison.Ordinal));
                Assert.Contains(controls.OfType<Button>(), button => button.Text.StartsWith("원문 정리", StringComparison.Ordinal));
                Assert.Contains(controls.OfType<TabPage>(), page => page.Text == "정리 비교");
                Assert.Single(controls.OfType<DataGridView>(), grid => grid.AccessibleName == "TXT 변환 목록");
                Assert.Single(controls.OfType<DataGridView>(), grid => grid.AccessibleName == "원문과 정리 결과");
                Assert.Equal(2, controls.OfType<RichTextBox>().Count(box => box.AccessibleName?.EndsWith("미리보기") == true));
                Assert.NotNull(window.Icon);
                var fileTen = new FileEntry(workspace.File("10화.txt"), 10);
                var fileTwo = new FileEntry(workspace.File("2화.txt"), 20);
                using var merge = new MergeForm([fileTen, fileTwo]);
                Assert.Equal([fileTwo, fileTen], merge.OrderedFiles);
                outcome.SetResult();
            }
            catch (Exception ex)
            {
                outcome.SetException(ex);
            }
        }) { IsBackground = true };
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start();
        await outcome.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task ChapterReviewScansPastPreviewFiltersIssuesAndRechecksDecisions()
    {
        using var workspace = new Workspace();
        string path = workspace.File("번호.txt");
        File.WriteAllText(path, "1화\n" + string.Concat(Enumerable.Repeat("본문\n", 200)) + "3화\n3화");
        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var window = new Form
                {
                    ClientSize = new(875, 410), ShowInTaskbar = false, Location = new(-32000, -32000),
                    StartPosition = FormStartPosition.Manual
                };
                var decisions = new Dictionary<long, bool>();
                using var review = new ChapterReviewPanel(path, new(), decisions, default);
                window.Controls.Add(review);
                window.Shown += async (_, _) =>
                {
                    try
                    {
                        await review.InspectAsync();
                        var controls = Descendants(review).ToArray();
                        var grid = Assert.Single(controls.OfType<DataGridView>());
                        var filter = Assert.Single(controls.OfType<CheckBox>());
                        var summary = Assert.Single(controls.OfType<Label>(), l => l.AccessibleName == "목차 검증 요약");
                        var evidence = Assert.Single(controls.OfType<Label>(), l => l.AccessibleName == "분량 비교 근거");
                        var gaps = Assert.Single(controls.OfType<ComboBox>());
                        Assert.True(grid.VirtualMode);
                        Assert.Equal(3, grid.RowCount);
                        Assert.Contains("확인 필요 2건", summary.Text);
                        Assert.True(grid.Height > 100);
                        filter.Checked = true;
                        Assert.Equal(2, grid.RowCount);
                        Assert.Equal("202", grid[0, 0].Value);
                        Assert.Equal("누락 의심", grid[2, 0].Value);
                        Assert.Contains("2화 미감지", grid[3, 0].Value?.ToString());
                        Assert.Equal("번호 중복", grid[2, 1].Value);
                        Assert.Equal("빈 구간 있음", grid[4, 1].Value);
                        decisions[203] = false;
                        await review.InspectAsync(203);
                        Assert.Equal(1, grid.RowCount);
                        filter.Checked = false;
                        Assert.Equal("제외", grid[2, 2].Value);
                        Assert.Equal("판단 보류", grid[4, 1].Value);
                        gaps.SelectedIndex = 1;
                        Assert.Equal(1, grid.RowCount);
                        Assert.Contains("400자", evidence.Text);
                        decisions.Clear();
                        File.WriteAllText(path, string.Concat(Enumerable.Range(1, 25)
                            .Where(n => n is not (8 or 17)).Select(n => $"{n}화\n{new string('가', n == 7 ? 2000 : 1000)}\n")));
                        await review.InspectAsync();
                        Assert.Equal(2, grid.RowCount);
                        Assert.Contains("본문 누락 의심 1구간", summary.Text);
                        Assert.Contains("제목 누락 추정 1구간", summary.Text);
                        Assert.Equal("제목 누락 추정", grid[4, 0].Value);
                        Assert.Contains("2.00배", evidence.Text);
                        grid.CurrentCell = grid[1, 1];
                        Assert.Contains("1.00배", evidence.Text);
                        gaps.SelectedIndex = 2;
                        Assert.Equal(1, grid.RowCount);
                        Assert.Equal("18화", grid[1, 0].Value);
                        gaps.SelectedIndex = 3;
                        Assert.Equal(1, grid.RowCount);
                        Assert.Equal("9화", grid[1, 0].Value);
                        gaps.SelectedIndex = 4;
                        Assert.Equal(0, grid.RowCount);
                        Assert.Contains("없습니다", evidence.Text);
                        File.WriteAllText(path, $"제11화(101화)\n{new string('가', 320)}\n제9화(102화)\n{new string('나', 320)}\n제13화(103화)");
                        await review.InspectAsync();
                        gaps.SelectedIndex = 5;
                        Assert.Equal(1, grid.RowCount);
                        Assert.Contains("번호·인식 의심 1구간", summary.Text);
                        Assert.Equal("번호·인식 의심", grid[4, 0].Value);
                        Assert.Contains("통산 번호 연속", evidence.Text);
                        Assert.Equal(7, gaps.Items.Count);
                        gaps.SelectedIndex = 6;
                        Assert.Equal("판단 보류", grid[4, 0].Value);
                        Assert.Equal(1, grid.RowCount);
                        await review.InspectAsync();
                        Assert.Equal(6, gaps.SelectedIndex);
                        Assert.Equal(1, grid.RowCount);
                        File.WriteAllText(path, "1화\n첫날\n2화\n다음 날");
                        await review.InspectAsync();
                        Assert.Equal(2, grid.RowCount);
                        Assert.False(evidence.Visible);
                        Assert.False(gaps.Enabled);
                        Assert.Equal(6, gaps.Items.Count);
                        result.SetResult();
                    }
                    catch (Exception ex) { result.TrySetException(ex); }
                    finally { window.Close(); }
                };
                Application.Run(window);
            }
            catch (Exception ex) { result.TrySetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await result.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task CleanupComparisonNavigatesAcrossOneSharedViewport()
    {
        var outcome = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ui = new Thread(() =>
        {
            try
            {
                using var window = new Form
                {
                    ClientSize = new(600, 320), ShowInTaskbar = false,
                    StartPosition = FormStartPosition.Manual, Location = new(-32000, -32000)
                };
                using var comparison = new CleanupComparisonView();
                window.Controls.Add(comparison);
                window.Show();
                var controls = Descendants(comparison).ToArray();
                var grid = Assert.Single(controls.OfType<DataGridView>());
                var next = Assert.Single(controls.OfType<Button>(), button => button.Text == "다음 변경");
                var previous = Assert.Single(controls.OfType<Button>(), button => button.Text == "이전 변경");
                var rows = Enumerable.Repeat(new CleanupComparisonRow("같은 줄", "같은 줄"), 321).ToArray();
                rows[3] = new("원문", "결과");
                rows[290] = new("지운 줄", null);

                comparison.ShowComparison(new(rows, [3, 290]));
                Assert.True(grid.VirtualMode);
                Assert.False(previous.Enabled);
                next.PerformClick();
                Assert.Equal(3, grid.FirstDisplayedScrollingRowIndex);
                Assert.Equal("원문", grid[0, 3].Value);
                Assert.Equal("결과", grid[1, 3].Value);
                next.PerformClick();
                Assert.Equal(290, grid.FirstDisplayedScrollingRowIndex);
                Assert.False(next.Enabled);
                previous.PerformClick();
                Assert.Equal(3, grid.FirstDisplayedScrollingRowIndex);

                comparison.ShowComparison(new([new("같은 줄", "같은 줄")], []));
                Assert.False(next.Enabled);
                Assert.False(previous.Enabled);
                Assert.Contains(controls.OfType<Label>(), label => label.Text == "변경 사항 없음");
                outcome.SetResult();
            }
            catch (Exception ex)
            {
                outcome.SetException(ex);
            }
        }) { IsBackground = true };
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start();
        await outcome.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (Control descendant in Descendants(child))
                yield return descendant;
        }
    }

    [Fact]
    public void SettingsRoundTripAndInvalidSettingsPreserveCurrentFile()
    {
        using var workspace = new Workspace();
        var store = new SettingsStore(workspace.Path);
        var settings = new AppSettings
        {
            OutputDirectory = workspace.Path, Parallelism = 3, RecursiveFolders = true, UseSourceFolder = true,
            Conversion = new(EncodingName: "cp949", Chapters: ChapterMode.Regex, TargetXhtmlBytes: 64 * 1024)
            {
                ChapterPattern = "^#\\d+$", Style = StylePreset.Custom,
                CustomCss = "body { line-height: 1.4; color: rgb(0, 0, 0); }",
                Cleanup = TextCleanupRules.NormalizeQuotes | TextCleanupRules.SplitLongParagraphs,
                ParagraphLength = 180
            }
        };
        store.Save(settings);
        Assert.Equal((settings, null), store.Load());
        Assert.Throws<InvalidDataException>(() => store.Save(settings with { Parallelism = 9 }));
        Assert.Equal((settings, null), store.Load());
        using var file = JsonDocument.Parse(File.ReadAllBytes(workspace.File("settings.json")));
        Assert.Equal(1, file.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Empty(Directory.EnumerateFiles(workspace.Path, "*.tmp"));
    }

    [Theory]
    [InlineData("{broken json")]
    [InlineData("{\"schemaVersion\":1,\"settings\":{\"parallelism\":0}}")]
    public void CorruptSettingsAreBackedUpAndDefaultsCanBeSaved(string corrupt)
    {
        using var workspace = new Workspace();
        string path = workspace.Write("settings.json", corrupt);
        var store = new SettingsStore(workspace.Path);
        var (settings, notice) = store.Load();
        Assert.Equal(new AppSettings(), settings);
        Assert.Contains("백업", notice);
        Assert.False(File.Exists(path));
        Assert.Equal(corrupt, File.ReadAllText(Assert.Single(Directory.EnumerateFiles(workspace.Path, "*.bak"))));
        store.Save(settings);
        Assert.Equal((settings, null), store.Load());
    }

    [Fact]
    public void SettingsPreserveTheCustomPresetAndCleanupOptionsBeforeCssIsEdited()
    {
        using var workspace = new Workspace();
        var store = new SettingsStore(workspace.Path);
        var settings = new AppSettings
        {
            OutputDirectory = workspace.Path,
            Conversion = new() { Style = StylePreset.Custom, Cleanup = TextCleanupRules.NormalizeQuotes }
        };

        store.Save(settings);

        Assert.Equal((settings, null), store.Load());
        Assert.Empty(Directory.EnumerateFiles(workspace.Path, "*.bak"));
    }

    [Fact]
    public async Task SettingsWritersKeepOneCompleteSnapshot()
    {
        using var workspace = new Workspace();
        var a = new AppSettings { Parallelism = 2, OutputDirectory = "A" };
        var b = new AppSettings { Parallelism = 4, OutputDirectory = "B" };
        await Task.WhenAll(Task.Run(() => new SettingsStore(workspace.Path).Save(a)),
            Task.Run(() => new SettingsStore(workspace.Path).Save(b)));
        var (settings, notice) = new SettingsStore(workspace.Path).Load();
        Assert.Contains(settings, new[] { a, b });
        Assert.Null(notice);
        Assert.Empty(Directory.EnumerateFiles(workspace.Path, "*.tmp"));
    }

    [Fact]
    public void FolderDiscoveryFiltersTxtAndVisitsSubfoldersOnlyWhenRequested()
    {
        using var workspace = new Workspace();
        string first = workspace.Write("one.TXT", "본문");
        string second = workspace.Write("sub/two.txt", "다른 본문");
        string wrong = workspace.Write("sub/info.md", "# 글");
        var top = FileDiscovery.Find([workspace.Path, first, wrong], recursive: false, CancellationToken.None);
        Assert.Equal(first, Assert.Single(top.Files).Path);
        Assert.Single(top.Notices);
        var all = FileDiscovery.Find([workspace.Path], recursive: true, CancellationToken.None);
        Assert.Equal([first, second], all.Files.Select(entry => entry.Path));
        Assert.Empty(all.Notices);
    }

    [Fact]
    public async Task QueueMaintainsSequentialOrderAndContinuesAfterFileFailure()
    {
        using var workspace = new Workspace();
        string path = workspace.Write("나중.txt", "정상 본문");
        var snapshots = new[] { new ConversionJob(workspace.File("missing.txt"), workspace.Path), new(path, workspace.Path) };
        var progress = new InlineProgress();
        await ConversionQueue.RunAsync(snapshots, 1, progress, CancellationToken.None);
        Assert.Equal([(0, QueueState.Started), (0, QueueState.Finished), (1, QueueState.Started), (1, QueueState.Finished)],
            progress.Messages.Where(message => message.State != QueueState.Progress).Select(message => (message.Index, message.State)));
        Assert.Equal([ConversionStatus.Failed, ConversionStatus.Succeeded],
            progress.Messages.Where(message => message.State == QueueState.Finished).Select(message => message.Result!.Status));
        Assert.True(File.Exists(workspace.File("나중.epub")));
    }

    [Fact]
    public async Task QueueReportsCancellationAndSkipsUnstartedItems()
    {
        using var workspace = new Workspace();
        var jobs = Enumerable.Range(1, 3).Select(i => new ConversionJob(workspace.Write($"{i}.txt", "변환 본문"), workspace.Path)).ToArray();
        using var token = new CancellationTokenSource();
        var progress = new InlineProgress(update =>
        {
            if (update.State == QueueState.Started)
                token.Cancel();
        });
        await ConversionQueue.RunAsync(jobs, 1, progress, token.Token);
        var finished = Assert.Single(progress.Messages, message => message.State == QueueState.Finished);
        Assert.Equal(ConversionStatus.Cancelled, finished.Result?.Status);
        Assert.Equal([1, 2], progress.Messages.Where(message => message.State == QueueState.Skipped).Select(message => message.Index));
        Assert.Empty(Directory.EnumerateFiles(workspace.Path, "*.epub"));
    }

    [Fact]
    public void TempRecoveryLimitsCleanupToOldUnlockedFilesUsingItsExactNamePattern()
    {
        using var workspace = new Workspace();
        string old = workspace.Write($".novel-{Guid.NewGuid():N}.tmp", "남은 작업");
        string recent = workspace.Write($".novel-{Guid.NewGuid():N}.tmp", "새 작업");
        string locked = workspace.Write($".novel-{Guid.NewGuid():N}.tmp", "다른 창의 작업");
        string unrelated = workspace.Write(".novel-user.tmp", "다른 파일");
        var originalTimestamp = DateTime.UtcNow.AddMinutes(-10);
        foreach (var file in new[] { old, locked, unrelated })
            File.SetLastWriteTimeUtc(file, originalTimestamp);
        using var active = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(old, Assert.Single(TempRecovery.Find(workspace.Path)));
        Assert.True(TempRecovery.Delete(old));
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(unrelated));
        Assert.False(TempRecovery.Delete(locked));
    }

    private sealed class InlineProgress(Action<QueueUpdate>? callback = null) : IProgress<QueueUpdate>
    {
        internal ConcurrentQueue<QueueUpdate> Messages { get; } = new();
        public void Report(QueueUpdate value)
        {
            Messages.Enqueue(value);
            callback?.Invoke(value);
        }
    }

    private sealed class Workspace : IDisposable
    {
        internal string Path { get; } = Directory.CreateTempSubdirectory("NovelEpub-DesktopTests-").FullName;
        internal string File(string name) => System.IO.Path.GetFullPath(System.IO.Path.Combine(Path, name));
        internal string Write(string name, string content)
        {
            string path = File(name);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            System.IO.File.WriteAllText(path, content);
            return path;
        }
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
