# 建築搬移與拖車使用手冊

只支援 RimWorld 1.7。原始碼在 `StandaloneFunctions/Relocatable/`，設計紀錄在 `Plans/Relocation_TowCart.md`。

| 元件 | 掛在 | 作用 |
|---|---|---|
| `Fortified.CompProperties_Relocatable` | 任何建築 | 玩家可以下搬移命令，殖民者把整座建築搬到新位置，內容物與狀態保留 |
| `Fortified.CompProperties_TowCart` | 拖車建築 | 殖民者搬移建築時自己去取的車 |
| `Fortified.CompProperties_TowCartSpot` | 停放點建築 | 拖車用完停放的位置與方向 |

只要有 Def 用到其中任一個元件，`FFF_Feature_Relocatable` 就會自動啟用，不用另外設定。
FFF 只提供基底，不附拖車成品。完整範例是 DMSE 的 `1.7/Defs/Aerocraft/DMSE_UAV_Runway.xml`（`DMSE_UAV_Medium`、`DMSE_Building_AircraftTug`、`DMSE_Building_AircraftTugSpot`）。

## 1. 最小用法

### 1.1 能搬移的建築

```xml
<li Class="Fortified.CompProperties_Relocatable">
  <carryStyle>Tow</carryStyle>
  <cartUse>Preferred</cartUse>
  <cartTags>
    <li>Aircraft</li>
  </cartTags>
</li>
```

不寫 `cartUse` 就是徒手搬，不需要拖車。

### 1.2 拖車

```xml
<ThingDef ParentName="FFF_TowCartBase">
  <defName>MyMod_TowCart</defName>
  <label>tow cart</label>
  <description>...</description>
  <graphicData>
    <texPath>Things/MyMod/TowCart</texPath>
    <graphicClass>Graphic_Multi</graphicClass>
    <drawSize>(2,2)</drawSize>
  </graphicData>
  <size>(2,2)</size>
  <costList><Steel>150</Steel></costList>
  <designationCategory>Misc</designationCategory>
  <comps>
    <li Class="Fortified.CompProperties_TowCart">
      <tags>
        <li>Aircraft</li>
      </tags>
    </li>
  </comps>
</ThingDef>
```

`FFF_TowCartBase` 已經附上「禁用」與「搬移」兩個元件（玩家可以禁用拖車，也可以手動搬移拖車），並且可以打包。
拖車必須是 edifice，基底的預設就是。

### 1.3 停放點

```xml
<ThingDef ParentName="FFF_TowCartSpotBase">
  <defName>MyMod_TowCartSpot</defName>
  <label>tow cart spot</label>
  <description>...</description>
  <designationCategory>Misc</designationCategory>
  <comps Inherit="False">
    <li Class="Fortified.CompProperties_TowCartSpot">
      <acceptTags>
        <li>Aircraft</li>
      </acceptTags>
    </li>
  </comps>
</ThingDef>
```

- 一定要寫 `Inherit="False"`，否則會和基底的元件重複。
- 停放點的 `size` 要容得下拖車。基底是 2×2；1×2 的車可以改用貼圖 `Things/Building/FFF_TowCartSpot_1x2`，並把 `size`、`drawSize` 都設成 (1,2)。
- 停放點必須可以旋轉，而且不是 edifice（`building.isEdifice` = false，基底已設定）。

## 2. 欄位

### 2.1 `CompProperties_Relocatable`

| 欄位 | 預設 | 說明 |
|---|---|---|
| `workTicksPickup` | 120 | 開始搬之前的作業時間 |
| `workTicksPlace` | 180 | 放下時的作業時間 |
| `moveSpeedFactor` | 0.5 | 徒手搬的移動速度倍率；用拖車時改用車的 `loadedSpeedFactor` |
| `allowRotate` | true | 能不能改變朝向 |
| `minConstructionSkill` | 0 | 搬的人需要的建造技能 |
| `researchPrerequisite` | null | 完成這項研究才能搬移 |
| `carryStyle` | `Push` | `Push`：推在前面，朝向不變；`Tow`：拖在後面，隨路線轉向 |
| `towDirections` | 8 | 拖行時朝向分成幾個方向 |
| `cartUse` | `None` | 見 §3 |
| `cartTags` | 空 | 能用的拖車類別，任一符合即可。`cartUse` 不是 `None` 時必填 |
| `cartMinCapacity` | 1 | 拖車等級的下限 |
| `maxFetchDistance` | 100 | 拖車離建築超過這個格數就不取（`Required` 有例外，見 §3） |

### 2.2 `CompProperties_TowCart`

| 欄位 | 預設 | 說明 |
|---|---|---|
| `tags` | 空 | 這台車能搬的類別；必填 |
| `capacity` | 1 | 等級；能搬 `cartMinCapacity` 不超過此值的建築 |
| `emptySpeedFactor` | 0.9 | 拖空車的移動速度倍率 |
| `loadedSpeedFactor` | 0.7 | 載著建築的移動速度倍率 |
| `workFactor` | 1 | 裝上與放下的工時倍率 |
| `mount` | `Carry` | `Carry`：車固定在建築下面，兩者一起轉；`Tug`：車在前面拉，兩者各自轉向 |
| `draw` | 見 §4 | 外觀參數 |

