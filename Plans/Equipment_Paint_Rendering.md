# 裝備塗裝渲染（武器與服裝）可行性檢視

> 狀態：**P1（材質共用）、P2（武器、vehicleTurret）、P3（服裝）、P4（介面與塗裝工作）都已實作**，1.7 遊戲內驗證通過（2026-12-15，RimWorld 1.7.5028）；1.6 只確認編譯通過
> 範圍：武器與 Apparel 使用現有塗裝系統（`CompPaintable`、`Fortified/StandardPaintable`、`FFF_CamoDef`），涵蓋 vehicleTurret 與通常渲染
> 對象：FFF 自己的 `CompVehicleWeapon`（`Components/Pawn/VehicleTurret/`），不是 Vehicle Framework 的 `Vehicles.VehicleTurret`
> 測試素材：`Dead-Man-Switch/1.7/Textures/Things/Weapons/DMS_DawnBladeM_Test(.png / _m.png)`

本文的來源標記：**【實測】** 在 1.7 遊戲內跑過；**【讀碼】** 由反編譯或原始碼推得，沒有實際執行。§1–§3 是實作前的檢視與原型數據，行號指 `abeefd5`；實作結果在 §4。

---

## 0. 結論

**有。武器與服裝可以用現有塗裝著色器，而且繪製時幾乎不增加成本。** 做法是三件事：

1. **相同塗裝共用同一組材質**：以「顏色＋亮度＋迷彩」為鍵，共用同一個 `List<ShaderParameter>`。
2. **在圖形「建立」時套用塗裝，不在每次讀取時套用**：武器掛 `GraphicData.GraphicColoredFor`，服裝掛 `ApparelGraphicRecordGetter.TryGetGraphicApparel`。結果存在原版自己的快取裡。
3. **vehicleTurret 另加「繼承載體塗裝」**：在 `CompVehicleWeapon` 快取一份圖形。

| 100 台載體同時在畫面上【實測】 | 幀時間中位數 |
|---|---|
| 未塗裝 A | 5.02 ms |
| 未塗裝 B（同條件對照，用來看噪音） | 4.98 ms |
| 塗裝，共用材質 | 4.97 ms |

塗裝與未塗裝的差距在噪音內。繪製期間建立掛鉤被呼叫 **0 次**。

**不能直接沿用現有的 `GetPaintedGraphic`**：它用在武器上會失敗（§2.1）。

### 不做（這一輪）

- Vehicle Framework 的砲塔：它不是 `Thing`，有自己的 `RGBMaterialPool` 與 `PatternDef`，需要另寫橋接。
- 裝備的疊加層（`FFF_OverlayDef`）：疊加層是照特定機體的 UV 畫的（`applicablePawnKinds`），套到武器上沒有意義。

---

## 1. 測試結果

![遊戲內對照圖](Equipment_Paint_Rendering.jpg)

| 項目【實測】 | 結果 |
|---|---|
| 武器自有塗裝：單色、迷彩、數位迷彩 | 正常，`_m` 遮罩有綁上，槍管維持原色 |
| vehicleTurret 四個方向：武器自有塗裝、繼承載體塗裝 | 正常 |
| 通常渲染：待機持槍、朝東／西瞄準 | 正常 |
| 拉遠鏡頭（人形改用 pawn 圖集） | 正常 |
| 服裝（`DMS_Apparel_TacticalCloak`） | 正常，受擊閃紅會正確疊上去 |
| 改色後 `Notify_ColorChanged()` | 立即更新，不影響其他武器 |
| 沒掛元件的武器 | 不受影響，仍是原版 Cutout |

### 1.1 測試貼圖的色彩

`DMS_DawnBladeM_Test` 把塗裝區提亮，未塗裝區與原圖逐像素相同。遮罩只有純紅與純黑，完整覆蓋可見像素。

| 項目 | 數值 |
|---|---|
| 最能還原原圖的 `defaultColor` | **(111, 111, 111)** |
| 還原後與原圖的誤差 | RMS 1.5 / 255，最大 4.9 / 255 |
| 若用 DMS 機體的預設色 (100, 102, 100) | 平均比原圖暗約 6.6 / 255 |

所以這張圖可以直接取代原圖，未塗裝時外觀不變：

