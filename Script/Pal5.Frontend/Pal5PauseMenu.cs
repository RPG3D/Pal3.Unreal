namespace ManagedSharpDemo;

using System.Text.Json.Nodes;
using UnrealSharp;
using UnrealSharp.Core;
using UnrealSharp.CoreUObject;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.UMG;

/// <summary>
/// In-game pause/settings overlay. This is the project's own UI (same route
/// as PAL4): JSON canvas + C# actions, with no native widget assets.
/// </summary>
internal sealed class Pal5PauseMenu : IDisposable
{
    public const string Resume = "pause_resume";
    public const string AutoStory = "pause_auto_story";
    public const string OpenSettings = "pause_settings";
    public const string Back = "pause_back";
    public const string Launcher = "pause_launcher";
    public const string Quit = "pause_quit";
    public const string MusicDown = "vol_music_down";
    public const string MusicUp = "vol_music_up";
    public const string VoiceDown = "vol_voice_down";
    public const string VoiceUp = "vol_voice_up";

    private Pal5PauseMenu(URuntimeJsonWidget widget) => Widget = widget;

    public URuntimeJsonWidget Widget { get; }

    public static Pal5PauseMenu? Create(float musicGain, float voiceGain, double viewportWidth, bool autoStory)
    {
        double viewportScale = Math.Max(0.001, UWidgetLayoutLibrary.ViewportScale);
        float scale = Math.Clamp((float)(viewportWidth / viewportScale) / 1280f, 0.7f, 2f);
        float panelWidth = 560f * scale;
        float panelHeight = 440f * scale;

        var main = new JsonArray
        {
            Text("pause_title", "暂  停", 36f * scale, 0, 24f * scale, panelWidth,
                32f * scale, new JsonArray(0.95, 0.86, 0.64, 1), "center"),
        };
        AddMenuButton(main, Resume, "继续游戏", 90f * scale, 46f * scale, scale);
        AddMenuButton(main, OpenSettings, "声音设置", 156f * scale, 46f * scale, scale);
        AddMenuButton(main, AutoStory, autoStory ? "自动剧情（调试） 开" : "自动剧情（调试） 关", 222f * scale, 46f * scale, scale);
        AddMenuButton(main, Launcher, "返回启动器", 288f * scale, 46f * scale, scale);
        AddMenuButton(main, Quit, "退出游戏", 354f * scale, 46f * scale, scale);

        var settings = new JsonArray
        {
            Text("settings_title", "声音设置", 32f * scale, 0, 22f * scale, panelWidth,
                30f * scale, new JsonArray(0.95, 0.86, 0.64, 1), "center"),
            Text("vol_music_label", "音乐音量", 24f * scale, 60f * scale, 116f * scale,
                180f * scale, 22f * scale, new JsonArray(0.9, 0.9, 0.84, 1), "left"),
            Text("vol_music_value", FormatGain(musicGain), 24f * scale, 250f * scale,
                116f * scale, 90f * scale, 22f * scale,
                new JsonArray(0.95, 0.82, 0.55, 1), "right"),
            Text("vol_voice_label", "语音音量", 24f * scale, 60f * scale, 186f * scale,
                180f * scale, 22f * scale, new JsonArray(0.9, 0.9, 0.84, 1), "left"),
            Text("vol_voice_value", FormatGain(voiceGain), 24f * scale, 250f * scale,
                186f * scale, 90f * scale, 22f * scale,
                new JsonArray(0.95, 0.82, 0.55, 1), "right"),
        };
        AddSmallButton(settings, MusicDown, "－", 360f * scale, 108f * scale, scale);
        AddSmallButton(settings, MusicUp, "＋", 430f * scale, 108f * scale, scale);
        AddSmallButton(settings, VoiceDown, "－", 360f * scale, 178f * scale, scale);
        AddSmallButton(settings, VoiceUp, "＋", 430f * scale, 178f * scale, scale);
        AddMenuButton(settings, Back, "返回", 300f * scale, 46f * scale, scale);

        var document = new JsonObject
        {
            ["root"] = new JsonObject
            {
                ["type"] = "canvas",
                ["children"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["type"] = "border",
                        ["id"] = "pause_dim",
                        ["anchor"] = "full",
                        ["color"] = new JsonArray(0, 0, 0, 0.5),
                    },
                    Panel("pause_main", main, panelWidth, panelHeight),
                    Panel("pause_settings", settings, panelWidth, panelHeight),
                },
            },
        };

