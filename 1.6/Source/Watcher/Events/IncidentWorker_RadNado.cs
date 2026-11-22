using RimWorld;
using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Watcher.FalloutRimworld.RadNado
{
    [DefOf]
    public static class RadNadoDefOf
    {
        public static GameConditionDef RadNado;
        public static IncidentDef RadNadoIncident;

        static RadNadoDefOf()
        {
            DefOfHelper.EnsureInitializedInCtor(typeof(RadNadoDefOf));
        }
    }

    public class GameCondition_RadNado : GameCondition
    {
        private int tornadoSpawnDelay = 60;
        private Thing radTornado;
        private int nextRoachSpawnTick = -1;
        private int totalSpawnedRoaches = 0;
        private const int MAX_ROACHES = 20;
        private GameCondition toxicFallout;
        private int nextRoachCheckTick = -1;

        private List<Pawn> spawnedRoaches = new List<Pawn>();

        private readonly Color skyColor = new Color(0.8f, 0.9f, 0.6f);
        private readonly Color skyShadow = new Color(0.7f, 0.8f, 0.5f);

        private static readonly HashSet<Thing> radTornadoes = new HashSet<Thing>();

        public override string Label => "RadNado.Condition.Label".Translate();

        public override string TooltipString => "RadNado.Condition.Description".Translate();

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref tornadoSpawnDelay, "tornadoSpawnDelay", 60);
            Scribe_References.Look(ref radTornado, "radTornado");
            Scribe_Values.Look(ref nextRoachSpawnTick, "nextRoachSpawnTick", -1);
            Scribe_Values.Look(ref totalSpawnedRoaches, "totalSpawnedRoaches", 0);
            Scribe_References.Look(ref toxicFallout, "toxicFallout");
            Scribe_Values.Look(ref nextRoachCheckTick, "nextRoachCheckTick", -1);
            Scribe_Collections.Look(ref spawnedRoaches, "spawnedRoaches", LookMode.Reference);

            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (spawnedRoaches == null)
                {
                    spawnedRoaches = new List<Pawn>();
                }
                spawnedRoaches.RemoveAll(p => p == null || p.Dead || p.Destroyed);

                if (radTornado != null && !radTornado.Destroyed)
                {
                    radTornadoes.Add(radTornado);
                }
            }
        }

        public override void Init()
        {
            base.Init();
            AddToxicFallout();
            int currentTick = Find.TickManager.TicksGame;
            nextRoachSpawnTick = currentTick + Rand.RangeInclusive(120, 240);
            nextRoachCheckTick = currentTick + 60;
        }

        public override void GameConditionTick()
        {
            base.GameConditionTick();

            if (SingleMap == null)
            {
                return;
            }

            if (tornadoSpawnDelay > 0)
            {
                tornadoSpawnDelay--;
                if (tornadoSpawnDelay == 0)
                {
                    SpawnRadTornado();
                }
            }

            if (radTornado != null)
            {
                if (radTornado.Destroyed || !radTornado.Spawned)
                {
                    radTornadoes.Remove(radTornado);
                    radTornado = null;
                }
                else
                {
                    ProcessTornadoEffects();
                }
            }

            int currentTick = Find.TickManager.TicksGame;
            if (currentTick >= nextRoachCheckTick)
            {
                MaintainRoachAggression();
                nextRoachCheckTick = currentTick + 120;
            }
        }

        private void MaintainRoachAggression()
        {
            if (SingleMap == null)
            {
                return;
            }

            spawnedRoaches.RemoveAll(p => p == null || p.Dead || p.Destroyed);

            for (int i = 0; i < spawnedRoaches.Count; i++)
            {
                Pawn roach = spawnedRoaches[i];
                if (roach.Spawned && !roach.Downed)
                {
                    EnsureRoachAggressive(roach);
                }
            }
        }

        private void EnsureRoachAggressive(Pawn roach)
        {
            if (roach.Faction != Faction.OfInsects)
            {
                roach.SetFaction(Faction.OfInsects);
            }

            CompCanBeDormant dormantComp = roach.GetComp<CompCanBeDormant>();
            if (dormantComp != null && !dormantComp.Awake)
            {
                dormantComp.WakeUp();
            }

            if (roach.mindState != null)
            {
                roach.mindState.canFleeIndividual = false;

                if (roach.mindState.duty == null || roach.mindState.duty.def != DutyDefOf.AssaultColony)
                {
                    roach.mindState.duty = new PawnDuty(DutyDefOf.AssaultColony);
                }
            }

            if (roach.CurJobDef != JobDefOf.AttackMelee && roach.CurJobDef != JobDefOf.Goto)
            {
                Pawn target = FindBestAttackTarget(roach);
                if (target != null)
                {
                    Job attackJob = JobMaker.MakeJob(JobDefOf.AttackMelee, target);
                    attackJob.maxNumMeleeAttacks = 999;
                    attackJob.expiryInterval = 240;
                    attackJob.checkOverrideOnExpire = true;

                    roach.jobs.StartJob(
                        attackJob,
                        JobCondition.InterruptForced,
                        resumeCurJobAfterwards: false,
                        cancelBusyStances: true
                    );
                }
            }
        }

        private Pawn FindBestAttackTarget(Pawn roach)
        {
            if (roach.Map == null)
            {
                return null;
            }

            Pawn bestTarget = null;
            float bestScore = float.MinValue;

            IReadOnlyList<Pawn> colonists = roach.Map.mapPawns.FreeColonistsSpawned;
            for (int i = 0; i < colonists.Count; i++)
            {
                Pawn pawn = colonists[i];
                if (pawn == null || pawn.Dead || pawn.Downed)
                {
                    continue;
                }

                float distance = pawn.Position.DistanceTo(roach.Position);
                if (distance > 55f)
                {
                    continue;
                }

                if (!roach.CanReach(pawn, PathEndMode.Touch, Danger.Deadly))
                {
                    continue;
                }

                float score = 100f / (distance + 1f);
                if (pawn.IsFighting()) score += 20f;
                if (pawn.Drafted) score += 15f;

                if (score > bestScore)
                {
                    bestScore = score;
                    bestTarget = pawn;
                }
            }

            if (bestTarget != null)
            {
                return bestTarget;
            }

            IReadOnlyList<Pawn> allPawns = roach.Map.mapPawns.AllPawnsSpawned;
            for (int i = 0; i < allPawns.Count; i++)
            {
                Pawn pawn = allPawns[i];
                if (pawn == null || pawn.Dead || pawn.Downed || pawn.Faction == Faction.OfInsects)
                {
                    continue;
                }

                if (pawn.RaceProps == null || !pawn.RaceProps.Animal || pawn.RaceProps.IsMechanoid)
                {
                    continue;
                }

                float distance = pawn.Position.DistanceTo(roach.Position);
                if (distance > 55f)
                {
                    continue;
                }

                if (!roach.CanReach(pawn, PathEndMode.Touch, Danger.Deadly))
                {
                    continue;
                }

                float score = 80f / (distance + 1f);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestTarget = pawn;
                }
            }

            return bestTarget;
        }

        private void AddToxicFallout()
        {
            if (SingleMap == null)
            {
                return;
            }

            GameConditionDef toxicDef = GameConditionDefOf.ToxicFallout;
            if (toxicDef != null && !SingleMap.gameConditionManager.ConditionIsActive(toxicDef))
            {
                toxicFallout = GameConditionMaker.MakeCondition(toxicDef, Duration);
                SingleMap.gameConditionManager.RegisterCondition(toxicFallout);
            }
        }

        private void SpawnRadTornado()
        {
            if (SingleMap == null)
            {
                return;
            }

            if (TryFindEdgeSpawnPosition(SingleMap, out IntVec3 spawnPos))
            {
                ThingDef tornadoDef = DefDatabase<ThingDef>.GetNamedSilentFail("Tornado");
                if (tornadoDef != null)
                {
                    radTornado = GenSpawn.Spawn(tornadoDef, spawnPos, SingleMap);
                    if (radTornado != null)
                    {
                        radTornadoes.Add(radTornado);
                        FleckMaker.ThrowSmoke(spawnPos.ToVector3Shifted(), SingleMap, 2f);
                    }
                }
            }
        }

        private bool TryFindEdgeSpawnPosition(Map map, out IntVec3 result)
        {
            int edgeOffset = 5;
            int minX = edgeOffset;
            int maxX = map.Size.x - edgeOffset - 1;
            int minZ = edgeOffset;
            int maxZ = map.Size.z - edgeOffset - 1;

            if (maxX <= minX || maxZ <= minZ)
            {
                result = map.Center;
                return result.InBounds(map);
            }

            for (int i = 0; i < 30; i++)
            {
                int side = Rand.Range(0, 4);
                IntVec3 candidate;

                switch (side)
                {
                    case 0:
                        candidate = new IntVec3(Rand.RangeInclusive(minX, maxX), 0, maxZ);
                        break;
                    case 1:
                        candidate = new IntVec3(maxX, 0, Rand.RangeInclusive(minZ, maxZ));
                        break;
                    case 2:
                        candidate = new IntVec3(Rand.RangeInclusive(minX, maxX), 0, minZ);
                        break;
                    default:
                        candidate = new IntVec3(minX, 0, Rand.RangeInclusive(minZ, maxZ));
                        break;
                }

                if (IsValidSpawnCell(candidate, map, requireUnfogged: true))
                {
                    result = candidate;
                    return true;
                }
            }

            return TryFindFallbackSpawnPosition(map, out result);
        }

        private bool TryFindFallbackSpawnPosition(Map map, out IntVec3 result)
        {
            IntVec3[] corners =
            {
                new IntVec3(2, 0, 2),
                new IntVec3(2, 0, map.Size.z - 3),
                new IntVec3(map.Size.x - 3, 0, 2),
                new IntVec3(map.Size.x - 3, 0, map.Size.z - 3)
            };

            for (int i = 0; i < corners.Length; i++)
            {
                if (IsValidSpawnCell(corners[i], map, requireUnfogged: false))
                {
                    result = corners[i];
                    return true;
                }
            }

            for (int i = 0; i < 20; i++)
            {
                IntVec3 candidate = GenerateRandomEdgePosition(map, 10);
                if (IsValidSpawnCell(candidate, map, requireUnfogged: false))
                {
                    result = candidate;
                    return true;
                }
            }

            result = map.Center;
            return map.Center.InBounds(map);
        }

        private IntVec3 GenerateRandomEdgePosition(Map map, int maxDistanceFromEdge)
        {
            int mapSizeX = map.Size.x;
            int mapSizeZ = map.Size.z;
            int side = Rand.Range(0, 4);

            switch (side)
            {
                case 0:
                    return new IntVec3(Rand.Range(0, mapSizeX), 0, Rand.Range(Mathf.Max(0, mapSizeZ - maxDistanceFromEdge), mapSizeZ));
                case 1:
                    return new IntVec3(Rand.Range(Mathf.Max(0, mapSizeX - maxDistanceFromEdge), mapSizeX), 0, Rand.Range(0, mapSizeZ));
                case 2:
                    return new IntVec3(Rand.Range(0, mapSizeX), 0, Rand.Range(0, Mathf.Min(mapSizeZ, maxDistanceFromEdge)));
                default:
                    return new IntVec3(Rand.Range(0, Mathf.Min(mapSizeX, maxDistanceFromEdge)), 0, Rand.Range(0, mapSizeZ));
            }
        }

        private bool IsValidSpawnCell(IntVec3 cell, Map map, bool requireUnfogged)
        {
            if (!cell.InBounds(map) || !cell.Standable(map) || cell.Roofed(map))
            {
                return false;
            }

            if (requireUnfogged && cell.Fogged(map))
            {
                return false;
            }

            TerrainDef terrain = cell.GetTerrain(map);
            if (terrain == null || terrain.affordances == null)
            {
                return false;
            }

            Building edifice = cell.GetEdifice(map);
            if (edifice != null && edifice.def.passability == Traversability.Impassable)
            {
                return false;
            }

            return true;
        }

        private void ProcessTornadoEffects()
        {
            if (radTornado == null || !radTornado.Spawned)
            {
                return;
            }

            int currentTick = Find.TickManager.TicksGame;

            if (currentTick % 60 == 0)
            {
                CreateGlowEffect();
            }

            if (currentTick % 30 == 0)
            {
                CreateAdditionalEffects();
            }

            if (currentTick >= nextRoachSpawnTick && totalSpawnedRoaches < MAX_ROACHES)
            {
                SpawnRadroaches();
                nextRoachSpawnTick = currentTick + Rand.RangeInclusive(200, 400);
            }
        }

        private void CreateGlowEffect()
        {
            if (radTornado == null || !radTornado.Spawned)
            {
                return;
            }

            Map map = radTornado.Map;
            for (int i = 0; i < 3; i++)
            {
                IntVec3 cell = radTornado.Position + new IntVec3(Rand.RangeInclusive(-6, 6), 0, Rand.RangeInclusive(-6, 6));
                if (cell.InBounds(map) && cell.Standable(map))
                {
                    Vector3 offset = new Vector3(Rand.Range(-0.5f, 0.5f), 0f, Rand.Range(-0.5f, 0.5f));
                    FleckMaker.ThrowDustPuff(cell.ToVector3Shifted() + offset, map, 1.2f);
                }
            }
        }

        private void CreateAdditionalEffects()
        {
            if (radTornado == null || !radTornado.Spawned)
            {
                return;
            }

            Map map = radTornado.Map;
            for (int i = 0; i < 2; i++)
            {
                IntVec3 cell = radTornado.Position + new IntVec3(Rand.RangeInclusive(-4, 4), 0, Rand.RangeInclusive(-4, 4));
                if (cell.InBounds(map))
                {
                    FleckMaker.ThrowDustPuff(cell.ToVector3Shifted(), map, 0.8f);
                }
            }
        }

        private void SpawnRadroaches()
        {
            if (radTornado == null || !radTornado.Spawned || totalSpawnedRoaches >= MAX_ROACHES)
            {
                return;
            }

            PawnKindDef roachDef = GetRoachDef();
            if (roachDef == null)
            {
                return;
            }

            int numRoaches = Mathf.Min(Rand.RangeInclusive(1, 3), MAX_ROACHES - totalSpawnedRoaches);

            for (int i = 0; i < numRoaches; i++)
            {
                IntVec3 spawnCell = GetRoachSpawnCell();
                if (spawnCell.IsValid && TrySpawnRoach(roachDef, spawnCell))
                {
                    totalSpawnedRoaches++;
                }
            }
        }

        private bool TrySpawnRoach(PawnKindDef roachDef, IntVec3 spawnCell)
        {
            if (radTornado == null || !radTornado.Spawned)
            {
                return false;
            }

            try
            {
                PawnGenerationRequest request = new PawnGenerationRequest(
                    kind: roachDef,
                    faction: Faction.OfInsects,
                    context: PawnGenerationContext.NonPlayer,
                    tile: radTornado.Map.Tile,
                    forceGenerateNewPawn: true,
                    developmentalStages: DevelopmentalStage.Adult,
                    allowAddictions: false,
                    fixedBiologicalAge: 1f,
                    fixedChronologicalAge: 1f
                );

                Pawn newRoach = PawnGenerator.GeneratePawn(request);
                if (newRoach == null)
                {
                    return false;
                }

                if (GenPlace.TryPlaceThing(newRoach, spawnCell, radTornado.Map, ThingPlaceMode.Near))
                {
                    spawnedRoaches.Add(newRoach);
                    SetupAggressiveRoach(newRoach);
                    return true;
                }

                newRoach.Destroy();
                return false;
            }
            catch (Exception ex)
            {
                Log.Error($"[RadNado] Error spawning roach: {ex}");
                return false;
            }
        }

        private void SetupAggressiveRoach(Pawn roach)
        {
            if (roach.Faction != Faction.OfInsects)
            {
                roach.SetFaction(Faction.OfInsects);
            }

            CompCanBeDormant dormantComp = roach.GetComp<CompCanBeDormant>();
            if (dormantComp != null)
            {
                dormantComp.WakeUp();
            }

            if (roach.mindState != null)
            {
                roach.mindState.duty = new PawnDuty(DutyDefOf.AssaultColony);
                roach.mindState.canFleeIndividual = false;
            }

            HediffDef radControlled = DefDatabase<HediffDef>.GetNamedSilentFail("RadNadoControlled");
            if (radControlled != null)
            {
                HealthUtility.AdjustSeverity(roach, radControlled, 1f);
            }
            else
            {
                HealthUtility.AdjustSeverity(roach, HediffDefOf.ToxicBuildup, 0.2f);
            }

            if (radTornado != null && radTornado.Spawned)
            {
                FleckMaker.ThrowDustPuff(roach.Position.ToVector3Shifted(), radTornado.Map, 0.6f);
            }

            EnsureRoachAggressive(roach);
        }

        private PawnKindDef GetRoachDef()
        {
            PawnKindDef def = DefDatabase<PawnKindDef>.GetNamedSilentFail("GlowingRadroach")
                           ?? DefDatabase<PawnKindDef>.GetNamedSilentFail("Radroach")
                           ?? DefDatabase<PawnKindDef>.GetNamedSilentFail("Megascarab");

            if (def != null)
            {
                return def;
            }

            List<PawnKindDef> allDefs = DefDatabase<PawnKindDef>.AllDefsListForReading;
            for (int i = 0; i < allDefs.Count; i++)
            {
                PawnKindDef pawnKind = allDefs[i];
                if (pawnKind.race?.race?.Insect == true)
                {
                    return pawnKind;
                }
            }

            return PawnKindDefOf.Megascarab;
        }

        private IntVec3 GetRoachSpawnCell()
        {
            if (radTornado == null || !radTornado.Spawned)
            {
                return IntVec3.Invalid;
            }

            Map map = radTornado.Map;
            for (int i = 0; i < 20; i++)
            {
                IntVec3 candidate = radTornado.Position + new IntVec3(Rand.RangeInclusive(-8, 8), 0, Rand.RangeInclusive(-8, 8));
                if (candidate.InBounds(map) &&
                    candidate.Walkable(map) &&
                    !candidate.Fogged(map) &&
                    (candidate - radTornado.Position).LengthHorizontal >= 3f)
                {
                    return candidate;
                }
            }

            return radTornado.Position.Walkable(map) ? radTornado.Position : IntVec3.Invalid;
        }

        public override float SkyTargetLerpFactor(Map map)
        {
            return 1f;
        }

        public override SkyTarget? SkyTarget(Map map)
        {
            return new SkyTarget(0.85f, new SkyColorSet(skyColor, Color.white, skyShadow, 1.1f), 1f, 1f);
        }

        public override void End()
        {
            base.End();

            if (radTornado != null)
            {
                radTornadoes.Remove(radTornado);
                if (!radTornado.Destroyed)
                {
                    radTornado.Destroy();
                }
                radTornado = null;
            }

            HediffDef radControlled = DefDatabase<HediffDef>.GetNamedSilentFail("RadNadoControlled");
            if (radControlled != null)
            {
                for (int i = 0; i < spawnedRoaches.Count; i++)
                {
                    Pawn roach = spawnedRoaches[i];
                    if (roach != null && !roach.Dead && !roach.Destroyed && roach.health?.hediffSet != null)
                    {
                        Hediff existing = roach.health.hediffSet.GetFirstHediffOfDef(radControlled);
                        if (existing != null)
                        {
                            roach.health.RemoveHediff(existing);
                        }
                    }
                }
            }

            spawnedRoaches.Clear();

            if (toxicFallout != null && !toxicFallout.Expired)
            {
                toxicFallout.End();
                toxicFallout = null;
            }
        }

        public static bool IsRadTornado(Thing tornado)
        {
            return tornado != null && radTornadoes.Contains(tornado);
        }
    }

    public class IncidentWorker_RadNado : IncidentWorker
    {
        protected override bool CanFireNowSub(IncidentParms parms)
        {
            Map map = parms.target as Map;
            if (map == null || map.gameConditionManager == null)
            {
                return false;
            }

            if (RadNadoDefOf.RadNado == null || map.gameConditionManager.ConditionIsActive(RadNadoDefOf.RadNado))
            {
                return false;
            }

            return !HasBugArtBuilding(map);
        }

        protected override bool TryExecuteWorker(IncidentParms parms)
        {
            Map map = parms.target as Map;
            if (map == null || map.gameConditionManager == null)
            {
                return false;
            }

            Thing bugArt = GetBugArtBuilding(map);
            if (bugArt != null)
            {
                ShowBlockedMessage(map, bugArt);
                return false;
            }

            GameConditionDef radNadoDef = RadNadoDefOf.RadNado;
            if (radNadoDef == null || map.gameConditionManager.ConditionIsActive(radNadoDef))
            {
                return false;
            }

            GameCondition radNado = GameConditionMaker.MakeCondition(radNadoDef, 22500);
            map.gameConditionManager.RegisterCondition(radNado);

            ShowTornadoMessage(map);
            return true;
        }

        private void ShowTornadoMessage(Map map)
        {
            Find.LetterStack.ReceiveLetter(
                "RadNado.Incident.LetterLabel".Translate(),
                "RadNado.Incident.LetterText".Translate(),
                LetterDefOf.ThreatBig,
                new LookTargets(map.Center, map)
            );
        }

        private void ShowBlockedMessage(Map map, Thing bugArt)
        {
            string messageLabel = "RadNado.Blocked.LetterLabel".Translate();
            string messageText = "RadNado.Blocked.LetterText".Translate();

            if (bugArt != null)
            {
                messageText += "\n\n" + "RadNado.Blocked.StatueLocation".Translate(bugArt.Position.x, bugArt.Position.z);
            }

            Find.LetterStack.ReceiveLetter(
                messageLabel,
                messageText,
                LetterDefOf.PositiveEvent,
                new LookTargets(bugArt ?? (TargetInfo)new TargetInfo(map.Center, map))
            );
        }

        private bool HasBugArtBuilding(Map map)
        {
            return GetBugArtBuilding(map) != null;
        }

        private Thing GetBugArtBuilding(Map map)
        {
            if (map == null)
            {
                return null;
            }

            List<Thing> things = map.listerThings.AllThings;
            for (int i = 0; i < things.Count; i++)
            {
                Thing thing = things[i];
                if (thing?.def != null && thing.def.defName == "BugArt")
                {
                    return thing;
                }
            }

            return null;
        }
    }
}