```xml
<graphicData>
  <texPath>Things/Weapons/DMS_DawnBladeM_Test</texPath>
  <drawSize>5</drawSize>
</graphicData>
<comps>  <!-- 加進原本的 comps，不要取代 -->
  <li Class="Fortified.CompProperties_Paintable">
    <defaultColor>(111, 111, 111)</defaultColor>
  </li>
</comps>
```

**貼圖與元件必須一起上。** 只換貼圖、沒有塗裝時，武器會亮得刺眼（對照圖 A 上排中間）。

---

## 2. 實作前的系統為什麼不能直接套用

以下是實作前的狀況，除了「沒有武器遮罩」與派系預設，都已在 P1–P4 處理。

### 2.1 武器的圖形多了一層包裝【實測】

`BaseWeapon` 與原版服裝基底都設了 `onGroundRandomRotateAngle`，所以 `Thing.Graphic` 是 `Graphic_RandomRotated`。`CompPaintable.GetPaintedGraphic`（`Mech/Painting/CompPaintable.cs:146`）拿 `baseGraphic.GetType()` 去要圖形，而這個包裝類別沒有無參數建構子。結果是 `BadGraphic` 加一則紅字：

```
Exception getting Verse.Graphic_RandomRotated at : ... violates the constraint of type 'T'
```

解法：先拆開包裝，替裡面的圖形上色，再包回去。

### 2.2 相同塗裝不會共用材質【實測】

`GraphicRequest` 與 `MaterialRequest` 以**參考**比較 `shaderParameters`。`GetOrBuildShaderParams`（`CompPaintable.cs:128`）每個元件各建一個 `List`，所以內容相同也不算同一份：

| 50 個相同塗裝 | 新增 Graphic | 新增 Material |
|---|---|---|
| 現有寫法（每個元件一份 List） | 50 | 50 |
| 共用方案 | **1** | **1** |

上表是單張圖的武器。四向圖每個單位最多 4 個材質。兩個池子都不會釋放，所以每次改色都永久留下一組。**現有的機體與建築走同一段程式，也有這個問題**【讀碼】。

調色視窗會放大它【讀碼】：拖動滑桿時，`Dialog_PaintConfig.cs:338` 每次變色都重建預覽圖形。共用方案救不了這一項（每個中間色都是新的鍵），所以改用一份專用的預覽材質（§4.1）。

### 2.3 單張圖的迷彩方向會錯【實測】

`ApplyPerDirectionProps`（`Harmony_Painting.cs:76`）依序對四個方向寫 `_CamoRotation`。`Graphic_Single` 四個方向是同一個材質，最後寫入的西向（+π/2）會蓋掉其他方向，實測讀回 1.5708，朝南時應該是 0。

裝備不應呼叫這個函式。對共用材質 `SetFloat` 也會影響所有使用者。

### 2.4 小於 512px 的地面物件會失去塗裝【實測】

原版把小於 512px 的物品貼圖併進靜態圖集。把測試圖縮成 256px 重現：換成圖集後，遮罩變成 `null`，UV 只剩一小塊，畫面上塗裝整個消失（對照圖 C）。解法是讓塗裝材質跳過圖集替換（對照圖 B）。

迷彩**建築**也有同樣問題：小於 512px 時花紋會取樣錯誤，P2 一併修正【實測】。

影響範圍不大：`Things/Weapons` 下，DMS 62 張有 6 張、DMSE 23 張有 2 張小於 512px。你的測試圖是 512px，不受影響。

### 2.5 其他缺口【讀碼】

| 缺口 | 位置 | 影響 |
|---|---|---|
| 沒有武器遮罩 | DMS、DMSE 的 `Things/Weapons` | 除了測試圖，85 張都沒有 `_m`。沒有遮罩就不會有塗裝 |
| 物品沒有塗裝按鈕 | `CompPaintable.cs:202` | 要求 `parent.Faction == OfPlayer`，物品沒有派系 |
| 派系預設不會套用 | `CompPaintable.cs:57` | 同上；直接生成在 pawn 身上的裝備也不會觸發 `PostSpawnSetup` |
| 舊存檔的武器會變白 | `CompPaintable.cs:168` | 見 §4.4 |
| 調色視窗只認 pawn 與建築 | `UI/Dialog_PaintConfig.cs:213, 341, 606` | 選到武器時沒有預覽 |
| UI 圖示 | 原版 `Widgets.GetIconFor` | 顯示未塗裝的底圖，也就是提亮後的淺色圖 |

