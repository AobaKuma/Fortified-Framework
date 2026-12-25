# BVR 系統 × Vehicle Framework 完整相容計畫

> 狀態：M1、M2、M3（改為傘兵，見 §6.7）、M4（見 §6.8）、M5 的雷達車、防空車、導彈發射車、電子戰車、砲塔方向（見 §6.9–§6.11、§6.13）已實作並通過遊戲內自動測試（2026-12-10，`_Sources/FortifiedVF.AutoTest -WithDmse`，154 項通過、0 失敗；傘兵一步因 VF 投放失敗而略過）；M5 的旅隊節點延後（見 §6.12）；M6 已實作（見 §6.14），已通過遊戲內自動測試（2026-12-18，164 項通過、0 失敗）；工作坊說明未做
> 範圍：FFF Aerospace 的飛彈／BVR 防空／雷達／電子戰／封鎖空域／打擊規劃（`FFF_AerospaceFeatures.Missiles`）
> 對象：Vehicle Framework（`SmashPhil.VehicleFramework`，本機原始碼 `Mods/Vehicle-Framework`，1.7.2537）

---

## 0. 目標

「完整相容」定義為以下四件事都成立：

1. **VF 飛行載具是 BVR 的合法目標**：世界地圖上飛行中的 `AerialVehicleInFlight`、地圖上降落／空投／掃射中的 `VehicleSkyfaller_*`，都能被 FFF 的雷達偵測、警報顯示、被攔截，結果用 VF 自己的墜毀流程呈現。
2. **VF 載具可以是 BVR 的平台**：雷達車、防空飛彈車、TEL（打擊用發射車）、電子戰車可以用 VF 載具做，接進現有的感測器／效果器網路。
3. **飛彈對地面載具的傷害正確**：爆炸、直擊、穿甲、殘骸傷害走 VF 的分區裝甲與元件損傷，而且打擊規劃能選載具當目標。
4. **兩套防空不打架**：VF 內建的世界層防空（`AirDefense` / `AntiAircraft` / Flak）與 FFF 的防空網路有明確的接管規則；封鎖空域會出現在 VF 的起飛規劃裡。

### 不做（這一輪）

- Vehicle Map Framework（`OELS.VehicleMapFramework`，載具上有地圖）的「載具地圖當據點」：列為 §8 後續。
- VF 載具自己的砲塔改用 FFF 攔截彈（VF `VehicleTurret` 的地對空射擊）：P3 只做「載具上的 FFF comp」，不改 VF 砲塔。
- 1.5 支援。只出 1.6 / 1.7。

---

## 1. 現況

### 1.1 FFF 這邊已有的擴充點（不必改核心就能接）

| 擴充點 | 位置 | 用途 |
|---|---|---|
| `IAirTrack` + `AirTrackProvider` | `Framework/AirDefenseFramework.cs`、`World/WorldComponent_AirDefenseNetwork.cs` | 外部世界層航跡；網路會自動包成 `ExternalAirTrack` 管偵測／鎖定狀態 |
| `IBlockadeTargetHandler` | `World/Alert/BlockadeInterception.cs` | 封鎖圈裡的飛行物：`InFlight` 判定與命中處理（轉移船就是這樣接的） |
| `AirTargetExtension`（DefModExtension） | `AirDefense/AirTargetExtension.cs` | 隱身、速度、高度、距離等級、領域、末端攔截倍率、殘骸外觀 |
| `IAirPayloadHolder` | `AirDefense/Patch_MakeDropPodAt.cs` | 來襲物列出艙內 pawn（判陣營、擊落時處理） |
| `IInterceptResolver` | 同上 | 被攔截時自訂結果（不用預設殘骸艙） |
| `IAirContactLabel` | 同上 | 警報裡的接觸名稱 |
| `IAirSensor` / `IAirEffector` / `IMapAirEffector` | `Framework/AirDefenseFramework.cs` | 第三方感測器、世界層武器、地圖層武器；`MapComponent_AirEffectors.RegisterAll` 註冊 |
| `AirDefenseModifier` / `AirDefensePipeline` | 同上 | 數值修正鏈（偵測、鎖定、命中、識破誘餌） |
| `AirDefenseHooks.MapAllows/WorldAllows` 事件 | `World/AirDefenseHooks.cs` | 事件否決與通知 |
| `ICombatCompat` 模式 | `Common/CombatCompat.cs` + `FortifiedCE` | 「核心不引用外部 mod、相容組件在啟動時塞實作」的既有範例 |

### 1.2 FFF 目前**接不到** VF 的地方

- **地圖層來襲**：`Patch_MakeDropPodAt` 只攔 `SkyfallerMaker.SpawnSkyfaller`；`Patch_ShipJobArrive` 只攔原版穿梭機。VF 的 `VehicleSkyfaller` **繼承 `Thing` 不是 `Skyfaller`**，由 `VehicleSkyfallerMaker` 建立、各 ArrivalModeWorker／ArrivalAction 直接 `GenSpawn.Spawn`（CenterDrop、EdgeDrop、TargetedDrop、LandToCell、CrashInMap、StrafeMap、Airdrop），全部繞過現有攔截。
- **`CombatDomainUtility.Of(Thing)` / `AirDefenseDetectionUtility.PawnsIn`** 只認 `Skyfaller.innerContainer`、`ActiveTransporter`、`CompTransporter`；`VehicleSkyfaller.vehicle` 和 `VehiclePawn.AllPawnsAboard` 都不認得。
- **世界層**：`AerialVehicleInFlight` 不是 `IAirTrack`，也不在 `BlockadeHitUtility.InFlight` 的名單 → 不被偵測、不觸發封鎖、不出現在 `Alert_WorldIncoming`。
- **地圖層追蹤模型假設「收起來、到時再放出來」**：`RegisterIncoming` 會 `DeSpawn` 來襲物，`AirDefenseTarget.Resolve` 再生成。VF 的 `VehicleSkyfaller_FlyOver` / `_Strafe` 是**全程在地圖上飛**、邊飛邊投彈掃射，不能收起來 → 需要核心新增「活目標」型態（§3 P2b）。

### 1.3 VF 這邊相關的結構

- `AerialVehicleInFlight : DynamicDrawnWorldObject`：`vehicle`、`flightPath`（`FlightNode` 清單，`First/Last/DistanceLeft/Circling/InRecon`）、`position`、`transition`、`speedPctPerTick`、`DrawPosAhead(int)`、`TakeDamage(DamageInfo, IntVec2)`、`InitiateCrashEvent(WorldObject culprit, params string[] reasons)`。
- VF 自己的世界防空：`Vehicles.World.AirDefense`（掛在據點的 WorldObjectComp）＋ `AirDefensePositionTracker`（世界元件，探照錐掃描、Flak 攻擊），受 `VehicleMod.settings.main.airDefenses` 開關。
- 地圖層：`VehicleSkyfaller_Arriving` / `_Crashing`（`_Crashing : _Arriving`，現成的墜毀演出）/ `_Leaving` / `_FlyOver` / `_Strafe`；轟炸彈是 `ProjectileSkyfaller`。
- AI 空降：`Raiders/PawnsArrivalModeWorker_Airdrop`、`Harmony/Patches/Patch_NpcAi.cs`。
- `VehicleDef : ThingDef` → `AirTargetExtension` 可以直接掛在 VehicleDef 的 `modExtensions`。
- 載具 comp：`VehicleComp`（`CompVehicleLauncher`、`CompFueledTravel` 皆是）。

