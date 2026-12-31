using System;
using PalUiFramework;

// This file is also compiled as-is in the three local adapter smoke tests.
// Only construction of the host and assertions about native controls vary.
public sealed class PortablePage : IDisposable
{
    private const string Json = @"{
      ""root"":{""type"":""canvas"",""children"":[
        {""type"":""button"",""id"":""apply"",""text"":""Apply"",""size"":[180,56]},
        {""type"":""switcher"",""id"":""tabs"",""position"":[0,70],""size"":[320,100],""children"":[
          {""type"":""canvas"",""id"":""first""},
          {""type"":""canvas"",""id"":""summary"",""children"":[
            {""type"":""text"",""id"":""label"",""size"":[280,36]},
            {""type"":""progressbar"",""id"":""progress"",""position"":[0,40],""size"":[280,18]}]}]},
        {""type"":""scrollbox"",""id"":""list"",""position"":[0,190],""size"":[320,120],
         ""child"":{""type"":""canvas"",""size"":[320,400],""children"":[
            {""type"":""text"",""id"":""row"",""text"":""Item"",""position"":[0,340],""size"":[120,40]}]}}
      ]}}";

    public UiPage Page { get; }
    public int Applied { get; private set; }

    public PortablePage(IPalUi ui)
    {
        Page = ui.Open(new UiPageSpec("PortablePage", Json, UiLayer.Menu, UiInteraction.Modal,
            new[] { new UiShortcut(UiKey.Enter, "apply") }));
        Page.Document.Get<UiButton>("apply").Clicked += Apply;
    }

    private void Apply()
    {
        var doc = Page.Document;
        if (!doc.Get<UiSwitcher>("tabs").Show("summary")) throw new InvalidOperationException("Cannot show summary");
        doc.Get<UiText>("label").Text = "完成";
        doc.Get<UiProgress>("progress").Value = .75f;
        doc.Get<UiScrollBox>("list").ScrollBy(24);
        Applied++;
    }

    public void Update(double delta)
    {
        if (Page.PollInput().IsActive("apply")) Apply();
        Page.Tick(delta);
    }

    public void Dispose() => Page.Dispose();
}
