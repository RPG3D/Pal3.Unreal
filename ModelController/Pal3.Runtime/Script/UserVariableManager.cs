// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Script
{
    using System.Collections.Generic;
    using System;
    using System.Collections;
    using Command.Extensions;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Utilities;

    /// <summary>
    /// Represents a store for variables of type <typeparamref name="TValue"/>
    /// associated with keys of type <typeparamref name="TVariable"/>.
    /// </summary>
    /// <typeparam name="TVariable">The type of the variable keys.</typeparam>
    /// <typeparam name="TValue">The type of the variable values.</typeparam>
    public interface IUserVariableStore<TVariable, TValue> :
        IEnumerable<KeyValuePair<TVariable, TValue>>
    {
        /// <summary>
        /// Sets the value of the variable associated with the specified key.
        /// </summary>
        /// <param name="variable">The key of the variable to set.</param>
        /// <param name="value">The value to set.</param>
        public void Set(TVariable variable, TValue value);

        /// <summary>
        /// Gets the value of the variable associated with the specified key.
        /// </summary>
        /// <param name="variable">The key of the variable to get.</param>
        /// <returns>The value of the variable associated with the specified key.</returns>
        public TValue Get(TVariable variable);
    }

    public sealed class UserVariableManager(Runtime.Pal3StoryController game) : IUserVariableStore<ushort, int>,
        ICommandExecutor<ScriptVarSetValueCommand>,
        ICommandExecutor<ScriptVarSetRandomValueCommand>,
        ICommandExecutor<ScriptVarAddValueCommand>,
        ICommandExecutor<ScriptVarDistractAnotherVarCommand>,
        ICommandExecutor<ScriptVarSetMazeSwitchStatusCommand>,
        ICommandExecutor<ScriptVarSetMoneyCommand>,
        ICommandExecutor<ScriptVarSetActorFavorCommand>,
        ICommandExecutor<ScriptVarSetMostFavorableActorIdCommand>,
        ICommandExecutor<ScriptVarSetLeastFavorableActorIdCommand>,
        ICommandExecutor<ScriptVarSetObjectUsageStatusCommand>,
        ICommandExecutor<ResetGameStateCommand>
    {
        private const int DEFAULT_VARIABLE_VALUE = 0;
        private readonly Dictionary<ushort, int> _variables = new ();

        public void Set(ushort variable, int value)
        {
            _variables[variable] = value;
        }

        public int Get(ushort variable)
        {
            return _variables.GetValueOrDefault(variable, DEFAULT_VARIABLE_VALUE);
        }

        public IEnumerator<KeyValuePair<ushort, int>> GetEnumerator()
        {
            return _variables.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return _variables.GetEnumerator();
        }

        public void Execute(ScriptVarSetValueCommand command)
        {
            Set(command.Variable, command.Value);
        }

        public void Execute(ScriptVarSetRandomValueCommand command)
        {
            Set(command.Variable, RandomGenerator.Range(0, command.MaxExclusiveValue));
        }

        public void Execute(ScriptVarAddValueCommand command)
        {
            Set(command.Variable, Get(command.Variable) + command.Value);
        }

        public void Execute(ScriptVarDistractAnotherVarCommand command)
        {
            int result = Get(command.VariableA) - Get(command.VariableB);
            Set(command.VariableA, result >= 0 ? result : -result);
        }

        public void Execute(ScriptVarSetMazeSwitchStatusCommand command)
        {
            bool on = game.SceneState.TryGetSceneObjectStateOverride(game.CurrentScene?.CityName ?? "", command.SceneName, command.ObjectId,
                out var state) && state.SwitchState == 1;
            Set(command.Variable, on ? 1 : 0);
        }

        public void Execute(ScriptVarSetObjectUsageStatusCommand command)
        {
            bool used = game.SceneState.TryGetSceneObjectStateOverride(game.CurrentScene?.CityName ?? "", command.SceneName, command.ObjectId,
                out var state) && state.TimesCount == 0;
            Set(command.Variable, used ? 1 : 0);
        }

        public void Execute(ScriptVarSetMoneyCommand command)
            => Set(command.Variable, game.Inventory.ScriptMoneyOverride ?? game.Inventory.GetTotalMoney());

        public void Execute(ScriptVarSetActorFavorCommand command)
            => Set(command.Variable, game.Favor.GetFavorByActor(command.ActorId));

        public void Execute(ScriptVarSetMostFavorableActorIdCommand command)
            => Set(command.Variable, game.Favor.GetMostFavorableActorId());

        public void Execute(ScriptVarSetLeastFavorableActorIdCommand command)
            => Set(command.Variable, game.Favor.GetLeastFavorableActorId());

        public void Execute(ResetGameStateCommand command)
        {
            _variables.Clear();
        }
    }
}