---

## 2. 架構

### 2.1 新組件 `FortifiedVF`

比照 `FortifiedCE`：

```
_Sources/FortifiedVF/FortifiedVF.csproj   只有 net10.0 → 1.7/VF/Assemblies（Aerospace 只編進 1.7 的 Fortified.dll，所以沒有 1.6 版）
                                          參考 Fortified.dll、Vehicles.dll、SmashTools.dll（預設取工作坊 3014915404 的 1.7/Assemblies，
                                          可用 -p:VehicleFrameworkAssemblies= 覆寫）
1.7/VF/{Assemblies,Languages}（之後視需要加 Defs、Patches）
```

`LoadFolders.xml` 的 v1.7 加 `<li IfModActive="SmashPhil.VehicleFramework">1.7/VF</li>`（放在 `1.7/Odyssey` 之後）。

原則：
- **Fortified.dll 永遠不引用 Vehicles.dll**。需要的核心改動只能是「新增中立的擴充介面」，VF 實作在 `FortifiedVF`。
- `FortifiedVF` 的 Harmony patch 掛自己的分類 `FFF.VF`：Fortified 的 `harmony.PatchCategory(string)` 只掃 Fortified 組件，所以由 `VFCompatBootstrap` 在 Missiles 功能啟用時自己 `PatchCategory(本組件, "FFF.VF")`。
- VF 改版斷 API 時只壞 `FortifiedVF`：啟動時用 `AccessTools` 檢查關鍵成員，缺了就記一行 warning 並停用該子功能，不拋例外。

### 2.2 核心需要新增的中立介面（Fortified.dll）

| 新增 | 原因 |
|---|---|
| `IAirPayloadDomain`（或擴充 `CombatDomainUtility.Of(Thing)` 加一個 resolver 委派清單） | 讓 `VehicleSkyfaller` 回報領域與 `AirTargetExtension`（取自 `vehicle.VehicleDef`） |
| `AirDefenseDetectionUtility.PawnsIn` 加 resolver 委派清單 | `VehicleSkyfaller` → `vehicle.AllPawnsAboard`；或讓 FortifiedVF 用 `IAirPayloadHolder` 包裝（但 VehicleSkyfaller 是 VF 的型別，不能直接實作介面 → 必須是委派） |
| `IInterceptResolver` 同樣改成「物件本身實作 **或** 註冊的 resolver」 | 理由同上 |
| **活目標**：`MapComponent_AirDefense.RegisterLiveTarget(Thing flyer, Faction defender, ILiveAirTarget adapter)` | FlyOver/Strafe 不能 DeSpawn；見 P2b |
| `AirspaceRestrictionUtility.CheckRoute` 已存在，無需新增 | P5 直接用 |

這些改動都是「多一個查詢點」，原版與現有內容行為不變。

---

## 3. 分階段實作

### P1 世界層：`AerialVehicleInFlight` 成為 BVR 航跡

**檔案**：`FortifiedVF/World/AerialVehicleAirTrack.cs`、`VFAirTrackProvider.cs`、`VFBlockadeTarget.cs`

1. `AerialVehicleAirTrack : IAirTrack`（包裝，不 patch VF 型別）：
   - `Self` = 該 `AerialVehicleInFlight`；`Attacker` = `vehicle.Faction`。
   - `Destination` = `flightPath.Last.Tile`；盤旋（`Circling`/`InRecon`）時當成在該 tile 上空盤旋。
   - `PositionAt(ticksAhead)`：沿 `flightPath` 節點逐段推進（`transition` + `speedPctPerTick` × ticks，跨節點時換段）。VF 有 `DrawPosAhead(int)` 可先試用；若它只算當前段，就自己走節點。必須無副作用。
   - `TicksToArrival`：`DistanceLeft` / 角速度；`VariableSpeed = false`（VF 等速）。
   - `Signature`：VehicleDef 上有 `AirTargetExtension` 就用；沒有則從 VF 的飛行速度 stat 推 `speed`，`altitude` 給「中空」預設（例如 3000 m），`stealthLevel = 0`。
   - `AltitudeAt`：起飛／降落段（`transition` 頭尾）做爬升俯衝；其餘巡航高度。
   - `Notify_Intercepted(Faction by)`：依命中傷害呼叫 `TakeDamage(new DamageInfo(...), cell)`（隨機選載具元件格）；載具失去飛行能力（VF 的 `CompVehicleLauncher` 判定）或 HP 低於門檻 → `InitiateCrashEvent(culprit: 攔截據點, "FFF.VF.ShotDownReason".Translate(by))`。**不**呼叫 `InterceptedPawnUtility`（VF 的 `IncidentWorker_ShuttleDowned` 會產生墜機點並處理乘員）。
2. `VFAirTrackProvider : AirTrackProvider`：每次 `CollectTracks` 列出所有飛行中（`Flying`）的 `AerialVehicleInFlight`；快取以 world object ID 為鍵，物件消失就丟。
   - 範圍：**所有陣營**都提供；防空網路自己判斷敵我（友軍飛過不會被打）。
3. `VFBlockadeTarget : IBlockadeTargetHandler`：`InFlight` = `AerialVehicleInFlight.Flying`；`TryApplyHit` 走同一套傷害／墜毀邏輯。
4. 抵達回報：patch `AerialVehicleInFlight.ArriveAtTile` 前綴，最後一個節點時呼叫 `WorldComponent_AirDefenseNetwork.ReportArrival(track)`，讓目的地據點的地圖層接手（接 P2a）。
5. 警報：敵對載具飛向玩家據點時出現在 `Alert_WorldIncoming`；`IAirContactLabel` 對未識別目標顯示「未知飛行器」。

**與 VF 自帶防空的接管規則**：
> M1 實作時確認：VF 1.7.2537 的 `OrderFlyToTiles` 已把 `AirDefensePositionTracker.RegisterAerialVehicle` 註解掉，VF 自帶的世界防空目前不會接戰任何載具，所以 M1 **不做**接管補丁。VF 恢復這段程式碼時再依下列規則補上。

（原規劃）新設定 `vfAirDefenseTakeover`，預設開：
- 開：patch `AirDefensePositionTracker` 的註冊入口（`RegisterAerialVehicle` 或 `WorldComponentTick`），對「FFF 防空網路會處理的據點」不跑 VF 的探照錐與 Flak；沒有 FFF 防空的據點仍由 VF 處理（避免把 VF 的難度整個拿掉）。
- 關：兩套並存，各打各的。
- 判定「FFF 會處理」= `WorldComponent_SettlementDefense.HasActiveDefense(parent)` 或該 tile 有 FFF 防空節點。

### P2a 地圖層：降落／空降的 `VehicleSkyfaller_Arriving`

**檔案**：`FortifiedVF/Map/Patch_VehicleSkyfallerArrival.cs`、`VehicleSkyfallerPayload.cs`

