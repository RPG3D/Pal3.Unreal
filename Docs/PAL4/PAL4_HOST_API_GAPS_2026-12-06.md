# PAL4 宿主 API 缺口清单（2026-12-06）

本清单记录 `AsHostTable.Generated.cs` 中已注册但 `Pal4GameSession` 没有实现的脚本宿主 API，供以后择机补桩。生成时已包含 `giNpcBlendIn` / `giNpcSetAng` 修复。

## 现状

- 游戏侧注册 `gi*`：**264**；有 handler：**101**；无 handler：**163**；显式 NoOp：**5**。
- 运行时 `stub-stats`（旧包）：`hosts=318 implemented=109 missing=209`；新增 NPC、世界地图与结局回标题实现后实现数应 +5。
- Q08 现场实际触发的空桩：`giGOBReset` ×41、`giCloseWeather` ×2、`giSetMinimapLevel` ×1、`giShowTutorial` ×1。
- **2026-12-06 已补**：`giEffectAttachToPlayer` / `giEffectDetachFromPlayer`（第三个参数按原版是左手标志；`attach:player:<slot>:L/R`，M14 的 H_TL03.2 等手部效果），并修正 `giEffectAttachToCurrentPlayer`/`giEffectAttachToNpc` 的同参数语义、`giWorldMapSetState`（`worldMap.init` 解锁表）、`giShowWorldMap`（原版大地图 UI + 选择后执行 `worldMap.<目的地>`；非迷宫场景可按 M / 触屏「御剑」主动打开）、`giGotoLogo`（M19 结局片尾后回原版主菜单并重置 BGM）。
- 完整注册顺序以 `Script/Pal4.Core/AngelScript/AsHostTable.Generated.cs` 为准；handler 是否缺失可由 `Pal4GameSession` 的字典键静态比对，运行时可随时用 `stub-stats` 复核。

## 优先实施建议

1. **过场/相机**：`giArenaReady` / `giArenaReadyRestore` / `giArenaHint`（NoOp）、`giArenaComeFromHere`、`giCameraCtrl*`、`giCameraSetCollide`、`giCameraSetDistOptEnable`。
2. **NPC 行为**：`giNpcCreate` / `giNpcDelete`、`giNpcPauseBeh` / `giNpcResumeBeh`、`giNpcSetEmotion` / `giNpcResetEmotion`、`giNpcFaceTo*`、`giNpcAttachEffect` / `giNpcDetachEffect`、`giNPCFlyTo`。
3. **GOB/特效**：`giGOBReset`、`giGOBScale`、`giGOBMovment`、`giGOBAttachToPlayer` / `giGOBDetachFromPlayer`、`giGOBSetPosition`、`giCGEffPlay` / `giCGEffStop`、`giMSTBlendIn` / `giMSTBlendOut`。
4. **玩家/队伍/经济**：`giPlayerSetLeader`、`giPlayerInTeam` / `giPlayerOutTeam`、`giPlayerSetAttr`、`giSetPlayerLevel`、装备/技能/换装、`giAddMoney` / `giGetMoney` / `giPayMoney`。
5. **UI/地图**：`giShowSignpost`、`giShowHint`、`giShowQuestDialog`、`giShowTutorial`、`giSetMinimapLevel` / `giSetMinimapExpmode`、`giStartUiTimer` 系列。
6. **战斗**：`giStartCombat`、`giAddCombatMonster`、`giConfigCombat*`（整套战斗未接）。
7. **音频**：`giScriptMusicMute` / `giScriptMusicPause` / `giScriptMusicResume`、`gi2DSoundStop` / `gi2DSoundStopID`。
8. **其他**：天气、红闪（OpenPAL4 本身为空）、怪物、交易/拼图/解谜、`giGotoLogoWait` 等。

## 显式 NoOp（5）

`giArenaReady`, `giArenaReadyRestore`, `giArenaHint`, `giIMMBegin`, `giIMMEnd`

## 完整缺口清单（163）

### Other（63）

