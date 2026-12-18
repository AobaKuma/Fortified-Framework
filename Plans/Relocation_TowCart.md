# 拖車系統實作計畫（CompRelocatable 擴充）

狀態：P1～P7 全部完成（2026-12-17）。用法見 `_Sources/Fortified/Docs/TowCart_Usage.md`。只支援 1.7（`StandaloneFunctions/Relocatable` 已從 net472 排除）。

---

## 0. 目標

拖車是地圖上獨立存在的建築。需要拖車的建築收到搬移命令後，殖民者自動完成整趟流程：

```
取車 → 拖空車到建築旁 → 裝上 → 拖到目標 → 放下建築
                          ↑                      │
                          └── 還有適用的搬移命令 ──┤
                                                 ↓ 沒有了
                           最近的空停放點（依其朝向停好）
                           沒有空停放點 → 送回取車的位置與朝向
```

### 已確認的決定

| 項目 | 決定 |
|---|---|
| 沒有可用拖車 | 由建築 Def 決定：`None`／`Preferred`／`Required`。舊 Def 預設 `None`，行為不變 |
| 匹配條件 | 標籤＋噸位等級 |
| 停放點 | 可旋轉的標記建築（免費、可穿越），一點停一台 |
| 沒有空停放點 | 送回這趟取車的位置與朝向 |
| 連續搬運 | 接著搬下一單，全部搬完才歸位 |
| 拖車停著時 | 可跨越（`PassThroughOnly`）、可小包 |
| 首批套用 | DMSE 跑道型 UAV（`DMSE_UAV_Medium` 等） |
| 飛機的掛載方式 | 車在機頭前牽引（`Tug`） |
| `Preferred` 的車都在忙 | 等車，不徒手搬 |
| 取車距離 | 超過 100 格不取；只有 `Required` 且沒有更近的車時例外 |
| 飛機牽引車 | 1×2、`Carry`（夾在機頭，使用者於 P6 改定，原為 2×2、`Tug`）、150 鋼鐵、隨 `DMSE_RunwayUAV` 解鎖，貼圖 `Things/MissileTow/planeTug`，預設色 (241, 193, 44) |
| 導彈掛彈車 | 本輪維持純外觀，只把繪製抽成共用 |

### 不做（這一輪）

- 導彈搬運、裝填改用實體拖車（牽涉原版 haul 與多個裝填 Job）。
- FTC 野戰餐車、DepthRim 穿梭艇改用拖車。兩者維持現狀，之後只需改 Def。
- 拖車耗油、機械體或載具牽引、跨地圖拖運。
- 1.5／1.6 支援。

---

## 1. 現況

| 部分 | 現在怎麼做 | 對本計畫的影響 |
|---|---|---|
| `CompRelocatable` | 存一筆命令（目標格、朝向），`SetOrder`／`CancelOrder` | 介面不變，`StrikeSortie` 出擊計畫可照舊呼叫 |
| `JobDriver_Relocate` | A = 建築或中斷格；走過去 → 拆固定 → 推 → 放下 | 前後各加一段，中間加迴圈 |
| `WorkGiver_Relocate` | 掃 `Orders`；`NonScanJob` 接手中斷 | 加入選車 |
| `MapComponent_RelocationTransit` | 以 `RelocationEntry` 保管離地的建築並繪製；中斷後停在原地 | `RelocationEntry` 加拖車欄位 |
| `TowKinematics` | 拖行姿態，建築與導彈車共用 | 直接沿用 |
| `MissileTowUtility.TryDraw` | 車身、拖桿、握把的繪製 | 抽出共用繪製 |
| `ExclusiveCustody` | 物件在地圖與保管者間移動的唯一入口 | 拖車離地、落地也一律走這裡 |

已在 1.6 原始碼查證的原版規則（動工時以 1.7 組件再核對一次）：

- 停放點設 `isEdifice=false`、`FloorEmplacement`，edifice 拖車就能蓋在上面：`CanPlaceBlueprintOver` 放行，`SpawningWipes` 也不會清掉它。DMSE 的機庫停機坪已是同樣做法。
- `CanPlaceBlueprintAt_NewTemp` 有 `skipBlockingThing` 參數，可在檢查時忽略指定物件。

