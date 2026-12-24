using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text;
using NovelEpub.Core.Reading;
using Vortice;
using Vortice.Direct2D1;
using Vortice.DirectWrite;

namespace NovelEpub.WinForms;

internal sealed partial class ReaderCanvas : Control
{
    private sealed record Hit(RectangleF Bounds, float Origin, Slice Piece, ReadingBlock Block)
    {
        private IDWriteTextLayout? layout;
        internal IDWriteTextLayout Layout(Pagination pager) => layout ??= pager.Layout(Block);
        internal void Release() => layout?.Dispose();
    }
    private Pagination? hitPager;
    private readonly List<Hit> hits = [];
    private Bitmap? frame;
    private string spoken = "";
    private Color highlight;
    private TextPoint? from, to;
    private Point down, contact;
    private int pointerId = -1, wheelDelta;
    internal event Action<int>? WheelStep;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal byte[]? CustomCover { get; set; }
    internal event Action<TextPoint>? Pointed;
    internal event Action<string>? Follow;
    internal event Action<int>? Navigate;
    internal event Action<int>? Zoom;
    internal ReaderCanvas()
    {
        DoubleBuffered = true;
        animation.Tick += (_, _) =>
        {
            if (elapsed.ElapsedMilliseconds >= duration) FinishTurn();
            else Invalidate();
        };
        TabStop = true;
        AccessibleRole = AccessibleRole.Document;
        AccessibleName = "읽기 본문";
        SetStyle(ControlStyles.Selectable, true);
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new DocumentAccess(this);
    private sealed class DocumentAccess(ReaderCanvas view) : ControlAccessibleObject(view)
    {
        public override string? Value { get => view.spoken; set { } }
        public override string? Description => view.spoken;
    }

    private void ClearHits()
    {
        foreach (var hit in hits) hit.Release();
        hits.Clear();
        from = to = null;
    }

    internal void Display(ReadingDocument book, TextEngine engine, PageGeometry geo, ReaderPage[] pages,
        bool rightToLeft, string title, int number, int direction = 0)
    {
        var size = ClientSize;
        if (size.Width < 1 || size.Height < 1) return;
        var key = new FrameKey(engine.Options, geo, size, number, pages.FirstOrDefault()?.Start ?? default);
        var ready = TakePrepared(key) ?? Render(book, engine, key, pages, rightToLeft, title, Handle, default, CustomCover);
        ClearHits();
        hitPager = new(book, geo, engine);
        hits.AddRange(ready.Hits);
        highlight = engine.Options.ColorOf(engine.Options.Selection);
        spoken = ready.Text;
        AcceptFrame(ready.Image, direction, engine.Options, geo.Count == 2 && number > 0);
        AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
    }

    private static ReadyFrame Render(ReadingDocument book, TextEngine engine, FrameKey key, ReaderPage[] pages,
        bool rightToLeft, string title, nint window, CancellationToken token, byte[]? customCover = null)
    {
        var (o, geo, size, number, _) = key;
        var hits = new List<Hit>();
        var text = new StringBuilder();
        var images = new List<(RectangleF Bounds, string? Path, string Alt)>();
        var next = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb);
        try
        {
            engine.Paint(next, window, target =>
            {
                for (int index = 0; index < pages.Length; index++)
                {
                    int side = rightToLeft ? geo.Count - 1 - index : index;
                    var rect = geo.Column(side, size, o.Mirror);
                    foreach (var slice in pages[index].Pieces)
                    {
                        token.ThrowIfCancellationRequested();
                        var block = book.Read(slice.Block);
                        var box = new RectangleF(rect.X, rect.Y + slice.Top, rect.Width, slice.Height);
                        if (block.Image != null)
                        {
                            if (o.Publisher && block.Style?.Width is > 0 and < 1)
                            {
                                float w = box.Width * block.Style.Width.Value;
                                box.X += (box.Width - w) / 2; box.Width = w;
                            }
                            images.Add((box, block.Image, block.Text)); text.AppendLine(block.Text); continue;
                        }
                        float margin = engine.Margin(block, rect.Width);
                        box.X += margin; box.Width -= 2 * margin;
                        float y = box.Y - slice.Skip;
                        using var layout = new Pagination(book, geo, engine).Layout(block);
                        hits.Add(new(box, y, slice, block));
                        text.AppendLine(block.Text[slice.Offset..slice.End]);
                        target.PushAxisAlignedClip(new RawRectF(box.Left, box.Top, box.Right, box.Bottom), AntialiasMode.Aliased);
                        try
                        {
                            using var link = target.CreateSolidColorBrush(TextEngine.Rgb(o.ColorOf(o.Link)));
                            foreach (var span in block.Runs)
                            {
                                if (span.Link != null) layout.SetDrawingEffect(link, new((uint)span.Start, (uint)span.Length));
                                if (span.Ruby is not { } ruby || span.Start < slice.Offset || span.Start >= slice.End) continue;
                                var run = layout.HitTestTextRange((uint)span.Start, (uint)span.Length, box.X, y);
                                if (run.Length == 0) continue;
                                using var label = engine.Layout(ruby, box.Width, false, false);
                                label.SetFontSize(engine.Em * .44f, new(0, (uint)ruby.Length));
                                label.SetLineSpacing(LineSpacingMethod.Uniform, engine.Em * .55f, engine.Em * .44f);
                                label.TextAlignment = TextAlignment.Leading;
                                float x = run[0].Left + Math.Max(0, (run[0].Width - label.Metrics.Width) * .5f);
                                engine.Draw(target, label, x, run[0].Top, o.Ink);
                            }
                            engine.Draw(target, layout, box.X, y, block.Heading ? o.Heading : o.Ink);
                        }
                        finally { target.PopAxisAlignedClip(); }
                    }
                }
            });
            using var g = Graphics.FromImage(next);
            using var rule = new Pen(Color.FromArgb(53, o.ColorOf(o.Ink)));
            using var label = new SolidBrush(Color.FromArgb(185, o.ColorOf(o.Ink)));
            using var font = new Font(SystemFonts.MessageBoxFont!.FontFamily, Math.Max(10, 12 * geo.Scale), GraphicsUnit.Pixel);
            using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            if (number < 0)
            {
                images.Add((new RectangleF(16, 16, size.Width - 32, size.Height - 32), null, "표지"));
                text.Append(title + " 표지");
            }
            else if (geo.Count == 2 && o.Divider)
                g.DrawLine(rule, size.Width / 2, 0, size.Width / 2, size.Height);
            for (int i = 0; i < pages.Length; i++)
            {
                var rect = geo.Column(rightToLeft ? geo.Count - 1 - i : i, size, o.Mirror);
                if (o.Header)
                {
                    var chapter = book.Chapters.LastOrDefault(c => c.Point.CompareTo(pages[i].Start) <= 0)?.Title;
                    using var format = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
                    g.DrawString(i == 0 ? title : chapter ?? title, font, label, new RectangleF(rect.X, rect.Y - 37 * geo.Scale, rect.Width, 25 * geo.Scale), format);
                    g.DrawLine(rule, rect.X, rect.Y - 12 * geo.Scale, rect.Right, rect.Y - 12 * geo.Scale);
                }
                if (o.Footer && number > 0) g.DrawString((number + i).ToString(), font, label, new PointF(rect.X + rect.Width / 2, rect.Bottom + 22 * geo.Scale), center);
            }
            foreach (var image in images)
            {
                try
                {
                    using var data = new MemoryStream((image.Path == null ? customCover : null) ?? book.ImageBytes(image.Path) ?? throw new InvalidDataException());
                    using var bitmap = Image.FromStream(data);
                    float ratio = Math.Min(image.Bounds.Width / bitmap.Width, image.Bounds.Height / bitmap.Height);
                    float w = bitmap.Width * ratio, h = bitmap.Height * ratio;
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.DrawImage(bitmap, image.Bounds.X + (image.Bounds.Width - w) / 2, image.Bounds.Y + (image.Bounds.Height - h) / 2, w, h);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidDataException or OutOfMemoryException or IOException)
                {
                    g.DrawString("이미지를 표시할 수 없습니다 · " + image.Alt, font, label, image.Bounds, center);
                }
            }
            return new(next, (number > 0 ? $"{number}쪽 · " : "") + text, hits);
        }
        catch { next.Dispose(); throw; }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (PaintTransition(e.Graphics)) return;
        if (frame != null) e.Graphics.DrawImageUnscaled(frame, 0, 0);
        if (from == null || to == null || from == to) return;
        using var brush = new SolidBrush(Color.FromArgb(110, highlight));
        foreach (var h in hits)
        {
            var (start, len) = Range(h);
            if (len == 0) continue;
            foreach (var r in h.Layout(hitPager!).HitTestTextRange((uint)start, (uint)len, h.Bounds.X, h.Origin))
                e.Graphics.FillRectangle(brush, r.Left, r.Top, r.Width, r.Height);
        }
    }

