using System;
using System.Reflection;
using Pal3.Core.Contract.Constants;
using Pal3.Core.Contract.Enums;

namespace Pal3.Core;

public enum Pal3Edition { Original, SideStory }

/// <summary>The wire format and game tables selected when the session starts.</summary>
public sealed class Pal3Profile
{
    public static Pal3Profile Original { get; } = new(Pal3Edition.Original);
    public static Pal3Profile SideStory { get; } = new(Pal3Edition.SideStory);

    public Pal3Edition Edition { get; }
    public bool IsPal3A => Edition == Pal3Edition.SideStory;
    public string GameId => IsPal3A ? "pal3a" : "pal3";
    public string AppName => IsPal3A ? "PAL3A" : "PAL3";
    public PlayerActorId FlyingCompanion => IsPal3A ? PlayerActorId.TaoZi : PlayerActorId.HuaYing;
    public string Title => IsPal3A ? "仙劍奇俠傳三外传" : "仙劍奇俠傳三";
    public string ThemeMusic => IsPal3A ? "P01" : "PI01";
    public ActorConstants Actors { get; }
    public FileConstants Files { get; }
    public EffectConstants Effects { get; }
    public MusicConstants Music { get; }
    public SceneConstants Scenes { get; }
    public WorldMapConstants WorldMap { get; }

    private Pal3Profile(Pal3Edition edition)
    {
        Edition = edition;
        Actors = new(IsPal3A);
        Files = new(IsPal3A);
        Effects = new(IsPal3A, Files);
        Music = new(IsPal3A);
        Scenes = new(IsPal3A);
        WorldMap = new(IsPal3A);
    }

    public bool Supports(MemberInfo member) =>
        member.GetCustomAttribute<EditionOnlyAttribute>() is not { } restriction || restriction.Edition == Edition;
}

/// <summary>Applies to whole commands, additional serialized arguments and edition-specific behaviors.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, Inherited = false)]
public sealed class EditionOnlyAttribute(Pal3Edition edition) : Attribute
{
    public Pal3Edition Edition { get; } = edition;
}
