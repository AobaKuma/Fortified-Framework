# Vehicle Framework 相容層（BVR 防空 × VF 載具）

適用：RimWorld 1.7，需要 Vehicle Framework（`SmashPhil.VehicleFramework`）。程式在 `1.7/VF/Assemblies/FortifiedVF.dll`（namespace `FortifiedVF`），只在 VF 啟用時由 `LoadFolders.xml` 載入。航太功能本身見 [Aerospace_Extension_Usage.md](Aerospace_Extension_Usage.md)。

設計與實作紀錄：`Plans/BVR_VehicleFramework_Compat.md`。遊戲內自動測試：`_Sources/FortifiedVF.AutoTest/`。

## 玩家會看到什麼

**世界地圖**
- 飛行中的 VF 載具（`AerialVehicleInFlight`）是防空網路的航跡：會被雷達發現、出現在警戒與戰情室、被敵方防空鎖定與攔截。
- 被命中時機體受傷（經 VF 的裝甲與元件結算）；毀損、失去動力或擲中擊落機率就墜毀，走 VF 自己的墜機流程（墜機地圖、乘員、信件）。NPC 載具在沒有地圖的 tile 上被擊落時直接連同乘員銷毀，不產生地圖。
- 封鎖空域對 VF 載具同樣有效；發射載具時，選目標的畫面會標出會穿過的封鎖空域。

**殖民地地圖**
- 敵方 VF 載具降落、VF 傘兵（`ParatrooperDrop`）會像空投艙一樣被防空收起、攔截；沒被攔下的照常落地。
- 導彈的直擊、溫壓、熱閃、動能彈片與攔截殘骸會打在載具上（打在離爆點最近的那一格，方向依爆點，所以會打到正面或側面裝甲）。

**防空載具**（需要內容 mod 提供，FFF 本身不附）
- 雷達車、防空車、導彈發射車、電子戰車：玩家要按「部署」，部署完成前裝置不運作；部署中與已部署時不能徵召（要先收起）。可以設定需要有人坐的崗位。
- NPC 的這類載具停著就算部署。
- 有砲塔的載具，部署時砲塔會轉向目標或發射方位；雷達天線會空轉。

**已知限制**
- 載具商隊不是防空節點（延後，見計畫書 §6.12）。
- VF 自己的砲塔不會打 BVR 目標；防空要用下面的 comp。

## 讓飛行載具成為航跡

不必寫 XML：所有能飛的 VF 載具都會被追蹤，沒寫的值用預設。要調整時在 `VehicleDef` 加：

```xml
<modExtensions>
  <!-- 雷達特徵：與導彈、空投艙相同的欄位 -->
  <li Class="Fortified.AirTargetExtension">
    <distanceLevel>1</distanceLevel>   <!-- 被發現的距離等級 -->
    <stealthLevel>0</stealthLevel>     <!-- 隱身等級 -->
    <speed>20</speed>
    <altitude>3000</altitude>          <!-- 公尺；決定哪些防空打得到 -->
  </li>
  <!-- 被命中時 -->
  <li Class="FortifiedVF.VFAirInterceptExtension">
    <hitDamage>60</hitDamage>                  <!-- 每次命中的傷害（隨機機體格） -->
    <hitDamageDef>Bomb</hitDamageDef>          <!-- 預設 Bomb -->
    <hitArmorPenetration>-1</hitArmorPenetration> <!-- 負值 = 傷害種類預設 -->
    <downChancePerHit>0.6</downChancePerHit>   <!-- 機體還能飛時，額外被擊落的機率 -->
  </li>
</modExtensions>
```

## 防空載具

每台都由 VF 的 `VehicleDef` 加上 comp 組成。裝置 comp 都會檢查部署狀態；沒有 `CompProperties_VehicleDeployment` 時，載具停著就算部署。

### 部署

```xml
<li Class="FortifiedVF.CompProperties_VehicleDeployment">
  <deployTicks>600</deployTicks>       <!-- 按下部署到可運作的時間 -->
  <operatorRole>operator</operatorRole> <!-- VF 崗位 key；這個崗位沒人時不運作。可省略 -->
</li>
```

部署狀態會存檔（`fffDeploying`、`fffDeployedAt`）。崗位要寫在載具的 `properties.roles`。

### 雷達車

`CompProperties_VehicleSearchRadar` 繼承核心的 `CompProperties_SearchRadar`，欄位相同（`searchDistance`、`worldDetectionRange` 等），另外要求部署。

```xml
<li Class="FortifiedVF.CompProperties_VehicleSearchRadar">
  <searchDistance>100</searchDistance>
  <worldDetectionRange>6</worldDetectionRange>
</li>
```

部署的雷達車也會被反輻射導彈當成目標（收起時不會）。

### 防空車

```xml
<li Class="FortifiedVF.CompProperties_VehicleAirDefense">
  <hitChance>0.5</hitChance>
  <cooldownTicks>180</cooldownTicks>
  <midcourse>true</midcourse>     <!-- 打中過程（遠程）目標 -->
  <terminal>true</terminal>       <!-- 打末端目標 -->
  <ammoDef>MyMod_SAMRound</ammoDef> <!-- 從載具貨艙取；省略 = 不用彈藥 -->
  <ammoPerShot>1</ammoPerShot>
  <fireSound>MyMod_SAMLaunch</fireSound>
</li>
```