### 2.3 `CompProperties_TowCartSpot`

| 欄位 | 預設 | 說明 |
|---|---|---|
| `acceptTags` | 空 | 接受的拖車類別，任一符合即可；空白 = 全收 |

## 3. 什麼時候用車

| 情況 | `None` | `Preferred` | `Required` |
|---|---|---|---|
| 距離內有可用的車 | 徒手 | 用車 | 用車 |
| 距離內有車，但都在忙 | 徒手 | 等車 | 等車 |
| 只有距離外的車 | 徒手 | 徒手 | 去取，都在忙就等 |
| 沒有車 | 徒手 | 徒手 | 等待，顯示「需要拖車」 |

- 「在忙」是指被別人保留，或正在取車、載運、歸位、中斷待接手。
- 被禁用、走不到、待拆除的車當作不存在。
- 等待的原因會顯示在建築的檢視列；出擊計畫等車時也會顯示在狀態列。

殖民者搬完一座後，會先用同一台車接著搬其他合用的命令，全部做完才停車。停車順序：

1. 最近的空停放點（類別符合、沒有被占用）。
2. 沒有停放點時，送回取車前的位置。
3. 原位置被占時，停在附近 8 格內。

拖車不會自動停到其他搬移命令的目標上，也不會停進跑道淨空區。

中途被打斷時：空車就地放下，稍後由搬運工作送回；載著建築時，車和建築一起停在原地並發出警報，任何人都可以接手。

## 4. 外觀：`draw`

車身用拖車建築自己的 `graphicData`。距離比例都以 `drawSize.y` 為準，從貼圖中心算起；換貼圖時要重新調整。

| 欄位 | 預設 | 說明 |
|---|---|---|
| `handleTexPath`、`gripTexPath` | 飛彈拖車的拖桿、握把 | 空字串 = 不畫 |
| `handleWidth`、`handleLength` | 0.37、0.75 | 拖桿寬度；車頭到拉的人的距離 |
| `gripSize` | 0.45 | 握把大小 |
| `frontFraction`、`rearFraction` | 0.48 | 中心到車頭、車尾的比例 |
| `hitchFraction` | 0.44 | 中心到拖桿起點的比例 |
| `loadGap` | 0.25 | 車尾到建築前緣的間隔（格）；負值 = 建築前緣伸進車身。用於 `Tug` 與 `carryAtFront` |
| `carryAtFront` | false | 只用於 `Carry`：車固定在建築前緣，不在正中央（例：夾住機頭的牽引架） |
| `directions` | 8 | 車身朝向分成幾個方向；0 = 連續轉向。`Carry` 載著建築時跟著建築轉，不看這個值 |
| `loadDirections` | 0 | 只用於 `Tug`：建築朝向分成幾個方向；0 = 連續轉向 |
| `drawLink` | true | 只用於 `Tug`：在車尾與建築之間畫牽引桿 |

貼圖的車頭朝上（北）。飛機牽引車的設定：

```xml
<mount>Carry</mount>
<draw>
  <frontFraction>0.28</frontFraction>
  <rearFraction>0.42</rearFraction>
  <hitchFraction>0.25</hitchFraction>
  <loadGap>-0.5</loadGap>
  <carryAtFront>true</carryAtFront>
</draw>
```

### 4.1 載著的建築保持直立

載著的建築預設把北面貼圖整張旋轉，適合俯視的貼圖（飛機）。貼圖有立面的建築（雕像、貨箱）會看起來倒下，往南走時上下顛倒；
這種建築的 `graphicData` 改用 `Fortified.Graphic_MultiUpright`，搬運時會換成該方向的貼圖，不旋轉：

```xml
<graphicClass>Fortified.Graphic_MultiUpright</graphicClass>
```

它只有四個方向。非 1×1 的建築把 `towDirections` 設成 4，車才不會在斜走時轉 45 度而和建築對不齊。

拖行的畫面不檢查碰撞，大型建築轉彎時會掃過牆壁。

## 5. C# 接口

### 5.1 作業中禁止搬移

建築類別或它的任一元件實作 `IRelocationBlocker`：

```csharp
public bool BlocksRelocation(out string reason)
{
    reason = busy ? "MyMod.Busy".Translate().ToString() : null;
    return busy;
}
```

### 5.2 下命令與查詢

```csharp
CompRelocatable reloc = building.GetComp<CompRelocatable>();
if (reloc.CanRelocateNow(out string why) && reloc.CanPlaceAt(cell, rot, map).Accepted)
{
    reloc.SetOrder(cell, rot);
}
// 卡在等車或缺車時的原因；可以開工時為 null
string wait = TowCartFinder.WaitReason(TowCartFinder.Decide(null, reloc, out _));
```

搬移途中建築不在地圖上（`Spawned` = false），由 `MapComponent_RelocationTransit` 保管，用 `EntryFor(building)` 查詢。

### 5.3 登記要淨空的地

拖車自動歸位時會避開這些地方；玩家手動搬移不受限。

```csharp
TowCartFinder.KeepClearRules.Add((map, rect) => MyZone.Overlaps(map, rect));
```

跑道的規則在 `Aerospace/Aerocraft/Gates/AirGateKeepClear.cs`。
