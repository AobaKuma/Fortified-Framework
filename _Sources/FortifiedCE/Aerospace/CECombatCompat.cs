using System.Collections.Generic;
using System.Reflection;
using CombatExtended;
using CombatExtended.CombatExtended.Jobs.Utils;
using CombatExtended.Compatibility;
using CombatExtended.WorldObjects;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.Sound;
using Fortified;

namespace FortifiedCE
{
    /// <summary>啟動時把 CE 相容層掛到 DMSE 的 <see cref="CombatCompat.Active"/>。</summary>
    [StaticConstructorOnStartup]
    public static class CECompatBootstrap
    {
        static CECompatBootstrap()
        {
            CombatCompat.Active = new CECombatCompat();
            AirDefenseExtensions.AddProvider(new ShellTrackProvider());
            Log.Message("[Fortified] Combat Extended compatibility active.");
        }
    }

    /// <summary>
    /// DMSE 的 Combat Extended 相容層。CE 的砲塔是 <see cref="Building_TurretGunCE"/>（不是原版 Building_TurretGun），
    /// 彈藥在 gun 的 <see cref="CompAmmoUser"/> 彈匣裡，砲彈是 <see cref="ProjectileCE"/>；DMSE 本體透過
    /// <see cref="ICombatCompat"/> 存取這些，不直接參考 CE。
    /// </summary>
    public class CECombatCompat : ICombatCompat
    {
        // ── 共用 ──

        /// <summary>建築用的 CE 彈藥 comp：CE 砲塔取 gun 的 CompAmmoUser，其他 Building_Turret 交給 CE 的 TurretRegistry。</summary>
        public static CompAmmoUser AmmoOf(Thing building)
        {
            if (building is Building_TurretGunCE ce) { return ce.CompAmmo; }
            return building?.TryGetComp<CompAmmoUser>();
        }

        private static CompAmmoUser MagazineOf(Thing building)
        {
            CompAmmoUser ammo = AmmoOf(building);
            return ammo != null && ammo.HasMagazine ? ammo : null;
        }

        // ── 砲塔頭 ──

        public bool TryFaceTurret(Thing building, LocalTargetInfo target)
        {
            if (!(building is Building_TurretGunCE ce) || ce.top == null) { return false; }
            ce.top.ForceFaceTarget(target);
            return true;
        }

        public bool TrySetTurretRotation(Thing building, float angleDeg)
        {
            if (!(building is Building_TurretGunCE ce) || ce.top == null) { return false; }
            ce.top.CurRotation = angleDeg;
            return true;
        }

        // ── 彈匣 ──

        public bool HasMagazine(Thing building) => MagazineOf(building) != null;

        public ThingDef LoadedProjectile(Thing building)
        {
            CompAmmoUser ammo = MagazineOf(building);
            if (ammo == null) { return null; }
            // CE 關掉彈藥系統時沒有彈種，彈匣照樣計數，打 verb 預設的投射物
            if (!ammo.UseAmmo) { return ammo.CurMagCount > 0 ? ammo.parent.def.Verbs.FirstOrFallback()?.defaultProjectile : null; }
            return ammo.CurMagCount > 0 ? ammo.CurAmmoProjectile : null;
        }

        public int LoadedRounds(Thing building) => MagazineOf(building)?.CurMagCount ?? 0;

        public bool TryConsumeRounds(Thing building, int rounds)
        {
            CompAmmoUser ammo = MagazineOf(building);
            if (ammo == null || rounds <= 0) { return ammo != null; }
            if (ammo.CurMagCount < rounds) { return false; }
            // 直接改彈匣計數（等同 CompAmmoUser.Notify_ShotFired 的彈匣分支，但不需要 wielder/turret 交叉連結）
            ammo.CurMagCount = ammo.CurMagCount - rounds;
            if (ammo.CurMagCount == 0 && building is Building_TurretGunCE ce && ce.Spawned)
            {
                // 打空了：照 CE 砲塔的規則叫人／自動裝彈機補彈
                ce.TryOrderReload();
            }
            else if (ammo.CurMagCount == 0 && ammo.IsEquippedGun)
            {
                // 手持武器（CompEquippedAirDefense）打空了：持有者照 CE 的規則換彈
                ammo.TryStartReload();
            }
            return true;
        }

