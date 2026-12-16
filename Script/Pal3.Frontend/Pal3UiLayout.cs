using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.SlateCore;
using UnrealSharp.UMG;
using UnrealSharp.Core;
using UnrealSharp.Engine;

namespace ManagedSharpDemo
{
    internal static class Pal3UiLayout
    {
        public static string ConsumeClick(URuntimeJsonWidget widget) =>
            widget.ConsumeClickedButton(out var id) ? id.ToString().ToLowerInvariant() : string.Empty;

        public static void ConfigureMenuScroll(URuntimeJsonWidget widget)
        {
            if (widget.WidgetTree.RootWidget is not UCanvasPanel root ||
                root.GetChildAt(0) is not UBorder { Content: UCanvasPanel panel } ||
                panel.GetChildAt(1) is not UScrollBox scroll ||
                scroll.GetChildAt(0) is not UCanvasPanel rows)
                return;

            scroll.AlwaysShowScrollbar = true;
            for (int i = 0; i < rows.ChildrenCount; i++)
            {
                // Let the scroll box capture a swipe that starts on a button.
                if (rows.GetChildAt(i) is UButton row) row.TouchMethod = EButtonTouchMethod.PreciseTap;
            }
        }

        public static URuntimeJsonWidget Create(string name, int zOrder, bool interactive = false, string? overridePath = null)
        {
            string path = string.IsNullOrWhiteSpace(overridePath)
                ? $"Script/Pal3.Frontend/Layouts/{name}.json"
                : overridePath;
            return URuntimeJsonWidgetLibrary.CreateJsonWidgetFromFile(path, zOrder, interactive);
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

        public static void Set(URuntimeJsonWidget widget, string id, string key, string nativeText,
            params FFormatArgumentData[] arguments)
        {
            using var value = arguments.Length == 0 ? Get(key, nativeText) : Format(key, nativeText, arguments);
            widget.SetElementTextValue(id, value);
        }
    }
}
