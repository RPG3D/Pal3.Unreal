using Pal3.Game;
using Pal.UI;
using Pal3.Game.Dev;
using Pal3.Game.GameSystems.Dialogue;
using UnrealSharp.Engine;
using PalUnreal.UI;
using UnrealSharp.UMG;

namespace ManagedPalUnreal
{
    internal sealed class Pal3DialogueChoices : IDisposable
    {
        private IReadOnlyList<string>? _choices;
        private PalWidget? _widget;
        private int _page;
        private int _pageSize;

        public void Tick(APlayerController pc)
        {
            var choices = DialoguePresentation.Choices;
            if (!ReferenceEquals(choices, _choices))
            {
                _choices = choices;
                _page = 0;
                if (choices.Count == 0)
                {
                    if (_widget == null) return;
                    Dispose();
                    pc.ShowMouseCursor = false;
                    WidgetLibrary.SetInputMode_GameOnly(pc, flushInput: true);
                    return;
                }
                double scale = UWidgetLayoutLibrary.ViewportScale;
                _pageSize = Pal3ChoiceLayout.PageSize(choices.Count, scale > 0 ? UWidgetLayoutLibrary.ViewportSize.Y / scale : 0,
                    DialoguePresentation.ChoicePrompt.Length > 0);
                Show(choices, 0);
            }

            if (_widget == null) return;
            string id = Pal3UiLayout.ConsumeClick(_widget);
            if (id == "previous" && _page > 0)
            {
                Show(choices, _page - 1);
            }
            else if (id == "next" && (_page + 1) * _pageSize < choices.Count)
            {
                Show(choices, _page + 1);
            }
            else if (int.TryParse(id, out int index))
            {
                Pal3Boot.Game.Story.Dialogue.TryChoose(index);
            }
        }

        private void Show(IReadOnlyList<string> choices, int page)
        {
            string layout = Pal3ChoiceLayout.Build(choices, page, _pageSize, DialoguePresentation.ChoicePrompt.Length > 0);
            var widget = PalWidget.CreateJsonWidget(layout, 110);
            if (widget == null)
            {
                UnrealSharp.Log.UnrealLogger.LogError("Pal3", "Unable to display the PAL3 dialogue choices widget.");
                return;
            }
            Dispose();
            _widget = widget;
            _page = page;
        }

        public void Dispose()
        {
            if (_widget != null) PalWidget.RemoveJsonWidget(_widget);
            _widget = null;
        }
    }
}
