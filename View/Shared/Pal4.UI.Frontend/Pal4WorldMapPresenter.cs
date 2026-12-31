using PalUiFramework;
using System;
using System.Collections.Generic;
using Pal.UI.Frontend;
using Pal4.Core.UI;
using Pal4.Core.Game;

namespace Pal4.UI.Frontend;

/// <summary>One world map interaction per open page. Atlas uploads stay in the engine adapters.</summary>
public sealed class Pal4WorldMapPresenter
{
    private readonly UiDocument _view;
    private readonly Dictionary<string, string?> _destinations = new(StringComparer.OrdinalIgnoreCase);
    private int _revision = -1;
    public string? PendingDestination { get; private set; }

    public Pal4WorldMapPresenter(UiDocument view, IEnumerable<Pal4MenuButtonPlacement> buttons)
    {
        _view = view;
        foreach (var button in buttons)
            _destinations.Add("wm_" + button.Id, Pal4WorldMapLayout.TryGetDestination(button.Normal.Image, out var destination)
                ? destination : null);
        view.SetOrder(Pal4WorldMapLayout.CloseButtonId, 5);
        foreach (var id in Pal4WorldMapLayout.ConfirmElementIds)
        {
            view.SetVisible(id, false);
            view.SetOrder(id, 10);
        }
    }

    private static bool Unlocked(Pal4GameSession game, string? destination) =>
        destination != null && game.WorldMapStates.TryGetValue(destination, out int state) && state > 0;

    private void Refresh(Pal4GameSession game)
    {
        if (_revision == game.WorldMapRevision) return;
        _revision = game.WorldMapRevision;
        foreach (var pair in _destinations)
        {
            bool enabled = Unlocked(game, pair.Value);
            _view.SetButtonEnabled(pair.Key, enabled);
            _view.SetOrder(pair.Key, enabled ? 1 : 0);
        }
        if (PendingDestination != null && !Unlocked(game, PendingDestination)) HideConfirm();
    }

    public void Tick(Pal4GameSession game)
    {
        if (!game.WorldMapOpen) return;
        Refresh(game);
        while (game.WorldMapOpen && _view.TryConsumeClick(out var action))
            HandleAction(game, action);
    }

    public void HideConfirm()
    {
        if (PendingDestination == null) return;
        PendingDestination = null;
        foreach (var id in Pal4WorldMapLayout.ConfirmElementIds) _view.SetVisible(id, false);
        _view.ClearClicks();
    }

    public string HandleAction(Pal4GameSession game, string action)
    {
        if (!game.WorldMapOpen || string.IsNullOrWhiteSpace(action)) return "ignored";
        action = action.Trim().ToLowerInvariant();
        if (action == Pal4WorldMapLayout.ConfirmNoId)
        {
            HideConfirm();
            return "ok";
        }
        if (PendingDestination is { } pending)
        {
            if (action != Pal4WorldMapLayout.ConfirmYesId) return "ignored";
            HideConfirm();
            if (!Unlocked(game, pending)) return "locked";
            return game.SelectWorldMapDestination(pending) ? "ok" : "rejected";
        }
        if (action == Pal4WorldMapLayout.ConfirmYesId) return "ignored";
        if (action == Pal4WorldMapLayout.CloseButtonId)
        {
            game.CloseWorldMap();
            return "ok";
        }
        if (!_destinations.TryGetValue(action, out string? destination)) return "unknown";
        if (destination == null) return "ignored";
        if (!Unlocked(game, destination)) return "locked";
        PendingDestination = destination;
        string title = Pal4WorldMapLayout.TitleForDestination(destination) ?? destination;
        _view.SetText(Pal4WorldMapLayout.ConfirmTextId, $"是否御剑前往【{title}】？");
        foreach (var id in Pal4WorldMapLayout.ConfirmElementIds) _view.SetVisible(id, true);
        _view.ClearClicks();
        return "confirm";
    }
}
