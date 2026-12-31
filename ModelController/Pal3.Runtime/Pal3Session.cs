using Pal3.Core;
using Pal3.Core.DataReader.Gdb;
using Pal3.Core.DataReader.Sce;
using Pal3.Core.DataReader.Txt;
using Pal3.Game.Script;
using Pal3.Game.Command;
using Pal3.Game.Script.Patcher;
using Pal3.Core.Command;

namespace Pal3.Runtime;

/// <summary>Per-game wire formats and command state. There is no process-wide edition in Core or Runtime.</summary>
public sealed class Pal3Session
{
    public ICommandExecutorRegistry<ICommand> Executors { get; } = new CommandExecutorRegistry<ICommand>();
    public IPalScriptPatcher ScriptPatcher { get; }
    public Pal3Input Input { get; } = new();
    public StoryCatalog Stories { get; }
    public Pal3TitleScene Title { get; }
    public Pal3Profile Profile { get; }
    public Pal3CommandCodec Commands { get; }
    public SceCommandTypeResolver CommandTypes { get; }
    public SceCommandParser Parser { get; }
    public Pal3Readers Readers { get; }
    public SceCommandPreprocessor Preprocessor { get; } = new();

    public Pal3StoryController? Story { get; private set; }

    public Pal3StoryController StartStory(IPal3ScriptHost host, SceFile systemScripts, SceFile worldMapScripts,
        IDictionary<int, GameItemInfo> items, TaskDefinitionFile? tasks = null,
        bool allowMissingPlotItems = false, int? scriptMoneyOverride = null)
    {
        if (Story != null) throw new InvalidOperationException("Dispose the active story before starting another.");
        Pal.Compat.MathUtil.ThrowIfNull(host, nameof(host));
        Pal.Compat.MathUtil.ThrowIfNull(systemScripts, nameof(systemScripts));
        Pal.Compat.MathUtil.ThrowIfNull(worldMapScripts, nameof(worldMapScripts));
        Pal.Compat.MathUtil.ThrowIfNull(items, nameof(items));
        return Story = new Pal3StoryController(this, host, systemScripts, worldMapScripts, items, tasks,
            allowMissingPlotItems, scriptMoneyOverride);
    }

    internal void EndStory(Pal3StoryController story)
    {
        if (Story == story) Story = null;
    }

    public Pal3Session(Pal3Profile profile)
    {
        Profile = profile;
        Title = new Pal3TitleScene(profile);
        Stories = new StoryCatalog(profile);
        ScriptPatcher = profile.IsPal3A ? new SideStoryScriptPatcher() : new OriginalScriptPatcher();
        Readers = new Pal3Readers(profile);
        Preprocessor.Init(typeof(ICommand).Assembly, typeof(Pal3Session).Assembly);
        CommandTypes = new SceCommandTypeResolver(profile);
        CommandTypes.Init();
        Parser = new SceCommandParser(CommandTypes);
        Commands = new Pal3CommandCodec(profile);
    }
}
