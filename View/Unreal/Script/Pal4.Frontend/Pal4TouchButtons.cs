using Pal4.Core.Archive;
using UnrealSharp.Engine;
using UnrealSharp.CoreUObject;
using PalUnreal.UI;
using UnrealSharp.UMG;

namespace ManagedPalUnreal;

/// <summary>Touch controls for the current PAL4 session.</summary>
internal sealed class Pal4TouchButtons : IDisposable
{
    public const string Menu = "touch_menu";
    public const string Interact = "touch_interact";
    public const string Skip = "touch_skip";
    public const string Jump = "touch_jump";
    public const string WorldMap = "touch_worldmap";

    private const string ActionButton = "touch_action";
    private const string LayoutPath = "Script/Pal4.Frontend/Layouts/Pal4TouchButtons.json";

    private PalWidget? _widget;
    public void AdvanceAnimations(float delta) => _widget?.Document.Animations.Tick(delta);
    private HudArtwork? _art;
    private (bool Menu, bool Interact, bool Skip, bool Jump, bool WorldMap) _visible;
    private string _dataRoot = "";
    private UTexture2D? _pointer;
    private HudArtwork.Clip? _talk;
    private UTexture2D? _shownTarget;

    public void SetDataRoot(string root)
    {
        if (_dataRoot == root) return;
        Dispose();
        _dataRoot = root;
    }

    private void LoadArtwork(PalWidget widget)
    {
        _art = new HudArtwork(widget);
        if (IsSupported)
        {
            _pointer = _art.BindCursor(ActionButton, Path.Combine(_dataRoot, "cursor", "default.cur"),
                Path.Combine(_dataRoot, "cursor", "default.curx"));
            _talk = _art.LoadCursor(Path.Combine(_dataRoot, "cursor", "talk.ani"));
            widget.SetElementVisible("touch_target", false);
        }
        try
        {
            using var archive = Pal4CpkArchive.Open(Path.Combine(_dataRoot, "ui.cpk"));
            UTexture2D? Atlas(string name) => archive.FindByPath($"imagesets/{name}.png") is { } entry
                ? RenderingLibrary.ImportBufferAsTexture2D(archive.ReadAllBytes(entry)) : null;

            _art.BindImage(Menu, "菜单", () => Atlas("biaoti30"), 0, 0, 165, 352);
        }
        catch (Exception error) when (error is IOException or InvalidDataException)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal4", $"[pal4] touch art: {error.Message}");
            widget.SetElementText(Menu, "菜单");
            widget.SetElementImage(Menu + "_art", null!);
        }
    }

    public void PlayAutoSave()
    {
        if (!IsSupported && _widget == null)
        {
            _widget = HudArtwork.CreateSaveLogo();
            if (_widget != null) LoadArtwork(_widget);
        }
        _widget?.PlayJsonAnimation(new("AutoSave"));
    }

    public bool ShowTarget(FVector2D position, bool talk, float deltaTime)
    {
        if (_widget == null || !_visible.Interact) return false;
        if (talk) _talk?.Advance(deltaTime);
        var frame = talk ? _talk?.Current ?? _pointer : _pointer;
        if (frame == null) return false;
        if (!ReferenceEquals(_shownTarget, frame))
        {
            if (!_widget.SetElementImage("touch_target", frame)) return false;
            if (_shownTarget == null) _widget.SetElementVisible("touch_target", true);
            _shownTarget = frame;
        }
        _widget.SetElementRenderTranslation("touch_target", position);
        return true;
    }

    public void HideTarget()
    {
        if (_shownTarget != null) _widget?.SetElementVisible("touch_target", false);
        _shownTarget = null;
    }

    public static bool IsSupported => PalTouchStick.IsSupported;

    public string ConsumeClick()
    {
        if (_widget == null) return "";
        if (!_widget.ConsumeClickedButton(out var clicked)) return "";

        return clicked.ToString().ToLowerInvariant() switch
        {
            Menu when _visible.Menu => Menu,
            Jump when _visible.Jump => Jump,
            WorldMap when _visible.WorldMap => WorldMap,
            ActionButton when _visible.Interact => Interact,
            Skip when _visible.Skip => Skip,
            _ => "",
        };
    }

    public void Tick(bool inputBlocked, bool canWalk, bool dialogVisible, bool movie, bool jumpAvailable,
        bool interactionAvailable, bool worldMapAvailable = false)
    {
        if (!IsSupported) return;

        var visible = (
            Menu: !inputBlocked && !movie,
            Interact: !inputBlocked && canWalk && !dialogVisible && interactionAvailable,
            Skip: movie,
            Jump: !inputBlocked && canWalk && !dialogVisible && jumpAvailable,
            WorldMap: !inputBlocked && canWalk && !dialogVisible && !movie && worldMapAvailable);
        if (_widget == null)
        {
            if (!visible.Menu && !visible.Interact && !visible.Skip && !visible.Jump &&
                !visible.WorldMap) return;
            _widget = PalWidget.CreateJsonWidgetFromFile(LayoutPath, 130, false);
            if (_widget == null) return;
            LoadArtwork(_widget);
        }

        if (_visible == visible) return;
        _visible = visible;
        if (!visible.Interact) HideTarget();

        _art!.Show(Menu, visible.Menu);
        _widget.SetElementVisible(Jump, visible.Jump);
        _widget.SetElementVisible(WorldMap, visible.WorldMap);
        _art.Show(ActionButton, visible.Interact);
        _widget.SetElementVisible(Skip, visible.Skip);
        _widget.Visibility = visible.Menu || visible.Skip || visible.Jump || visible.WorldMap
            ? ESlateVisibility.SelfHitTestInvisible
            : ESlateVisibility.Collapsed;
    }

    public void Dispose()
    {
        if (_widget != null) PalWidget.RemoveJsonWidget(_widget);
        _widget = null;
        _art?.Dispose();
        _art = null;
        _visible = default;
        _talk = null;
        _shownTarget = _pointer = null;
    }
}
