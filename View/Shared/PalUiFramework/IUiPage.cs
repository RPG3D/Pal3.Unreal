namespace PalUiFramework;

/// <summary>A mounted page owns a document and host rendering resources.</summary>
public interface IUiPage : IDisposable
{
    UiDocument Document { get; }
}