        public bool TryAutoload(Thing turret, Building_Storage storage)
        {
            CompAmmoUser ammo = MagazineOf(turret);
            if (ammo == null) { return false; }   // 不是 CE 彈匣砲：交回 DMSE 走原版裝填
            if (!ammo.UseAmmo || storage == null || !storage.Spawned) { return true; }

            // 只在空匣、或選定彈種已換掉且匣內是別種彈時補；跟 CE 自動裝彈機一樣不打斷射擊中的砲
            bool wrongType = ammo.CurrentAmmo != ammo.SelectedAmmo;
            if (!ammo.EmptyMagazine && !wrongType) { return true; }
            if (turret is Building_Turret t && t.AttackVerb?.state == VerbState.Bursting) { return true; }

            Thing stack = FindAmmo(storage, ammo);
            if (stack == null) { return true; }

            if (!ammo.EmptyMagazine)
            {
                // 換彈種：先把匣內的退到架旁（CE 的 TryUnload 會把彈放在砲旁）
                if (!ammo.TryUnload(out _, forceUnload: true)) { return true; }
            }
            ammo.SelectedAmmo = (AmmoDef)stack.def;
            ammo.LoadAmmo(stack);
            SoundDefOf.Artillery_ShellLoaded.PlayOneShot(new TargetInfo(turret.Position, turret.Map));
            return true;
        }

        /// <summary>架上可用的彈：優先砲塔選定的彈種，沒有時用同一彈藥組裡的其他彈種。</summary>
        private static Thing FindAmmo(Building_Storage storage, CompAmmoUser ammo)
        {
            AmmoSetDef set = ammo.CurAmmoSet;
            if (set?.ammoTypes == null) { return null; }
            Thing fallback = null;
            Map map = storage.Map;
            List<IntVec3> cells = storage.AllSlotCellsList();
            for (int c = 0; c < cells.Count; c++)
            {
                List<Thing> things = map.thingGrid.ThingsListAtFast(cells[c]);
                for (int i = 0; i < things.Count; i++)
                {
                    Thing t = things[i];
                    if (!(t.def is AmmoDef def) || t.stackCount <= 0) { continue; }
                    if (storage.Faction != null && t.IsForbidden(storage.Faction)) { continue; }
                    if (!InSet(set, def)) { continue; }
                    if (def == ammo.SelectedAmmo) { return t; }
                    fallback ??= t;
                }
            }
            return fallback;
        }

        private static bool InSet(AmmoSetDef set, AmmoDef def)
        {
            for (int i = 0; i < set.ammoTypes.Count; i++)
            {
                if (set.ammoTypes[i].ammo == def) { return true; }
            }
            return false;
        }

        // ── 投射物 ──

        /// <summary>同 CE 的 TravelingShell：從地圖外的高處以固定速度飛入（CE 世界砲擊的落彈參數）。</summary>
        private const float ArrivedShotHeight = 200f;
        private const float ArrivedShotSpeed = 55f;

        public bool TryLaunchIncomingShell(ThingDef projectileDef, Map map, IntVec3 entry, IntVec3 target,
            Thing launcher, Faction attacker)
        {
            if (projectileDef == null || !typeof(ProjectileCE).IsAssignableFrom(projectileDef.thingClass)) { return false; }
            if (!(projectileDef.projectile is ProjectilePropertiesCE pprops)) { return false; }
            LaunchIncoming(projectileDef, map, entry, target, ArrivedShotHeight, pprops.isInstant ? pprops.speed : ArrivedShotSpeed, launcher, attacker);
            return true;
        }

        private static readonly FieldInfo LauncherFactionField = AccessTools.Field(typeof(ProjectileCE), "savedLauncherFaction");

        /// <summary>從地圖外的高處射向目標格（同 CE 的 TravelingShell.LaunchProjectile），發射者可以在別的地圖上，也可以是 null。</summary>
        internal static void LaunchIncoming(ThingDef projectileDef, Map map, IntVec3 entry, IntVec3 target,
            float height, float speed, Thing launcher, Faction attacker)
        {
            var pprops = (ProjectilePropertiesCE)projectileDef.projectile;
            Vector3 source = new Vector3(entry.x, height, entry.z);
            Vector3 targetPos = target.ToVector3Shifted();

            ProjectileCE projectile = (ProjectileCE)ThingMaker.MakeThing(projectileDef);
            float shotRotation = pprops.TrajectoryWorker.ShotRotation(pprops, source, targetPos);
            float shotAngle = pprops.TrajectoryWorker.ShotAngle(pprops, source, targetPos, speed);

            projectile.canTargetSelf = false;
            projectile.Position = entry;
            projectile.SpawnSetup(map, false);
            // ProjectileCE.Launch 會用 launcher.Map 查「本圖進入格」的屋頂（Position.Roofed(launcher.Map)）。砲塔在別的地圖上，
            // 直接傳它會查錯地圖，發射地圖較小時還會越界；launcher 為 null 則是 NRE。
            // 所以先拿砲彈自己過這道檢查（已生成、在本圖），發射後再換成真正的發射者。
            projectile.Launch(projectile, new Vector2(source.x, source.z), shotAngle, shotRotation, height, speed);
            projectile.launcher = ResolveLauncher(launcher, attacker);
            // 沒有發射者時，CE 改看砲彈記住的派系（LauncherFaction）判斷敵我。
            if (projectile.launcher == null) { LauncherFactionField?.SetValue(projectile, attacker); }
        }

