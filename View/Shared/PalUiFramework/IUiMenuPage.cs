namespace PalUiFramework;

/// <summary>Host operations used by list, pause and story pages.</summary>
public interface IUiMenuPage : IUiPage, IUiScrollTarget
{
    bool IsValid { get; }
    void SetRootVisible(bool visible);
    void ScrollScrollBoxBy(string id, float delta);
    void ResetScrollBox(string id);
}

public interface IUiScrollTarget
{
    void EnsureScrollElementVisible(string scrollId, string elementId);
}
