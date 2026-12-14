# BVR 防空 × Vehicle Framework 遊戲內自動測試

開發用工具，不隨模組上傳。測試的是 `1.7/VF` 相容層（FortifiedVF，計畫書 `Plans/BVR_VehicleFramework_Compat.md` 的 M1 世界層、M2 地圖層降落攔截、M3 傘兵攔截、M4 導彈對載具的傷害、M5 載具防空平台）。

```powershell
powershell -ExecutionPolicy Bypass -File _Sources\FortifiedVF.AutoTest\run_autotest.ps1
```

腳本做的事：

1. 建置 FortifiedVF，再把測試 harness 建置到 `<RimWorld>\Mods\_FFFVF_AutoTest`（獨立的模組資料夾，含一架測試用飛機 `FFFVFTest_Aircraft`（乘員的 `chanceToHit` 為 0，命中只打機體）與一座不用電的測試搜索雷達 `FFFVFTest_SearchRadar`；VF 本身沒有飛機）。
2. 在 `_Sources\FortifiedVF.AutoTest\bin\run` 建立獨立的存檔資料夾（`-savedatafolder`），只啟用 Harmony、五個 DLC、FFF、Vehicle Framework 與 harness。你平常的模組清單、存檔和設定都不會被動到；`Prefs.xml` 會從你的設定複製過來（語言、視窗大小）。
3. 用 `-quicktest -fffvfautotest` 啟動遊戲。harness 用固定世界種子、Cassandra 粗暴開一個墜毀劇本殖民地，跑完所有檢查後寫報告並關閉遊戲。

報告：`_Sources\FortifiedVF.AutoTest\bin\run\FFFVF_AutoTest_Report.txt`。每行 `PASS`／`FAIL`，`SKIP` 是條件不足沒跑的項目；最後列出測試期間所有的錯誤與警告，標記 `OURS` 的是訊息裡出現 FortifiedVF 或測試飛機名稱的。

本機 `Mods` 裡若有和工作坊版同 packageId 的 Vehicle Framework（例如原始碼 checkout），遊戲會優先載入本機那份；腳本偵測到時改啟用工作坊版（`smashphil.vehicleframework_steam`），因為 FortifiedVF 是對工作坊版的 DLL 建置的。

參數：`-Seed <字串>` 換世界種子，`-TimeoutMinutes <分鐘>`（預設 15），`-WithDmse` 一併啟用 DMS 本體與 Expedition（NPC 據點的合成防空來自 DMSE 的陣營準則，沒有它交戰項目會 SKIP），`-WithoutDlc ideology,anomaly` 拿掉指定 DLC，`-ExtraMods <id,id>` 在 VF 之後多載入模組。

```powershell
powershell -ExecutionPolicy Bypass -File _Sources\FortifiedVF.AutoTest\run_autotest.ps1 -WithDmse
```

## 檢查項目

