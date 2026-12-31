using Pal.UI.Frontend;
using PalUiFramework;
using UnrealSharp.Core;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.InputCore;
using UnrealSharp.PalUnreal;
using UnrealSharp.UMG;

namespace PalUnreal.UI;

public sealed class UnrealPalUi(Func<uint, UTexture2D>? resolve = null) : PalUiHost<PalWidget>
{
    public override string LoadLayout(string group, string name)
    {
        var folder = group == "Shared" ? "Shared" : group + ".Frontend";
        var path = $"Script/{folder}/Layouts/{name}.json";
        return UProjectFileLibrary.ReadText(Path.Combine(UProjectFileLibrary.ProjectDirectory, path), out string json)
            ? json : throw new FileNotFoundException(path);
    }

    protected override PalWidget Create(UiPageSpec spec)
    {
        int layer = spec.Layer switch
        {
            UiLayer.SceneLabel => 105, UiLayer.SceneEffect => 106, UiLayer.Hud => 131,
            UiLayer.Menu => 140, UiLayer.Transition => 210, _ => throw new ArgumentOutOfRangeException()
        };
        var ui = (spec.Interaction == UiInteraction.Passive
            ? PalWidget.CreatePassiveJsonWidget(spec.Json, layer)
            : PalWidget.CreateJsonWidget(spec.Json, layer))
            ?? throw new InvalidOperationException($"Cannot create {spec.Name}");
        if (spec.Interaction == UiInteraction.Modal) ui.Visibility = ESlateVisibility.Visible;
        return ui;
    }

    protected override void BindImages(PalWidget ui, IReadOnlyDictionary<string, UiImageSource> images)
    {
        new Materials(resolve ?? throw new InvalidOperationException("Missing UI texture resolver"))
            .Attach(ui.Document, images, (id, texture, material) =>
            {
                bool bound = material == null ? ui.SetElementImage(id, texture) : ui.SetElementMaterial(id, material);
                if (!bound) throw new InvalidOperationException($"Cannot bind image {id}");
            });
    }

    private sealed class Materials(Func<uint, UTexture2D> resolve)
        : UiMaterialBindings<UTexture2D, UMaterialInstanceDynamic>("Unreal", resolve)
    {
        protected override UMaterialInstanceDynamic Create(string asset)
        {
            var parent = UObject.StaticLoadObject<UMaterialInterface>(asset) ?? throw new InvalidDataException(asset);
            return MaterialLibrary.CreateDynamicMaterialInstance(parent)
                ?? throw new InvalidDataException($"Invalid UI material {asset}");
        }
        protected override void SetFloat(UMaterialInstanceDynamic m, string name, float value) =>
            m.SetScalarParameterValue(new FName(name), value);
        protected override void SetVector(UMaterialInstanceDynamic m, string name, System.Numerics.Vector4 v) =>
            m.SetVectorParameterValue(new FName(name), new FLinearColor { R = v.X, G = v.Y, B = v.Z, A = v.W });
        protected override void SetTexture(UMaterialInstanceDynamic m, string name, UTexture2D value) =>
            m.SetTextureParameterValue(new FName(name), value);
        protected override void Release(UMaterialInstanceDynamic m) { } // Held by the UMG brush until GC.
    }
}

public sealed partial class PalWidget
{
    private static readonly FKey[] Shortcuts = Enum.GetValues<UiKey>().Select(key => key switch
    {
        UiKey.Space => Keys.SpaceBar,
        UiKey.Backspace => Keys.BackSpace,
        _ => new FKey(key.ToString())
    }).ToArray();
    private APlayerController? _inputPlayer;

    void IUiSurface.PumpInput()
    {
        _inputPlayer = UGameplayStatics.GetPlayerController(0);
        while (IsValid() && ConsumeClickedButton(out var id)) Document.Click(id.ToString());
    }

    bool IUiSurface.ReadKey(UiKey key, bool held)
    {
        if (_inputPlayer == null) return false;
        var native = Shortcuts[(int)key];
        return held ? _inputPlayer.IsInputKeyDown(native) : _inputPlayer.WasInputKeyJustPressed(native);
    }
}