1. 單一攔截點：postfix `VehicleSkyfaller_Arriving.SpawnSetup(map, respawningAfterLoad)`（`!respawningAfterLoad` 時），涵蓋所有 ArrivalModeWorker 與 `PawnsArrivalModeWorker_Airdrop`，不必逐個 patch 生成點。排除 `_Crashing`（已在墜毀）。
2. 陣營：`vehicle.Faction`；`comp.ResolveDefender(faction)` 有防禦方才收起。
3. 收起後由 `AirDefenseTarget` 持有；未被攔截 → 原物件重新生成，VF 的降落流程照常（需驗證 `VehicleSkyfaller_Arriving` DeSpawn→Spawn 後內部計時與 `vehicle` 引用不會壞：重點看 `SpawnSetup` 是否重設 `ticksToImpact`、是否重複 `vehicle.DeSpawn`）。如果重生不安全 → 改用 P2b 的活目標模式（不收起、只在命中時轉成墜毀）。
4. 被攔截（registered resolver 版的 `IInterceptResolver`）：在原落點附近生成 `VehicleSkyfaller_Crashing`（VF 現成的墜毀演出、碎片、傷害），載具本體依命中套傷害；乘員由 VF 墜毀處理，不走殘骸空投艙。
5. 領域與特徵：`CombatDomainUtility.Of` 的 resolver 回傳 `vehicle.VehicleDef` 上的 `AirTargetExtension`（沒有時：空中、預設值）。
6. 玩家自己的降落：與 `Patch_ShipJobArrive` 一致，敵方地圖上的雷達也會攔玩家的 VF 載具（敵方據點的地圖層防空）。

### P2b 地圖層：FlyOver / Strafe（活目標）

這是唯一需要較大核心改動的部分。

1. 核心：`MapComponent_AirDefense` 新增「活目標」：
   - 不 DeSpawn；`AirDefenseTarget` 持有 `Thing` 引用與一個 `ILiveAirTarget` adapter（`DrawPos`、`TicksRemaining`、`TryApplyHit(hitChance, by)`、`Alive`）。
   - 接戰階段直接用 `MapAirPhase.Terminal` + `Hovering = true` 的路徑（盤旋導彈已有：`TicksToImpact` = 剩餘飛行時間），中過程攔截彈從火控雷達朝 `DrawPos` 飛。
   - 存檔：活目標只存 Thing 引用（`Scribe_References`），載入後 adapter 由 resolver 重建。
2. VF 端：postfix `VehicleSkyfaller_FlyOver.SpawnSetup` 註冊；adapter 的 `TryApplyHit` → 在目前位置把 FlyOver 換成 `_Crashing`（拿掉 FlyOver、以相同 vehicle 生成 Crashing）。
3. `ManPortableSAM`、`CompTerminalCIWS`、`CompBuildingTurretGun` 都能對活目標開火（走現有 `IMapAirEffector` 判定即可，只要階段與高度對）。
4. VF 的轟炸彈 `ProjectileSkyfaller`：**不**列為攔截目標（數量多、時間短），只在 P6 視需要加 CIWS。

### P3 VF 載具作為 BVR 平台

**檔案**：`FortifiedVF/Comps/CompVehicleAirSensor.cs`、`CompVehicleAirEffector.cs`、`CompVehicleMissileLauncher.cs`、`CompVehicleJammer.cs`

1. 每個是 `VehicleComp`，**包裝**既有的 FFF 屬性類別（例如沿用 `CompProperties_SearchRadar` 的欄位），不複製邏輯：
   - 雷達車 → `IAirSensor`（地圖層預警窗口＋世界層探測半徑）。
   - 防空車 → `IMapAirEffector`（地圖層）；彈藥用 VF 的貨艙或 comp 自己的彈倉（與 `CompMissileLauncher` 相同的裝填工作）。
   - TEL → 能被 `CompStrikeConsole` / `MapComponent_StrikePlanner` 當發射源（確認發射源查詢是看 `CompMissileLauncher` 還是介面；若是具體型別，核心抽一個 `IMissileLaunchSite` 介面）。
   - 電子戰車 → `CompJammer` 等效。
2. 註冊：`VehiclePawn.SpawnSetup` / `DeSpawn` 時 `MapComponent_AirEffectors.RegisterAll/DeregisterAll`。
3. 運作條件（`Online`）：需要「部署」狀態——載具停止、引擎關閉、指定角色（雷達操作員）有人。未部署時雷達關閉、發射器不能開火（行進間不能射，貼近真實 TEL/SAM）。用 gizmo 切換「部署／收起」，部署需要時間。
4. 砲塔頭方向：`CompTurretFacingRenderer` 的轉向需求改走一個 `ITurretFacing` 介面，VF 端以 `VehicleTurret` 角度實作（或由 comp 自己畫發射架）。
5. **旅隊層（世界）**：載具旅隊裡有部署過的雷達／防空車時，旅隊作為 `IAirDefense` 節點（`WorldObjectComp` 掛在 `VehicleCaravan`），可攔截飛向自己 tile 的目標。這一項放在 P3 最後，若 `VehicleCaravan` 不好掛 comp 就延後。

範例 Def：`_Sources/Examples` 加一台 VF 雷達車與一台 SAM 車（無貼圖也行，驗證用）。

### P4 傷害與打擊

1. 爆炸：`MissileExplosion.Do` → `GenExplosion`，VF 已 patch 爆炸對載具的傷害分配；需驗證導彈大半徑爆炸對大型載具（多格）的結果合理（不會每格都吃一次全額）。
2. 直擊：檢查所有直接 `TakeDamage` 的戰鬥部／酬載（刀刃、鎢針、穿甲彈頭），對 `VehiclePawn` 改呼叫 VF 的「指定格受擊」路徑，讓元件損傷與裝甲正確。`DirectArmorPenetration` 的刻度對 VF 裝甲值是否合理 → 用 2–3 台常見載具（VVE 坦克、RimThunder）實測數值表。
3. CE + VF 同時啟用：`ICombatCompat.TryDoMissileExplosion` 優先；確認 VF 的 CE 相容（Vehicles 的 CE patch）不會吃掉兩次傷害。
4. 打擊規劃：`Dialog_StrikePlan` / `StrikeRoundUtility` 的目標選擇要能選 `VehiclePawn`；導引類型（`GuidanceType`）對移動中的載具：主動尋標可追、座標導引打預定點。
5. 攔截殘骸（`InterceptDebris`）落在載具上的傷害一併走 VF。
6. 世界層打擊命中載具旅隊：`WorldObject_Missile` 命中 tile 上是 `VehicleCaravan` 時對載具造成傷害（目前對一般旅隊的處理要延伸）。

### P5 介面與規劃

1. VF 起飛規劃（`LaunchTargeter`）：在航線預覽時呼叫 `AirspaceRestrictionUtility.CheckRoute(faction, origin, target)`，穿越封鎖圈就在游標旁顯示警告文字（比照 `TransferAirDefenseIntegration.AirspaceProblem`），不阻止起飛。
2. 世界覆蓋圖：`showBVRWorldCoverage` 開啟時在 VF 航線規劃中也畫敵方防空圈。
3. 翻譯：`1.7/VF/Languages/{English,ChineseTraditional,ChineseSimplified}/Keyed/FFF_VF.xml`（擊落原因、未知飛行器、部署 gizmo、接管設定）。繁中詞彙依現有 DMS 詞彙表。
4. 設定頁：Aerospace 設定區塊在 VF 啟用時多一段「Vehicle Framework」：接管 VF 世界防空、VF 載具預設高度。
5. `ConceptTeachUtility`：第一次有 VF 飛機被雷達偵測時提示。

### P6 收尾：多人、存檔、效能