---

## 3. 方案比較

| 方案 | 每幀成本 | 評估 |
|---|---|---|
| **A. 建立時套用＋共用方案（建議）** | 無 | 不需要自己的圖形快取，原版的失效機制直接可用 |
| B. 放寬現有的 `Thing.get_Graphic` postfix | 每次讀取多約 17–19 ns【實測】 | 可行。100 台載體每幀讀 200 次，只多約 3–4 µs；但所有 Thing 的讀取都要多付判斷成本，還要自己管快取 |
| C. `MaterialPropertyBlock` | 4000 次繪製多約 **2 ms**【實測】 | 不建議。原版武器繪製也沒有傳入 MPB 的位置 |
| D. 原版 `CompColorable`＋CutoutComplex | 無 | 沒有迷彩與第三色，不符需求 |
| E. 預先烘焙成貼圖 | 無 | 每種組合一張貼圖，吃顯存。只適合 UI 圖示 |
| F. GPU instancing | — | 1.7 引擎不會自動合批【讀碼】，要改著色器並自行管理，目前數量用不到 |

A 勝過 B 的主因是結構單純，不是那幾 µs。

### 3.1 大量繪製的量測【實測】

每幀直接畫 4000 次，12 輪、輪替順序，取各輪中位數的中位數：

| 材質 | 幀時間 | 提交耗時（CPU） |
|---|---|---|
| 什麼都不畫 | 2.71 ms | 0.00 ms |
| 原版 Cutout，1 個材質 | 6.02 ms | 0.54 ms |
| 原版 Cutout（對照） | 6.00 ms | 0.54 ms |
| 塗裝，1 個方案 | 5.92 ms | 0.55 ms |
| 塗裝，12 個方案交錯 | 6.14 ms | 0.56 ms |
| 塗裝，200 個各自的材質 | 6.20 ms | 0.59 ms |
| 塗裝，每次繪製用 MPB | **7.90 ms** | **0.81 ms** |

- 塗裝著色器不比原版 Cutout 慢到量得出來。
- 共用方案的主要好處是**不讓圖形與材質無限累積**，幀時間只有小幅差異。
- 這些是單機、1280×720、視窗未取得焦點的數字，看相對差距即可。

---

## 4. 已實作的內容

| 檔案（`_Sources/Fortified/`） | 內容 |
|---|---|
| `Mech/Painting/PaintScheme.cs`（新） | `PaintKey`、共用方案 `PaintScheme`、調色視窗專用的 `PaintPreview` |
| `Mech/Painting/EquipmentPaint.cs`（新） | 武器與服裝的圖形解析、`GraphicColoredFor` 與 `TryGetGraphicApparel` 掛鉤、跳過靜態圖集、每幀繪製用的快取 `PaintedGraphicCache` |
| `Mech/Painting/CompPaintable.cs` | `Scheme`、`PaintGraphic`、`IsDefaultPaint`、`IsBlank`；物品的改色通知與讀檔預設值 |
| `Mech/Painting/Harmony_Painting.cs`、`PawnRenderNode_Painting.cs`、`UI/Dialog_PaintConfig.cs` | 改用共用方案與預覽材質 |
| `Components/Pawn/VehicleTurret/` | `inheritCarrierPaint`、`TurretGraphicFor`；`DrawTuret` 只讀一次圖形並改用 `MatSingleFor` |
| 四個自訂繪製點（§4.7） | 改由 `EquipmentPaint` 取得圖形 |
| `Mech/Painting/JobDriver_PaintItem.cs`、`WorkGiver_PaintItem.cs`、`PaintWork.cs`（新） | 裝備的塗裝工作；染料計算與取用由機體、建築、裝備共用 |
| `UI/EquipmentPaintCommand.cs`（新） | 穿戴者的「裝備塗裝」按鈕 |
| `Mech/Painting/Patch_EquipmentPaintIcon.cs`（新） | UI 圖示、造型台預覽、染色完成時清除塗裝 |

DMS 端：`DMS_Apparel_TacticalCloak` 加上塗裝元件（起始色 115），外觀不變。`DMS_Gun_DawnbladeM` 換成 `DMS_DawnBladeM_Test` 並加上塗裝元件，`DMS_Mech_Tarbosaurus` 開啟 `inheritCarrierPaint`。