---

## 2. 資料結構

### 2.1 建築端：`CompProperties_Relocatable` 新增

```xml
<li Class="Fortified.CompProperties_Relocatable">
  ...
  <cartUse>Preferred</cartUse>          <!-- None（預設）／Preferred／Required -->
  <cartTags><li>Aircraft</li></cartTags> <!-- 任一符合即可 -->
  <cartMinCapacity>2</cartMinCapacity>   <!-- 拖車等級 ≥ 此值 -->
  <maxFetchDistance>100</maxFetchDistance> <!-- 拖車離建築超過此距離就不取（預設 100） -->
</li>
```

`ConfigErrors`：`cartUse` 不是 `None` 時 `cartTags` 不可為空。

### 2.2 拖車端：`CompTowCart`

| 欄位 | 用途 |
|---|---|
| `tags`、`capacity` | 匹配 |
| `emptySpeedFactor`、`loadedSpeedFactor` | 空車、載重時的移速倍率；載重時取代建築自己的 `moveSpeedFactor` |
| `workFactor` | 裝上與放下的工時倍率 |
| `mount` | `Carry`：建築架在車上（船架）；`Tug`：車在建築前方牽引（飛機） |
| `draw` | 共用外觀參數（§5） |

存檔狀態：`homeCell`、`homeRot`（這趟出發的位置）、`needsReturn`（用完還沒歸位）。變成小包時清除。

拖車自己也掛 `CompRelocatable`（`cartUse=None`、`Tow`），玩家可手動搬移。

### 2.3 停放點：`CompTowCartSpot`（掛在一般 `Building` 上）

- `isEdifice=false`、`Standable`、`FloorEmplacement`、免費、`rotatable`。
- `acceptTags`：空白 = 全收。占地必須容得下該拖車。
- 預設提供一種與測試拖車同尺寸的停放點；不同尺寸的拖車由各模組配自己的。
- 「空的」= 範圍內沒有別的 edifice、沒有藍圖或框架、沒被別人保留、沒有待執行的搬移命令指向它。
- 停放朝向 = 停放點的朝向，選取時畫出箭頭。

### 2.4 搬運紀錄：`RelocationEntry` 新增

```csharp
public Thing cart;      // 載著 building 的拖車；null = 徒手，或這筆本身就是空車
public RigStage stage;  // Fetching／Loaded／Returning；徒手搬運一律 Loaded
```

**`building` 永遠是這筆的主體，不會是 null**，現有查詢（`EntryFor`、`IsCarrying`、繪製、存檔）才能沿用：

| 階段 | `building` | `cart` | `targetCell` |
|---|---|---|---|
| Fetching 取車 | 拖車 | null | — |
| Loaded 載運 | 建築 | 拖車（或 null = 徒手） | 搬移目標 |
| Returning 歸位 | 拖車 | null | 停放點或 home |

現有 `PostLoadInit` 只以 `building` 判斷是否保留，拖車要另外檢查。`held` 必須同時保管兩者，`building` 遺失時拖車仍要落地，不能跟著消失。

---

## 3. 工作流程

### 3.1 選車（`TowCartFinder`）

`MapComponent_RelocationTransit` 記錄地圖上的拖車與停放點（元件生成時登記），不掃全地圖。

候選條件：我方、標籤與等級符合、已生成、未禁用、可保留、走得到、沒有拆除或小包指示。分數 = 人到車＋車到建築的距離，取最小。

距離上限 `maxFetchDistance` 預設 100 格，以**拖車到建築**的直線距離計（不看人在哪，同一筆命令的結果才不會因人而異）。放在建築端 Def，可調整。

| 情況 | None | Preferred | Required |
|---|---|---|---|
| 100 格內有可用的車 | 徒手 | 用車 | 用車 |
| 100 格內有車，但都在忙 | 徒手 | 等車 | 等車 |
| 只有 100 格外的車 | 徒手 | 徒手 | 去取（都在忙就等） |
| 完全沒有車 | 徒手 | 徒手 | 等待，顯示「需要拖車」 |

