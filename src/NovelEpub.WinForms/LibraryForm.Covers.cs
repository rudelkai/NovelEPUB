using System.Drawing.Drawing2D;
using NovelEpub.Library;

namespace NovelEpub.WinForms;

internal sealed partial class LibraryForm
{
    private void SwitchView(bool covers)
    {
        if (settings.CoverView != covers)
        {
            var next = settings with { CoverView = covers };
            try { store.Save(next); }
            catch (Exception ex) when (IsOperationalError(ex)) { ShowError(ex); return; }
            settings = next;
            ApplyView(covers);
        }
        if (covers)
            shelf.Focus();
        else
            grid.Focus();
    }

    private void ApplyView(bool covers)
    {
        listMode.SetSelected(!covers);
        coverMode.SetSelected(covers);
        grid.Visible = !covers;
        shelf.Visible = covers;
        if (covers)
            shelf.RefreshBooks(false);
        else if (grid.CurrentCell is { RowIndex: >= 0 } cell && !cell.Displayed)
            grid.FirstDisplayedScrollingRowIndex = cell.RowIndex;
    }

    private Task EditCoverAsync() => Current is { } row ? WorkAsync("표지 설정", async token =>
    {
        var book = await Task.Run(() => library.GetBook(row.Id), token);
        string? path = book.Override?.CoverPath is { } saved ? Path.Combine(library.Root, saved) : null;
        byte[]? embedded = null;
        if (row.HasEpub)
        {
            try { embedded = await Task.Run(() => library.ReadEmbeddedCover(book, token), token); }
            catch (Exception ex) when (IsOperationalError(ex)) { /* A new image can still be assigned. */ }
        }
        using var dialog = new LibraryCoverDialog(row, path, book.Override?.IncludeCoverPage ?? true, embedded);
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return null;
        var selected = dialog.Value;
        await Task.Run(() => library.SetCoverAsync(row.Id, selected, token), token);
        return selected is null ? "직접 지정한 표지를 해제했습니다." : "도서 표지를 저장했습니다.";
    }) : Task.CompletedTask;

    private sealed class ViewButton : Button
    {
        private readonly bool covers;
        internal ViewButton(bool covers)
        {
            this.covers = covers;
            AccessibleName = covers ? "표지 보기" : "목록 보기";
            Size = new Size(35, 29);
            FlatStyle = FlatStyle.Flat;
            Margin = new Padding(0, 0, covers ? 5 : 2, 0);
            SetSelected(false);
        }

        internal void SetSelected(bool selected)
        {
            BackColor = selected ? Ui.Accent : Ui.Paper;
            ForeColor = selected ? Ui.OnAccent : Ui.Ink;
            FlatAppearance.BorderColor = selected ? Ui.Accent : Ui.Line;
            AccessibleDescription = selected ? "선택됨" : null;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using var brush = new SolidBrush(ForeColor);
            int unit = Math.Max(1, Math.Min(Width, Height) / 14);
            int x = Width / 2 - 4 * unit, y = Height / 2 - 4 * unit;
            if (covers)
            {
                for (int i = 0; i < 4; i++)
                    e.Graphics.FillRectangle(brush, x + i % 2 * 5 * unit, y + i / 2 * 5 * unit, 3 * unit, 3 * unit);
            }
            else
                for (int i = 0; i < 3; i++)
                {
                    e.Graphics.FillRectangle(brush, x, y + i * 3 * unit, 2 * unit, 2 * unit);
                    e.Graphics.FillRectangle(brush, x + 3 * unit, y + i * 3 * unit + unit / 2, 6 * unit, unit);
                }
        }
    }

    // The grid owns the selection in both views. Only visible covers are decoded, one at a time.
    private sealed class CoverShelf : ScrollableControl
    {
        private static readonly Color[] Colors = [Color.FromArgb(56, 82, 103), Color.FromArgb(65, 100, 94),
            Color.FromArgb(106, 79, 89), Color.FromArgb(100, 86, 67), Color.FromArgb(79, 83, 113)];
        private readonly LibraryForm owner;
        private readonly Dictionary<string, Bitmap?> thumbnails = [];
        private CancellationTokenSource images = new();
        private bool loading;
        private int focusIndex, anchor;
        private int Columns => Math.Max(1, ClientSize.Width / LogicalToDeviceUnits(152));
        private int CellWidth => ClientSize.Width / Columns;
        private int CellHeight => LogicalToDeviceUnits(238);
        private int First => Math.Max(0, -AutoScrollPosition.Y / CellHeight * Columns);
        private int End => Math.Min(owner.books.Count, First + (ClientSize.Height / CellHeight + 2) * Columns);

