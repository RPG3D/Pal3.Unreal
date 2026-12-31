namespace PalUiFramework;

/// <summary>A bound handle lives for one document. Pending changes are applied by FlushChanges.</summary>
public class UiElement
{
    protected readonly UiDocument Document;
    public UiNode Node { get; }
    internal UiElement(UiDocument document, UiNode node) => (Document, Node) = (document, node);
    public string Id => Node.Id;
    public bool Visible { set => Document.Queue(Id, UiChannel.Visible, new UiValue(value ? "Visible" : "Collapsed")); }
    public float Opacity { set => Document.Queue(Id, UiChannel.Opacity, new UiValue(Math.Clamp(value, 0, 1))); }
    public void Translate(float x, float y) => Document.Queue(Id, UiChannel.Translation, new UiValue(x, y));
}

public class UiText : UiElement
{
    internal UiText(UiDocument document, UiNode node) : base(document, node) { }
    public string Text { set => Document.Queue(Id, UiChannel.Text, new UiValue(value ?? "")); }
}

public sealed class UiButton : UiText
{
    internal UiButton(UiDocument document, UiNode node) : base(document, node) { }
    public event Action? Clicked;
    internal bool Dispatch()
    {
        if (Clicked == null) return false;
        Clicked.Invoke();
        return true;
    }
    internal void Detach() => Clicked = null;
}

public sealed class UiProgress : UiElement
{
    internal UiProgress(UiDocument document, UiNode node) : base(document, node) { }
    public float Value { set => Document.Queue(Id, UiChannel.Progress, new UiValue(Math.Clamp(value, 0, 1))); }
}

public sealed class UiImage : UiElement
{
    internal UiImage(UiDocument document, UiNode node) : base(document, node) { }
    public System.Numerics.Vector4 Tint { set => Document.Queue(Id, UiChannel.Color, new UiValue(value)); }
    public UiMaterial? Material => Document.MaterialFor(Id);
}

public sealed class UiScrollBox : UiElement
{
    internal UiScrollBox(UiDocument document, UiNode node) : base(document, node) { }
    public void ScrollBy(float delta) => Document.ScrollScrollBoxBy(Id, delta);
    public void Reset() => Document.ResetScrollBox(Id);
}

public sealed class UiSwitcher : UiElement
{
    internal UiSwitcher(UiDocument document, UiNode node) : base(document, node) { }
    public bool Show(string page) => Document.Containers.SetSwitcherPage(Id, page);
}
