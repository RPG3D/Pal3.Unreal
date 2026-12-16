// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Core.DataReader.Gdb
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using Contract.Enums;

    public sealed class GdbFileReader(Pal3Profile profile) : IFileReader<GdbFile>
    {
        public GdbFile Read(GameBoxReader reader, int codepage)
        {
            _ = reader.ReadString(128, codepage); // header string

            uint combatActorDataOffset = reader.ReadUInt32();
            int numOfActors = reader.ReadInt32();

            uint skillDataOffset = reader.ReadUInt32();
            int numOfSkills = reader.ReadInt32();

            uint itemDataOffset = reader.ReadUInt32();
            int numOfItems = reader.ReadInt32();

            uint comboSkillDataOffset = reader.ReadUInt32();
            int numOfComboSkills = reader.ReadInt32();

            reader.Seek(combatActorDataOffset, SeekOrigin.Begin);
            Dictionary<int, CombatActorInfo> combatActorInfos = new();
            for (int i = 0; i < numOfActors; i++)
            {
                CombatActorInfo actor = ReadCombatActorInfo(reader, codepage);
                combatActorInfos[(int) actor.Id] = actor;
            }

            reader.Seek(skillDataOffset, SeekOrigin.Begin);
            Dictionary<int, SkillInfo> skillInfos = new();
            for (int i = 0; i < numOfSkills; i++)
            {
                SkillInfo skill = ReadSkillInfo(reader, codepage);
                skillInfos[(int) skill.Id] = skill;
            }

            reader.Seek(itemDataOffset, SeekOrigin.Begin);
            Dictionary<int, GameItemInfo> gameItems = new();
            for (int i = 0; i < numOfItems; i++)
            {
                GameItemInfo item = ReadGameItemInfo(reader, codepage);
                gameItems[(int) item.Id] = item;
            }

            reader.Seek(comboSkillDataOffset, SeekOrigin.Begin);
            Dictionary<int, ComboSkillInfo> comboSkillInfos = new();
            for (int i = 0; i < numOfComboSkills; i++)
            {
                ComboSkillInfo comboSkill = ReadComboSkillInfo(reader, codepage);
                comboSkillInfos[(int) comboSkill.Id] = comboSkill;
            }

            return new GdbFile(combatActorInfos,
                skillInfos,
                gameItems,
                comboSkillInfos);
        }

        private static CombatActorInfo ReadCombatActorInfo(GameBoxReader reader, int codepage)
        {
            uint id = reader.ReadUInt32();
            CombatActorType type = (CombatActorType) reader.ReadUInt16();
            string description = reader.ReadString(512, codepage);
            string modelId = reader.ReadString(30, codepage);
            string iconId = reader.ReadString(32, codepage);
            int[] elementAttributeValues = reader.ReadInt32s(5);
            string name = reader.ReadString(32, codepage);
            int level = reader.ReadInt32();
            int[] attributeValues = reader.ReadInt32s(12);
            byte[] combatStateImpactTypes = reader.ReadBytes(31);
            _ = reader.ReadByte(); // padding
            int maxRound = reader.ReadInt32();
            int specialActionId = reader.ReadInt32();
            float escapeRate = reader.ReadSingle();
            ushort[] mainActorFavor = reader.ReadUInt16s(6);
            int experience = reader.ReadInt32();
            ushort money = reader.ReadUInt16();
            _ = reader.ReadUInt16(); // padding
            uint normalAttackModeId = reader.ReadUInt32();
            byte heightLevel = reader.ReadByte();
            byte moveRangeLevel = reader.ReadByte();
            byte attackRangeLevel = reader.ReadByte();
            byte moveSpeedLevel = reader.ReadByte();
            byte chaseSpeed = reader.ReadByte();
            _ = reader.ReadBytes(3); // padding
            uint[] skillIds = reader.ReadUInt32s(4);
            byte[] skillLevels = reader.ReadBytes(4);
            int spImpactValue = reader.ReadInt32();
            float[] properties = reader.ReadSingles(10);
            uint normalLoot = reader.ReadUInt32();
            short normalLootCount = reader.ReadInt16();
            _ = reader.ReadInt16(); // padding
            uint corpseId = reader.ReadUInt32();
            uint corpseSkillId = reader.ReadUInt32();
            short corpseSuccessRate = reader.ReadInt16();
            short stealableMoneyAmount = reader.ReadInt16();
            uint stealableItemId = reader.ReadUInt32();
            short stealableItemCount = reader.ReadInt16();
            short moneyWhenKilled = reader.ReadInt16();

            return new CombatActorInfo()
            {
                Id = id,
                Type = type,
                Description = description,
                ModelId = modelId,
                IconId = iconId,
                ElementAttributeValues = GetElementAttributeValues(elementAttributeValues),
                Name = name,
                Level = level,
                AttributeValues = GetActorAttributeValues(attributeValues),
                CombatStateImpactTypes = GetCombatStateImpactTypes(combatStateImpactTypes),
                MaxRound = maxRound,
                SpecialActionId = specialActionId,
                EscapeRate = escapeRate,
                MainActorFavor = mainActorFavor,
                Experience = experience,
                Money = money,
                NormalAttackModeId = normalAttackModeId,
                HeightLevel = heightLevel,
                MoveRangeLevel = moveRangeLevel,
                AttackRangeLevel = attackRangeLevel,
                MoveSpeedLevel = moveSpeedLevel,
                ChaseSpeedLevel = chaseSpeed,
                SkillIds = skillIds,
                SkillLevels = skillLevels,
                SpImpactValue = spImpactValue,
                Properties = properties,
                NormalLoot = normalLoot,
                NormalLootCount = normalLootCount,
                CorpseId = corpseId,
                CorpseSkillId = corpseSkillId,
                CorpseSuccessRate = corpseSuccessRate,
                StealableMoneyAmount = stealableMoneyAmount,
                StealableItemId = stealableItemId,
                StealableItemCount = stealableItemCount,
                MoneyWhenKilled = moneyWhenKilled,
            };
        }

        private SkillInfo ReadSkillInfo(GameBoxReader reader, int codepage)
        {
            uint id = reader.ReadUInt32();
            SkillType type = (SkillType)reader.ReadByte();
            _ = reader.ReadBytes(3); // padding
            byte[] elementAttributes = reader.ReadInt32s(5).Select(_ => (byte)_).ToArray();

            string name = reader.ReadString(32, codepage);
            string description = reader.ReadString(512, codepage);
            byte[] mainActorCanUse = reader.ReadBytes(5);
            TargetRangeType targetRangeType = (TargetRangeType)reader.ReadByte();
            byte specialSkillId = reader.ReadByte();
            byte[] attributeImpactType = reader.ReadBytes(12);
            _ = reader.ReadByte(); // padding
            short[] attributeImpactValue = reader.ReadInt16s(12);
            byte successRateLevel = reader.ReadByte();
            _ = reader.ReadByte(); // padding
            byte[] combatStateImpactTypes = reader.ReadInt16s(31).Select(_ => (byte)_).ToArray();

            AttributeImpactType spConsumeImpactType = (AttributeImpactType)reader.ReadInt32();
            AttributeImpactType mpConsumeImpactType = (AttributeImpactType)reader.ReadInt32();

            int spConsumeValue = reader.ReadInt32();
            int mpConsumeValue = reader.ReadInt32();

            int specialConsumeType = reader.ReadInt32();
            AttributeImpactType specialConsumeImpactType = (AttributeImpactType)reader.ReadByte();
            _ = reader.ReadBytes(3); // padding
            int specialConsumeValue = reader.ReadInt32();

            byte level = reader.ReadByte();
            byte[] timesBeforeLevelUp = reader.ReadBytes(4);

            byte requiredActorLevel = reader.ReadByte();
            byte magicLevel = reader.ReadByte();
            _ = reader.ReadByte(); // padding
            uint nextLevelSkillId = reader.ReadUInt32();
            byte isUsableOutsideCombat = reader.ReadByte();
            _ = reader.ReadBytes(3); // padding
            uint[] compositeSkillIds = reader.ReadUInt32s(3);
            uint[] compositeRequiredSkillIds = reader.ReadUInt32s(3);
            byte[] compositeRequiredSkillLevels = reader.ReadBytes(3);
            byte[] compositeRequiredCurrentSkillLevels = reader.ReadBytes(3);
            byte[] compositeRequiredActorLevels = reader.ReadBytes(3);
            byte canTriggerComboSkill = reader.ReadByte();
            _ = reader.ReadBytes(2); // padding

            return new SkillInfo()
            {
                Id = id,
                Type = type,
                ElementAttributes = GetElementAttributes(elementAttributes),
                Name = name,
                Description = description,
                ApplicableActors = GetPlayerActorIds(mainActorCanUse),
                TargetRangeType = targetRangeType,
                SpecialSkillId = specialSkillId,
                AttributeImpacts = GetActorAttributeImpacts(attributeImpactType, attributeImpactValue),
                SuccessRateLevel = successRateLevel,
                CombatStateImpactTypes = GetCombatStateImpactTypes(combatStateImpactTypes),
                SpConsumeImpactType = spConsumeImpactType,
                MpConsumeImpactType = mpConsumeImpactType,
                SpConsumeValue = spConsumeValue,
                MpConsumeValue = mpConsumeValue,
                SpecialConsumeType = specialConsumeType,
                SpecialConsumeImpactType = specialConsumeImpactType,
                SpecialConsumeValue = specialConsumeValue,
                Level = level,
                TimesBeforeLevelUp = timesBeforeLevelUp,
                RequiredActorLevel = requiredActorLevel,
                MagicLevel = magicLevel,
                NextLevelSkillId = nextLevelSkillId,
                IsUsableOutsideCombat = isUsableOutsideCombat,
                CompositeSkillIds = compositeSkillIds,
                CompositeRequiredSkillIds = compositeRequiredSkillIds,
                CompositeRequiredSkillLevels = compositeRequiredSkillLevels,
                CompositeRequiredCurrentSkillLevels = compositeRequiredCurrentSkillLevels,
                CompositeRequiredActorLevels = compositeRequiredActorLevels,
                CanTriggerComboSkill = canTriggerComboSkill,
            };
        }

        private GameItemInfo ReadGameItemInfo(GameBoxReader reader, int codepage)
        {
            uint id = reader.ReadUInt32();
            string name = reader.ReadString(32, codepage);
            string modelName = reader.ReadString(30, codepage);
            string iconName = reader.ReadString(30, codepage);
            string description = reader.ReadString(512, codepage);
            int price = reader.ReadInt32();
            ItemType type = (ItemType) reader.ReadByte();
            WeaponType weaponType = (WeaponType) reader.ReadByte();
            byte[] mainActorCanUse = reader.ReadBytes(5);
            byte[] elementAttributes = reader.ReadBytes(5);
            int ancientValue = reader.ReadInt32();
            ItemSpecialType itemSpecialType = (ItemSpecialType) reader.ReadByte();
            TargetRangeType targetRangeType = (TargetRangeType) reader.ReadByte();
            PlaceOfUseType placeOfUseType = (PlaceOfUseType) reader.ReadByte();
            byte[] attributeImpactType = reader.ReadBytes(12);
            _ = reader.ReadByte(); // padding
            short[] attributeImpactValue = reader.ReadInt16s(12);
            byte[] combatStateImpactTypes = reader.ReadBytes(31);
            _ = reader.ReadByte(); // padding
            short[] combatStateImpactValue = reader.ReadInt16s(31);
            _ = reader.ReadBytes(2); // padding

            var item = new GameItemInfo()
            {
                Id = id,
                Name = name,
                ModelName = modelName,
                IconName = iconName,
                Description = description,
                Price = price,
                Type = type,
                WeaponType = weaponType,
                ApplicableActors = GetPlayerActorIds(mainActorCanUse),
                ElementAttributes = GetElementAttributes(elementAttributes),
                AncientValue = ancientValue,
                ItemSpecialType = itemSpecialType,
                TargetRangeType = targetRangeType,
                PlaceOfUseType = placeOfUseType,
                AttributeImpacts = GetActorAttributeImpacts(attributeImpactType, attributeImpactValue),
                CombatStateImpacts = GetCombatStateImpacts(
                    GetCombatStateImpactTypes(combatStateImpactTypes), combatStateImpactValue),

            };

            if (profile.IsPal3A)
            {
                item.Unknown1 = reader.ReadInt32();
                item.Unknown2 = reader.ReadUInt32();
            }
            else item.ComboCount = reader.ReadInt32();

            item.SpSavingPercentage = reader.ReadInt16();
            item.MpSavingPercentage = reader.ReadInt16();
            item.CriticalAttackAmplifyPercentage = reader.ReadInt16();
            item.SpecialSkillSuccessRate = reader.ReadInt16();
            if (profile.IsPal3A)
            {
                item.CreatorActorId = (PlayerActorId)reader.ReadInt32();
                item.MaterialId = reader.ReadUInt32();
                item.ProductType = reader.ReadInt32();
                item.ProductId = reader.ReadUInt32();
                item.RequiredFavorValue = reader.ReadUInt32();
            }
            else
            {
                item.OreId = reader.ReadUInt32();
                item.ProductId = reader.ReadUInt32();
                item.ProductPrice = reader.ReadInt32();
                item.SynthesisMaterialIds = reader.ReadUInt32s(2);
                item.SynthesisProductId = reader.ReadUInt32();
            }
            return item;
        }

        private ComboSkillInfo ReadComboSkillInfo(GameBoxReader reader, int codepage)
        {
            string name = reader.ReadString(32, codepage);
            uint id = reader.ReadUInt32();
            uint[] mainActorRequirements = reader.ReadUInt32s(4);
            ElementPositionRequirementType[] elementPositionRequirements = reader.ReadBytes(4)
                .Select(_ => (ElementPositionRequirementType)_).ToArray();
            uint skillId = reader.ReadUInt32();
            WeaponType[] weaponTypeRequirements = reader.ReadBytes(4).Select(_ => (WeaponType)_).ToArray();
            _ = reader.ReadBytes(4); // not used
            ActorCombatStateType[] combatStateRequirements = reader.ReadInt32s(3)
                .Select(_ => (ActorCombatStateType)_).ToArray();
            string description = reader.ReadString(512, codepage);
            TargetRangeType targetRangeType = (TargetRangeType)reader.ReadByte();

            byte[] attributeImpactType = reader.ReadBytes(12);
            _ = reader.ReadBytes(3); // padding
            short[] attributeImpactValue = reader.ReadInt16s(12);

            int unknown = profile.IsPal3A ? reader.ReadInt32() : 0;

            return new ComboSkillInfo()
            {
                Name = name,
                Id = id,
                MainActorRequirements = mainActorRequirements,
                ElementPositionRequirements = elementPositionRequirements,
                SkillId = skillId,
                WeaponTypeRequirements = weaponTypeRequirements,
                CombatStateRequirements = combatStateRequirements,
                Description = description,
                TargetRangeType = targetRangeType,
                AttributeImpacts = GetActorAttributeImpacts(attributeImpactType, attributeImpactValue),
                Unknown = unknown,
            };
        }

        private static Dictionary<ElementType, int> GetElementAttributeValues(int[] elementAttributeValues)
        {
            Dictionary<ElementType, int> elementAttributeValueMap = new ();

            foreach (ElementType elementType in Enum.GetValues(typeof(ElementType)))
            {
                if (elementType == ElementType.None) continue;
                elementAttributeValueMap[elementType] = elementAttributeValues[(int)elementType - 1];
            }

            return elementAttributeValueMap;
        }

        private static Dictionary<ActorAttributeType, int> GetActorAttributeValues(int[] attributeValues)
        {
            Dictionary<ActorAttributeType, int> attributeValueMap = new ();

            foreach (ActorAttributeType attributeType in Enum.GetValues(typeof(ActorAttributeType)))
            {
                attributeValueMap[attributeType] = attributeValues[(int)attributeType];
            }

            return attributeValueMap;
        }

        private static HashSet<PlayerActorId> GetPlayerActorIds(byte[] mainActorCanUse)
        {
            HashSet<PlayerActorId> playerActorIds = new ();

            for (int i = 0; i < 5; i++)
            {
                if (mainActorCanUse[i] == 1)
                {
                    playerActorIds.Add((PlayerActorId)i);
                }
            }

            return playerActorIds;
        }

        private static HashSet<ObjectElementType> GetElementAttributes(byte[] elementAttributes)
        {
            HashSet<ObjectElementType> elementAttributeSet = new ();

            for (int i = 0; i < 5; i++)
            {
                if (elementAttributes[i] == 1)
                {
                    elementAttributeSet.Add((ObjectElementType)i);
                }
            }

            return elementAttributeSet;
        }

        private static Dictionary<ActorCombatStateType, CombatStateImpactType> GetCombatStateImpactTypes(
            byte[] combatStateImpactTypes)
        {
            Dictionary<ActorCombatStateType, CombatStateImpactType> combatStateImpacts = new ();

            foreach (ActorCombatStateType combatState in Enum.GetValues(typeof(ActorCombatStateType)))
            {
                CombatStateImpactType impactType = (CombatStateImpactType)combatStateImpactTypes[(int) combatState];
                if (impactType != CombatStateImpactType.None)
                {
                    combatStateImpacts[combatState] = impactType;
                }
            }

            return combatStateImpacts;
        }

        private static Dictionary<ActorCombatStateType, CombatStateImpact> GetCombatStateImpacts(
            Dictionary<ActorCombatStateType, CombatStateImpactType> combatStateImpactTypes,
            short[] combatStateImpactValues)
        {
            Dictionary<ActorCombatStateType, CombatStateImpact> combatStateImpacts = new ();

            foreach (ActorCombatStateType combatState in Enum.GetValues(typeof(ActorCombatStateType)))
            {
                short impactValue = combatStateImpactValues[(int) combatState];
                if (impactValue != 0)
                {
                    combatStateImpacts[combatState] = new CombatStateImpact
                    {
                        Type = combatStateImpactTypes.GetValueOrDefault(combatState, CombatStateImpactType.None),
                        Value = impactValue
                    };
                }
            }

            return combatStateImpacts;
        }

        private static Dictionary<ActorAttributeType, AttributeImpact> GetActorAttributeImpacts(
            byte[] attributeImpactType, short[] attributeImpactValue)
        {
            Dictionary<ActorAttributeType, AttributeImpact> attributeImpacts = new ();

            foreach (ActorAttributeType attributeType in Enum.GetValues(typeof(ActorAttributeType)))
            {
                short impactValue = attributeImpactValue[(int) attributeType];
                if (impactValue != 0)
                {
                    attributeImpacts[attributeType] = new AttributeImpact()
                    {
                        Type = (AttributeImpactType)attributeImpactType[(int)attributeType],
                        Value = impactValue,
                    };
                }
            }

            return attributeImpacts;
        }
    }
}