「在忙」= 被別人保留，或正在保管中（取車、載運、歸位、中斷待接手）；保管中的車以目前位置算距離。被禁用、走不到、待拆除的車視為不存在，`Preferred` 才不會永遠等一台不能用的車。

等車時命令保留，顯示「等待拖車」；該車的連續搬運（§3.4）通常會直接接走這一單。

等待的原因（「等待拖車」「需要拖車」）要顯示在：建築檢視列、右鍵選單（`JobFailReason`）、出擊計畫狀態列。命令仍可下達，不鎖按鈕。

### 3.2 Job 目標

| 目標 | 內容 |
|---|---|
| A | 要搬的建築，或中斷處的格子 |
| B | 拖車；無效 = 徒手（目前 B 傳目標格，但 driver 沒有使用） |
| C | 站立格，沿用 |

`TryMakePreToilReservations` 同時保留 A 與 B，任一失敗就不接工作。

### 3.3 Toil 順序

1. **取車**（有 B 才做）：走到 B → 短暫等待 → 記下 home → 拖車進保管（Fetching）。
2. **拖空車**：走到 A 旁，用 `emptySpeedFactor`。
3. **裝上**：等待 `workTicksPickup × workFactor` → 建築進保管，紀錄轉成 Loaded。
4. **拖運**：走到目標旁，沿用現有步驟。
5. **放下**：建築落地，紀錄轉回「主體 = 拖車」。
6. **找下一單**：見 §3.4，有就換掉 A、保留它並跳回步驟 2。
7. **歸位**：見 §3.5，走過去、拖車落地、清除 `needsReturn`。

注意：現有 driver 在建立 Toil 時就讀出 `workTicksPickup`／`workTicksPlace`。有了迴圈後每單的建築不同，必須改成 Toil 開始時才讀。中斷接手（A 是格子）目前固定用 180，也一併改為讀紀錄裡的建築。

### 3.4 連續搬運

- 從 `Orders` 找同一台車適用、該殖民者能做、走得到、可保留的命令，取離目前位置最近的一筆。
- 飢餓或疲勞達緊急程度、或收到玩家強制工作時，不再接單，直接歸位。
- 預設只接 `cartUse != None` 的命令。

### 3.5 歸位

1. 離目前位置最近、合用的空停放點（剛才取車的那個也算）。
2. 沒有 → `home` 位置與朝向。
3. `home` 被占 → 附近 8 格內最近的合法位置（沿用 `Place` 的做法）。
4. 還是沒有 → 就地找最近的合法位置。

歸位落點不得壓到任何待執行搬移命令的目標，也不得落在跑道淨空區內，否則拖車會擋住起飛。後者由 Aerospace 端以介面提供判斷，不讓 Relocatable 直接依賴它。

---

## 4. 中斷與例外

| 狀況 | 處理 |
|---|---|
| 取車途中中斷 | 空車就近落地，設 `needsReturn`；命令仍在，下一個人重新選車 |
| 載運途中中斷 | 沿用現狀：車與建築一起停在原地（保管中、發 Alert），任何人可接手 |
| 歸位途中中斷 | 空車就近落地，設 `needsReturn` |
| `needsReturn` 的拖車 | 由低優先的 WorkGiver 送回；期間仍可被其他命令取用。`home` 跟著車走，不因中斷改寫 |
| 取車途中命令被取消 | 停止前往，直接進入歸位 |
| 拖車先被拆除、摧毀 | 保留失敗，Job 結束，下一輪重選 |
| 目標格正好停著這台車 | 檢查時以 `skipBlockingThing` 忽略已選定的車；若停著別的拖車則不能下令 |
| 目標附近放不下 | 沿用現狀停在原地。現有程式會立刻被同一人重新接手並重複發訊息，需加重試冷卻 |
| 讀檔 | 沿用現狀：一律視為中斷。空車在讀檔完成後落地，不在 `ExposeData` 內生成 |
| 地圖移除 | 拖車隨保管者一起消失，與建築相同 |

不變條件：任何時刻，拖車只在「地圖上」或「保管中」其中一處。以 `ExclusiveCustody.Problems` 驗證。

---

## 5. 繪製

