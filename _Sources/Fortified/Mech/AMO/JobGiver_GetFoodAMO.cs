using RimWorld;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.Noise;

namespace Fortified
{
    public class JobGiver_GetFoodAMO : ThinkNode_JobGiver
    {
        private float minEnergyLevelPercentage = 0f;

        private float maxEnergyLevelPercentage = 1f;

        public bool forceScanWholeMap;

        public override ThinkNode DeepCopy(bool resolve = true)
        {
            JobGiver_GetFoodAMO obj = (JobGiver_GetFoodAMO)base.DeepCopy(resolve);
            obj.minEnergyLevelPercentage = minEnergyLevelPercentage;
            obj.maxEnergyLevelPercentage = maxEnergyLevelPercentage;
            obj.forceScanWholeMap = forceScanWholeMap;
            return obj;
        }

        public override float GetPriority(Pawn pawn)
        {
            Need_MechEnergy food = pawn.needs.energy;
            Log.Message("Getting AMO eating priority: " + pawn.ThingID);
            if (food == null)
            {
                return 0f;
            }
            if (food.CurLevelPercentage < minEnergyLevelPercentage)
            {
                return 0f;
            }
            if (food.CurLevelPercentage > maxEnergyLevelPercentage)
            {
                return 0f;
            }
            if (food.CurLevelPercentage < 0.3f)
            {
                return 9.5f;
            }
            return 0f;
        }

        protected override Job TryGiveJob(Pawn pawn)
        {
            Need_MechEnergy food = pawn.needs.energy;
            if (food == null)
            {
                return null;
            }
            float curLevelPercentage = food.CurLevelPercentage;
            if (curLevelPercentage < minEnergyLevelPercentage)
            {
                return null;
            }
            if (curLevelPercentage > maxEnergyLevelPercentage)
            {
                return null;
            }
            if (!(pawn is ArtificialOrganism amo) || amo.ArtificialOrganismComp?.Props.eatsFood == false)
            {
                return null;
            }
            Log.Message("Getting AMO eating job: " + pawn.ThingID);
            FoodPreferability foodPreferability = FoodPreferability.MealAwful;
            bool desperate = false;
            bool allowCorpse = false;
            if(curLevelPercentage <= 0.05f)
            {
                foodPreferability = FoodPreferability.DesperateOnly;
                desperate = true;
                allowCorpse = true;
            }
            else if (curLevelPercentage <= 0.15f)
            {
                foodPreferability = FoodPreferability.RawBad;
            }
            FoodPreferability minPrefOverride = foodPreferability;
            if (!TryFindBestFoodSourceFor(pawn, pawn, desperate, out var foodSource, out var foodDef, canRefillDispenser: true, canUseInventory: true, canUsePackAnimalInventory: true, allowForbidden: false, allowCorpse, allowSociallyImproper: false, pawn.IsWildMan(), forceScanWholeMap, ignoreReservations: false, calculateWantedStackCount: false, allowVenerated: false, minPrefOverride))
            {
                Log.Message("1");
                return null;
            }
            if (foodSource is Pawn pawn2)
            {
                Job job = JobMaker.MakeJob(FFF_DefOf.FFF_PredatorHunt_AMO, pawn2);
                job.killIncappedTarget = true;
                Log.Message("2");
                return job;
            }
            if (foodSource is Plant && foodSource.def.plant.harvestedThingDef == foodDef)
            {
                Log.Message("3");
                return JobMaker.MakeJob(JobDefOf.Harvest, foodSource);
            }
            if (foodSource is Building_NutrientPasteDispenser building_NutrientPasteDispenser && !building_NutrientPasteDispenser.HasEnoughFeedstockInHoppers())
            {
                Building building = building_NutrientPasteDispenser.AdjacentReachableHopper(pawn);
                if (building != null)
                {
                    ISlotGroupParent hopperSgp = building as ISlotGroupParent;
                    Job job2 = WorkGiver_CookFillHopper.HopperFillFoodJob(pawn, hopperSgp, forced: false);
                    if (job2 != null)
                    {
                        Log.Message("4");
                        return job2;
                    }
                }
                foodSource = BestFoodSourceOnMap(pawn, pawn, desperate, out foodDef, FoodPreferability.MealLavish, allowPlant: false, !pawn.IsTeetotaler(), allowCorpse: false, allowDispenserFull: false, allowDispenserEmpty: false, allowForbidden: false, allowSociallyImproper: false, allowHarvest: false, forceScanWholeMap);
                if (foodSource == null)
                {
                    Log.Message("5");
                    return null;
                }
            }
            if (!Toils_Ingest.TryFindChairOrSpot(pawn, foodSource, out var _))
            {
                Log.Message("6");
                return null;
            }
            float nutrition = FoodUtility.GetNutrition(pawn, foodSource, foodDef);
            Pawn pawn3 = (foodSource.ParentHolder as Pawn_InventoryTracker)?.pawn;
            if (pawn3 != null && pawn3 != pawn)
            {
                Job job3 = JobMaker.MakeJob(JobDefOf.TakeFromOtherInventory, foodSource, pawn3);
                job3.count = WillIngestStackCountOf(pawn, foodDef, nutrition);
                Log.Message("7");
                return job3;
            }
            Job job4 = JobMaker.MakeJob(FFF_DefOf.FFF_Ingest_AMO, foodSource);
            job4.count = WillIngestStackCountOf(pawn, foodDef, nutrition);
            Log.Message("8");
            return job4;
        }