        internal CoverShelf(LibraryForm owner)
        {
            this.owner = owner;
            AccessibleName = "도서 표지 목록";
            AccessibleRole = AccessibleRole.List;
            SetStyle(ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
            DoubleBuffered = AutoScroll = TabStop = true;
            Dock = DockStyle.Fill;
            BackColor = Ui.Paper;
        }

        internal void RefreshBooks(bool reset)
        {
            if (reset)
            {
                ClearThumbnails();
                images = new();
            }
            if (!Visible)
                return;
            LayoutBooks();
            int index = owner.grid.Rows.GetFirstRow(DataGridViewElementStates.Selected);
            focusIndex = anchor = owner.grid.CurrentCell is { Selected: true } current ? current.RowIndex : Math.Max(0, index);
            Reveal(focusIndex);
            Invalidate();
        }

        private void LayoutBooks()
        {
            int columns = Columns;
            AutoScrollMinSize = new Size(0, ((owner.books.Count + columns - 1) / columns) * CellHeight);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (owner is not null && Visible)
                LayoutBooks();
        }

        protected override void OnScroll(ScrollEventArgs se)
        {
            base.OnScroll(se);
            Invalidate();
        }

        private void Reveal(int index)
        {
            int y = index / Columns * CellHeight;
            if (y < -AutoScrollPosition.Y)
                AutoScrollPosition = new Point(0, y);
            else if (y + CellHeight > ClientSize.Height - AutoScrollPosition.Y)
                AutoScrollPosition = new Point(0, Math.Max(0, y + CellHeight - ClientSize.Height));
        }

        private int Hit(Point p)
        {
            if (CellWidth < 1 || p.X < 0 || p.X >= Columns * CellWidth || p.Y < 0)
                return -1;
            int index = (p.Y - AutoScrollPosition.Y) / CellHeight * Columns + p.X / CellWidth;
            return index < owner.books.Count ? index : -1;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            int index = Hit(e.Location);
            if (index < 0)
                owner.grid.ClearSelection();
            else if (e.Button != MouseButtons.Right || !IsSelected(index))
                Choose(index, e.Button == MouseButtons.Right ? Keys.None : ModifierKeys);
        }

        protected override async void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left && Hit(e.Location) >= 0 && owner.active is null)
                await owner.OpenOrPreviewAsync();
        }

