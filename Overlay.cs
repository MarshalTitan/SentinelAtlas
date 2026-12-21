using System.Numerics;
using Dalamud.Bindings.ImGui;
using SentinelCore.UI;
using static SentinelCore.UI.Obsidian;

namespace SentinelAtlas;

internal sealed partial class Feature
{
    private bool overlayFirst = true, lastMini;
    private long overlayRefreshAt;
    private readonly List<(string Name, string Time)> pins = new(4);
    private float lastScale;
    private Vector2 lastExtent;

    public void ExtraDraw()
    {
        if (Book is not { Overlay: true } j || (player != null && !Live))
        {
            overlayFirst = true;
            return;
        }
        using var style = ObsidianStyle.Push(settings.Design, Fonts);
        var scale = Math.Clamp(ObsidianStyle.Scale, .5f, 4f);
        var viewport = ImGui.GetMainViewport();
        var extent = viewport.Size;
        if (extent.X < 1 || extent.Y < 1) extent = ImGui.GetIO().DisplaySize;
        if (extent.X < 1 || extent.Y < 1) return;
        var origin = viewport.Pos;
        bool mini = j.OverlayMinimized;
        var min = Vector2.Min(extent, new Vector2(342, mini ? SentinelFloating.HeaderHeight : 107) * scale);
        var max = mini ? new Vector2(extent.X, min.Y) : extent;
        var size = Vector2.Clamp(new Vector2(float.IsFinite(j.OverlayWidth) ? j.OverlayWidth : 430,
            float.IsFinite(j.OverlayHeight) ? j.OverlayHeight : 237) * scale, min, max);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, min);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        try
        {
            ImGui.SetNextWindowSizeConstraints(min, max);
            if (overlayFirst || lastScale != scale || lastMini != mini || lastExtent != extent)
            {
                // Preserve the original persisted pixel offset. Store expanded dimensions
                // in logical units and restore them after minimizing or changing scale.
                var pos = new Vector2(float.IsFinite(j.X) ? j.X : 54, float.IsFinite(j.Y) ? j.Y : 136);
                ImGui.SetNextWindowPos(origin + Vector2.Clamp(pos, Vector2.Zero, extent - size), ImGuiCond.Always);
                ImGui.SetNextWindowSize(size, ImGuiCond.Always);
                overlayFirst = false;
                lastScale = scale;
                lastMini = mini;
                lastExtent = extent;
            }

            var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoCollapse |
                ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoBackground |
                ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoMove;
            if (j.Locked) flags |= ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoResize;
            if (mini) flags |= ImGuiWindowFlags.NoResize;
            bool visible = ImGui.Begin("##SentinelAtlasPins", flags);
            try
            {
                if (!visible) return;
                var opacity = SentinelWindowOpacity.Normalize(j.OverlayOpacity ?? settings.Opacity);
                if (j.OverlayOpacity != opacity) { j.OverlayOpacity = opacity; SaveSoon(); }
                SentinelFloating.Draw("Pinned discoveries", ObsidianIcon.Map, scale,
                    new(opacity, value => { j.OverlayOpacity = value; SaveSoon(); }, SaveSoon), mini,
                    () => { j.OverlayMinimized = !mini; SaveSoon(); },
                    () => { j.Overlay = false; SaveSoon(); },
                    body => DrawPins(body, j), SentinelCore.UI.Appearance.Resolve(settings.Theme) == Theme, j.Locked);
                var actual = ImGui.GetWindowSize();
                var offset = ImGui.GetWindowPos() - origin;
                var location = Vector2.Clamp(offset, Vector2.Zero, Vector2.Max(Vector2.Zero, extent - actual));
                if (!ImGui.IsMouseDown(ImGuiMouseButton.Left) && location != offset)
                    ImGui.SetWindowPos(origin + location);
                var logical = actual / scale;
                if (j.X != location.X || j.Y != location.Y ||
                    (!mini && (Math.Abs(j.OverlayWidth - logical.X) > 1 / scale ||
                        Math.Abs(j.OverlayHeight - logical.Y) > 1 / scale)))
                {
                    j.X = location.X; j.Y = location.Y;
                    if (!mini) { j.OverlayWidth = logical.X; j.OverlayHeight = logical.Y; }
                    SaveSoon();
                }
            }
            finally { ImGui.End(); }
        }
        finally { ImGui.PopStyleVar(3); }
    }

    private void DrawPins(ObsidianCanvas c, Journal j)
    {
        var ms = Environment.TickCount64;
        if (ms >= overlayRefreshAt)
        {
            overlayRefreshAt = ms + 1000;
            pins.Clear();
            foreach (var row in Pinned(j))
                if (atlas.Status(row, j) != State.Complete)
                    pins.Add((row.Name, row.At?.Coords ?? atlas.Zones[row.Zone].Name));
        }
        uint accent = SentinelCore.UI.Appearance.Resolve(settings.Theme) == Theme ? Mint : Blue;
        int first = Math.Max(0, (int)(ImGui.GetScrollY() / c.Scale / 45) - 1);
        int end = Math.Min(pins.Count, first + (int)(c.Height / 45) + 4);
        for (int i = first; i < end; i++)
        {
            float y = 25 + 45 * i;
            if (i > 0) c.Line(14, y - 22, c.Width - 14, y - 22, Rule, 1, .5f);
            c.Dot(17, y, 3, accent);
            c.Text(pins[i].Name, 31, y, 17, c.Width - 169, Ink, true);
            c.Text(pins[i].Time, c.Width - 133, y, 17, 117, accent, align: 1);
        }
        if (pins.Count == 0) c.Text("No pending pins", 18, 25, 17, c.Width - 36, Silver);
        c.Cursor(0, 0);
        ImGui.Dummy(new Vector2(1, (Math.Max(1, pins.Count) * 45 + 5) * c.Scale));
    }
}