它是地圖層的 `IMapAirEffector`：目標挑選、擲骰與特效都由框架做，跟建築防空一樣。檢視面板會顯示狀態與彈藥數。

### 導彈發射車（TEL）

`CompProperties_VehicleMissileLauncher` 繼承核心的 `CompProperties_MissileRailLauncher`（發射、飛行與冷卻欄位相同），彈藥是載具貨艙裡的導彈：

```xml
<li Class="FortifiedVF.CompProperties_VehicleMissileLauncher">
  <launchCooldownTicks>300</launchCooldownTicks>
  <launchForwardCells>1</launchForwardCells>
  <missiles>                         <!-- 可省略：省略時，有導彈設定的物品都算 -->
    <thingDefs><li>MyMod_CruiseMissile</li></thingDefs>
  </missiles>
</li>
```

部署後會出現在打擊規劃裡；收起時不能發射。

### 電子戰車

`CompProperties_VehicleJammer` 繼承核心的 `CompProperties_Jammer`：

```xml
<li Class="FortifiedVF.CompProperties_VehicleJammer">
  <jamPower>0.6</jamPower>
  <jamLevel>3</jamLevel>
  <worldRange>8</worldRange>
</li>
```

### 砲塔方向

讓載具上的 VF 砲塔當作防空裝置的砲塔頭（發射車的升空方位、防空車開火方向、雷達天線）：

```xml
<li Class="Vehicles.CompProperties_VehicleTurrets">
  <turrets>
    <li>
      <turretDef>MyMod_LauncherTurret</turretDef>
      <key>launcher</key>
    </li>
  </turrets>
</li>
<li Class="FortifiedVF.CompProperties_VehicleTurretFacing">
  <turretKey>launcher</turretKey>       <!-- 上面砲塔的 key -->
  <rotationSpeedDegPerTick>3</rotationSpeedDegPerTick>
  <trackAirTargets>true</trackAirTargets> <!-- 沒有指令時朝最近的來襲目標 -->
  <idleSpinDegPerTick>0</idleSpinDegPerTick> <!-- 雷達天線用：沒有目標時空轉 -->
</li>
```

- 只在部署時轉。
- VF 的 `VehicleTurretDef` 的 `graphicData` 要寫 `<graphicClass>Vehicles.Graphic_Turret</graphicClass>`，否則 VF 畫砲塔時每幀出錯。
- 核心的砲塔頭介面是 `Fortified.ITurretFacing`（`TurretFacing.For(thing)`）；建築用 `CompTurretFacingRenderer`，載具用這個 comp。其他 mod 的旋轉平台也可以實作它。

## 給 C# 的擴充點

| 想做的事 | 用什麼 |
|---|---|
| 導彈打到東西時改用自己的傷害方式 | `Fortified.MissileDirectDamage.Override`（FortifiedVF 用它把傷害交給 VF 的 `TryTakeDamage`） |
| 自己的旋轉砲塔頭 | 實作 `Fortified.ITurretFacing` |
| 發射架的彈藥從別的容器拿 | 繼承 `CompMissileLauncher_Rail`，覆寫 `HeldContainer`、`IsStrikeRound` |
| 裝置在某些狀態下不該被反輻射看見 | 覆寫 `CompAirDefenseDevice.ActiveForSeeker` |

注意：FortifiedVF 的 class 不能繼承 VF 的型別（例如 `VehicleComp`）。FFF 在 VF 之前載入，繼承 VF 型別會讓整個組件載入失敗。自己的 mod 若在 VF 之後載入，則沒有這個限制。

## 存檔

- 世界航跡是即時從 VF 讀的，不存檔；移除 VF 或關掉航太功能，存檔不會壞。
- 被收起的 VF 降落與傘兵存在殖民地地圖的防空資料裡。移除 VF 後它們讀不回來，載入時會丟掉並在 Log 留一則警告。
- 部署狀態、防空車冷卻存在載具身上；移除 FFF 時那些載具的 comp 會讀不到，這是 VF 自己會報的錯，跟其他缺少 comp 的情況相同。

## 多人（Multiplayer）

跟核心航太功能相同：模擬本身是確定性的（裝置依 ID 排序、擲骰用遊戲的 `Rand`、航跡依 VF 的清單順序），但玩家操作（部署／收起按鈕、打擊規劃）沒有同步。Multiplayer 目前只支援到 1.6，航太功能只有 1.7，兩者不會同時載入。

## 效能

- 世界航跡只掃 VF 自己維護的飛行載具清單（`VehicleWorldObjectsHolder.AerialVehicles`），成本跟飛行中的載具數成正比。
- 每條航跡的航段（各節點位置與弧長）每 tick 只算一次，攔截求解反覆查詢位置時用快取；同一 tick 重新規劃航線時會重算。
