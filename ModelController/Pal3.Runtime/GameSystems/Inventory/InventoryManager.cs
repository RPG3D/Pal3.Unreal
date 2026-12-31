// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.GameSystems.Inventory
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using Command.Extensions;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Enums;
    using Core.DataReader.Gdb;

    public sealed class InventoryManager :
        ICommandExecutor<InventoryAddItemCommand>,
        ICommandExecutor<InventoryRemoveItemCommand>,
        ICommandExecutor<InventoryAddMoneyCommand>,
        ICommandExecutor<ResetGameStateCommand>
    {
        private const int MONEY_ITEM_ID = 0;

        private readonly IDictionary<int, GameItemInfo> _gameItemInfos;
        private readonly IDictionary<int, int> _items = new Dictionary<int, int>();

        private readonly Action<ICommand> _execute;

        internal InventoryManager(IDictionary<int, GameItemInfo> items, Action<ICommand> execute)
        {
            _gameItemInfos = items;
            _execute = execute;
            _items[MONEY_ITEM_ID] = 0;
        }

        public override string ToString()
        {
            StringBuilder sb = new();

            sb.Append("----- Inventory info -----\n");
            sb.Append($"Total money: {_items[MONEY_ITEM_ID]}\n");

            foreach ((int id, int count) in _items.Where(_ => _.Key != MONEY_ITEM_ID))
            {
                sb.Append($"{_gameItemInfos[id].Name}({id}) x {count} [{_gameItemInfos[id].Type}]\n");
            }

            return sb.ToString();
        }

        public bool HaveItem(int itemId)
        {
            return _items.ContainsKey(itemId) ||
                   (AllowMissingPlotItems && _gameItemInfos.TryGetValue(itemId, out var item) && item.Type == ItemType.Plot);
        }

        // Hosts without all acquisition routes can opt into the legacy story shortcuts.
        public bool AllowMissingPlotItems { get; init; }
        public int? ScriptMoneyOverride { get; init; }

        public int GetTotalMoney()
        {
            return _items[MONEY_ITEM_ID];
        }

        public IEnumerable<KeyValuePair<int, int>> GetAllItems()
        {
            return _items.Where(_ => _.Key != MONEY_ITEM_ID);
        }

        public void Execute(InventoryAddItemCommand command)
        {
            if (!_gameItemInfos.ContainsKey(command.ItemId)) return;

            if (_items.ContainsKey(command.ItemId))
            {
                _items[command.ItemId] += command.Count;
            }
            else
            {
                _items[command.ItemId] = command.Count;
            }

            string itemName = _gameItemInfos[command.ItemId].Name;

            _execute(new UIDisplayNoteCommand($"得到{itemName}"));
        }

        public void Execute(InventoryRemoveItemCommand command)
        {
            if (!_gameItemInfos.ContainsKey(command.ItemId)) return;
            if (!_items.ContainsKey(command.ItemId)) return;

            _items[command.ItemId] -= 1;

            if (_items[command.ItemId] <= 0)
            {
                _items.Remove(command.ItemId);
            }

            string itemName = _gameItemInfos[command.ItemId].Name;

            _execute(new UIDisplayNoteCommand($"失去{itemName}"));
        }

        public void Execute(InventoryAddMoneyCommand command)
        {
            _items[MONEY_ITEM_ID] += command.ChangeAmount;

            if (_items[MONEY_ITEM_ID] < 0) _items[MONEY_ITEM_ID] = 0;

            if (_items[MONEY_ITEM_ID] == 0)
            {
                _execute(new UIDisplayNoteCommand($"失去全部文钱"));
            }
            else if (command.ChangeAmount > 0)
            {
                _execute(new UIDisplayNoteCommand($"得到{command.ChangeAmount}文钱"));
            }
            else if (command.ChangeAmount < 0)
            {
                _execute(new UIDisplayNoteCommand($"失去{-command.ChangeAmount}文钱"));
            }
        }

        public void Execute(ResetGameStateCommand command)
        {
            _items.Clear();
            _items[MONEY_ITEM_ID] = 0; // reset money
        }
    }
}
