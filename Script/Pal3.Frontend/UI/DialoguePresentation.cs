using Pal3.Core.Command.SceCommands;
using Pal3.Game.Data;
using Pal3.Game.Scene;
using UnrealSharp.Engine;

namespace Pal3.Game.Dev;

/// <summary>Resolve the current story's portrait to a UE texture on demand.</summary>
public static class DialoguePresentation
{
    public sealed record Portrait(UTexture2D Texture, bool RightAligned, float U0, float V0, float U1, float V1);
    private static GameSystems.Dialogue.DialogueManager? Model => Pal3Boot.IsGameReady ? ActivePal3.Session.Story?.Dialogue : null;
    public static string Text => Model?.Text ?? "";
    public static string ChoicePrompt => Model?.ChoicePrompt ?? "";
    public static IReadOnlyList<string> Choices => Model?.Choices ?? [];
    public static Portrait? Avatar => Resolve(Model?.Avatar);
    public static Portrait? ChoiceAvatar => Resolve(Model?.ChoiceAvatar);

    private static DialogueRenderActorAvatarCommand? _command;
    private static Portrait? _portrait;
    public static void Clear() { _command = null; _portrait = null; }

    private static Portrait? Resolve(DialogueRenderActorAvatarCommand? command)
    {
        if (command == null) return null;
        if (ReferenceEquals(command, _command)) return _portrait;
        _command = command;
        _portrait = null;
        if (Pal3Boot.Game.Scenes.GetCurrentScene()?.GetActor(command.ActorId) is not { } actor) return null;
        var sprite = Pal3Boot.Game.Resources.GetActorAvatarSprite(actor.Name, command.AvatarTextureName);
        if (sprite?.Texture is not Pal3Texture { UeTexture: not null } texture) return null;
        if (!texture.TryGetAlphaBounds(out float u0, out float v0, out float u1, out float v1))
            (u0, v0, u1, v1) = (0, 0, 1, 1);
        return _portrait = new Portrait(texture.UeTexture, command.RightAligned == 1, u0, v0, u1, v1);
    }
}