### 4.1 共用規則

- 鍵是三個顏色、亮度、迷彩、疊加層。沒有迷彩時第二、三色不影響畫面，統一成同一個值。
- 機體與建築會對材質寫入疊加層與迷彩旋轉，所以疊加層必須在鍵裡，否則同色不同疊加層的機體會互相覆寫。
- 裝備用 `PaintScheme.WithoutOverlay`，不會因為載體的疊加層多出一組材質。
- 由方案產生的材質不可再改寫。調色視窗要改寫材質，因此另用 `PaintPreview`。

### 4.2 讓武器可以塗裝

```xml
<!-- 武器：貼圖旁要有 _m 遮罩（純紅為塗裝區），貼圖與元件必須一起更換 -->
<uiIconPath>原本的貼圖</uiIconPath>
<uiIconScale>原本的值 × drawSize</uiIconScale>
<graphicData><texPath>提亮過的貼圖</texPath></graphicData>
<comps>
  <li Class="Fortified.CompProperties_Paintable"><defaultColor>(111, 111, 111)</defaultColor></li>
</comps>

<!-- 載體的 Fortified.CompProperties_VehicleWeapon -->
<inheritCarrierPaint>true</inheritCarrierPaint>
```

指定 `uiIconPath` 後，原版不再把 `drawSize` 乘進圖示比例，所以 `uiIconScale` 要自己乘上去。這樣 UI 圖示會維持原圖，不會變成提亮後的淺色圖。

### 4.3 繼承規則

| 載體 | 武器 | 結果 |
|---|---|---|
| 沒上色（預設色或全白） | 沒上色 | 武器維持自己的預設色，與改版前外觀相同 |
| 有上色 | 沒上色 | 武器套用載體的顏色、迷彩、亮度 |
| 任何 | 自己有上色 | 用武器自己的塗裝 |

載體**只有疊加層**、沒有改色時，視為沒上色。

砲塔與車體同一套迷彩時，輪廓會融進車體。目前沒有處理，需要的話可讓繼承的塗裝略為調亮或調暗。

### 4.4 舊存檔

原提案是另存一個標記，實作時改成更簡單的做法：物品的 `color1` 讀檔預設值就是 `defaultColor`。沒有資料的舊武器會得到預設色，刻意塗成白色的武器仍會存成白色。機體與建築維持原本的白色預設，不影響既有存檔。

### 4.5 與原型不同的地方

- **沒有 def 查表。** 掛鉤只在圖形建立時執行，直接查元件就夠了，也不必處理重新載入 def 後表格過期的問題。
- **物品的 `comp.Notify_ColorChanged()` 可以直接呼叫**，與機體的用法一致。它會通知 parent 清除快取，並以旗標避免遞迴。

### 4.6 驗證【實測】

同一支測試用改版前後的 DLL 各跑一次：

| 項目 | 改版前 | 改版後 |
|---|---|---|
| 20 台相同塗裝的機體 | +20 Graphic、+60 Material | **+1、+3** |
| 機體調色視窗拖過 100 個顏色 | +100、+300 | **0、0** |
| 調色視窗重烤 4 次縮圖（機體、建築各一次） | 各 +36、+108 | **0、0** |
| 機體、建築、調色縮圖共 66 張的外觀 | — | 與改版前最多差 1 / 255 |
| 50 把相同塗裝的武器 | 無法塗裝 | +1、+1 |

- 改版後 32 項檢查全部通過，沒有記錄到錯誤。涵蓋繼承規則、換武器、改色、地面與手持、存讀檔。
- **舊存檔**：用改版前的 DLL 與 def 存檔，再以改版後讀取。武器是預設色，載體塗裝保留，只有上過色的載體會傳給武器。
- 預設色的黎明之刃與原圖相比：RMS 1.5 / 255，最大 8 / 255，輪廓相同。
- `TurretGraphicFor` 每次呼叫：載體沒上色 14 ns，有迷彩 57 ns。100 座砲塔每幀約 6 µs。

### 4.7 服裝

**沒上色的服裝完全維持原版外觀**，包括材料色、染色、意識形態配色與風格顏色。這點與武器不同：武器的貼圖是提亮過的，一定要乘上預設色。