1. Multiplayer：`Common/MultiplayerCompat.cs` 對新增 gizmo（部署／收起）與設定註冊同步方法；攔截擲骰已在模擬內，不需特別處理。
2. 存檔：
   - 航跡由 provider 即時提供，不進存檔 → 移除 VF 或 FortifiedVF 後存檔不壞。
   - 活目標用 Thing 引用，VF 移除時該引用為 null → 載入時清掉。
   - 載具上的 comp 存在載具上，移除 FortifiedVF 只會產生 VF 自己的「找不到 comp class」錯誤 → 文件註明。
3. 效能：`VFAirTrackProvider` 每次收集是 O(世界物件)；改成監聽 `AerialVehicleInFlight.SpawnSetup/Destroy` 維護清單。`PositionAt` 在攔截求解中會被反覆呼叫 → 節點長度預先快取。

---

## 4. 測試計畫

延用 `_Tools/TESTING.md` 的流程，並在 `FortifiedVF` 加 Dev actions：

| # | 情境 | 預期 |
|---|---|---|
| T1 | 敵對 VF 飛機（dev 生成 `AerialVehicleInFlight`）飛向有 FFF 雷達＋SAM 的玩家據點 | 世界警報出現、鎖定、攔截彈飛出、命中後 VF 墜機事件，墜機點有載具與乘員 |
| T2 | 同上但沒有 FFF 防空，VF 防空開啟 | VF Flak 照常 |
| T3 | 接管開／關 × 據點有／無 FFF 防空 四種組合 | 只有一套在打 |
| T4 | 玩家 VF 飛機穿越敵對 NPC 封鎖圈 | 起飛規劃顯示警告；飛行中被接戰 |
| T4b | 玩家 VF 飛機飛越中立陣營（含它的封鎖圈） | 被偵測到時扣 5 好感，每趟每陣營一次；不鎖定、不發射；從該陣營據點起降不扣（`World/NeutralOverflight.cs`） |
| T5 | AI 空降（`PawnsArrivalModeWorker_Airdrop`）到有雷達的玩家地圖 | 地圖層警報與攔截；被攔截者以 `_Crashing` 墜毀 |
| T6 | VF 掃射（StrafeMap）經過有 CIWS／MANPADS 的地圖 | 掃射途中被擊落、在當下位置墜毀；未擊落則照常掃射離場 |
| T7 | 存讀檔：T1、T5、T6 進行中存檔再讀 | 狀態延續，無錯誤 |
| T8 | 雷達車／SAM 車部署與收起；行進間 | 部署後註冊為感測器／效果器；行進中離線 |
| T9 | 導彈打靜止／移動中的坦克；CE 開／關 | 傷害落在元件上、穿甲合理、無雙重傷害 |
| T10 | 關閉 Missiles 功能 | FortifiedVF 的 patch 全部不生效，VF 行為與未裝 FFF 相同 |
| T11 | 只裝 FFF 不裝 VF | 不載入 `1.x/VF`，無錯誤 |

---

## 5. 風險與待查

1. **`VehicleSkyfaller_Arriving` 能否安全 DeSpawn 再 Spawn**（P2a 第 3 點）：若不行，P2a 也改走活目標模式，P2b 要先做。→ 先讀 `VehicleSkyfaller.SpawnSetup/DeSpawn` 與 `VehicleSkyfaller_Arriving.Tick`。
2. **`DrawPosAhead` 的語意**：只算當前節點段的話，自己實作多節點外推。
3. **VF 1.7 的 API 穩定度**：VF 仍在改（`Vehicles.World` 命名空間、`AirDefensePositionTracker` 標註「Reimplement as world comp」）。關鍵成員用 `AccessTools` 啟動檢查。
4. **墜機事件的 culprit**：`IncidentWorker_ShuttleDowned` 對 culprit 型別是否有假設（VF 預期是自己的 `AirDefense` 的 parent）。
5. **VF 的世界飛行高度**：`Elevation` 目前固定回 0，高度只能用設定值，不能從 VF 讀。
6. **TEL 的發射源查詢**：若打擊規劃寫死 `Building` / `CompMissileLauncher`，需要核心抽介面（P3 第 1 點），工作量會變大。
7. **兩套防空並存時的平衡**：VF Flak 的命中與 FFF 不同刻度；接管預設開可以避開，但要在設定說明裡寫清楚。

---

## 6. 檔案清單（預計）

**核心（Fortified.dll，只加擴充點）**
- `AirDefense/Patch_MakeDropPodAt.cs`：`PawnsIn` resolver、`IInterceptResolver` resolver 註冊
- `AirDefense/CombatDomain.cs`：`Of(Thing)` resolver
- `AirDefense/MapComponent_AirDefense.cs`、`AirDefense/AirDefenseWave.cs`：活目標
- `AirDefense/CompTurretFacingRenderer.cs`：`ITurretFacing`（P3）
- `Missile/Strike/*`：發射源介面（視 §5-6 結果）

**FortifiedVF（新）**
- `FortifiedVF.csproj`、`VFCompatBootstrap.cs`（啟動檢查、註冊 provider/handler/resolver）
- `World/AerialVehicleAirTrack.cs`、`World/VFAirTrackProvider.cs`、`World/VFBlockadeTarget.cs`、`World/Patch_VFAirDefenseTakeover.cs`、`World/Patch_AerialVehicleArrive.cs`
- `Map/Patch_VehicleSkyfallerArrival.cs`、`Map/Patch_VehicleFlyOver.cs`、`Map/VehicleSkyfallerResolvers.cs`
- `Comps/CompVehicleAirSensor.cs`、`Comps/CompVehicleAirEffector.cs`、`Comps/CompVehicleMissileLauncher.cs`、`Comps/CompVehicleJammer.cs`、`Comps/VehicleDeployment.cs`
- `Damage/VehicleMissileDamage.cs`
- `UI/Patch_LaunchTargeterAirspace.cs`、`UI/VFSettingsSection.cs`
- `Dev/DebugActions_VF.cs`

**資料**
- `LoadFolders.xml`
- `1.6/VF/`、`1.7/VF/`（Assemblies、Patches：對常見 VF 飛機加 `AirTargetExtension` 的範例、Languages）
- `_Sources/Fortified/Docs/VehicleFramework_Usage.md`（給內容作者：怎麼在 VehicleDef 上設 `AirTargetExtension`、怎麼做雷達車／SAM 車）

---

## 6.5 M1 實作紀錄（2026-12-08）

| 檔案 | 內容 |
|---|---|
| `_Sources/FortifiedVF/VFCompatBootstrap.cs` | 先跑 `HarmonyEntry` 靜態建構子確保功能開關已決定；Missiles 關閉或 VF 私有成員缺少時不啟用；註冊航跡來源、封鎖處理器、掛 `FFF.VF` 補丁 |
| `VFReflection.cs` | `speedPctPerTick`、`BaseWorldTargeter.origin` 的 FieldRef |
| `World/AerialVehicleAirTrack.cs` | `IAirTrack`：目前航段角速度 = 航段弧長 × `speedPctPerTick`；`PositionAt` 沿剩餘節點逐段外推；`TicksToArrival` = 剩餘弧長 ÷ 角速度；目的地變更時 `RouteRevision` 遞增；特徵取 VehicleDef 的 `AirTargetExtension` |
| `World/AerialVehicleTrackProvider.cs` | 列出所有飛行中的 VF 載具；正在違反封鎖的那幾架交給 `BlockadeViolatorTrack`（同一物件只能有一條航跡）；`AerialVehicleBlockadeTarget` 接封鎖命中 |
| `World/AerialVehicleHitUtility.cs` | 命中：`VFAirInterceptExtension`（預設 60 點 Bomb、擊落率 0.6）經 VF 分區裝甲結算；毀損／不能動／擲中 → 擊落。玩家載具或下方有地圖 → VF `InitiateCrashEvent`（擊落者 = 攔截陣營最近的據點）；NPC 載具且下方沒地圖 → 連同乘員銷毀 |
| `World/Patch_AerialVehicleArrive.cs` | 最後一個航段抵達時（抵達動作前）對非友方目的地 `ReportArrival` |
| `UI/Patch_LaunchTargeterAirspace.cs` | 起飛規劃：出發點 → 已選節點 → 游標，任一段穿越封鎖圈就在游標下方顯示紅字警告；航線不變時快取 60 幀 |
| `1.7/VF/Languages/*/Keyed/FFF_VF.xml` | 英／繁／簡 4 個 key |

