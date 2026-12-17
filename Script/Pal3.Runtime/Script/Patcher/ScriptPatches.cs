// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Script.Patcher
{
    using System.Collections.Generic;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Constants;

    public interface IPalScriptPatcher
    {
        // A replacement may have its virtual actor ID resolved in place.
        // Reuse the lookup table, never the mutable command instance.
        IReadOnlyDictionary<string, Func<ICommand>> PatchedCommands { get; }

        public bool TryPatchCommandInScript(PalScriptType scriptType,
            uint scriptId,
            string scriptDescription,
            long positionInScript,
            int codepage,
            ICommand command,
            out ICommand fixedCommand)
        {
            string cmdHashKey = $"{codepage}_{scriptType}_{scriptId}_{scriptDescription}" +
                                $"_{positionInScript}_{command.GetType()}";

            if (PatchedCommands.TryGetValue(cmdHashKey, out var create))
            {
                fixedCommand = create();
                return true;
            }

            fixedCommand = command;
            return false;
        }
    }

    public sealed class OriginalScriptPatcher : IPalScriptPatcher
    {
        public IReadOnlyDictionary<string, Func<ICommand>> PatchedCommands { get; } = new Dictionary<string, Func<ICommand>>
        {
            {
                $"{936}_{PalScriptType.Scene}_{1005}_龙葵苏醒2_{3891}_{typeof(ActorPathToCommand)}",
                () => new ActorPathToCommand(ActorConstants.PlayerActorVirtualID, 288, 20, 0)
            },
            {
                $"{950}_{PalScriptType.Scene}_{1005}_龍葵甦醒2_{3891}_{typeof(ActorPathToCommand)}",
                () => new ActorPathToCommand(ActorConstants.PlayerActorVirtualID, 288, 20, 0)
            },
            {
                $"{936}_{PalScriptType.Scene}_{1001}_初到镇江_{392}_{typeof(ActorMoveToCommand)}",
                () => new ActorPathToCommand(1, 318, 142, 0)
            },
            {
                $"{950}_{PalScriptType.Scene}_{1001}_初到鎮江_{392}_{typeof(ActorMoveToCommand)}",
                () => new ActorPathToCommand(1, 318, 142, 0)
            },
            {
                $"{936}_{PalScriptType.Scene}_{1001}_初到镇江_{688}_{typeof(ActorMoveToCommand)}",
                () => new ActorPathToCommand(3, 327, 140, 0)
            },
            {
                $"{950}_{PalScriptType.Scene}_{1001}_初到鎮江_{688}_{typeof(ActorMoveToCommand)}",
                () => new ActorPathToCommand(3, 327, 140, 0)
            },
            {
                $"{936}_{PalScriptType.Scene}_{1001}_初到镇江_{930}_{typeof(ActorMoveToCommand)}",
                () => new ActorPathToCommand(4, 346, 137, 0)
            },
            {
                $"{950}_{PalScriptType.Scene}_{1001}_初到鎮江_{930}_{typeof(ActorMoveToCommand)}",
                () => new ActorPathToCommand(4, 346, 137, 0)
            }
        };
    }

    public sealed class SideStoryScriptPatcher : IPalScriptPatcher
    {
        public IReadOnlyDictionary<string, Func<ICommand>> PatchedCommands { get; } = new Dictionary<string, Func<ICommand>>
        {
            {
                $"{936}_{PalScriptType.Scene}_{2002}_王蓬絮_{3648}_{typeof(PlaySfxCommand)}",
                () => new PlaySfxCommand("wd347", 1)
            },
            {
                $"{950}_{PalScriptType.Scene}_{2002}_王蓬絮_{3648}_{typeof(PlaySfxCommand)}",
                () => new PlaySfxCommand("wd347", 1)
            }
        };
    }
}