| 狀態 | 結果 |
|---|---|
| 沒上色（與 `defaultColor` 相同），或只有疊加層 | 原版圖形，染色照常 |
| 有上色 | 塗裝取代染色；改回 `defaultColor` 後，原本的染色會回來 |
| 屍體穿過 | 塗裝的三個顏色各自套用原版的腐色公式。只影響塗裝區，原版則是整張變色 |
| 雕像 | 維持原版的單色 |

`defaultColor` 等於「沒上色」，所以不要設成玩家可能會用的顏色。用預設的純白會讓玩家無法把衣服塗成白色。

```xml
<!-- 穿著貼圖旁要有 m 遮罩，例如 X_Male_southm；不需要開 useWornGraphicMask，也不需要換貼圖 -->
<li Class="Fortified.CompProperties_Paintable"><defaultColor>(115, 115, 115)</defaultColor></li>
```

地上的物品圖示若有 `_m` 遮罩，會顯示完整塗裝。沒有的話（例如戰術斗篷的 `icon.png`）會以主色整張染色，不顯示迷彩。

| 繪製點 | 處理 |
|---|---|
| 一般服裝、服裝架 | 掛 `TryGetGraphicApparel`；結果存在原版的繪製節點裡，改色時由原版重建 |
| `PawnRenderNode_MaskedApparel`、`PawnRenderNode_ApparelColor` | 節點內呼叫 `ResolveWorn`。前者上色後不再套用 `colorTwo` |
| `PawnRenderNode_SubTurretGun` | 用子砲塔武器自己的塗裝。**沒有繼承載體塗裝**，`inheritCarrierPaint` 目前只對 `CompVehicleWeapon` 有效 |
| `CompAimingEquipmentGraphic` | 每幀讀取，經 `PaintedGraphicCache` |
| `CompMultipleTurretGun`、`Building_DeactivatedMech` | 讀 `Thing.Graphic`，P2 已涵蓋 |

驗證【實測】：新增 30 項檢查，連同 P1、P2 的項目全部重跑並通過。

- 20 人穿同一塗裝的斗篷：+1 Graphic、+3 Material；實際繪製 60 幀期間沒有重建。
- 5 種體型、4 個方向、服裝架、自訂節點、手持瞄準圖、腐色、存讀檔都正確。
- 沒上色的斗篷與原版取得**同一個** Graphic 物件。
- 沒上色的斗篷不會寫入顏色資料，與舊存檔的情況相同，讀取後染色保留。
- P1 的 66 張外觀比對重跑，仍與改版前最多差 1 / 255。

### 4.8 介面與塗裝工作

**按鈕**

| 裝備在哪裡 | 按鈕 |
|---|---|
| 地上或儲存區 | 選取物品後有「更改塗裝」、「取消塗裝」、「貼上配置」，與機體相同 |
| 穿在殖民者身上、裝在機體上 | 選取該角色後有一個「裝備塗裝」按鈕，列出身上可塗裝的裝備。徵召中或多選時不顯示 |
| 服裝架、其他容器內 | 沒有按鈕，要先取出 |

**視窗**：服裝以穿戴者的體型顯示穿著圖，可轉四個方向；沒上色時顯示原本的染色。新增「還原預設」，對機體與建築也有效，按下確認後才會施工。裝備沒有疊加層。

**工作**（`FFF_PaintItemWorkGiver`，製作類，每件 1 份染料）

- 穿戴中的裝備不必脫下。負責製作工作的人會自己替自己上色。
- 沒有開啟製作工作的人與機體，由別人走過去施工，對方會停下來等。睡覺、徵召中的人不會被打擾。
- 塗裝者中途被叫走時，等待者會立即恢復行動，請求保留。等待的判斷改成看塗裝者手上的工作，機體塗裝也受惠。

**UI 圖示**：掛 `Widgets.GetIconFor`，裝備頁、攻擊按鈕等使用 `Widgets.ThingIcon` 的地方都會顯示塗裝。塗裝著色器在捲動區內不會被裁切，所以烘焙成 128px 貼圖，每個塗裝材質一張，不釋放。以 def 而非個別物品繪製的圖示（例如製作清單）不變。沒上色且另外指定了 `uiIconPath` 的武器維持指定的圖示。

**造型台**：替已塗裝的服裝選了新染色時，預覽顯示染色後的外觀；實際染色完成後塗裝會被清除。沒有換染色的服裝仍顯示塗裝。