        /// <summary>
        /// 落彈的發射者：CE 近防砲與護盾用 launcher.HostileTo 判斷敵我，所以盡量不留 null。
        /// 砲塔還在就用砲塔；不在了，NPC 人形陣營改用該陣營的世界 pawn（同 CE 的 HostilitySheller）。
        /// 玩家與非人形陣營沒有合適的代替者，回 null：敵我改由砲彈記住的派系判斷。
        /// </summary>
        private static Thing ResolveLauncher(Thing launcher, Faction attacker)
        {
            if (launcher != null && !launcher.Destroyed) { return launcher; }
            if (attacker == null || attacker.IsPlayer || !attacker.def.humanlikeFaction
                || attacker.def.pawnGroupMakers.NullOrEmpty()) { return null; }
            return attacker.GetRandomWorldPawn();
        }

        public void CollectShellImpacts(Map map, List<ShellImpact> into) => CEShellImpacts.Collect(map, into);

        // ── 世界砲擊沒有地圖的據點 ──

        public WorldObject UnloadedStrikeTarget(PlanetTile tile, ThingDef shell)
        {
            // WorldObjectDamageWorker 直接讀 shellingProps，沒有的砲彈會拋例外
            if (!tile.Valid || !((shell?.GetProjectile()?.projectile as ProjectilePropertiesCE)?.shellingProps != null)) { return null; }
            foreach (WorldObject wo in Find.WorldObjects.ObjectsAt(tile))
            {
                if (wo.Destroyed || wo.Faction == Faction.OfPlayer) { continue; }
                if (wo is MapParent mp && mp.HasMap) { return null; }
                // 兩個元件缺一不可，同 CE 的 TravelingShell.TryShell
                if (wo.GetComponent<HealthComp>() != null && wo.GetComponent<HostilityComp>() != null) { return wo; }
            }
            return null;
        }

        /// <summary>
        /// 照 CE 的 TravelingShell.TryShell：先好感與報復，再逐發扣據點血量。
        /// 報復的來源只給世界格（同 CE）：帶上砲的座標，CE 的反砲擊會每發都落在同一格。
        /// 扣血的來源帶地圖，CE 的任務結算要用。
        /// </summary>
        public bool TryStrikeUnloaded(PlanetTile tile, ThingDef shell, int count, Faction attacker, GlobalTargetInfo source)
        {
            if (attacker == null) { return false; }
            WorldObject target = UnloadedStrikeTarget(tile, shell);
            if (target == null) { return false; }

            if (target.Faction != null)
            {
                target.GetComponent<HostilityComp>().TryHostilityResponse(attacker, new GlobalTargetInfo(source.Tile));
            }
            HealthComp health = target.GetComponent<HealthComp>();
            for (int i = 0; i < count && !target.Destroyed; i++)
            {
                health.ApplyDamage(shell, attacker, source);
            }
            return true;
        }

        // ── 目標標記 ──

        private static ThingDef MarkerDef => ThingDef.Named(ArtilleryMarker.MarkerDef);

        public bool TryGetArtilleryMark(Map map, Faction faction, out IntVec3 cell)
        {
            cell = IntVec3.Invalid;
            if (map == null || faction == null) { return false; }
            ArtilleryMarker newest = null;
            List<Thing> markers = map.listerThings.ThingsOfDef(MarkerDef);
            for (int i = 0; i < markers.Count; i++)
            {
                // CE 的標記只記施放者，不記陣營；編號越大越新。
                if (markers[i] is ArtilleryMarker m && !m.Destroyed && m.caster?.Faction == faction
                    && (newest == null || m.thingIDNumber > newest.thingIDNumber)) { newest = m; }
            }
            if (newest == null) { return false; }
            cell = newest.Position;
            return cell.InBounds(map);
        }