- 從 `MissileTowUtility.TryDraw` 抽出 `TowCartRenderer`：輸入車身中心、角度、拉的人位置、外觀參數，畫車身、拖桿、握把。導彈路徑改呼叫它，**畫面必須與現在相同**。
- `MissileTowProps` 的欄位名稱不動（DMSE 的 Def 在用）；共用參數另立 `TowCartDrawProps`，由前者轉換。
- `Carry`：拖車在下、建築在上，同一中心與角度。
- `Tug`：拉的人 → 拖車 → 建築。拖車跟著人、建築跟著拖車，各跑一次 `TowKinematics.Step`。`RelocationEntry` 加 `cartPos`、`cartAngle`（純繪製，不存檔）。
- 中斷時一起畫在停下的位置；現有黃框涵蓋兩者。

---

## 6. 分階段實作

每階段結束都能編譯、可進遊戲測試，舊的三個使用者行為不變。

### P1 拖車與停放點（完成）
- `CompTowCart`、`CompTowCartSpot`、地圖登記、建築端新欄位與檢查。
- FFF 只放抽象基底 `FFF_TowCartBase`、`FFF_TowCartSpotBase`，由各模組繼承；測試用成品放在 DMSE AutoTest，不出貨給玩家。
- 停放點之間不能重疊（原版允許非 edifice 疊放，由 `PlaceWorker_TowCartSpot` 擋下）。
- `homeCell`、`needsReturn` 到 P2 才會用到，留到 P2 加；`draw` 留到 P5。
- **驗收**：可建造、小包、重裝；拖車能停在停放點上且不清掉它；選取時看得到朝向。以 `run_autotest.ps1 -Only relocation` 驗證通過。

### P2 單趟流程（完成）
- 選車在 `TowCartFinder.Decide`；淨空規則用 `TowCartFinder.KeepClearRules` 登記，跑道、停機坪、起降坪由 `Aerospace/Aerocraft/Gates/AirGateKeepClear.cs` 提供。
- 停放點若位在淨空區內，自動歸位時也會跳過；回原位不受此限。
- 正被玩家下令手動搬移的拖車算「在忙」。
- 空車中斷就近落地、記住原位、中斷接手已先完成（P3 還要做的見下）。
- 驗證：`run_autotest.ps1 -Only relocation`，含 P1 共 111 項，多個地圖種子通過。
- 選車、Job 步驟 1–5 與 7、三種 `cartUse`、提示文字。
- **驗收**：取車 → 搬運 → 依朝向歸位；沒有停放點時送回原處；`None` 的建築與現在一致；§3.1 表格每一格各測一次。

### P3 中斷與存讀檔（完成）
- 空車送回：`WorkGiver_ReturnTowCart`（搬運類，優先度 16，略高於一般搬運、低於搬移的 60）。中斷放下後 300 tick 才派人送回，期間其他搬移命令可以立刻取用。
- 放不下：該筆標記 `blocked`，訊息只發一次；每 120 tick 檢查目標附近有沒有空間，有了才再派人。
- 目標上停著合用的車：可以下令，並固定用那一台（別台來了也放不下）。停著兩台以上、或那台不能用時不能下令。
- 取車、載運、歸位三個階段各做過徵召、擊倒、存讀檔，車與建築都不消失、不重複，最後由別人完成。
- 已知限制（原本就有）：保管中的建築不能選取，目標一直沒有空間時無法改目標或取消，只能清出空間。
- 驗證：`run_autotest.ps1 -Only relocation`，含 P1、P2 共 207 項。

### P4 連續搬運（完成）
- 放下建築後由 `TowCartFinder.NextLoad` 找同一台車合用、離目前位置最近的命令，換掉目標接著搬；都沒有才停車。途中命令被取消也會改找下一單。
- 以下情況送完手上這一單就收車：很餓、很累、需要治療、不在工作／任意時段、玩家排了別的工作。
- 超過取車距離的下一單，只有非用車不可、又沒有別的車可用時才去。目標上停著別台車的命令不接（要用那一台）。
- 接手中斷搬運的人搬完後同樣會接下一單。工作的開始方式存在 `startMode`，讀檔後步驟清單才會一致。
- 順帶修正：建築落地後命令沒有從 `Orders` 清單移除（P1 前就有）。
- 驗證：`run_autotest.ps1 -Only relocation`，含 P1～P3 共 245 項。