    private (int Start, int Length) Range(Hit hit)
    {
        var a = from!.Value;
        var b = to!.Value;
        if (a.CompareTo(b) > 0) (a, b) = (b, a);
        int i = hit.Piece.Block;
        if (i < a.Block || i > b.Block) return (0, 0);
        int start = i == a.Block ? Math.Max(hit.Piece.Offset, a.Offset) : hit.Piece.Offset;
        int end = i == b.Block ? Math.Min(hit.Piece.End, b.Offset) : hit.Piece.End;
        return (start, Math.Max(0, end - start));
    }

    internal string SelectedText()
    {
        if (from == null || to == null || from == to) return "";
        var s = new StringBuilder();
        foreach (var hit in hits)
        {
            var (a, n) = Range(hit);
            if (n == 0) continue;
            if (s.Length > 0 && !hit.Block.Continued && hit.Piece.Offset == 0) s.AppendLine();
            s.Append(hit.Block.Text, a, n);
        }
        return s.ToString();
    }

    private TextPoint? Locate(Point p, out string? link)
    {
        link = null;
        foreach (var hit in hits)
        {
            if (!hit.Bounds.Contains(p)) continue;
            var t = hit.Layout(hitPager!).HitTestPoint(p.X - hit.Bounds.Left, p.Y - hit.Origin, out var trailing, out var inside);
            if (inside) link = hit.Block.Runs.FirstOrDefault(r => r.Link != null && t.TextPosition >= r.Start && t.TextPosition < r.Start + r.Length)?.Link;
            return new(hit.Piece.Block, Math.Clamp((int)(t.TextPosition + (trailing ? t.Length : 0)), hit.Piece.Offset, hit.Piece.End));
        }
        return null;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button != MouseButtons.Left) return;
        FinishTurn();
        down = e.Location;
        from = to = Locate(e.Location, out _);
        if (from is { } point) Pointed?.Invoke(point);
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = Locate(e.Location, out var link);
        Cursor = link != null ? Cursors.Hand : p != null ? Cursors.IBeam : Cursors.Default;
        if (e.Button == MouseButtons.Left && from != null && p != null && p != to) { to = p; Invalidate(); }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left || from != to) return;
        if (Math.Abs(e.X - down.X) > 65 && Math.Abs(e.Y - down.Y) < 60) { Navigate?.Invoke(Math.Sign(down.X - e.X)); return; }
        Locate(e.Location, out var link);
        if (link != null) Follow?.Invoke(link);
        else Navigate?.Invoke(e.X < Width / 4 ? -1 : e.X > Width * 3 / 4 ? 1 : 0);
    }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        wheelDelta += e.Delta;
        int steps = wheelDelta / SystemInformation.MouseWheelScrollDelta;
        wheelDelta %= SystemInformation.MouseWheelScrollDelta;
        if (steps == 0) return;
        if (ModifierKeys.HasFlag(Keys.Control)) Zoom?.Invoke(steps);
        else WheelStep?.Invoke(-steps);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetPointerType(uint id, out uint type);

    protected override void WndProc(ref Message m)
    {
        // Handle touch before Windows promotes it to a mouse drag (text selection).
        const int pointerDown = 0x246, pointerUp = 0x247, pointerUpdate = 0x245, captureChanged = 0x24C;
        int id = (int)(m.WParam & 0xffff);
        if (m.Msg == pointerDown && GetPointerType((uint)id, out uint kind) && kind == 2)
        {
            if (pointerId < 0)
            {
                FinishTurn(); Focus();
                contact = PointToClient(new Point((int)m.LParam));
                pointerId = id;
            }
            return;
        }
        if (id == pointerId)
        {
            if (m.Msg == pointerUpdate) return;
            if (m.Msg == captureChanged) pointerId = -1;
            if (m.Msg == pointerUp)
            {
                pointerId = -1;
                if (((long)m.WParam & 0x80000000) != 0) return;
                var p = PointToClient(new Point((int)m.LParam));
                int dx = p.X - contact.X, dy = p.Y - contact.Y;
                if (Math.Abs(dx) > LogicalToDeviceUnits(45) && Math.Abs(dx) > Math.Abs(dy))
                    Navigate?.Invoke(-Math.Sign(dx));
                else if (Math.Abs(dx) + Math.Abs(dy) < LogicalToDeviceUnits(25))
                {
                    var tap = new MouseEventArgs(MouseButtons.Left, 1, p.X, p.Y, 0);
                    OnMouseDown(tap); OnMouseUp(tap);
                }
                return;
            }
        }
        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { ClearPrepared(); FinishTurn(); animation.Dispose(); ClearHits(); frame?.Dispose(); }
        base.Dispose(disposing);
    }
}
