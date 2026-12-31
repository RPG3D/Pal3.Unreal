using Pal3.Game.State;
using System.Text.Json.Nodes;

namespace ManagedPalUnreal;

internal static class Pal3SaveMenuLayout
{
    public static readonly string Json = Pal.UI.Frontend.MenuLayouts.Pal3Saves(SaveManager.ManualSlotCount);
}

internal static class Pal3TravelMenuLayout
{
    public static string Build(string title, IReadOnlyList<(string Id, string Label)> destinations,
        string backId, string backLabel, string emptyText, JsonObject keyActions) =>
        Pal.UI.Frontend.MenuLayouts.Travel(title, destinations, backId, backLabel, emptyText, keyActions);
}