**遊戲內自動測試**（`_Sources/FortifiedVF.AutoTest`，DMST harness 格式，`run_autotest.ps1 -WithDmse`）：啟動與補丁、航跡幾何與抵達時間（誤差 0 格、1 tick）、改航、命中未擊落、NPC 空地擊落、NPC 玩家地圖上空擊落、玩家擊落產生墜機地圖、封鎖命中分派、存讀檔、DMSE 據點強制封鎖後的偵測／接戰／封鎖違規者不重複成航跡，60 項全過。

測試抓到並已修正的問題：
- **飛行中的載具完全不受傷**：VF 的 `statHandler.TakeDamage(dinfo)` 用載具（不在地圖上）的地圖座標 -1000 當命中格，被 `IntVec2.IsValid` 擋掉；另一個多載依 `vehicle.Rotation` 旋轉也不可靠。改為在機體占地上隨機挑一格直接呼叫 `ApplyDamage`。
- **命中多半被裝甲彈開**：`hitArmorPenetration = -1` 被 VF 當成穿甲 -1 直接相減（對 0.2 裝甲 60% 彈開、其餘減半）。負值現在改用傷害種類的預設穿甲（Bomb = 0.1），沒有預設時為傷害 × 0.015。
- 觀察：飛行中的載具命中多落在內部元件（引擎）——VF 的命中格對照表似乎只在生成到地圖時建立。效果是「打掉動力 → 擊落」，目前接受。
- 環境：本機 `Mods/Vehicle-Framework` 原始碼與工作坊版同 packageId 時遊戲會載入本機那份（沒有 DLL）；測試腳本偵測到時改用 `smashphil.vehicleframework_steam`。

仍待人工驗證：§4 的 T3（現改為「VF 防空不作用」）、T7（起飛警告的介面）。特別注意：
- `AerialVehicleInFlight.DrawPos` 在太空層物件上的座標是否與 FFF 的 `MissileWorldUtility.TileCenter` 同半徑（影響偵測距離）。
- NPC 載具墜入既有地圖時 VF 的 `ArrivalAction_CrashInMap` 對非玩家陣營是否正常。
- 世界層攔截訊息會先出現框架的「已被攔截」，未擊落時再出現「命中但仍在飛行」。

## 6.6 M2 實作紀錄（2026-12-08）

§5-1 驗證結果：**可以**收起再放回。`VehicleSkyfaller.DeSpawn` 只把載具移出 innerContainer、釋放預占格，`vehicle` 欄位保留；`VehicleSkyfaller_Arriving.SpawnSetup` 重新裝入載具、重跑 `launchProtocol.Prepare` 與降落動畫；`ExposeData` 深存載具。所以 P2a 照「收起 → 攔截或放行」做，不必改活目標模式。

與原計畫不同的地方：
- **攔截點改在 `GenSpawn.Spawn` 主多載的 postfix**，不是 `SpawnSetup`：VF 的所有降落（中央、邊緣、指定落點、`ArrivalAction_LandToCell`）都經它生成、生成後就返回；在 `SpawnSetup` 裡 DeSpawn 會打斷 `GenSpawn` 自己後續的步驟。
- **核心加的是一個通用轉接器 `IAirPayloadAdapter`**（`Aerospace/AirDefense/AirPayloadAdapters.cs`），取代原計畫分散的 `PawnsIn` / `IInterceptResolver` / `CombatDomain` resolver：一個介面回答乘員、陣營、`AirTargetExtension`、警報名稱、被攔截時的收場。核心各處（`AirDefenseTarget` 的乘員／名稱／`SpawnDebris`／`Discard`、`AirTargetExtension.Of`、`CombatDomainUtility.Of`、世界事件的攻擊方）都先問轉接器。
- `AirDefenseTarget.Releasing`：放行（`Resolve` → `TryDrop`）期間為 true，FortifiedVF 看到就不再收起。放行時 `TryDrop` 用預設方向（北），所以 prefix 改回收起前的 `Rotation`（DeSpawn 後保留、有存檔）。

| 檔案 | 內容 |
|---|---|
| `Fortified/Aerospace/AirDefense/AirPayloadAdapters.cs` | `IAirPayloadAdapter` 與註冊表 |
| `AirDefenseWave.cs`、`AirTargetExtension.cs`、`CombatDomain.cs`、`MapComponent_AirDefense.cs`、`CompTerminalCIWS.cs`、`World/AirDefenseHooks.cs` | 改用 `AirTargetExtension.Of(thing)`／轉接器；`Releasing` 旗標 |
| `FortifiedVF/Map/Patch_VehicleSkyfallerSpawn.cs` | postfix：非讀檔、非放行、`_Arriving` 且非 `_Crashing`、地圖上有敵對陣營運作中的感測器（預警窗口 ≥ 0）→ DeSpawn 交給 `RegisterIncoming`；prefix：放行時保留方向 |
| `FortifiedVF/Map/VehicleSkyfallerPayloadAdapter.cs` | 被攔截：載具受一次攔截傷害（與世界層共用 `AerialVehicleHitUtility.Damage`），在落點生成 VF 的 `VehicleSkyfaller_Crashing`（同 `ArrivalAction_CrashInMap`），乘員交給 VF 的墜毀處理；玩家相關時發訊息 `FFF.VF.VehicleLandingIntercepted` |

自動測試新增：沒有敵方雷達時玩家降落不受影響；敵方降落被收起（名稱、乘員、特徵、`TrackDetected`）；未攔截放回原地、方向不變、不再被收起、落地；中過程（`Discard`）與末端（`SpawnDebris`）兩種攔截都轉成 VF 墜毀並受傷；收起中存讀檔後仍被收起、放行方向不變並落地。

這次測試另外抓到並修正的世界層問題：
- **在沒有地圖的據點正上方擊落玩家飛機會讓 VF 出錯**：`IncidentWorker_ShuttleDowned` 生成的是據點的地圖、再把它當 `CrashSite` 用（NullReferenceException），飛機不墜落，之後每 tick 還有 VF recon 的錯誤。FortifiedVF 擊落前把飛機的位置（`position`、`transition` 歸零；VF 墜機時以 DrawPos 重算所在格）挪到相鄰的空陸地格。新測試項直接在據點上空擊落驗證。
- **NPC 在空地被擊落時乘員被直接銷毀**：命中可能已打死乘員並留下故事，被故事引用的 pawn 被銷毀會讓下次存檔出現未存的參照。改為移出載具、交給世界 pawn 後殺死。
- 測試飛機的乘員 `chanceToHit` 設 0：VF 的命中會依此機率改打乘員（單人駕駛被打死 → 不能動 → 擊落），讓「命中未擊落」與受傷檢查變成看運氣。

