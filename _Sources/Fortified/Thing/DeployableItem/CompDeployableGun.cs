using Multiplayer.API;
using RimWorld;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 掛在一般槍械上：徵召中的 pawn 可以從背包或手上把它架設成 <see cref="turret"/>。
    /// 陣地必須掛 <see cref="CompProperties_EmplacedGun"/> 並指回這把槍。用法見 Docs/DeployableGun_Usage.md。
    /// </summary>
    public class CompProperties_DeployableGun : CompProperties
    {
        public ThingDef turret;

        public CompProperties_DeployableGun()
        {
            compClass = typeof(CompDeployableGun);
        }

        public override IEnumerable<string> ConfigErrors(ThingDef parentDef)
        {
            foreach (string err in base.ConfigErrors(parentDef))
            {
                yield return err;
            }
            if (turret?.GetCompProperties<CompProperties_EmplacedGun>()?.gun != parentDef)
            {
                yield return $"{nameof(CompProperties_DeployableGun)} needs a turret whose {nameof(CompProperties_EmplacedGun)} points back at this gun.";
            }
        }
    }

    /// <summary>
    /// 給「本身就是一般武器」的可部署槍械使用。<see cref="MinifiedThingDeployable"/> 只能由建築迷你化而來，
    /// 直接生成（NPC 配槍、商人、獎勵）會得到沒有 InnerThing 的空殼，也沒有品質；
    /// 這裡的槍維持普通武器，架設期間由陣地上的 <see cref="CompEmplacedGun"/> 保管原槍，拾起時原樣交還。
    /// </summary>
    public class CompDeployableGun : ThingComp, IGizmoGiver
    {
        public ThingDef TurretDef => ((CompProperties_DeployableGun)props).turret;

        public Gizmo GetGizmoForPawn(Pawn pawn)
        {
            if (!DeployUtility.CanOperateDeployable(pawn))
            {
                return null;
            }

            Command_Target command = new Command_Target
            {
                defaultLabel = "FFF.DeployableGun.SetUp".Translate(TurretDef.label),
                defaultDesc = "FFF.DeployableGun.SetUpDesc".Translate(),
                icon = TurretDef.uiIcon,
                targetingParams = DeployUtility.TargetParam(pawn),
                action = delegate (LocalTargetInfo target)
                {
                    SyncedSetUp(parent, target.Cell, pawn);
                }
            };
            if (!pawn.Drafted)
            {
                command.Disable("FFF.DisabledUndrafted".Translate());
            }
            else if (BiocodedToOther(pawn))
            {
                command.Disable("BiocodedCodedForSomeoneElse".Translate());
            }
            return command;
        }

        private bool BiocodedToOther(Pawn pawn)
        {
            return CompBiocodable.IsBiocoded(parent) && !CompBiocodable.IsBiocodedFor(parent, pawn);
        }

        /// <summary>多人模式同步入口。單機時等同直接呼叫 <see cref="SetUp"/>。</summary>
        [SyncMethod]
        public static void SyncedSetUp(ThingWithComps gun, IntVec3 cell, Pawn workerPawn)
        {
            gun?.GetComp<CompDeployableGun>()?.SetUp(cell, workerPawn);
        }

        /// <summary>在相鄰格架設並讓 pawn 操作。失敗時槍留在原處。</summary>
        public bool SetUp(IntVec3 cell, Pawn workerPawn)
        {
            if (parent.Destroyed || workerPawn == null || BiocodedToOther(workerPawn))
            {
                return false;
            }

            Building turret = (Building)ThingMaker.MakeThing(TurretDef);
            turret.HitPoints = CompEmplacedGun.RescaleHitPoints(parent, turret);
            if (!DeployUtility.TryPlace(turret, cell, workerPawn))
            {
                return false;
            }

            parent.holdingOwner?.Remove(parent);
            turret.GetComp<CompEmplacedGun>().Hold(parent, workerPawn);
            return true;
        }
    }

    /// <summary>掛在陣地建築上：這座陣地是由哪把槍架設而成。</summary>
    public class CompProperties_EmplacedGun : CompProperties_UseEffect
    {
        public ThingDef gun;

        public CompProperties_EmplacedGun()
        {
            compClass = typeof(CompEmplacedGun);
        }

        public override IEnumerable<string> ConfigErrors(ThingDef parentDef)
        {
            foreach (string err in base.ConfigErrors(parentDef))
            {
                yield return err;
            }
            if (gun == null)
            {
                yield return $"{nameof(CompProperties_EmplacedGun)} has no gun.";
            }
            if (parentDef.Minifiable)
            {
                yield return $"{nameof(CompProperties_EmplacedGun)} needs <minifiedDef IsNull=\"True\" />: uninstalling would pack the gun into a box.";
            }
        }
    }

    /// <summary>
    /// 架設期間保管原槍，拾起時把同一把槍（品質、生物編碼等不變，耐久依比例換算）交還。
    /// 繼承 <see cref="CompMinifyToInventory"/> 以沿用派系門檻與機械體的拾起支援。
    /// </summary>
    public class CompEmplacedGun : CompMinifyToInventory
    {
        // 陣地不是由槍架設而來（開發者模式直接生成）時為 null，拾起時補一把新的。
        private ThingWithComps gun;

        internal static int RescaleHitPoints(Thing from, Thing to)
        {
            return Mathf.Clamp(Mathf.RoundToInt((float)from.HitPoints / from.MaxHitPoints * to.MaxHitPoints), 1, to.MaxHitPoints);
        }

        public void Hold(ThingWithComps held, Pawn workerPawn)
        {
            gun = held;
            using (DeployContext.Push(workerPawn))
            {
                CompatHook(gun, (Building)parent, true);
            }
        }

        private ThingWithComps Release()
        {
            ThingWithComps released = gun ?? (ThingWithComps)ThingMaker.MakeThing(((CompProperties_EmplacedGun)props).gun);
            gun = null;
            released.HitPoints = RescaleHitPoints(parent, released);
            return released;
        }

        public override void DoEffect(Pawn usedBy)
        {
            if (!parent.Spawned || !CanBeUsedBy(usedBy).Accepted)
            {
                return;
            }

            ThingWithComps released = Release();
            using (DeployContext.Push(usedBy))
            {
                CompatHook(released, (Building)parent, false);
            }
            parent.Destroy();
            // 拿得動就上手，否則進背包，再不行就落地。
            MinifyInto(usedBy, released, replacePrimary: false);
        }

        /// <summary>當成建築拆除時也還槍；陣地 Def 應設 resourcesFractionWhenDeconstructed 為 0，避免再多還材料。</summary>
        public override void PostDestroy(DestroyMode mode, Map previousMap)
        {
            base.PostDestroy(mode, previousMap);
            if (mode == DestroyMode.Deconstruct && previousMap != null)
            {
                GenPlace.TryPlaceThing(Release(), parent.Position, previousMap, ThingPlaceMode.Near);
            }
        }

        public override void PostExposeData()
        {
            base.PostExposeData();
            Scribe_Deep.Look(ref gun, "gun");
        }

        /// <summary>
        /// 供兼容層（例如 FortifiedCE）在槍與陣地之間搬移設定。
        /// <paramref name="setUp"/> 為 true 表示槍 → 陣地（陣地已生成），false 表示陣地 → 槍（陣地尚未移除）。
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void CompatHook(ThingWithComps gun, Building turret, bool setUp) { }
    }
}