`giNewGame`, `giSystemExchange`, `giGetGoodsOpenCondition`, `giOpenWeather`, `giCloseWeather`, `giSetMinimapExpmode`, `giGetRandnum`, `giFlushTailYAngle`, `giAddCombatMonster`, `giConfigCombatParam`, `giConfigCombatBgm`, `giConfigCombatCamera`, `giStartCombat`, `giGOMTouch`, `giSetPlayerLevel`, `giAddPlayerEquip`, `giOpenMovieFlag`, `giAddQuestComplatePercentage`, `giAddEquipment`, `giSetFullHP`, `giSetFullMP`, `giGetPlayerLevel`, `giGetPuzzleGameResult`, `giEventVolumeVisible`, `giAllPlayerGarb2`, `giAllPlayerGarb1`, `giGetVisibleMonster`, `giGrantSystemUi`, `giOpenSystemUi`, `giGrantSmithSystem`, `giGrantMagicSystem`, `giScriptClearCTXButCurrent`, `giAddMoney`, `giPayMoney`, `giHideGASkillObject`, `giLINGSHALegsInjured`, `giLINGSHALegsHealing`, `giStartUiTimer`, `giGetMoney`, `giGetQuestDialogResult`, `giCheckEquipInInventory`, `giRemoveEquipment`, `giAddPrescription`, `giEnableShadow`, `giAddRoundTimes`, `giConfigCombatGroundCamera`, `giAddPlayerFavor`, `giGetPalTestResult`, `giSetMinimapLevel`, `giMstAttachEffect`, `giMstDetachEffect`, `giConfigCombatVipMonster`, `giEnableSTS`, `giClearUiTimer`, `giPauseUiTimer`, `giResumeUiTimer`, `giSetFullRage`, `giCurrentPlayerEndMove`, `giStartTradeSystem`, `giStartPuzzleGame`, `giStartJigsawGame`, `giNPCFlyTo`, `giGotoLogoWait`

### Camera（10）

`giCameraCtrlYPR`, `giCameraCtrlDist`, `giCameraCtrlYPRD`, `giCameraGetDist`, `giCameraGetYaw`, `giCameraGetPitch`, `giCameraGetRoll`, `giCameraSetCollide`, `giCameraSetDistOptEnable`, `giCameraRunCircle`

### Arena（4）

`giArenaComeFromHere`, `giArenaGetName`, `giArenaGetArea`, `giArenaSkillEnable`

### Player（29）

`giPlayerSetLeader`, `giPlayerAttachCollision`, `giPlayerDetachCollision`, `giPlayerInTeam`, `giPlayerOutTeam`, `giPlayerSetAttr`, `giPlayerGetLeader`, `giPlayerUnHoldAct`, `giPlayerAddSkill`, `giPlayerRandomPosition`, `giPlayerGarb2`, `giPlayerGarb1`, `giPlayerSetEmotion`, `giPlayerResetEmotion`, `giPlayerTakeARest`, `giPlayerSetPosRot`, `giPlayerSetPosRot`, `giPlayerForbidenSkill`, `giPlayerHookEffect`, `giPlayerDetachEffect`, `giPlayerSetRot`, `giPlayerFaceToPlayer`, `giPlayerFaceToNpc`, `giPlayerBackTo`, `giPlayerBlendOut`, `giPlayerBlendIn`, `giPlayerFaceToCurrentPlayer`, `giPlayerDoActionRepeat`, `giPlayerEndActionRepeat`

### Npc（16）

`giNpcCreate`, `giNpcDelete`, `giNpcPauseBeh`, `giNpcResumeBeh`, `giNpcUnHoldAct`, `giNpcSetEmotion`, `giNpcResetEmotion`, `giNpcAttachEffect`, `giNpcDetachEffect`, `giNpcBackTo`, `giNpcSetRot`, `giNpcFaceToNpc`, `giNpcFaceToPlayer`, `giNpcDoActionRepeat`, `giNpcEndActionRepeat`, `giNpcEndMove`

### Monster（3）

`giMonsterStopPursuit`, `giMonsterSetHide`, `giMonsterSetVisible`

### ScriptMusic（3）

`giScriptMusicMute`, `giScriptMusicPause`, `giScriptMusicResume`

### WorldMap（已实现）

`giWorldMapSetState`、`giShowWorldMap`

### 2DSound（2）

`gi2DSoundStop`, `gi2DSoundStopID`

### CGEff（2）

`giCGEffPlay`, `giCGEffStop`

### Show（4）

`giShowHint`, `giShowSignpost`, `giShowQuestDialog`, `giShowTutorial`

### PlayerCurrent（10）

`giPlayerCurrentRandomPosition`, `giPlayerCurrentSetEmotion`, `giPlayerCurrentResetEmotion`, `giPlayerCurrentGetPosX`, `giPlayerCurrentGetPosZ`, `giPlayerCurrentDoAction`, `giPlayerCurrentEndAction`, `giPlayerCurrentWalkTo`, `giPlayerCurrentFaceToGOB`, `giPlayerCurrentMovment`

### GOB（10）

`giGOBAttachToPlayer`, `giGOBAttachToCurrentPlayer`, `giGOBDetachFromPlayer`, `giGOBDetachFromCurrentPlayer`, `giGOBAttachToNpc`, `giGOBDetachFromNPC`, `giGOBSetPosition`, `giGOBReset`, `giGOBMovment`, `giGOBScale`

### Pet（1）

`giPetShow`

### Ui（1）

`giUiTimerGetSaveData`

### Flash（2）

`giFlashOutRed`, `giFlashInRed`

### Object（1）

`giObjectDoAction`

### MST（2）

`giMSTBlendOut`, `giMSTBlendIn`

