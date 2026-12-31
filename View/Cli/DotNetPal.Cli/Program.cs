using GameHost.Contracts;

return new CatalogCommands().Run(args);

sealed class CatalogCommands
{
    public int Run(string[] args)
    {
        string command = args.Length == 0 ? "help" : args[0].Trim().ToLowerInvariant();
        switch (command)
        {
            case "nullui":
                return DotNetPal.Cli.NullUiCommand.Run(args[1..]);
            case "nullrhi":
                return DotNetPal.Cli.NullRhiCommand.Run(args[1..]);
            case "games":
                foreach (GameDescriptor game in GameCatalogReader.ReadDefault())
                    Console.WriteLine($"{game.Id}\t{game.Title}\t{game.EntryAssembly}");
                return 0;
            case "validate":
                IReadOnlyList<GameDescriptor> games = GameCatalogReader.ReadDefault();
                if (games.Count == 0) throw new InvalidDataException("Empty game catalog.");
                Console.WriteLine($"ok: {games.Count} games ({string.Join(", ", games.Select(g => g.Id))})");
                return 0;
            case "help":
            case "--help":
            case "-h":
                PrintUsage();
                return 0;
            case "pal4":
            case "pal5":
                Console.Error.WriteLine($"Use the dedicated View/Cli/{command}.Cli project for the full {command} command surface.");
                return 2;
            case "gujian3":
                Console.Error.WriteLine("Use dotnet run --project View/Cli/Gujian3.Cli -- --help");
                return 2;
            default:
                Console.Error.WriteLine($"unknown command: {command}");
                PrintUsage();
                return 1;
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine("DotNetPal CLI");
        Console.WriteLine("  games                 list the canonical game catalog");
        Console.WriteLine("  nullui [--help]       check shared pages, launchers and virtual lists without an engine");
        Console.WriteLine("  nullrhi [game]        exercise static scene submission without a GPU (--help for options)");
        Console.WriteLine("  validate              validate the embedded PAL game catalog");
        Console.WriteLine("  help                  show this help");
        Console.WriteLine("Dedicated tools: View/Cli/Pal4.Cli, View/Cli/Pal5.Cli, View/Cli/Gujian3.Cli");
    }
}
