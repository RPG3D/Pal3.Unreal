using System.Text.Json;
using GameHost.Contracts;
using Pal.UI;
using Pal.UI.Frontend;
using PalUiFramework.Null;

namespace DotNetPal.Cli;

internal static class NullUiCommand
{
    public static int Run(string[] args)
    {
        bool list = args.FirstOrDefault() == "--list";
        int count = 0;
        bool invalid = list
            ? args.Length != 2 || !int.TryParse(args[1], out count) || count < 1
            : args.Length > 1;
        if (invalid || args.FirstOrDefault() is "--help" or "-h")
        {
            Console.WriteLine("nullui [path/to/GameLauncher.json | --list COUNT]");
            return invalid ? 2 : 0;
        }
        try
        {
            using var host = new NullUi();
            if (list)
            {
                ProbeList(host, count);
                Require(host.Count == 0, "list page leaked");
            }
            else if (args.Length == 0)
            {
                var layouts = typeof(SharedLayouts).Assembly;
                int pages = 0;
                foreach (var name in layouts.GetManifestResourceNames().Order(StringComparer.Ordinal))
                {
                    if (!name.StartsWith("Pal.UiLayouts.", StringComparison.Ordinal) || !name.EndsWith(".json")) continue;
                    using var stream = layouts.GetManifestResourceStream(name)!;
                    using var json = JsonDocument.Parse(stream);
                    if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("root", out _))
                        continue;
                    using var page = host.Mount(json.RootElement.GetRawText());
                    pages++;
                }
                Require(pages > 0 && host.Count == 0, "empty or leaked layout set");
                Console.WriteLine($"ok: {pages} embedded layouts, live={host.Count}");
            }
            else
            {
                var games = GameCatalogReader.ReadDefault();
                var catalog = LauncherLayout.BindGames(File.ReadAllText(args[0]), games, g => g.Id, g => g.Title);
                foreach (var (width, height) in new[] { (1280, 720), (1920, 1080), (2520, 1080) })
                {
                    host.Viewport = new System.Numerics.Vector2(width, height);
                    using var launcher = host.Mount(InkLauncher.Compose(catalog));
                    string? clipboard = null;
                    using var presenter = new LauncherPresenter(launcher.Document, json => host.Mount(json),
                        text => clipboard = text, LauncherPlatform.Desktop, "DotNetPal", "local");
                    presenter.Refresh(games[0].Id, null, false);
                    launcher.Document.Clicked += id => presenter.HandleSharedAction(id);
                    bool themed = launcher.Document.Layout.Elements.ContainsKey("host_theme");
                    void ToggleTheme()
                    {
                        bool before = presenter.IsNight;
                        Require(launcher.Press("host_theme"), "cannot switch theme");
                        // The ink launcher fades over 2.6 seconds and can start at night.
                        for (int i=0; i<30; i++) presenter.Tick(.1f);
                        Require(before != presenter.IsNight && launcher.PaletteWrites > 0, "theme did not reach launcher");
                    }
                    if (themed)
                    {
                        if (presenter.IsNight) ToggleTheme();
                        ToggleTheme();
                    }
                    Require(launcher.Press("host_help") && host.Count == 2, "help missing");
                    var help = host.Top!;
                    if (themed) Require(help.PaletteWrites > 0, "help did not inherit theme");
                    host.FlushLayout();
                    int measurements = help.TextMeasures;
                    Require(!launcher.Press("host_start"), "modal leaked input");
                    Require(help.Press("host_help_switch") && help.Press("host_help_copy") &&
                        clipboard?.Contains("HouseArrest") == true, "help switch or copy failed");
                    host.FlushLayout();
                    Require(help.TextMeasures > measurements && host.FlushLayout() == 0,
                        "caption change did not settle");
                    help.ScrollScrollBoxBy("host_help_scroll", 80);
                    host.Viewport = new System.Numerics.Vector2(800, 450);
                    Require(host.FlushLayout() > 0 && host.FlushLayout() == 0 &&
                        help.Document.TryGetPlacement("host_help_copy", out var button) &&
                        button.Position.Y + button.Size.Y <= 450.001f &&
                        help.Text("host_help_text") == clipboard && help.ScrollOffset("host_help_scroll") == 80,
                        "resize lost the help layout or contents");
                    Require(help.Press("host_help_close") && host.Top == launcher, "close failed");
                    if (themed) ToggleTheme();
                    Require(launcher.Press("host_start"), "launcher did not recover input");
                }
                Require(host.Count == 0, "leaked launcher");
                Console.WriteLine($"ok: {games.Count} games, 3 viewport sizes, resize, modal and copy, live={host.Count}");
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("nullui: " + ex.Message);
            return 1;
        }
    }

    private static void ProbeList(NullUi host, int count)
    {
        const string id = "save_slots";
        using var page = host.Mount(SharedLayouts.BuildSaveMenu(1920, 1080, count - 1));
        int reads = 0;
        var list = page.Document.BindList(id, count, index => { reads++; return index; },
            index => $"slot_{index}", (row, index) => page.Document.SetText(row, $"Slot {index}"));
        int initial = reads;
        Require(initial == Math.Min(list.Capacity, count), "unexpected initial reads");
        list.EnsureVisible(count - 1);
        int jumped = reads - initial;
        string action = $"slot_{count - 1}";
        string? button = page.Document.RowForAction(id, action);
        Require(button != null && page.Press(button), "last row unavailable");
        list.ScrollTo(0);
        Require(page.Document.TryConsumeClick(out var result) && result == action, "wrong action after recycling");
        Require(jumped <= list.Capacity && reads <= initial + 2 * list.Capacity, "window read budget exceeded");
        Console.WriteLine($"ok: items={count} pool={list.Capacity} initialReads={initial} jumpReads={jumped} " +
            $"totalReads={reads} click={result}");
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }
}