**順帶修正**：調色視窗的清理由 `Close` 移到 `PostClose`。原版以新視窗取代同類視窗時不會呼叫 `Close`，多選機體開視窗會遺留預覽副本與貼圖。

驗證【實測】：新增 48 項檢查，連同 P1–P3 共 111 項全部通過，沒有記錄到錯誤；66 張外觀比對仍最多差 1 / 255。

- 殖民者由原版工作系統自己找到目標並完成塗裝：地上的武器、自己的斗篷、別人身上的斗篷與武器。機體武器的工作由測試指派。染料數量每次都相符。
- 沒有染料、物品被禁止、穿戴者徵召中時不會施工；中途取消不會損失染料。
- 整台機體的塗裝流程重跑，行為與染料用量不變。
- 取一次圖示：一般物品約 0.3 µs，塗裝武器約 0.4 µs（沒有量改版前的數字）。

### 4.9 與其他模組【讀碼，皆未實際同時執行】

| 模組 | 判斷 |
|---|---|
| Combat Extended | 武器材質沿用原版取得的結果，可相容。`WeaponPlatform` 用自己的圖形快取，不會有塗裝 |
| HAR、VEF | 以 Transpiler 修改 `TryGetGraphicApparel`，與這裡的 Postfix 可並存 |
| Vehicle Framework | 不受影響，也不會得到塗裝 |

### 4.10 自訂塗裝預設

玩家可把目前的塗裝存成有名稱的預設，供機體、建築、武器與服裝共用。程式在 `Mech/Painting/PaintPreset.cs` 與 `UI/Dialog_PaintPresets.cs`。

- **存放**：`Config/FFF_PaintPresets/*.xml`，一個預設一檔，不進存檔，所以任何存檔都能使用，也能直接複製檔案分享。壞掉的檔案會略過並記錄警告。
- **調色視窗**：「塗裝預設」按鈕可保存、載入、覆蓋、重新命名、刪除。載入只更新預覽，按下確認後才會施工。
- **不相容的內容**：疊加層只套用到適用的機體，其他對象會略過。迷彩或疊加層以 defName 保存；缺少提供它的模組時視為沒有，檔案內容保留。

---

## 5. 進度

| 階段 | 內容 | 狀態 |
|---|---|---|
| **P1 材質共用** | 共用方案；機體與建築改用；調色預覽不再累積材質 | 完成 |
| **P2 武器** | 建立掛鉤、跳過圖集、vehicleTurret 繼承、`DrawTuret` 修正、舊存檔 | 完成 |
| **P3 服裝** | `TryGetGraphicApparel` 掛鉤與 §4.7 的自訂節點；腐色處理 | 完成 |
| **P4 介面** | 視窗支援裝備、按鈕與塗裝工作、UI 圖示、造型台染色 | 完成 |

**美術：** 黎明之刃目前直接使用檔名帶 `_Test` 的貼圖，正式發佈前可改名並同步更新 `texPath`。其他武器照測試圖的做法，塗裝區提亮，遮罩以純紅標出，並為每把武器算出能還原原圖的 `defaultColor`。`DMS_Apparel_TacticalCloak` 已有完整的遮罩（5 種體型 × 北東南 3 向，共 15 張），但 def 沒開 `useWornGraphicMask`；P3 直接使用這些遮罩，沒有開啟 `useWornGraphicMask`，所以沒上色時外觀不變。

---

## 6. 尚未驗證

- **1.6 遊戲內**：只確認編譯通過並建置了 DLL，沒有在 1.6 執行。
- **與 CE、HAR、VEF 同時載入**。
- 多人模式、風格（StyleDef）武器、堆疊或隨機圖形的武器。
- 機械體替人塗裝（工作類型允許機械體執行時）、以右鍵指定優先塗裝。
- 服裝的穿著圖形在風格（StyleDef）與兒童體型下的表現。
- 量測只在一台機器上做過。

**測試時注意：** 1.7 在螢幕休眠或鎖定時會停止繪製，遊戲更新照常執行。「繪製時沒有重建」這類檢查要先確認真的有畫面，否則會空過。

實作時可重做的檢查：Debug output 的 `AllGraphicsLoaded` 看圖形數；100 台載體比較塗裝前後的幀時間，並輪替量測順序（第一次量測沒有輪替，曾出現 0.3–0.7 ms 的假差距，重測後消失）。