AI 突襲與 lord（2026-12-10 查證）：VF 不會讓帶 lord 的載具降落。降落只發生在世界飛行抵達（`ArrivalAction_LoadMap` → `AerialVehicleArrivalModeWorker.VehicleArrived` 與 `ArrivalAction_LandToCell`）；VF 的載具突襲走地圖邊緣步行進場（`Patch_NpcAi`），VF 的 `PawnsArrivalModeWorker_Airdrop` 是運輸機飛越投下傘兵（`DropShip`／`Paratrooper`，屬 P2b 的範圍），都不經 `VehicleSkyfaller_Arriving`。核心 `Resolve` 的 `wave.lord` 只給原版空投艙用，VF 降落的波次沒有 lord，不需要補。別的 mod 若在降落前就把載具放進 lord：收起期間載具物件不變，原版 `Lord` 不會剔除未生成的成員，放行落地後仍在同一個 lord。自動測試加了這一項（突襲 lord 的唯一成員被收起、放行、落地後仍在 lord、期間無錯誤）。

## 6.7 M3 實作紀錄（2026-12-10）：改做 VF 傘兵，掃射延後

**原計畫的 P2b 在 VF 1.7 打不到東西**（查的是遊戲實際載入的工作坊 `Vehicles.dll`）：
- 掃射的入口 `AerialVehicleArrivalAction_StrafeMap` 沒有任何地方建立；`VehicleSkyfallerMaker.MakeSkyfallerFlyOver` 只被它呼叫。
- `VehicleSkyfaller_FlyOver.ExitMap` 先 Destroy 再 `throw new NotImplementedException("TODO")`——就算生成了，飛出地圖也會出錯。
- 所以「活目標」核心改動（P2b 第 1 點）先不做，等 VF 完成掃射再回來。

**改做 VF 實際會出現的空中威脅：傘兵突襲**（`PawnsArrivalModeDef ParatrooperDrop`，`PawnsArrivalModeWorker_Airdrop`，Paratroopers 功能旗標在正式版開啟）：
- 運輸機（`DropShip`）只是 `AirdropManager` 裡的資料加音效，地圖上沒有物件，無從射擊。
- 每個傘兵各自是一個原版 `Skyfaller`（`AirdropSkyfaller`，innerContainer 裝 pawn），經 `GenSpawn.Spawn` 生成。核心本來就會處理裝 pawn 的原版 skyfaller（收起、放行重生、`SpawnDebris` 殺死乘員並以殘骸空投落下屍體），所以只要在生成時收起。
- `Patch_VehicleSkyfallerSpawn` 加一個分支：`AirdropSkyfaller` 且內容物可判定陣營（`AirDefenseDetectionUtility.GetDropFaction`，只裝物資的空投包沒有陣營）→ 與空投艙相同規則收起。核心不需改動。
- 突襲的 lord 在 `Arrive` 之後就建立、傘兵當時還在運輸機裡，所以收起期間仍屬於 lord，放行落地後照常進攻。

自動測試新增（真的觸發一次 `RaidEnemy` + `ParatrooperDrop`，玩家地圖上有測試雷達）：每個 VF 投下的傘兵都被收起、沒有人未經攔截落地；收起期間都在突襲 lord；中過程與末端攔截各打一個（乘員死亡、末端的屍體以殘骸空投落到地圖上）；其餘放行、不再被收起、落地且仍在 lord。harness 記錄 VF 每次投放的結果。

這次測試另外抓到的核心問題：**世界球面距離偶爾是 NaN**。原版 `GenMath.SphericalDistance` 只在兩向量完全相等時回 0，幾乎相等時內積的浮點誤差略大於 1，`Acos` 回 NaN（測到的是航跡預測與實際位置重合時「誤差 NaN 格」）。NaN 會讓攔截解算、封鎖與航線檢查、導彈飛行的距離比較全部變成 false。核心新增 `MissileWorldUtility.SphericalDistance`（內積夾在 [-1, 1]），Aerospace 內 19 處呼叫全部改用它。

觀察到的 VF 行為（不是本相容層造成）：VF 的投放點沿一條橫越地圖的線，每點要在 12 格內找到沒迷霧、可到達的格；找不到時 `OnFailureToDrop` 等 5 秒「真實時間」才讓 pawn 從邊緣走進來，期間 pawn 不在地圖、不在世界 pawn，存檔會出現未存參照、讀檔後 lord 遺失成員。某次測試 5 人突襲有 4 人投放失敗。測試在可用傘兵少於 3 個時記為 SKIP 並寫出失敗數。

## 6.8 M4 實作紀錄（2026-12-10）：導彈對載具的傷害

**查證（P4 各點）：**
1. 爆炸：VF 已 patch `Explosion.AffectCell`（只讓載具邊緣格受爆）與 `DamageWorker.ExplosionDamageThing`（改道 `VehiclePawn.TryTakeDamage(dinfo, 格)`，並讓同一爆炸對載具的每個受爆邊緣格各算一次）。導彈爆炸走 `MissileExplosion.Do` → 原版 `GenExplosion`，所以已經落在正確元件上、元件裝甲照算。「每個邊緣格各吃一次」是 VF 的設計，不改。
2. 直擊：問題在這裡。刀刃、溫壓、鎢針空爆、分段載荷的閃光灼傷、攔截殘骸都直接 `TakeDamage`，VF 的 `PreApplyDamage` 不知道來源格，就打在離 instigator（發射建築，可能在別張地圖）最近的格或隨機格。反碉堡的結構傷害只算 `Building`，載具不受。
3. CE + VF：本機沒有 CE，未驗證；直擊路徑改走 `TryTakeDamage` 後，CE 的載具相容若 patch 的是 `PreApplyDamage` 就不會重複。留待有 CE 環境時跑 T9。
4. 打擊規劃：所有瞄準都是選格（`canTargetLocations`），點在載具上就是打它所在的格，已可用。地圖上「追蹤移動中目標」對任何 pawn 都不存在，不是載具特有，不在本里程碑。
5. 攔截殘骸：併入第 2 點。
6. 世界層命中旅隊：核心目前對任何旅隊都沒有世界層傷害，不是載具特有，延後（另開功能）。

**實作：**
- 核心新增 `MissileDirectDamage`（`Aerospace/Common/MissileDirectDamage.cs`）：`Apply(受害者, 傷害, 爆心)`，以及兩個相容層掛鉤 `Override`、`IsVehicle`。原版行為不變（沒有掛鉤時就是 `TakeDamage`）。
- 改走它的地方：`WarheadEffect_Thermobaric`、`WarheadEffect_KineticBlades`、鎢針空爆、分段載荷閃光灼傷、`InterceptDebrisChunk.DamageAt`；`PayloadEffect_BunkerBuster` 的結構傷害改成「建築或載具」。
- FortifiedVF `Map/VehicleDirectDamage.cs`：受害者是生成中的 `VehiclePawn` → 取離爆心最近的佔用格，傷害方向設為「爆心 → 載具中心」（VF 依方向從那一側往內穿透），呼叫 `TryTakeDamage`。

**自動測試**（新測試載具 `FFFVFTest_Tank`：3×3、無裝甲，前後各一排外部裝甲元件、內部車體）：北方刀刃只傷前裝甲、南方溫壓只傷後裝甲、北方導彈爆炸只傷前裝甲（VF 自己的改道）、南側反碉堡結構傷害落在後裝甲、載具仍在。