- 啟動：飛彈與防空功能已開（測試飛機的 `AirTargetExtension` 會自動開啟）、FortifiedVF 已啟用、`ArriveAtTile` 與 `LaunchTargeter.TargeterOnGUI` 掛上 `Fortified.VF` 的 patch、測試飛機有兩個擴充。
- 航跡與抵達：敵方飛機從 12–16 格外經過一個轉折點飛向殖民地。航跡來源要提供它，目的地、目標據點、攻擊方正確，防空網路與封鎖都認得它。航跡預測 30 tick 後與過了轉折點後的位置，實際飛過去比對（誤差 0.25／0.5 格內）；預測的抵達時間與實際抵達誤差在 max(20 tick, 5%) 內；抵達時發出 `TrackArrived`，之後不再是航跡。
- 改航：飛行中重新下令，航跡的目的地跟著換、`RouteRevision` 加一。
- 命中未擊落：擊落機率設 0，命中後機體血量下降（最多打三次，以防 VF 把傷害打在乘員身上）、繼續飛、仍是航跡。
- NPC 在空地被擊落：飛機銷毀、乘員死亡並留作世界 pawn（不直接銷毀，以免被故事引用的 pawn 讓存檔出錯），不產生墜機地圖。
- NPC 在玩家地圖上空被擊落：走 VF 的墜機流程，墜落物出現在殖民地地圖上，不另開墜機地圖；600 tick 後落地（測完清掉飛機與乘員）。
- 玩家飛機被擊落：產生一個有地圖的墜機地點，飛機墜落在那張地圖上（測完移除地圖）。
- 封鎖命中分派：`BlockadeHitUtility.ApplyHit` 經註冊的處理器打到 VF 飛機並擊落。
- 在沒有地圖的據點正上方擊落玩家飛機：VF 的墜機事件會生成據點地圖並在把它當墜機地點時出錯；FortifiedVF 把墜機挪到旁邊的空格。檢查沒有錯誤、據點沒生成地圖、墜機地點在相鄰格且飛機墜在那裡。
- 地圖層降落（M2）：玩家降落在沒有敵方雷達的地圖上不受影響；放上玩家的測試雷達後，敵方降落（`VehicleSkyfaller_Arriving`，照 VF `ArrivalAction_LandToCell` 的方式生成）被收起成防空目標，警報名稱、乘員、`AirTargetExtension`、`TrackDetected` 事件都對；窗口到了沒被攔截就放回原地、方向不變、不再被收起，載具落地；這架敵機降落前先放進一個突襲 lord（模擬別的 mod 派來的載具），落地後仍在同一個 lord。
- 地圖層攔截：一個用中過程命中（`RemoveTarget` → `Discard`）、一個用末端命中（`SpawnDebris`），都改成 VF 的 `VehicleSkyfaller_Crashing` 墜毀、載具受一次攔截傷害（這一步把穿甲設成高於機體裝甲，避免 VF 的裝甲擲骰）。
- 傘兵突襲（M3）：用 VF 的 `ParatrooperDrop` 對殖民地發動一次真的突襲（測試雷達還在）。VF 投下的每個傘兵都要被收起、收起期間仍在突襲 lord；一個中過程、一個末端攔截（死亡、末端屍體以殘骸空投落到地圖上）；其餘放行後落地、仍在 lord。harness 記錄 VF 每次投放的落點與結果；VF 自己投放失敗（找不到落點）太多、可用傘兵少於 3 個時記為 SKIP。
- 導彈對載具的傷害（M4）：在殖民地生成 3×3 測試坦克（`FFFVFTest_Tank`，前後裝甲排＋內部車體），依序用北方動能刀刃、南方溫壓、北方導彈爆炸、南側反碉堡結構傷害打它，檢查每次只傷到靠爆心那一側的元件。
- 載具防空平台（M5）：雷達車（需要操作員、部署 300 ticks）的部署／收起、徵召限制、感測器狀態，停著的 NPC 雷達車算部署；防空車（部署 60 ticks、必中、每發一個鋼鐵）打下一架被收起的敵方降落機並扣彈、冷卻、沒彈不能開火。部署中的雷達車留到存讀檔後檢查。導彈發射車：發射、飛行與彈體 def 在執行時從內容 mod 的發射軌複製（沒有 DMSE 時 SKIP）；貨艙裡只有導彈算彈藥，收起時不能發射，部署後發射一枚、用掉導彈、進入冷卻、導彈進入世界。電子戰車：收起時不干擾、反輻射看不到；部署後干擾並停用通訊、成為反輻射彈的最佳目標；收起立即停止。砲塔方向：雷達車、防空車、TEL 各有一個 VF 測試砲塔（`FFFVFTest_Turret`，經 `ITurretFacing`）；雷達天線部署後空轉、收起後停，防空車開火後砲塔朝向落點，TEL 收起時不轉、部署後依瞄準指令轉到正東（90 度）。
- 存讀檔：存檔時另有一架被地圖層防空收起的敵方降落；讀檔後仍被收起、乘員還在，放行時方向不變並落地。飛行中的敵機存檔再讀檔，仍在飛；讀檔過程遊戲會先跑幾個 tick（VF 那幾 tick 有時移動、有時不動），所以位置要落在存檔前預測的航線上、介於存檔點與「那幾個 tick 後」之間；航跡來源重新提供、目的地與速度不變、讀檔後的位置預測仍準。
- 交戰與封鎖（需要 `-WithDmse`）：完成雷達網研究，把最近的有庫存敵方據點強制設為第五階段（封鎖）。封鎖圈生效、從殖民地到該據點的航線被判定受限；再讓玩家飛機飛進去，據點要偵測並接戰（或封鎖攔截把它列為違規者），而且同一架飛機不會同時是封鎖違規者又是航跡來源的航跡；被擊落時要有自己的墜機地圖。

harness 直接呼叫遊戲的 tick（`TickManager.DoSingleTick`），所以飛行、抵達、墜落都是 VF 自己跑的，不是直接呼叫私有方法。命中用 `IAirTrack.Notify_Intercepted`，與防空網路攔截命中時走同一個入口；擊落機率在每一步前改寫測試飛機的 `VFAirInterceptExtension`，結果不靠亂數。

報告最後的「No errors from FortifiedVF」只看訊息裡出現本相容層名稱的錯誤；其他模組或原版的錯誤列在報告最後，但不算失敗。
