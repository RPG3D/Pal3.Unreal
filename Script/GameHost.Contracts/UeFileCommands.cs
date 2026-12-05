namespace GameHost.Contracts;

using System;
using System.IO;
using UnrealSharp.SharpDemo;

/// <summary>UE platform-file adapter. The standalone CLI uses ordinary files.</summary>
public static class UeFileCommands
{
    public static FileCommandServer Create(string directory, object capabilities) => new(directory,
        path => { if (!UProjectFileLibrary.CreateDirectory(path)) throw new IOException("Cannot create command directory."); },
        path => UProjectFileLibrary.FindFiles(path, "*.request.json"),
        path => UProjectFileLibrary.ReadText(path, out string text) ? text : throw new IOException("Cannot read command."),
        path => { if (!UProjectFileLibrary.DeleteFile(path)) throw new IOException("Cannot claim command."); },
        (path, text) => { if (!UProjectFileLibrary.WriteTextAtomic(path, text)) throw new IOException("Cannot publish command response."); },
        capabilities);
}