        private static HashSet<Thing> filtered = new HashSet<Thing>();

        public static bool TryFindBestFoodSourceFor(Pawn getter, Pawn eater, bool desperate, out Thing foodSource, out ThingDef foodDef, bool canRefillDispenser = true, bool canUseInventory = true, bool canUsePackAnimalInventory = false, bool allowForbidden = false, bool allowCorpse = true, bool allowSociallyImproper = false, bool allowHarvest = false, bool forceScanWholeMap = false, bool ignoreReservations = false, bool calculateWantedStackCount = false, bool allowVenerated = false, FoodPreferability minPrefOverride = FoodPreferability.Undefined)
        {
            using (new ProfilerBlock("TryFindBestFoodSourceFor"))
            {
                if (allowVenerated && TryFindBestFoodSourceFor(getter, eater, desperate, out foodSource, out foodDef, canRefillDispenser, canUseInventory, canUsePackAnimalInventory, allowForbidden, allowCorpse, allowSociallyImproper, allowHarvest, forceScanWholeMap, ignoreReservations, calculateWantedStackCount, allowVenerated: false, minPrefOverride))
                {
                    return true;
                }
                bool canManipulateTools = getter.RaceProps.ToolUser && getter.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation);
                bool allowDrug = !eater.IsTeetotaler();
                Thing thing = null;
                Pawn packAnimal = null;
                if (canUseInventory)
                {
                    if (canManipulateTools)
                    {
                        thing = BestFoodInInventory(getter, eater, (minPrefOverride == FoodPreferability.Undefined) ? FoodPreferability.MealAwful : minPrefOverride, FoodPreferability.MealLavish, 0f, allowDrug: false, allowVenerated);
                    }
                    if (thing != null)
                    {
                        if (getter.Faction != Faction.OfPlayer)
                        {
                            foodSource = thing;
                            foodDef = GetFinalIngestibleDef(foodSource);
                            return true;
                        }
                        CompRottable compRottable = thing.TryGetComp<CompRottable>();
                        if (compRottable != null && compRottable.Stage == RotStage.Fresh && compRottable.TicksUntilRotAtCurrentTemp < 30000)
                        {
                            foodSource = thing;
                            foodDef = GetFinalIngestibleDef(foodSource);
                            return true;
                        }
                    }
                }
                Pawn getter2 = getter;
                Pawn eater2 = eater;
                bool allowPlant = getter == eater;
                bool allowForbidden2 = allowForbidden;
                bool allowVenerated2 = allowVenerated;
                ThingDef foodDef2;
                Thing thing2 = BestFoodSourceOnMap(getter2, eater2, desperate, out foodDef2, FoodPreferability.MealLavish, allowPlant, allowDrug, allowCorpse, allowDispenserFull: true, canRefillDispenser, allowForbidden2, allowSociallyImproper, allowHarvest, forceScanWholeMap, ignoreReservations, calculateWantedStackCount, minPrefOverride, null, allowVenerated2);
                if (thing2 == null && thing == null)
                {
                    thing = FirstFoodInClosestPackAnimalInventory((minPrefOverride == FoodPreferability.Undefined) ? FoodPreferability.MealAwful : minPrefOverride);
                }
                if (thing != null || thing2 != null)
                {
                    if (thing == null && thing2 != null)
                    {
                        foodSource = thing2;
                        foodDef = foodDef2;
                        return true;
                    }
                    ThingDef finalIngestibleDef = GetFinalIngestibleDef(thing);
                    if (thing2 == null)
                    {
                        foodSource = thing;
                        foodDef = finalIngestibleDef;
                        return true;
                    }
                    float num = FoodOptimality(eater, thing2, foodDef2, (getter.Position - thing2.Position).LengthManhattan);
                    float num2 = FoodOptimality(eater, thing, finalIngestibleDef, (packAnimal != null) ? (getter.Position - packAnimal.Position).LengthManhattan : 0);
                    num2 -= 32f;
                    if (num > num2)
                    {
                        foodSource = thing2;
                        foodDef = foodDef2;
                        return true;
                    }
                    foodSource = thing;
                    foodDef = GetFinalIngestibleDef(foodSource);
                    return true;
                }
                if (canUseInventory && canManipulateTools)
                {
                    thing = BestFoodInInventory(getter, eater, FoodPreferability.DesperateOnly, FoodPreferability.MealLavish, 0f, allowDrug);
                    if (thing == null)
                    {
                        thing = FirstFoodInClosestPackAnimalInventory(FoodPreferability.DesperateOnly);
                    }
                    if (thing != null)
                    {
                        foodSource = thing;
                        foodDef = GetFinalIngestibleDef(foodSource);
                        return true;
                    }
                }
                if (thing2 == null && getter == eater)
                {
                    Pawn pawn = BestPawnToHuntForPredator(getter, forceScanWholeMap);
                    if (pawn != null)
                    {
                        foodSource = pawn;
                        foodDef = GetFinalIngestibleDef(foodSource);
                        return true;
                    }
                }
                foodSource = null;
                foodDef = null;
                return false;
                Thing FirstFoodInClosestPackAnimalInventory(FoodPreferability foodPref)
                {
                    Thing result = null;
                    if (canUseInventory && canUsePackAnimalInventory && canManipulateTools && getter.Map != null)
                    {
                        foreach (Pawn spawnedColonyAnimal in getter.Map.mapPawns.SpawnedColonyAnimals)
                        {
                            Thing thing3 = BestFoodInInventory(spawnedColonyAnimal, eater, foodPref, FoodPreferability.MealLavish, 0f, allowDrug: false, allowVenerated);
                            if (thing3 != null && (packAnimal == null || (getter.Position - packAnimal.Position).LengthManhattan > (getter.Position - spawnedColonyAnimal.Position).LengthManhattan) && !spawnedColonyAnimal.IsForbidden(getter) && getter.CanReach(spawnedColonyAnimal, PathEndMode.OnCell, Danger.Some))
                            {
                                packAnimal = spawnedColonyAnimal;
                                result = thing3;
                            }
                        }
                    }
                    return result;
                }
            }
        }

