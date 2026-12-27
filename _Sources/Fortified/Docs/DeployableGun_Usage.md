# DeployableGun 使用手冊 — 一般槍械的架設

讓一把**普通武器**可以從背包或手上架設成陣地。與 `FFF_MinifiedTurretEquippable` 的差別：

| | `MinifiedThingDeployable` | `CompDeployableGun` |
|---|---|---|
| 槍的本體 | 建築迷你化後的外殼 | 普通武器，`thingClass` 不變 |
| 直接生成（NPC 配槍、商人、獎勵） | 沒有 InnerThing 的空殼 | 正常 |
| 品質、生物編碼 | 無 | 保留 |
| 配方指向 | 陣地建築 | 槍 |

## 槍

```xml
<comps>
  <!-- 地面上的「拾起」：拿不動的人收進背包 -->
  <li Class="CompProperties_Usable">
    <useJob>TriggerObject</useJob>
    <useLabel>Pick up {0_label}</useLabel>
  </li>
  <li Class="CompProperties_UseEffect">
    <compClass>Fortified.CompMinifyToInventory</compClass>
  </li>
  <li Class="Fortified.CompProperties_DeployableGun">
    <turret>My_Turret</turret>
  </li>
</comps>
```

## 陣地

```xml
<ThingDef ParentName="BaseArtilleryBuilding">
  <defName>My_Turret</defName>
  <minifiedDef IsNull="True" />
  <designationCategory Inherit="False" />
  <resourcesFractionWhenDeconstructed>0</resourcesFractionWhenDeconstructed> <!-- 拆除還槍，不再還材料 -->
  <comps>
    <li Class="CompProperties_Usable">
      <useJob>TriggerObject</useJob>
      <useLabel>Pick up {0_label}</useLabel>
    </li>
    <li Class="Fortified.CompProperties_EmplacedGun">
      <gun>My_Gun</gun>
    </li>
  </comps>
  ...
</ThingDef>
```

- 兩邊必須互相指向，否則載入時會有 config error。
- 耐久依比例換算；陣地被摧毀時槍一起消失。
- CE：彈匣內容與射擊模式會跟著走，槍與 `turretGunDef` 的彈藥組、彈匣容量必須相同。
