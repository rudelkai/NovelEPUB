namespace NovelEpub.WinForms;

// Store offsets relative to the working area, including on displays left of the primary.
internal sealed record WindowPlacement(string Display, int Left, int Top, int Width, int Height,
    int Dpi, bool Maximized)
{
    internal static WindowPlacement Capture(Form form, bool wasMaximized)
    {
        var state = form.WindowState;
        var bounds = state == FormWindowState.Normal ? form.Bounds : form.RestoreBounds;
        var screen = state == FormWindowState.Minimized ? Screen.FromRectangle(bounds) : Screen.FromControl(form);
        return new(screen.DeviceName, bounds.Left - screen.WorkingArea.Left, bounds.Top - screen.WorkingArea.Top,
            bounds.Width, bounds.Height, form.DeviceDpi,
            state == FormWindowState.Maximized || state == FormWindowState.Minimized && wasMaximized);
    }

    internal Screen Target(Screen fallback) =>
        Screen.AllScreens.FirstOrDefault(s => string.Equals(s.DeviceName, Display, StringComparison.OrdinalIgnoreCase)) ?? fallback;

    // Call after handle creation so that the target monitor's DPI is available.
    internal void Restore(Form form, Screen target)
    {
        var area = target.WorkingArea;
        form.MinimumSize = new Size(Math.Min(form.MinimumSize.Width, area.Width), Math.Min(form.MinimumSize.Height, area.Height));
        form.Bounds = Fit(area, form.MinimumSize, form.DeviceDpi);
        form.WindowState = Maximized ? FormWindowState.Maximized : FormWindowState.Normal;
    }

    internal Rectangle Fit(Rectangle area, Size minimum, int dpi)
    {
        int Scale(int value) => (int)Math.Clamp(Math.Round(value * (double)dpi / Math.Clamp(Dpi, 48, 960)),
            int.MinValue, int.MaxValue);
        int width = Math.Clamp(Scale(Width), Math.Min(minimum.Width, area.Width), area.Width);
        int height = Math.Clamp(Scale(Height), Math.Min(minimum.Height, area.Height), area.Height);
        return new Rectangle(area.Left + Math.Clamp(Scale(Left), 0, area.Width - width),
            area.Top + Math.Clamp(Scale(Top), 0, area.Height - height), width, height);
    }
}