**測試中看到的 VF 問題**：某次傘兵突襲 VF 把所有投放點都算在 (0,0,0)，5 次投放全部失敗。傘兵步驟在 VF 一個都沒投下時記 SKIP。

## 6.9 M5 實作紀錄（2026-12-10）：載具防空平台，第一部分

**核心不需改動**：`IAirSensor`（感測器）與 `IMapAirEffector`（地圖層點防禦武器）本來就是給第三方用的擴充點，向 `MapComponent_AirEffectors` 註冊即可；框架負責挑目標、擲骰、攔截特效、戰情終端的自動接戰與禁射。

**FortifiedVF `Platforms/`：**
- `CompVehicleDeployment`：部署／收起。玩家載具要停住、未徵召、（若有 `operatorRole`）操作員在位才能部署，經 `deployTicks` 完成；部署（含部署中）不能徵召——玩家載具要徵召才能下移動命令，所以也不能移動。收起立即生效。NPC 載具沒在移動就算部署。存檔保存狀態。
- `CompVehicleSearchRadar`：繼承出貨的 `CompSearchRadar`（欄位與計算完全沿用，警報、電子戰、戰情室都當一般雷達看），`Active` 再加上「已部署」。
- `CompVehicleAirDefense`：`IMapAirEffector`。命中率、冷卻、中過程／末端可否接戰、每發從載具貨艙扣 `ammoDef`、開火音效。
- `Patch_VehicleCanDraft`：`VehiclePawn.CanDraft` postfix，部署中的玩家載具不能徵召。
- 翻譯：部署、收起、狀態、彈藥（英、繁中、簡中）。

**踩到的坑：**
- FortifiedVF 的類別**不能繼承 VF 的型別**。FFF 常排在 VF 前面載入；第一版的 comp 繼承 VF 的 `VehicleComp`，載入 FortifiedVF 時解析不到基底類別，整個組件被拒絕（`ReflectionTypeLoadException`），連既有的 M1–M4 功能都失效。改成 `ThingComp`，徵召限制改用 Harmony。之後新增的類別也要遵守。
- VF 讓 NPC 載具一直保持徵召，所以 NPC 的「部署」只看有沒有在移動。

**自動測試**（測試載具 `FFFVFTest_RadarTruck`：需要操作員、部署 300 ticks；`FFFVFTest_SamTruck`：部署 60 ticks、必中、每發一個鋼鐵）：收起時雷達關閉；沒操作員不能部署；部署中不能徵召、雷達仍關；部署完成後是地圖上的運作中感測器、有世界探測距離；收起立即關閉、可徵召；停著的 NPC 雷達車算部署；防空車收起時不能開火、已註冊；部署後打下一架被收起的敵方降落機（VF 墜機）、扣一個鋼鐵、進入冷卻；沒彈藥不能開火；部署中的雷達車存讀檔後仍部署、仍不能徵召。另外 M4 坦克步驟的空地條件放寬（某張地圖找不到 15×15 空地而 SKIP）。

**M5 其餘：** 砲塔頭方向見 §6.13；載具旅隊節點延後（見 §6.12）。TEL 見 §6.10，電子戰車見 §6.11。

## 6.10 M5 實作紀錄（2026-12-10）：導彈發射車（TEL）

**查證**：打擊規劃與控制台找發射源是靠 `MapComponent_StrikePlanner.launchers`（`CompMissileLauncher_WorldTargeting`，核心型別、不綁建築），發射流程也只用 `parent` 的位置、朝向與地圖。唯一綁建築的是發射軌（`CompMissileLauncher_Rail`）從 `parent` 的 `IThingHolder` 容器拿導彈；原版 `Pawn.GetDirectlyHeldThings` 回 null。另外發射軌把容器裡「不是攔截彈」的東西都當對地彈——彈架有儲存篩選所以沒問題，載具貨艙則會把鋼鐵、食物當導彈。

**核心改動**（`CompMissileRailLauncher.cs`）：`HeldContainer` 改成 `protected virtual`，新增 `protected virtual bool IsStrikeRound(Thing)`。彈架行為不變。

**FortifiedVF `Platforms/CompVehicleMissileLauncher.cs`**：繼承發射軌（核心型別，不違反「不繼承 VF 型別」）。容器改成載具貨艙；`missiles`（與彈架儲存篩選同格式的 `ThingFilter`）決定哪些貨物算導彈，沒設時帶導彈設定（`CompMissileConfig` 或 `MissileItemExtension`）的物品才算；`Active` 再加上「已部署」。選靶、打擊規劃、波次、導引通道、升空與世界航跡全部沿用。

**自動測試**（`FFFVFTest_TelTruck`；發射、飛行與彈體 def 在執行時從內容 mod 的發射軌複製，沒有 DMSE 時 SKIP；這次用到 `DMSE_Launch_Loiter` / `DMSE_WorldObject_Loiter` 與 `FFF_Missile_LightLoiter`）：貨艙裡只有導彈算彈藥、鋼鐵不算；打擊規劃列為發射源；有發射設定；收起時不能發射；部署後對鄰格發射成功、導彈用掉、鋼鐵不動、進入冷卻；導彈升空進入世界。

**小問題（未改）**：收起時發射失敗的原因沿用核心的「裝置不可用（無電力、損壞或已關閉）」，對載具不夠準確；要改需要核心讓 `Active` 失敗時能帶原因。

## 6.11 M5 實作紀錄（2026-12-10）：電子戰車與反輻射目標

**電子戰車**（`Platforms/CompVehicleJammer.cs`）：繼承出貨的干擾站 `CompJammer`（世界層干擾圈、導引破壞、通訊台停用、戰情室），`Active` 加上「已部署」。干擾圈以載具所在地圖的 tile 為中心，與干擾站相同。

**查到的缺口與核心改動：**
- 反輻射尋標頭只掃建築（`HostileBuildings`），雷達車、干擾車開機也打不到。新增 `GuidanceType.HostileEmitters`：敵對建築，加上帶 `CompSearchRadar`／`CompFireControlRadar`／`CompJammer` 的生成中 pawn（一般 pawn 沒有這些 comp，行為不變）；`BestRadarCell` 改用它，`RadarPowerLevel`、`PowerDraw` 的參數從 `Building` 放寬為 `ThingWithComps`。電磁訊號退化與最大建築仍只看建築。
- 反輻射看的是 `ActiveForSeeker`，不是 `Active`，而且不能覆寫——收起的雷達車／干擾車仍會被當成開機。`CompAirDefenseDevice.ActiveForSeeker` 改成 virtual；雷達車與干擾車都加上「已部署」。

**自動測試**（`FFFVFTest_JammerTruck`：部署 60 ticks、干擾等級 3，高於測試雷達）：註冊為地圖干擾機；收起時不干擾、不發射、反輻射看不到；部署後干擾、停用通訊、世界層干擾看得到它、成為反輻射彈的最佳目標；收起後立即停止。

## 6.12 M5 決定（2026-12-10）：載具旅隊防空節點延後