        public static ThingDef GetFinalIngestibleDef(Thing foodSource, bool harvest = false)
        {
            if (foodSource is Building_NutrientPasteDispenser building_NutrientPasteDispenser)
            {
                return building_NutrientPasteDispenser.DispensableDef;
            }
            if (foodSource is Pawn pawn)
            {
                return pawn.RaceProps.corpseDef;
            }
            if (harvest && foodSource is Plant { HarvestableNow: not false } plant && plant.def.plant.harvestedThingDef.IsIngestible)
            {
                return plant.def.plant.harvestedThingDef;
            }
            return foodSource.def;
        }

        public static Thing BestFoodInInventory(Pawn holder, Pawn eater = null, FoodPreferability minFoodPref = FoodPreferability.NeverForNutrition, FoodPreferability maxFoodPref = FoodPreferability.MealLavish, float minStackNutrition = 0f, bool allowDrug = false, bool allowVenerated = false)
        {
            if (holder.inventory == null)
            {
                return null;
            }
            if (eater == null)
            {
                eater = holder;
            }
            ThingOwner<Thing> innerContainer = holder.inventory.innerContainer;
            for (int i = 0; i < innerContainer.Count; i++)
            {
                Thing thing = innerContainer[i];
                if (thing.def.IsNutritionGivingIngestible && thing.IngestibleNow && WillEat(eater, thing.def, holder) && (int)thing.def.ingestible.preferability >= (int)minFoodPref && (int)thing.def.ingestible.preferability <= (int)maxFoodPref && !thing.def.IsDrug && thing.GetStatValue(StatDefOf.Nutrition) * (float)thing.stackCount >= minStackNutrition)
                {
                    return thing;
                }
            }
            return null;
        }