        /// <summary>
        /// CE 跨地圖射擊只檢查目標格上有沒有 ArtilleryMarker，所以放在同一格。準度取自標定的人與他手上的標定器，同 CE 的望遠鏡；
        /// 雷射標定不受光線與天氣影響。標記照 CE 的時間（1800 ticks）自己消失。
        /// </summary>
        public void Notify_LaserMarkPlaced(LaserDesignatorMark mark, Thing placer)
        {
            if (mark == null || !mark.Spawned) { return; }
            // 同一格重複標定：換成新的，時間重新起算（同 ArtilleryMarker.AttachTo）。
            List<Thing> here = mark.Position.GetThingList(mark.Map);
            for (int i = here.Count - 1; i >= 0; i--)
            {
                if (here[i] is ArtilleryMarker old && (old.caster == null || old.caster.Faction == mark.owner)) { old.Destroy(); }
            }

            var marker = (ArtilleryMarker)ThingMaker.MakeThing(MarkerDef);
            if (placer is Pawn pawn)
            {
                marker.caster = pawn;
                marker.aimingAccuracy = pawn.GetStatValue(CE_StatDefOf.AimingAccuracy);
                marker.sightsEfficiency = Mathf.Max(1f, pawn.equipment?.Primary?.GetStatValue(CE_StatDefOf.SightsEfficiency) ?? 1f);
            }
            GenSpawn.Spawn(marker, mark.Position, mark.Map);
        }

        // ── NPC 陣地補給 ──

        public bool TryGetMagazineRefill(Building turret, float refillBelowPercent, float refillToPercent,
            out ThingDef ammoDef, out int count)
        {
            ammoDef = null;
            count = 0;
            CompAmmoUser ammo = MagazineOf(turret);
            if (ammo == null || !ammo.UseAmmo || ammo.MagSize <= 0) { return false; }
            float percent = (float)ammo.CurMagCount / ammo.MagSize;
            if (percent >= refillBelowPercent) { return false; }

            ammoDef = ammo.SelectedAmmo ?? ammo.CurrentAmmo;
            if (ammoDef == null && ammo.CurAmmoSet?.ammoTypes?.Count > 0) { ammoDef = ammo.CurAmmoSet.ammoTypes[0].ammo; }
            if (ammoDef == null) { return false; }

            // refillToPercent 可以大於 1：補滿彈匣之外再多給幾匣備彈（MissileBaseTurretAmmoSupply.magazineStock）。
            int target = Mathf.CeilToInt(ammo.MagSize * Mathf.Max(0f, refillToPercent));
            count = Mathf.Max(1, target - ammo.CurMagCount);
            return true;
        }

        public bool MagazineFull(Building turret)
        {
            CompAmmoUser ammo = MagazineOf(turret);
            return ammo == null || ammo.FullMagazine;
        }

        public Job MakeMagazineLoadJob(Pawn pawn, Building turret, Thing ammo)
        {
            CompAmmoUser comp = MagazineOf(turret);
            if (comp == null || !(ammo is AmmoThing) || comp.MissingToFullMagazine <= 0) { return null; }
            if (!(ammo.def is AmmoDef def) || !InSet(comp.CurAmmoSet, def)) { return null; }
            // CE 的 ReloadTurret 裝的是砲塔選定的彈種
            comp.SelectedAmmo = def;
            Job job = JobMaker.MakeJob(CE_JobDefOf.ReloadTurret, turret, ammo);
            job.count = Mathf.Min(ammo.stackCount, comp.MissingToFullMagazine);
            job.playerForced = true;
            return job;
        }

        public bool IsMagazineLoadJob(JobDef def) => def == CE_JobDefOf.ReloadTurret;

        // ── 導彈爆炸與直接傷害 ──

        public bool TryDoMissileExplosion(MissileExplosionArgs args) => MissileExplosionCE.TryDo(args);

        public float MissileDirectArmorPenetration(float vanillaPen, DamageDef damageDef, IReadOnlyList<Def> sources)
            => MissileExplosionCE.DirectPen(vanillaPen, damageDef, sources);

        public bool TurretUsable(Pawn pawn, Building turret)
        {
            CompAmmoUser ammo = AmmoOf(turret);
            if (ammo == null || !ammo.UseAmmo || !ammo.HasMagazine || ammo.CurMagCount > 0) { return true; }
            // 空匣：附近有彈可以裝才去操作（CE 的炮手會自己裝填）
            return turret is Building_Turret t && JobGiverUtils_Reload.MakeReloadJob(pawn, t) != null;
        }
    }
}