P3-5（部署過雷達／防空車的載具旅隊作為世界層 `IAirDefense` 節點）經使用者同意延後，原因：
- 世界層防空節點整套綁在 `MapParent` 上：`AirDefenseNode.parent`、鎖定與發射紀錄（`lockNode`、`launchNode`，會存檔）、警戒階段（`StateOf(MapParent)`）、封鎖圈、世界圈繪製、公開事件 API 的 `Site`，約 40 處。旅隊（`Caravan`／`VehicleCaravan`）不是 `MapParent`，要支援就得把節點改成 `WorldObject`，牽動存檔與其他 mod 讀的事件 API。
- 目前沒有東西會飛向旅隊：核心對旅隊沒有世界層傷害（§6.8 第 6 點），NPC 打擊只選據點。旅隊節點唯一的作用是攔截從附近經過的航跡（例如飛向殖民地的導彈），收益小於風險。

**何時回來做**：等「世界層導彈能打擊旅隊」做出來（旅隊成為目標），節點才有實際用途；那時一併評估把節點泛化為 `WorldObject`。另一個較輕的選項（只在 FortifiedVF 做、不進核心網路的獨立屏障：沒有警戒、世界圈、戰情室）也一併記在這裡備查。

## 6.13 M5 實作紀錄（2026-12-10）：砲塔頭方向

- **核心**：新增 `AirDefense/ITurretFacing.cs`（`CurRotation`、`TurnSpeedDegPerTick`、`CanTurn`、`ForceFaceTarget`、`IsFacing`）與 `TurretFacing.For(thing)`（第一個實作它的 comp）。`CompTurretFacingRenderer` 實作它。原本直接取 `CompTurretFacingRenderer` 的地方改走介面：攔截發射架的升空角度與「轉到了才發射」（`AirDefense/CompMissileLauncher`）、打擊發射架的升空角度（`Missile/CompMissileLauncher`）、發射佇列的人工瞄準與瞄準完成（`MapComponent_MissileLaunchQueue`）、CIWS、砲擊（`CompArtilleryStrike`）。架上導彈的畫面位置（ammo offset）仍只屬於 `CompTurretFacingRenderer`；`CompBuildingTurretGun` 只用在建築上，沒改。
- **FortifiedVF**：`Platforms/CompVehicleTurretFacing`（ThingComp，不繼承 VF 型別）轉的是 VF 砲塔（`turretKey`），自己不畫圖。只在部署時轉；有外部指令朝指令，否則（`trackAirTargets`）朝本陣營最近的被收起目標，再沒有就依 `idleSpinDegPerTick` 空轉（雷達天線）。角度用 VF 的 `AngleToPoint`（0 = 北、順時針，與原版相同），同時寫 `TurretRotation` 與 `TurretRotationTargeted`，VF 自己的轉向不會把它轉回去。一般 ThingComp 在 VF 載具上每 tick 都會跑（`RecacheCompTickers` 只略過按需 tick 的 `VehicleComp`）。
- `CompVehicleAirDefense` 開火時對砲塔頭下 60 ticks 的指令，朝它打的落點。
- **測試**：三台測試車加上同一個 VF 測試砲塔（`FFFVFTest_Turret`）。雷達車部署後天線會轉、收起後停；防空車擊落降落後砲塔朝向落點；TEL 收起時不聽瞄準指令，部署後轉到正東（90 度，驗證 VF 與原版角度一致）。新增 6 項，全過。
- **注意**：VF 砲塔 def 要寫 `graphicClass` 為 `Vehicles.Graphic_Turret`，否則 VF 每幀畫砲塔時 NullReference，日誌被洗滿、測試停在一半。

## 6.14 M6 實作紀錄（2026-12-18）：多人、存檔、效能、文件

- **效能**
  - `AerialVehicleTrackProvider` 改掃 VF 的 `VehicleWorldObjectsHolder.AerialVehicles`（VF 在世界物件加入／移除時維護，依加入順序），不再掃全部世界物件；沒有這個元件時退回全掃。
  - `AerialVehicleAirTrack` 的航段（各節點位置、弧長、總長）每 tick 只算一次，`PositionAt` 與 `TicksToArrival` 共用。同一 tick 內節點數或終點改變（重新規劃航線）時重算。
- **存檔**
  - 核心 `MapComponent_AirDefense` 載入時丟掉讀不回來的被收起目標（例如移除 VF 後的 VF 降落），以及因此變空的波次，並留一則警告。
  - 世界層已經安全：攔截彈與封鎖攔截存檔時不寫已消失的目標，讀回 null 時結算為未命中。航跡不存檔。
  - 載具上的部署與冷卻狀態存在 comp 裡；移除 FFF 時由 VF 報缺少 comp，文件已註明。
- **多人**：跟核心航太相同的立場，不做同步（Multiplayer 只到 1.6，航太只有 1.7）。FortifiedVF 的模擬已確認是確定性的：唯一的擲骰用 `Rand`；唯一走訪字典的地方只用來刪除過期項目，順序不影響結果；航跡依 VF 清單順序。
- **文件**：新增 `_Sources/Fortified/Docs/VehicleFramework_Compat_Usage.md`（玩家會看到什麼、飛行載具的 XML、四種防空載具與砲塔方向的 XML、C# 擴充點、存檔、多人、效能），並從 `Aerospace_Extension_Usage.md` 連過去。
- **未做**：工作坊說明。要寫進 FFF 的 About 或工作坊頁面，措辭留給使用者決定。
- **測試**：2026-12-18 跑 `-WithDmse`：162 項通過、1 項失敗（3 則錯誤、27 則警告，多為已知的讀檔派系關係錯誤）。航跡、航線變更、命中、讀檔後航跡等段落都通過。
  - 失敗的是「防空網路認得這條航跡」。原因在測試，不在 M6：網路每 tick 只問一次航跡來源（`AirDefenseExtensions.ProvidedTracksThisTick`，12-11 加入，晚於上次全數通過的 12-10），測試在同一 tick 中途生成載具後立刻問網路，拿到的是生成前的清單。遊戲中載具下一 tick 就會被看到。
  - 已把這項檢查移到走過 30 tick 之後。重跑（2026-12-18 13:57）：164 項通過、0 失敗，2 則錯誤都是已知的讀檔派系關係錯誤；傘兵一步這次也有跑（5 個傘兵全被收起）。

## 7. 建議順序與里程碑

1. **M1（P1 + P5-1）**：世界層追蹤、攔截、墜機、封鎖、起飛警告。這一步做完就已經是玩家最有感的部分（VF 飛機會被 BVR 打下來）。
2. **M2（P2a，先驗證 §5-1）**：地圖層空降攔截。（已完成，見 §6.6）
3. **M3（P2b）**：活目標（掃射機）——核心改動最大，單獨一個里程碑。（VF 1.7 的掃射尚未完成，改做傘兵，見 §6.7；活目標延後到 VF 完成掃射）
4. **M4（P4）**：傷害與打擊載具。
5. **M5（P3）**：載具平台。（雷達車、防空車、TEL、電子戰車、砲塔方向已完成，見 §6.9–§6.11、§6.13；旅隊節點延後，見 §6.12）
6. **M6（P6 + 文件）**：多人、效能、使用說明、工作坊說明。（多人、存檔、效能、使用說明已完成，見 §6.14；工作坊說明未做）

## 8. 後續（不在本計畫）

- Vehicle Map Framework：載具地圖（艦艇、移動基地）作為防空據點與被打擊目標。
- VF 砲塔用 FFF 防空彈藥（`VehicleTurret` → `IMapAirEffector`）。
- NPC 陣營的 VF 空襲納入 `MissileDoctrineDef`（NPC 用飛機與飛彈混合打擊）。