        public static Thing BestFoodSourceOnMap(Pawn getter, Pawn eater, bool desperate, out ThingDef foodDef, FoodPreferability maxPref = FoodPreferability.MealLavish, bool allowPlant = true, bool allowDrug = true, bool allowCorpse = true, bool allowDispenserFull = true, bool allowDispenserEmpty = true, bool allowForbidden = false, bool allowSociallyImproper = false, bool allowHarvest = false, bool forceScanWholeMap = false, bool ignoreReservations = false, bool calculateWantedStackCount = false, FoodPreferability minPrefOverride = FoodPreferability.Undefined, float? minNutrition = null, bool allowVenerated = false)
        {
            foodDef = null;
            bool getterCanManipulate = getter.RaceProps.ToolUser && getter.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation);
            if (!getterCanManipulate && getter != eater)
            {
                Log.Error(getter?.ToString() + " tried to find food to bring to " + eater?.ToString() + " but " + getter?.ToString() + " is incapable of Manipulation.");
                return null;
            }
            FoodPreferability minPref;
            if (minPrefOverride == FoodPreferability.Undefined)
            {
                if (desperate)
                {
                    minPref = FoodPreferability.DesperateOnly;
                }
                else
                {
                    minPref = FoodPreferability.RawBad;
                }
            }
            else
            {
                minPref = minPrefOverride;
            }
            Predicate<Thing> foodValidator = delegate (Thing t)
            {
                IntVec3 intVec;
                if(t is Plant)
                {
                    return false;
                }
                if (t is Building_NutrientPasteDispenser building_NutrientPasteDispenser)
                {
                    if (!allowDispenserFull || !getterCanManipulate || (int)ThingDefOf.MealNutrientPaste.ingestible.preferability < (int)minPref || (int)ThingDefOf.MealNutrientPaste.ingestible.preferability > (int)maxPref || !WillEat(eater, ThingDefOf.MealNutrientPaste, getter) || (t.Faction != getter.Faction && t.Faction != getter.HostFaction) || (!allowForbidden && t.IsForbidden(getter)) || !building_NutrientPasteDispenser.powerComp.PowerOn || (!allowDispenserEmpty && !building_NutrientPasteDispenser.HasEnoughFeedstockInHoppers()) || !t.InteractionCell.Standable(t.Map) || !getter.Map.reachability.CanReachNonLocal(getter.Position, new TargetInfo(t.InteractionCell, t.Map), PathEndMode.OnCell, TraverseParms.For(getter, Danger.Some)))
                    {
                        return false;
                    }
                    intVec = building_NutrientPasteDispenser.InteractionCell;
                }
                else
                {
                    if ((int)t.def.ingestible.preferability < (int)minPref || (int)t.def.ingestible.preferability > (int)maxPref || !WillEat(eater, t.def, getter) || !t.def.IsNutritionGivingIngestible || !t.IngestibleNow || (!allowCorpse && t is Corpse) || (!allowDrug && t.def.IsDrug) || (!allowForbidden && t.IsForbidden(getter)) || (!desperate && t.IsNotFresh()) || t.IsDessicated() || (!getter.AnimalAwareOf(t) && !forceScanWholeMap))
                    {
                        return false;
                    }
                    int stackCount = 1;
                    float singleFoodNutrition = t.GetStatValue(StatDefOf.Nutrition);
                    if (minNutrition.HasValue)
                    {
                        stackCount = FoodUtility.StackCountForNutrition(minNutrition.Value, singleFoodNutrition);
                    }
                    else if (calculateWantedStackCount)
                    {
                        stackCount = WillIngestStackCountOf(eater, t.def, singleFoodNutrition);
                    }
                    if (!ignoreReservations && !getter.CanReserve(t, 10, stackCount))
                    {
                        return false;
                    }
                    intVec = t.PositionHeld;
                }
                return (!getter.roping.IsRoped || intVec.InHorDistOf(getter.roping.RopedTo.Cell, 8f)) ? true : false;
            };
            ThingRequest thingRequest = ThingRequest.ForGroup(ThingRequestGroup.FoodSourceNotPlantOrTree);
            Thing bestThing;
            if (getter.RaceProps.Humanlike || getter.IsColonyMechPlayerControlled)
            {
                bestThing = SpawnedFoodSearchInnerScan(eater, getter.Position, getter.Map.listerThings.ThingsMatching(thingRequest), PathEndMode.ClosestTouch, TraverseParms.For(getter), 9999f, foodValidator);
                if (allowHarvest && getterCanManipulate)
                {
                    Thing thing = GenClosest.ClosestThingReachable(searchRegionsMax: (!forceScanWholeMap || bestThing != null) ? 30 : (-1), root: getter.Position, map: getter.Map, thingReq: ThingRequest.ForGroup(ThingRequestGroup.HarvestablePlant), peMode: PathEndMode.Touch, traverseParams: TraverseParms.For(getter), maxDistance: 9999f, validator: delegate (Thing x)
                    {
                        Plant plant = (Plant)x;
                        if (!plant.HarvestableNow)
                        {
                            return false;
                        }
                        ThingDef harvestedThingDef = plant.def.plant.harvestedThingDef;
                        if (!harvestedThingDef.IsNutritionGivingIngestible)
                        {
                            return false;
                        }
                        if (!WillEat(eater, harvestedThingDef, getter))
                        {
                            return false;
                        }
                        if (!getter.CanReserve(plant))
                        {
                            return false;
                        }
                        if (!allowForbidden && plant.IsForbidden(getter))
                        {
                            return false;
                        }
                        return (bestThing == null || (int)GetFinalIngestibleDef(bestThing).ingestible.preferability < (int)harvestedThingDef.ingestible.preferability) ? true : false;
                    });
                    if (thing != null)
                    {
                        bestThing = thing;
                        foodDef = GetFinalIngestibleDef(thing, harvest: true);
                    }
                }
                if (foodDef == null && bestThing != null)
                {
                    foodDef = GetFinalIngestibleDef(bestThing);
                }
            }
            else
            {
                int maxRegionsToScan = GetMaxRegionsToScan(getter, forceScanWholeMap);
                filtered.Clear();
                foreach (Thing item in GenRadial.RadialDistinctThingsAround(getter.Position, getter.Map, 2f, useCenter: true))
                {
                    if (item is Pawn pawn && pawn != getter && pawn.IsAnimal && pawn.CurJob != null && pawn.CurJob.def == FFF_DefOf.FFF_Ingest_AMO && pawn.CurJob.GetTarget(TargetIndex.A).HasThing)
                    {
                        filtered.Add(pawn.CurJob.GetTarget(TargetIndex.A).Thing);
                    }
                }
                bool ignoreEntirelyForbiddenRegions = !allowForbidden && ForbidUtility.CaresAboutForbidden(getter, cellTarget: true) && getter.playerSettings?.EffectiveAreaRestrictionInPawnCurrentMap != null;
                Predicate<Thing> validator = delegate (Thing t)
                {
                    if (!foodValidator(t))
                    {
                        return false;
                    }
                    if (filtered.Contains(t))
                    {
                        return false;
                    }
                    if (!(t is Building_NutrientPasteDispenser) && (int)t.def.ingestible.preferability <= 2)
                    {
                        return false;
                    }
                    return !t.IsNotFresh();
                };
                bestThing = GenClosest.ClosestThingReachable(getter.Position, getter.Map, thingRequest, PathEndMode.OnCell, TraverseParms.For(getter), 9999f, validator, null, 0, maxRegionsToScan, forceAllowGlobalSearch: false, RegionType.Set_Passable, ignoreEntirelyForbiddenRegions);
                filtered.Clear();
                if (bestThing == null)
                {
                    desperate = true;
                    bestThing = GenClosest.ClosestThingReachable(getter.Position, getter.Map, thingRequest, PathEndMode.OnCell, TraverseParms.For(getter), 9999f, foodValidator, null, 0, maxRegionsToScan, forceAllowGlobalSearch: false, RegionType.Set_Passable, ignoreEntirelyForbiddenRegions);
                }
                if (bestThing != null)
                {
                    foodDef = GetFinalIngestibleDef(bestThing);
                }
            }
            return bestThing;
        }

        private static Thing SpawnedFoodSearchInnerScan(Pawn eater, IntVec3 root, List<Thing> searchSet, PathEndMode peMode, TraverseParms traverseParams, float maxDistance = 9999f, Predicate<Thing> validator = null)
        {
            if (searchSet == null)
            {
                return null;
            }
            Pawn pawn = traverseParams.pawn ?? eater;
            int num = 0;
            int num2 = 0;
            Thing result = null;
            float num3 = 0f;
            float num4 = float.MinValue;
            for (int i = 0; i < searchSet.Count; i++)
            {
                Thing thing = searchSet[i];
                num2++;
                float num5 = (root - thing.Position).LengthManhattan;
                if (!(num5 > maxDistance))
                {
                    num3 = FoodOptimality(eater, thing, GetFinalIngestibleDef(thing), num5);
                    if (!(num3 < num4) && pawn.Map.reachability.CanReach(root, thing, peMode, traverseParams) && thing.Spawned && (validator == null || validator(thing)))
                    {
                        result = thing;
                        num4 = num3;
                        num++;
                    }
                }
            }
            return result;
        }

        public static float FoodOptimality(Pawn eater, Thing foodSource, ThingDef foodDef, float dist, bool takingToInventory = false)
        {
            float num = 300f;
            num -= dist;
            bool flag = eater is ArtificialOrganismHumanlike;
            switch (foodDef.ingestible.preferability)
            {
                case FoodPreferability.NeverForNutrition:
                    return -9999999f;
                case FoodPreferability.DesperateOnly:
                    num -= 150f;
                    break;
                case FoodPreferability.DesperateOnlyForHumanlikes:
                    if (flag)
                    {
                        num -= 150f;
                    }
                    break;
            }
            CompRottable compRottable = foodSource.TryGetComp<CompRottable>();
            if (compRottable != null)
            {
                if (compRottable.Stage == RotStage.Dessicated)
                {
                    return -9999999f;
                }
                if (!takingToInventory && compRottable.Stage == RotStage.Fresh && compRottable.TicksUntilRotAtCurrentTemp < 30000)
                {
                    num += 12f;
                }
            }
            if (foodDef.ingestible != null)
            {
                if (flag)
                {
                    num += foodDef.ingestible.optimalityOffsetHumanlikes;
                    if (foodDef.ingestible.preferability == FoodPreferability.RawTasty)
                    {
                        num += ThingDefOf.MealSimple.ingestible.optimalityOffsetHumanlikes;
                    }
                }
                else
                {
                    num += foodDef.ingestible.optimalityOffsetFeedingAnimals;
                }
            }
            return num;
        }

        private static List<Pawn> tmpPredatorCandidates = new List<Pawn>();

        private static Pawn BestPawnToHuntForPredator(Pawn predator, bool forceScanWholeMap)
        {
            if (predator.meleeVerbs.TryGetMeleeVerb(null) == null)
            {
                return null;
            }
            bool flag = false;
            if (predator.health.summaryHealth.SummaryHealthPercent < 0.25f)
            {
                flag = true;
            }
            tmpPredatorCandidates.Clear();
            int maxRegionsToScan = GetMaxRegionsToScan(predator, forceScanWholeMap);
            if (maxRegionsToScan < 0)
            {
                tmpPredatorCandidates.AddRange(predator.Map.mapPawns.AllPawnsSpawned);
            }
            else
            {
                TraverseParms traverseParms = TraverseParms.For(predator);
                RegionTraverser.BreadthFirstTraverse(predator.Position, predator.Map, (Region from, Region to) => to.Allows(traverseParms, isDestination: true), delegate (Region x)
                {
                    List<Thing> list = x.ListerThings.ThingsInGroup(ThingRequestGroup.Pawn);
                    for (int i = 0; i < list.Count; i++)
                    {
                        tmpPredatorCandidates.Add((Pawn)list[i]);
                    }
                    return false;
                }, maxRegionsToScan);
            }
            Pawn pawn = null;
            float num = 0f;
            for (int num2 = 0; num2 < tmpPredatorCandidates.Count; num2++)
            {
                Pawn pawn2 = tmpPredatorCandidates[num2];
                if (predator.GetDistrict() == pawn2.GetDistrict() && predator != pawn2 && (!flag || pawn2.Downed) && FoodUtility.IsAcceptablePreyFor(predator, pawn2) && predator.CanReach(pawn2, PathEndMode.ClosestTouch, Danger.Deadly) && !pawn2.IsForbidden(predator))
                {
                    float preyScoreFor = FoodUtility.GetPreyScoreFor(predator, pawn2);
                    if (preyScoreFor > num || pawn == null)
                    {
                        num = preyScoreFor;
                        pawn = pawn2;
                    }
                }
            }
            tmpPredatorCandidates.Clear();
            return pawn;
        }

        public static int WillIngestStackCountOf(Pawn ingester, ThingDef def, float singleFoodNutrition)
        {
            if (def.IsDrug)
            {
                return def.ingestible.defaultNumToIngestAtOnce;
            }
            int num = FoodUtility.StackCountForNutrition((ingester.needs.energy.MaxLevel - ingester.needs.energy.CurLevel) / 100f, singleFoodNutrition);
            if (def.ingestible.maxNumToIngestAtOnce > 0)
            {
                num = Mathf.Min(num, def.ingestible.maxNumToIngestAtOnce);
            }
            if (num < 1)
            {
                num = 1;
            }
            return num;
        }

        private static int GetMaxRegionsToScan(Pawn getter, bool forceScanWholeMap)
        {
            if (forceScanWholeMap)
            {
                return -1;
            }
            if (getter.Faction == Faction.OfPlayer)
            {
                return 100;
            }
            return 30;
        }

        public static bool WillEat(Pawn p, ThingDef food, Pawn getter = null)
        {
            if (food.ingestible == null)
            {
                return false;
            }
            if (food.ingestible.preferability == FoodPreferability.Undefined)
            {
                return false;
            }
            if (p.foodRestriction != null)
            {
                FoodPolicy currentRespectedRestriction = p.foodRestriction.GetCurrentRespectedRestriction(getter);
                if (currentRespectedRestriction != null && !currentRespectedRestriction.Allows(food))
                {
                    return false;
                }
            }
            return true;
        }
    }
}
