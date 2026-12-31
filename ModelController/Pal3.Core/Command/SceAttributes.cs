// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Core.Command
{
    using System;

    /// <summary>
    /// Attribute for SceCommands
    /// Id: SceCommand ID
    /// Description: Command description
    /// UserVariableMask: SceCommand property user variable mask
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class SceCommandAttribute : Attribute
    {
        public SceCommandAttribute(ushort commandId, string description)
        {
            CommandId = commandId;
            Description = description;
        }

        /// <summary>
        /// SceCommand Id
        /// </summary>
        public ushort CommandId { get; }

        /// <summary>
        /// Description of the command
        /// </summary>
        public string Description { get; }
    }

    /// <summary>
    /// Attribute for SceUserVariable
    /// User variables are used to store the state of the game, and can be used in scripts.
    /// This attribute is used to mark the field that represents the user variable.
    /// </summary>
    [AttributeUsage(AttributeTargets.Property, AllowMultiple = false)]
    public sealed class SceUserVariableAttribute : Attribute
    {
    }

    /// <summary>
    /// Attribute for SceActorId
    /// ActorId can be -1 (byte value is 255) which means the current player-controlled actor
    /// This attribute is used to mark the field that represents the actor id.
    /// </summary>
    [AttributeUsage(AttributeTargets.Property, AllowMultiple = false)]
    public sealed class SceActorIdAttribute : Attribute
    {
    }
}
