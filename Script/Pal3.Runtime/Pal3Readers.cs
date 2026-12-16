using Pal3.Core;
using Pal3.Core.DataReader;
using Pal3.Core.DataReader.Cvd;
using Pal3.Core.DataReader.Dat;
using Pal3.Core.DataReader.Data;
using Pal3.Core.DataReader.Gdb;
using Pal3.Core.DataReader.Ini;
using Pal3.Core.DataReader.Lgt;
using Pal3.Core.DataReader.Mov;
using Pal3.Core.DataReader.Msh;
using Pal3.Core.DataReader.Mtl;
using Pal3.Core.DataReader.Mv3;
using Pal3.Core.DataReader.Nav;
using Pal3.Core.DataReader.Pol;
using Pal3.Core.DataReader.Sce;
using Pal3.Core.DataReader.Scn;
using Pal3.Core.DataReader.Txt;

namespace Pal3.Runtime;

/// <summary>Typed resource readers owned by one game session. Hosts supply the original bytes.</summary>
public sealed class Pal3Readers
{
    private readonly Dictionary<Type, object> _readers = new();

    public Pal3Readers(Pal3Profile profile)
    {
        Register(new CvdFileReader());
        Register(new EffectLinkerFileReader());
        Register(new EffectDefinitionFileReader());
        Register(new GdbFileReader(profile));
        Register(new CombatCameraConfigFileReader());
        Register(new CombatConfigFileReader());
        Register(new MovConfigFileReader());
        Register(new Mv3ConfigFileReader());
        Register(new LgtFileReader());
        Register(new MovFileReader());
        Register(new MshFileReader());
        Register(new MtlFileReader());
        Register(new Mv3FileReader());
        Register(new NavFileReader());
        Register(new PolFileReader());
        Register(new SceFileReader());
        Register(new ScnFileReader(profile));
        Register(new CombatScnFileReader());
        Register(new TaskDefinitionFileReader());
    }

    private void Register<T>(IFileReader<T> reader) => _readers.Add(typeof(T), reader);

    public IFileReader<T> Get<T>() => (IFileReader<T>)_readers[typeof(T)];
}
