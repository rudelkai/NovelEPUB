using System.Reflection;
using System.Runtime.ExceptionServices;
using NovelEpub.Core.Reading;
using NovelEpub.Library;

namespace NovelEpub.WinForms.Tests;

// Application.OpenForms and WinForms menu focus are process-wide.
[CollectionDefinition("Reader desktop", DisableParallelization = true)]
public sealed class ReaderDesktopCollection { }

[Collection("Reader desktop")]
public sealed class ReaderScreenTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpenFlipReflowFullscreenAndResume(bool epub)
    {
        var temp = Directory.CreateTempSubdirectory("reader-test-");
        try
        {
            using var library = new BookLibrary(Path.Combine(temp.FullName, "shelf"));
            string path = Path.Combine(temp.FullName, "마지막 우편 열차.txt");
            File.WriteAllText(path, "제1장 사라진 역\n\n" + string.Join("\n", Enumerable.Range(1, 380).Select(i =>
                $"기차가 멈췄을 때 역의 시계는 열한 시 오십구 분을 가리켰다. {i}번째 편지. 한글과 English, 漢字.")));
            var id = (await library.ImportTextAsync(path)).BookId;
            if (epub) await library.ConvertAsync(id, new(new()));
            var book = library.GetBook(id);
            string hash = epub ? book.Editions[0].Sha256 : book.Source!.Sha256;
            if (epub) path = library.Resolve(book.Editions[0]);
            string format = epub ? "EPUB" : "TXT";
            Exception? error = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using var document = ReadingDocument.Open(path, hash);
                    var screen = epub ? Screen.AllScreens.Last() : Screen.AllScreens.First();
                    using var reader = new ReaderForm(new(id, "마지막 우편 열차", format, hash, document, null, library),
                        screen, () => new(), _ => { })
                    { Opacity = 0, ShowInTaskbar = false };
                    var canvas = reader.Controls.OfType<ReaderCanvas>().Single();
                    int stage = 0;
                    TextPoint point = default;
                    using var timer = new System.Windows.Forms.Timer { Interval = 350 };
                    void Key(Keys keys) => typeof(ReaderForm).GetMethod("ProcessCmdKey", BindingFlags.NonPublic | BindingFlags.Instance)!
                        .Invoke(reader, [new Message(), keys]);
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    timer.Tick += (_, _) =>
                    {
                        try
                        {
                            if (watch.Elapsed.TotalSeconds > 25) throw new TimeoutException($"stage {stage}");
                            if (reader.PageCount < 3) return;
                            Assert.NotEmpty(canvas.AccessibilityObject.Value!);
                            if (stage == 0)
                            {
                                Assert.Contains("기차가", canvas.AccessibilityObject.Value);
                                if (!epub)
                                {
                                    timer.Stop();
                                    var originalBounds = canvas.Bounds;
                                    Assert.Equal(reader.ClientRectangle, originalBounds);
                                    var bars = reader.Controls.OfType<Panel>().ToArray();
                                    Assert.Equal(2, bars.Length);
                                    Assert.All(bars, bar =>
                                    {
                                        Assert.True(canvas.Bounds.Contains(bar.Bounds));
                                        // This STA window is fully transparent, so OS pointer hit tests skip it.
                                        Assert.True(bar.Visible);
                                        Assert.True(reader.Controls.GetChildIndex(bar) < reader.Controls.GetChildIndex(canvas));
                                    });
                                    Key(Keys.Alt | Keys.Menu);
                                    Assert.Equal(originalBounds, canvas.Bounds);
                                    Assert.All(bars, bar => Assert.False(bar.Visible));
                                    Assert.True(canvas.Visible);
                                    Assert.Equal(reader.ClientRectangle, canvas.Bounds);
                                    Key(Keys.Alt | Keys.Menu);
                                    using var dialog = new ReadingSettingsDialog(new(), new(), "test", false, document) { Opacity = 0, ShowInTaskbar = false };
                                    dialog.Show(reader);
                                    Application.DoEvents();
                                    Assert.NotNull(dialog.Controls.OfType<PictureBox>().Single().Image);
                                    var tabs = dialog.Controls.OfType<TabControl>().Single();
                                    Assert.Equal(5, tabs.TabPages.Count);
                                    var size = tabs.TabPages[0].Controls.OfType<TableLayoutPanel>().Single()
                                        .Controls.OfType<NumericUpDown>().Single(c => c.AccessibleName == "글자 크기 (pt)");
                                    size.Value = 18.5m;
                                    Assert.Equal(18.5f, dialog.Value.Size);
                                    tabs.SelectedIndex = 4;
                                    Assert.True(tabs.SelectedTab!.Controls.Count > 0);
                                    dialog.CancelButton!.PerformClick();
                                    Assert.Equal(DialogResult.Cancel, dialog.DialogResult);
                                    Assert.Equal(default, reader.Position);
                                    timer.Start();
                                }
                                Key(Keys.PageDown);
                                point = reader.Position;
                                Assert.True(point.Block > 0);
                                Key(Keys.D2);
                            }
                            else if (stage == 1)
                            {
                                Assert.Equal(point, reader.Position);
                                Key(Keys.F11);
                                Assert.True(reader.Fullscreen);
                                Assert.Equal(screen.Bounds, reader.Bounds);
                            }
                            else if (stage == 2)
                            {
                                Assert.Equal(point, reader.Position);
                                Key(Keys.Escape);
                                Assert.False(reader.Fullscreen);
                                Assert.Equal(screen.DeviceName, Screen.FromControl(reader).DeviceName);
                                Key(Keys.Control | Keys.Oemplus);
                            }
                            else
                            {
                                Assert.Equal(point, reader.Position);
                                Key(Keys.End);
                                var last = reader.Position;
                                Assert.True(last.CompareTo(point) > 0);
                                Key(Keys.PageDown);
                                Assert.Equal(last, reader.Position);
                                Key(Keys.Home);
                                Assert.Equal(default, reader.Position);
                                Key(Keys.PageDown);
                                Key(Keys.PageDown);
                                Key(Keys.PageUp);
                                var turned = reader.Position;
                                Assert.True(turned.Block > 0);
                                reader.Width -= 65;
                                point = turned;
                                timer.Stop();
                                reader.Close();
                                Assert.Equal(point, library.ReadPosition(id, format, hash)!.Place.Position);
                            }
                            stage++;
                        }
                        catch (Exception ex) { error = ex; timer.Stop(); reader.Close(); }
                    };
                    timer.Start(); Application.Run(reader);
                }
                catch (Exception ex) { error = ex; }
            })
            { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA); thread.Start();
            Assert.True(thread.Join(30000));
            if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
            using var reopened = ReadingDocument.Open(path, hash);
            Assert.True(reopened.Restore(library.ReadPosition(id)!.Place).Block > 0);
        }
        finally { temp.Delete(true); }
    }
}
