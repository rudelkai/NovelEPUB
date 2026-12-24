using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace NovelEpub.WinForms;

internal sealed partial class ReaderCanvas
{
    private readonly System.Windows.Forms.Timer animation = new() { Interval = 15 };
    private readonly Stopwatch elapsed = new();
    private Bitmap? previous;
    private TurnEffect effect;
    private bool spread, wasSpread;
    private int direction, duration;

    [DllImport("user32.dll")]
    private static extern bool SystemParametersInfo(uint action, uint parameter, out int value, uint flags);

    private static bool MotionEnabled()
    {
        const uint getClientAreaAnimation = 0x1042;
        return SystemParametersInfo(getClientAreaAnimation, 0, out int enabled, 0) && enabled != 0;
    }

    private void AcceptFrame(Bitmap next, int sign, ReaderOptions options, bool two)
    {
        FinishTurn();
        var old = frame;
        frame = next;
        spread = two && wasSpread && !options.OneAtTime;
        wasSpread = two;
        // At most two opaque frames, including the destination. Skip animation above 96 MiB.
        if (sign != 0 && old != null && old.Size == next.Size && options.Effect != TurnEffect.None &&
            (long)next.Width * next.Height * 8 <= 96L * 1024 * 1024 && MotionEnabled())
        {
            previous = old;
            direction = sign;
            effect = options.Effect;
            duration = Math.Clamp(options.Duration, 80, 500);
            elapsed.Restart();
            animation.Start();
        }
        else old?.Dispose();
        Invalidate();
    }

    internal void FinishTurn()
    {
        if (previous == null) return;
        animation.Stop();
        previous.Dispose();
        previous = null;
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        FinishTurn();
        base.OnResize(e);
    }

    private bool PaintTransition(Graphics g)
    {
        if (previous == null || frame == null) return false;
        float t = elapsed.ElapsedMilliseconds / (float)duration;
        if (t >= 1 || ClientSize != frame.Size) { FinishTurn(); return false; }
        var state = g.Save();
        long start = Stopwatch.GetTimestamp();
        try
        {
            PaintTurn(g, previous, frame, effect, direction, spread, t * t * (3 - 2 * t));
            if (Stopwatch.GetElapsedTime(start).TotalMilliseconds < 50) return true;
        }
        catch (Exception ex) when (ex is ExternalException or ArgumentException or OutOfMemoryException) { }
        finally { g.Restore(state); }
        FinishTurn();
        return false;
    }

    internal static void PaintTurn(Graphics g, Bitmap before, Bitmap after, TurnEffect mode, int sign, bool two, float t)
    {
        int w = after.Width, h = after.Height;
        int offset = (int)Math.Round(w * t);
        if (t >= 1 || mode == TurnEffect.None) { g.DrawImageUnscaled(after, 0, 0); return; }
        if (t <= 0) { g.DrawImageUnscaled(before, 0, 0); return; }
        switch (mode)
        {
            case TurnEffect.Slide:
                g.DrawImageUnscaled(before, -sign * offset, 0);
                g.DrawImageUnscaled(after, sign * (w - offset), 0);
                break;
            case TurnEffect.Cover:
                g.DrawImageUnscaled(sign > 0 ? before : after, 0, 0);
                g.DrawImageUnscaled(sign > 0 ? after : before, sign > 0 ? w - offset : offset, 0);
                break;
            case TurnEffect.Fade:
                g.DrawImageUnscaled(before, 0, 0);
                using (var attributes = new ImageAttributes())
                {
                    attributes.SetColorMatrix(new ColorMatrix { Matrix33 = t });
                    g.DrawImage(after, new Rectangle(0, 0, w, h), 0, 0, w, h, GraphicsUnit.Pixel, attributes);
                }
                break;
            case TurnEffect.Paper:
                DrawLeaf(g, before, after, sign, two, t);
                break;
        }
    }

    private static void DrawLeaf(Graphics g, Bitmap before, Bitmap after, int sign, bool two, float t)
    {
        int width = after.Width, height = after.Height;
        bool front = !two ? sign > 0 : t < .5f;
        // In a spread, only the leaf turns. The other two faces remain flat.
        int side = two ? (front ? sign : -sign) : 1;
        int spine = two ? width / 2 : 0;
        int length = side == 1 ? width - spine : spine;
        float angle = MathF.PI * (two ? t : (front ? t : 1 - t) * .5f);
        float projection = Math.Abs(MathF.Cos(angle)), lift = MathF.Sin(angle);
        var leaf = front ? before : after;
        g.DrawImageUnscaled(two || front ? after : before, 0, 0);
        if (two)
        {
            int x = sign > 0 ? 0 : spine;
            var fixedPart = new Rectangle(x, 0, sign > 0 ? spine : width - spine, height);
            g.DrawImage(before, fixedPart, fixedPart, GraphicsUnit.Pixel);
        }
        int edge = spine + side * (int)Math.Round(length * projection);
        int shadow = Math.Max(2, (int)(length * .06f * lift));
        var rect = new Rectangle(side == 1 ? edge : edge - shadow, 0, shadow, height);
        var shade = Color.FromArgb((int)(80 * lift), Color.Black);
        using (var brush = new LinearGradientBrush(rect, side == 1 ? shade : Color.Transparent,
                   side == 1 ? Color.Transparent : shade, 0f))
            g.FillRectangle(brush, rect);
        if (edge == spine) return;
        // Cylindrical bend increases towards the free edge, keeping the binding still.
        int strips = Math.Min(32, length);
        int last = spine;
        g.InterpolationMode = InterpolationMode.Bilinear;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        for (int i = 1; i <= strips; i++)
        {
            float u = i / (float)strips;
            float curved = u + lift * .1f * MathF.Sin(MathF.PI * u);
            int x = spine + (int)Math.Round((edge - spine) * curved);
            if (x == last) continue;
            int rise = (int)(height * .036f * u * u * lift);
            int source = spine + side * length * (i - 1) / strips;
            int end = spine + side * length * i / strips;
            g.DrawImage(leaf, new Rectangle(Math.Min(last, x), -rise, Math.Abs(x - last), height + 2 * rise),
                new Rectangle(Math.Min(source, end), 0, Math.Abs(end - source), height), GraphicsUnit.Pixel);
            last = x;
        }
        var face = new Rectangle(Math.Min(spine, edge), 0, Math.Abs(edge - spine), height);
        using var gradient = new LinearGradientBrush(face, side == 1 ? shade : Color.Transparent,
            side == 1 ? Color.Transparent : shade, 0f);
        g.FillRectangle(gradient, face);
    }
}