### P5 繪製（完成）
- `TowCartRenderer`：`DrawBody`、`DrawHandle` 由導彈拖車與建築拖車共用；`DrawRig` 畫一筆建築搬運（空車、`Carry`、`Tug`）。`MissileTowProps` 欄位與導彈的畫面不變。
- 外觀參數在 `CompProperties_TowCart.draw`（`TowCartDrawProps`）：拖桿、握把、車頭／車尾／掛鉤離中心的比例（前後可不對稱）、方向數、`loadGap`（車尾到機頭的間隔，負值 = 機頭伸進車身）、`drawLink`（是否另畫牽引桿）。拖桿顏色跟著車的 `DrawColor`。
- `Tug`：拉的人 → 車 → 建築各算一次拖行，車尾與建築之間可畫牽引桿。一次要轉很多時逐格轉，不會一幀翻面。
- 中斷時車與建築停在當下的位置與角度，黃框涵蓋兩者；讀檔後依最後位置重新擺。
- 飛機牽引架貼圖 `Things/MissileTow/planeTug`（使用者繪製，A 字形、附遮罩），預設色 (241, 193, 44)。參數見 DMSE `DMSE_Building_AircraftTug`。
- 已知限制：繪製不管碰撞。轉彎時機翼可能壓過牆；從機尾裝上時，車會從飛機底下穿過。
- 驗證：`-Only relocation` 逐格檢查位移、轉角、拉距，並輸出 `reloc_tug_*`、`reloc_carry_*` 截圖。

### P6 DMSE 套用（完成）
- `DMSE_Building_AircraftTug`（飛機牽引車：1×2、150 鋼鐵）、`DMSE_Building_AircraftTugSpot`（牽引車停放點：1×2、免費），都隨 `DMSE_RunwayUAV` 解鎖，含繁中、簡中。
- `DMSE_UAV_Medium` 設 `Preferred`、標籤 `Aircraft`。移速：有車 0.7、徒手 0.4。
- 牽引車用 `Carry` + 新參數 `draw.carryAtFront`：車固定在機頭，和飛機一起轉。殖民者會走到機頭正前方才接車，站不了才改從旁邊。
- `Tug`（車與建築各自轉向）保留給其他模組，目前沒有成品使用；被拉的建築改為連續轉向（`loadDirections`），建築較大時前緣才不會脫離車。
- 出擊計畫狀態列：等車時在「等殖民者搬到起飛位置」後面附上原因。
- 驗證：`-Only aerocraft` 新增出擊流程（車被占用 → 等待 → 拖上跑道頭 → 停回停放點 → 起飛到位），沒有車的情況由原有測試涵蓋；`-Only relocation` 共 303 項，含四個方向停放與 `reloc_uav_*` 截圖。

### P7 收尾（完成）
- 繁中、簡中、英文文本（含 WorkGiver、JobDef、功能開關的 DefInjected）；`Docs/TowCart_Usage.md`；更新 `PROJECT_CLASS_LIST.md`。

### 檔案

| 檔案 | 動作 |
|---|---|
| `Relocatable/CompTowCart.cs`、`CompTowCartSpot.cs`、`TowCartFinder.cs`、`TowCartRenderer.cs` | 新增 |
| `Relocatable/CompRelocatable.cs`、`JobDriver_Relocate.cs`、`MapComponent_RelocationTransit.cs` | 修改 |
| `Aerospace/Missile/Haul/MissileTow.cs` | 只改繪製呼叫 |
| `1.7/Defs/Relocatable/FFF_Relocatable.xml`、`1.7/Languages/*/Keyed/FFF_Relocatable.xml` | 修改 |
| DMSE `1.7/Defs/Aerocraft/DMSE_UAV_Runway.xml` | 修改（P6） |
| DMSE `.source/DMSE.AutoTest/AutoTest_Relocation.cs` | 新增（P2 起逐步擴充） |

---

## 7. 待確認

| # | 問題 | 預設 | 最晚在 |
|---|---|---|---|
| 1 | 玩家能否指定某座停放點只給某台車？ | 不做，只用標籤 | P1 |
