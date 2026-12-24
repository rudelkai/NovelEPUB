using NovelEpub.Core.Reading;

namespace NovelEpub.WinForms.Tests;

public sealed class ReaderTurnTests
{
    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, -1)]
    [InlineData(true, 1)]
    [InlineData(true, -1)]
    public void TurnDrawsBothDirectionsAndFinishesOnSharpNewPage(bool spread, int sign)
    {
        using var before = new Bitmap(311, 159);
        using var after = new Bitmap(311, 159);
        using var target = new Bitmap(311, 159);
        using (var g = Graphics.FromImage(before)) g.Clear(Color.DarkRed);
        using (var g = Graphics.FromImage(after)) g.Clear(Color.SeaGreen);
        using var output = Graphics.FromImage(target);
        foreach (var effect in Enum.GetValues<TurnEffect>())
        {
            foreach (float time in new[] { .2f, .49f, .5f, .8f, 1f })
            {
                output.Clear(Color.Magenta);
                ReaderCanvas.PaintTurn(output, before, after, effect, sign, spread, time);
                for (int x = 0; x < target.Width; x++)
                {
                    int pixel = target.GetPixel(x, 67).ToArgb();
                    Assert.NotEqual(Color.Magenta.ToArgb(), pixel);
                    if (time == 1 || effect == TurnEffect.None)
                        Assert.Equal(Color.SeaGreen.ToArgb(), pixel);
                }
                if (effect == TurnEffect.Paper && spread && time < 1)
                {
                    Assert.Equal(Color.DarkRed.ToArgb(), target.GetPixel(sign > 0 ? 0 : 310, 67).ToArgb());
                    Assert.Equal(Color.SeaGreen.ToArgb(), target.GetPixel(sign > 0 ? 310 : 0, 67).ToArgb());
                }
            }
        }
    }

    [Fact]
    public void KoreanWordModeKeepsWholeWordsAndOriginalOffsets()
    {
        const string source="열차는 내일도 모레도 달린다";
        var block=new ReadingBlock(source,false,false,null,[],null);
        using var words=new TextEngine(new(){ByWord=true},1);
        using var letters=new TextEngine(new(){ByWord=false},1);
        using var sample=letters.Layout("열차는 내",500);
        float width=sample.Metrics.Width+1;
        using var a=words.Styled(block,source,width);
        using var b=letters.Styled(block,source,width);
        Assert.Equal(4,(int)a.LineMetrics[0].Length);
        Assert.True(b.LineMetrics[0].Length>=5);
        Assert.Equal(source.Length,a.LineMetrics.Sum(l=>(int)l.Length));
    }

    [Fact]
    public void RandomAccessMatchesEverySequentialPageWithMarginsAndLongParagraphs()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(path, Enumerable.Range(1, 55).Select(i => i % 7 == 0 ? $"제{i}장" :
                string.Concat(Enumerable.Repeat($"{i}장에 이르러 달빛은 강 너머로 번졌다. ", i % 17 + 1))));
            using var doc = ReadingDocument.Open(path);
            var options = new ReaderOptions { Before = 2, After = .75f, Mode = PageMode.Single };
            using var engine = new TextEngine(options, 1);
            var geometry = PageGeometry.Create(new Size(540, 437), options, 1);
            var pager = new Pagination(doc, geometry, engine);
            var pages = pager.Pages(default, true, default).ToArray();
            Assert.True(pages.Length > 15);
            Assert.Null(pager.PreviousNear(default, 1));
            Assert.Equal(pages[0].Start, pager.PreviousNear(pages[1].Start, 1));
            Assert.Equal(pages[0].Start, pager.PreviousNear(pages[2].Start, 2));
            Assert.Contains(pages, p => p.Start.Offset > 0);
            foreach (var page in pages)
            {
                var direct = pager.Pages(page.Start, true, default).First();
                Assert.Equal(page.Pieces, direct.Pieces);
            }
            foreach (var group in pages.SelectMany(p => p.Pieces).GroupBy(p => p.Block))
            {
                int end = 0;
                foreach (var piece in group) { Assert.Equal(end, piece.Offset); end = piece.End; }
                Assert.Equal(doc.Read(group.Key).Text.Length, end);
            }
        }
        finally { File.Delete(path); }
    }
}