        URuntimeJsonWidget? widget = URuntimeJsonWidgetLibrary.CreateJsonWidget(
            document.ToJsonString(), 140);
        if (widget == null) return null;
        var menu = new Pal5PauseMenu(widget);
        menu.ShowSettings(false);
        return menu;
    }

    public void ShowSettings(bool settings)
    {
        Widget.SetElementVisible("pause_main", !settings);
        Widget.SetElementVisible("pause_settings", settings);
    }

    public void SetVolumes(float musicGain, float voiceGain)
    {
        Widget.SetElementText("vol_music_value", FormatGain(musicGain));
        Widget.SetElementText("vol_voice_value", FormatGain(voiceGain));
    }

    public bool ConsumeClicked(out string action)
    {
        if (Widget.ConsumeClickedButton(out FName id))
        {
            action = id.ToString();
            return true;
        }

        action = string.Empty;
        return false;
    }

    public void Dispose() => URuntimeJsonWidgetLibrary.RemoveJsonWidget(Widget);

    private static string FormatGain(float gain) => $"{MathF.Round(Math.Clamp(gain, 0f, 1f) * 100f)}%";

    private static JsonObject Panel(string id, JsonArray children, float width, float height) => new()
    {
        ["type"] = "border",
        ["id"] = id,
        ["anchor"] = "center",
        ["position"] = new JsonArray(0, 0),
        ["size"] = new JsonArray(width, height),
        ["color"] = new JsonArray(0.035f, 0.075f, 0.075f, 0.97f),
        ["child"] = new JsonObject
        {
            ["type"] = "canvas",
            ["children"] = children,
        },
    };

    private static void AddMenuButton(JsonArray root, string id, string text, float y,
        float height, float scale)
    {
        root.Add(new JsonObject
        {
            ["type"] = "button",
            ["id"] = id,
            ["anchor"] = "top_left",
            ["position"] = new JsonArray(120f * scale, y),
            ["size"] = new JsonArray(320f * scale, height),
            ["text"] = text,
            ["fontSize"] = MathF.Max(14f, 24f * scale),
            ["align"] = "center",
            ["color"] = new JsonArray(0.93, 0.90, 0.80, 1),
            ["normalColor"] = new JsonArray(0.10f, 0.24f, 0.22f, 0.95f),
            ["hoverColor"] = new JsonArray(0.18f, 0.42f, 0.34f, 1),
            ["pressedColor"] = new JsonArray(0.26f, 0.54f, 0.42f, 1),
        });
    }

    private static void AddSmallButton(JsonArray root, string id, string text, float x,
        float y, float scale)
    {
        root.Add(new JsonObject
        {
            ["type"] = "button",
            ["id"] = id,
            ["anchor"] = "top_left",
            ["position"] = new JsonArray(x, y),
            ["size"] = new JsonArray(56f * scale, 40f * scale),
            ["text"] = text,
            ["fontSize"] = MathF.Max(14f, 24f * scale),
            ["align"] = "center",
            ["color"] = new JsonArray(0.95, 0.90, 0.78, 1),
            ["normalColor"] = new JsonArray(0.12f, 0.28f, 0.25f, 0.95f),
            ["hoverColor"] = new JsonArray(0.20f, 0.44f, 0.36f, 1),
            ["pressedColor"] = new JsonArray(0.28f, 0.56f, 0.44f, 1),
        });
    }

    private static JsonObject Text(string id, string text, float fontSize, float x, float y,
        float width, float height, JsonArray color, string align) => new()
    {
        ["type"] = "text",
        ["id"] = id,
        ["anchor"] = "top_left",
        ["position"] = new JsonArray(x, y),
        ["size"] = new JsonArray(width, height),
        ["text"] = text,
        ["fontSize"] = fontSize,
        ["align"] = align,
        ["color"] = color,
    };
}
