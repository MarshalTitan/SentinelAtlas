using System.Numerics;
using Dalamud.Bindings.ImGui;
using SentinelCore.UI;

namespace SentinelAtlas;

internal static class SurfaceTests
{
    public static unsafe void Run()
    {
        var ctx = ImGui.CreateContext();
        var count = 0;
        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.LogFilename = null;
            io.DeltaTime = 1 / 60f;
            io.Fonts.AddFontDefault();
            if (!io.Fonts.Build()) throw new InvalidOperationException("Font build");
            var options = new Settings();
            using var feature = Demo.Create(options);
            using var panel = new SentinelPanel(options, "Sentinel Atlas", feature.Pages, () => { }, feature.Draw) { Open = true };
            foreach (var (width, height, scale) in new[] { (1920, 1080, 1f), (2560, 1440, 1.25f), (3840, 2160, 2f) })
                foreach (var theme in ThemeSpec.BuiltIns.Append(ThemeSpec.BuiltIns[2] with { Accent = 0xffbb88 }))
                    foreach (var size in new[] { .85f, 1f, 1.35f })
                    {
                        io.DisplaySize = new Vector2(width, height);
                        io.FontGlobalScale = scale;
                        panel.Open = false;
                        options.Width = size == 1f ? 1506 : 720;
                        options.Height = size == 1f ? 974 : 520;
                        options.Design.TextScale = size;
                        options.Theme = Math.Min(Obsidian.Theme, (int)theme.Kind);
                        using var preview = Appearance.Preview(theme);
                        panel.Open = true;
                        for (int page = 0; page <= feature.Pages.Length + 1; page++)
                        {
                            options.Page = Math.Min(page, feature.Pages.Length);
                            options.Minimized = page > feature.Pages.Length;
                            for (int pass = 0; pass < 2; pass++)
                            {
                                feature.GridView=pass==1;
                                ImGui.NewFrame();
                                var stacks = (ctx.StyleVarStack.Size, ctx.ColorStack.Size, ctx.FontStack.Size, ctx.CurrentWindowStack.Size);
                                panel.Draw();
                                feature.Book!.Overlay=true;
                                feature.Book.OverlayMinimized=page>feature.Pages.Length;
                                feature.ExtraDraw();
                                if (stacks != (ctx.StyleVarStack.Size, ctx.ColorStack.Size, ctx.FontStack.Size, ctx.CurrentWindowStack.Size))
                                    throw new Exception($"Unbalanced page {page}");
                                ImGui.Render();
                                if (ImGui.GetDrawData().TotalVtxCount < 10) throw new Exception($"Empty window on {page}");
                            }
                            count++;
                        }
                    }
            options.Minimized = false;
            options.Theme = 2;
            options.Page = 0;
            foreach (var id in new ulong[] { 0, 2, 1 })
            {
                feature.SelectCharacter(id);
                for (int p = 0; p < feature.Pages.Length; ++p)
                {
                    options.Page = p;
                    ImGui.NewFrame();
                    var before = (ctx.ColorStack.Size, ctx.CurrentWindowStack.Size, ctx.FontStack.Size);
                    panel.Draw();
                    if (before != (ctx.ColorStack.Size, ctx.CurrentWindowStack.Size, ctx.FontStack.Size)) throw new Exception("Character switch stack leak");
                    ImGui.Render();
                    if (ImGui.GetDrawData().TotalVtxCount < 10) throw new Exception("Empty state");
                }
            }
            Console.WriteLine("PASS Logged out, new character and restored session pages");
        }
        finally { ImGui.DestroyContext(ctx); }
        Console.WriteLine($"PASS {count} native page, minimize, resolution, text and theme combinations across {ThemeSpec.BuiltIns.Count} presets.");
    }
}
