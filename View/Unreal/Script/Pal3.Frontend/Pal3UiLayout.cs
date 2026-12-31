using UnrealSharp.RuntimeWidgetLayout;
using PalUnreal.UI;
using UnrealSharp.SlateCore;
using UnrealSharp.UMG;
using UnrealSharp.Core;
using UnrealSharp.Engine;

namespace ManagedPalUnreal
{
    internal static class Pal3UiLayout
    {
        public static string ConsumeClick(PalWidget widget) =>
            widget.ConsumeClickedButton(out var id) ? id.ToString().ToLowerInvariant() : string.Empty;

        public static void ConfigureMenuScroll(PalWidget widget)
        {
            foreach (var node in widget.Document.Layout.Elements.Values)
            {
                if (node.Kind != PalUiFramework.UiKind.ScrollBox || widget.Native<UScrollBox>(node.Id) is not { } scroll)
                    continue;

                scroll.AlwaysShowScrollbar = true;
                // Let the scroll box capture a swipe that starts on a row button.
                foreach (var child in node.Children) ConfigureRows(child);
            }

            void ConfigureRows(PalUiFramework.UiNode node)
            {
                if (node.Kind == PalUiFramework.UiKind.Button && widget.Native<UButton>(node.Id) is { } row)
                    row.TouchMethod = EButtonTouchMethod.PreciseTap;
                foreach (var child in node.Children) ConfigureRows(child);
            }
        }

        public static PalWidget Create(string name, int zOrder, bool interactive = false, string? overridePath = null)
        {
            string path = string.IsNullOrWhiteSpace(overridePath)
                ? $"Script/Pal3.Frontend/Layouts/{name}.json"
                : overridePath;
            return PalWidget.CreateJsonWidgetFromFile(path, zOrder, interactive);
        }
    }

    internal static class Pal3UiText
    {
        public static FText Get(string key, string nativeText) =>
            URuntimeJsonWidgetLibrary.GetLocalizedText(key, nativeText);

        public static FText Format(string key, string nativeText, params FFormatArgumentData[] arguments)
        {
            using var pattern = Get(key, nativeText);
            return TextLibrary.Format(pattern, arguments);
        }

        public static FFormatArgumentData Text(string name, FText value) => new()
        {
            ArgumentName = name,
            ArgumentValueType = EFormatArgumentType.Text,
            ArgumentValue = value
        };

        public static FFormatArgumentData Number(string name, int value) => new()
        {
            ArgumentName = name,
            ArgumentValueType = EFormatArgumentType.Int,
            ArgumentValue = FText.None,
            ArgumentValueInt = value
        };

        public static void Set(PalWidget widget, string id, string key, string nativeText,
            params FFormatArgumentData[] arguments)
        {
            using var value = arguments.Length == 0 ? Get(key, nativeText) : Format(key, nativeText, arguments);
            widget.SetElementTextValue(id, value);
        }
    }
}