        protected override bool IsInputKey(Keys keyData) => (keyData & Keys.KeyCode) is
            Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown ||
            base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (owner.books.Count == 0)
                return;
            if (e.KeyData == (Keys.Control | Keys.A))
            {
                owner.grid.SelectAll();
                e.Handled = true;
                return;
            }
            int page = Columns * Math.Max(1, ClientSize.Height / CellHeight);
            int? index = e.KeyCode switch
            {
                Keys.Left => focusIndex - 1, Keys.Right => focusIndex + 1,
                Keys.Up => focusIndex - Columns, Keys.Down => focusIndex + Columns,
                Keys.PageUp => focusIndex - page, Keys.PageDown => focusIndex + page,
                Keys.Home => 0, Keys.End => owner.books.Count - 1, Keys.Space => focusIndex, _ => null
            };
            if (index is null)
                return;
            Choose(Math.Clamp(index.Value, 0, owner.books.Count - 1), e.Modifiers);
            Reveal(focusIndex);
            e.Handled = true;
        }

        private bool IsSelected(int index) =>
            (owner.grid.Rows.GetRowState(index) & DataGridViewElementStates.Selected) != 0;

        private void Choose(int index, Keys modifiers)
        {
            var grid = owner.grid;
            focusIndex = index;
            owner.binding = true;
            try
            {
                bool extend = modifiers.HasFlag(Keys.Shift);
                if (!extend)
                    anchor = index;
                if (modifiers.HasFlag(Keys.Control) && !extend)
                    grid.Rows[index].Selected = !IsSelected(index);
                else
                {
                    grid.ClearSelection();
                    grid.CurrentCell = grid[0, index];
                    for (int i = Math.Min(anchor, index); i <= Math.Max(anchor, index); i++)
                        grid.Rows[i].Selected = true;
                }
            }
            finally { owner.binding = false; }
            _ = owner.ShowDetailsAsync();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            for (int index = First; index < End; index++)
            {
                var bounds = new Rectangle(index % Columns * CellWidth, index / Columns * CellHeight + AutoScrollPosition.Y,
                    CellWidth, CellHeight);
                if (!e.ClipRectangle.IntersectsWith(bounds))
                    continue;
                var row = owner.books[index];
                bool selected = IsSelected(index);
                string status = owner.conversionStatuses.GetValueOrDefault(row.Id) ?? StatusLabel(row.Status);
                DrawBook(e.Graphics, bounds, row, status, thumbnails.GetValueOrDefault(row.Id), selected);
                if (Focused && index == focusIndex && ShowFocusCues)
                    ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(bounds, -4, -4));
            }
            if (!loading && Visible && !IsDisposed)
                _ = LoadVisibleAsync();
        }

        private void DrawBook(Graphics g, Rectangle bounds, BookRow book, string status, Bitmap? cover, bool selected)
        {
            int pad = LogicalToDeviceUnits(8);
            var tile = Rectangle.Inflate(bounds, -pad / 2, -pad / 2);
            if (selected)
            {
                using var highlight = new SolidBrush(SelectionBackground);
                g.FillRectangle(highlight, tile);
            }
            var textFlags = TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            int h = Math.Max(pad, tile.Height - 2 * Font.Height - 4 * pad);
            int w = Math.Min(Math.Max(1, tile.Width - 2 * pad), h * 7 / 10);
            var rect = new Rectangle(tile.Left + (tile.Width - w) / 2, tile.Top + pad, w, h);
            if (cover is not null)
            {
                double scale = Math.Min((double)w / cover.Width, (double)h / cover.Height);
                int width = Math.Max(1, (int)(cover.Width * scale)), height = Math.Max(1, (int)(cover.Height * scale));
                g.DrawImage(cover, rect.Left + (w - width) / 2, rect.Bottom - height, width, height);
            }
            else
            {
                using var background = new SolidBrush(SystemInformation.HighContrast ? Ui.Accent :
                    Colors[book.Id[0] % Colors.Length]);
                g.FillRectangle(background, rect);
                using var rule = new Pen(Color.FromArgb(70, Ui.OnAccent));
                g.DrawLine(rule, rect.Left + pad / 2, rect.Top, rect.Left + pad / 2, rect.Bottom);
                var face = Rectangle.Inflate(rect, -pad, -pad);
                face.Height -= 2 * Font.Height;
                string caption = book.Title;
                int suffix = caption.LastIndexOf(' ');
                if (suffix > 0 && caption.EndsWith('권') && char.IsDigit(caption[suffix + 1]))
                    caption = caption[..suffix] + "\n" + caption[(suffix + 1)..];
                TextRenderer.DrawText(g, caption, Ui.Strong, face, Ui.OnAccent,
                    textFlags | TextFormatFlags.WordBreak | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                face.Y = rect.Bottom - Font.Height - pad;
                face.Height = Font.Height;
                TextRenderer.DrawText(g, book.HasEpub ? "EPUB" : "TXT", Font, face, Ui.OnAccent,
                    textFlags | TextFormatFlags.SingleLine);
            }
            var title = new Rectangle(tile.Left, rect.Bottom + pad, tile.Width, Font.Height + 2);
            TextRenderer.DrawText(g, book.Title, Font, title, selected ? SelectionText : Ui.Ink, textFlags | TextFormatFlags.SingleLine);
            title.Offset(0, Font.Height + 3);
            TextRenderer.DrawText(g, string.IsNullOrWhiteSpace(book.Author) ? status : book.Author + " · " + status,
                Font, title, selected ? SelectionText : Ui.Muted, textFlags | TextFormatFlags.SingleLine);
        }

        private async Task LoadVisibleAsync()
        {
            loading = true;
            var token = images.Token;
            var library = owner.library;
            try
            {
                while (!token.IsCancellationRequested && Visible)
                {
                    string? id = null;
                    for (int i = First; i < End; i++)
                        if (!thumbnails.ContainsKey(owner.books[i].Id))
                        {
                            id = owner.books[i].Id;
                            break;
                        }
                    if (id is null)
                        break;
                    var thumbnail = await Task.Run(() => LoadThumbnail(library, id, token), token);
                    if (token.IsCancellationRequested)
                    {
                        thumbnail?.Dispose();
                        break;
                    }
                    if (thumbnails.Count >= Math.Max(64, End - First + 1))
                    {
                        var stale = thumbnails.Keys.First(key => !owner.rowIndexes.TryGetValue(key, out int i) ||
                            i < First || i >= End);
                        thumbnails[stale]?.Dispose();
                        thumbnails.Remove(stale);
                    }
                    thumbnails[id] = thumbnail;
                    Invalidate();
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally
            {
                loading = false;
                if (token.IsCancellationRequested && !IsDisposed)
                    Invalidate();
            }
        }

        private static Bitmap? LoadThumbnail(BookLibrary library, string id, CancellationToken token)
        {
            try
            {
                if (library.ReadCover(id, token) is not { } bytes)
                    return null;
                using var stream = new MemoryStream(bytes, writable: false);
                using var image = Image.FromStream(stream);
                double scale = Math.Min(240d / image.Width, 336d / image.Height);
                var result = new Bitmap(Math.Max(1, (int)(image.Width * scale)), Math.Max(1, (int)(image.Height * scale)));
                using var g = Graphics.FromImage(result);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(image, 0, 0, result.Width, result.Height);
                return result;
            }
            catch (Exception ex) when (IsOperationalError(ex) || ex is OutOfMemoryException or System.Runtime.InteropServices.ExternalException)
            {
                return null;
            }
        }

        private void ClearThumbnails()
        {
            images.Cancel();
            images.Dispose();
            foreach (var item in thumbnails.Values)
                item?.Dispose();
            thumbnails.Clear();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed)
                ClearThumbnails();
            base.Dispose(disposing);
        }
    }
}
