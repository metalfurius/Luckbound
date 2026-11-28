#if UNITY_EDITOR
using System;
using System.Globalization;
using System.Linq;
using System.Text;
using Luckbound.Content;
using Luckbound.Core.Crafting;
using Luckbound.Core.Expeditions;
using Luckbound.Core.Identifiers;
using Luckbound.Core.Inventory;
using Luckbound.Core.Pacts;
using Luckbound.Core.Saves;
using Luckbound.Core.Saves.V7;
using UnityEngine;

namespace Luckbound.App
{
    /// <summary>
    /// Builds detached data candidates for the V7 E1 cache pickup and E1-to-Guardian transition.
    /// This helper has no physical-contact, victory, publication, or storage authority.
    /// </summary>
    internal static class F10V7ExplorationCandidate
    {
        internal const string ExplorationNodeId = "sample.patio.exploration";
        internal const string ExplorationTemplateId = "room.patio.e1";
        internal const string CacheId = "cache.exploration";
        internal const string GuardianNodeId = "sample.patio.guardian";
        internal const string GuardianTemplateId = "room.patio.guardian";

        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        internal enum PreparedOperation
        {
            CachePickup = 1,
            AdvanceToGuardian = 2
        }

        /// <summary>A detached calculation result. Reading it does not authorize a commit.</summary>
        internal sealed class Prepared
        {
            internal readonly string _sourceJson;
            internal readonly string _nextStateJson;
            internal readonly string _commonCandidateJson;
            internal readonly string _candidateInventorySnapshotJson;
            internal readonly string _sourceCheckpointJson;
            internal readonly EncounterPlanPinV1 _targetPin;
            internal readonly EncounterCatalogRegistryV1 _registry;
            internal readonly PreparedOperation _operation;
            internal readonly ExpeditionRunConfiguration _candidateRun;
            internal readonly InventoryOperationOutcome _cacheOutcome;

            internal Prepared(string sourceJson, ExpeditionSaveDataV7 nextState,
                ExpeditionSaveData commonCandidate, ExpeditionRunConfiguration candidateRun,
                InventoryOperationOutcome cacheOutcome, string resultId, string resultJson,
                EncounterPlanPinV1 targetPin, EncounterCatalogRegistryV1 registry,
                PreparedOperation operation, string sourceCheckpointJson)
            {
                _sourceJson = sourceJson;
                _nextStateJson = JsonUtility.ToJson(SaveV7Clone.Clone(nextState));
                _commonCandidateJson = JsonUtility.ToJson(commonCandidate.Clone());
                _candidateInventorySnapshotJson = JsonUtility.ToJson(candidateRun.Inventory.CreateSnapshot());
                _sourceCheckpointJson = sourceCheckpointJson;
                _targetPin = targetPin;
                _registry = registry;
                _operation = operation;
                _candidateRun = candidateRun;
                _cacheOutcome = cacheOutcome;
                ResultId = resultId ?? string.Empty;
                ResultJson = resultJson ?? string.Empty;
            }

            internal ExpeditionRunConfiguration CandidateRun => _candidateRun;

            /// <summary>Returns a fresh detached common view on every read.</summary>
            internal ExpeditionSaveData CommonCandidate =>
                JsonUtility.FromJson<ExpeditionSaveData>(_commonCandidateJson);

            internal InventoryOperationOutcome CacheOutcome => _cacheOutcome;
            internal string ResultId { get; }
            internal string ResultJson { get; }
        }

        internal static bool TryPrepareCachePickup(string confirmedSourceJson,
            F10V7ExpeditionReadProjection currentProjection, ExpeditionRunConfiguration sourceRun,
            EncounterCatalogRegistryV1 exactRegistry, out Prepared prepared, out string error)
        {
            prepared = null;
            error = string.Empty;
            if (!TryRestoreSource(confirmedSourceJson, currentProjection, sourceRun, exactRegistry,
                    out SourceContext source, out error)) return false;
            if (!TryResolvePolicy(source, out RewardContext reward, out error)) return false;
            if (!TryValidateRoomPaymentUnpaid(source, reward, out error)) return false;

            string[] priorClaims = source.State.claimedRewardIds;
            ExpeditionInventorySnapshot beforeSnapshot = source.Run.Inventory.CreateSnapshot();
            TransactionId cacheTransactionId = ApplicationBootstrapper.CreateF10CacheTransactionId(
                reward.CacheReward.GoldGrantId);
            bool cacheClaimed = priorClaims.Contains(reward.CacheReward.GoldGrantId, StringComparer.Ordinal);
            bool cacheTransactionExists = HasTransactionId(beforeSnapshot, cacheTransactionId);
            if (cacheClaimed || cacheTransactionExists)
                return Fail("The E1 cache is already claimed or has a durable transaction; another pickup candidate is not allowed.", out error);

            int goldBefore = source.Run.Inventory.Gold;
            int expectedGold;
            try { expectedGold = checked(goldBefore + reward.CacheReward.Gold); }
            catch (OverflowException) { return Fail("The deterministic cache grant exceeds the supported gold balance.", out error); }

            InventoryOperationOutcome cacheOutcome = source.Run.Inventory.TryAddGold(
                reward.CacheReward.Gold, cacheTransactionId);
            if (cacheOutcome == null || !cacheOutcome.Succeeded || cacheOutcome.WasReplay ||
                cacheOutcome.TransactionId != cacheTransactionId ||
                !string.Equals(cacheOutcome.ItemId, "currency.gold", StringComparison.Ordinal) ||
                source.Run.Inventory.Gold != expectedGold)
                return Fail("The deterministic E1 cache transaction was rejected or replayed unexpectedly.", out error);

            string inventoryJson = JsonUtility.ToJson(source.Run.Inventory.CreateSnapshot());
            ExpeditionSaveData common = source.Common.Clone();
            common.inventorySnapshotJson = inventoryJson;
            common.claimedRewardIds = priorClaims.Concat(new[] { reward.CacheReward.GoldGrantId })
                .OrderBy(id => id, StringComparer.Ordinal).ToArray();

            ExpeditionSaveDataV7 nextState = SaveV7Clone.Clone(source.State);
            nextState.inventorySnapshotJson = inventoryJson;
            nextState.claimedRewardIds = (string[])common.claimedRewardIds.Clone();
            prepared = CreatePrepared(confirmedSourceJson, nextState, common, source.Run,
                cacheOutcome, string.Empty, string.Empty, source.Pin, exactRegistry,
                PreparedOperation.CachePickup, source.State.roomEntryCheckpointJson);
            return true;
        }

        internal static bool TryPrepareAdvanceToGuardian(string confirmedSourceJson,
            F10V7ExpeditionReadProjection currentProjection, ExpeditionRunConfiguration sourceRun,
            EncounterCatalogRegistryV1 exactRegistry, out Prepared prepared, out string error)
        {
            prepared = null;
            error = string.Empty;
            if (!TryRestoreSource(confirmedSourceJson, currentProjection, sourceRun, exactRegistry,
                    out SourceContext source, out error)) return false;
            if (!TryResolvePolicy(source, out RewardContext reward, out error)) return false;
            if (!TryValidateRoomPaymentUnpaid(source, reward, out error)) return false;

            ExpeditionInventorySnapshot inventorySnapshot = source.Run.Inventory.CreateSnapshot();
            TransactionId cacheTransactionId = ApplicationBootstrapper.CreateF10CacheTransactionId(
                reward.CacheReward.GoldGrantId);
            bool cacheClaimed = source.State.claimedRewardIds.Contains(
                reward.CacheReward.GoldGrantId, StringComparer.Ordinal);
            bool cacheTransactionExists = HasTransactionId(inventorySnapshot, cacheTransactionId);
            bool cacheTransactionExact = HasSuccessfulCacheTransaction(inventorySnapshot,
                cacheTransactionId, reward.CacheReward.Gold);
            if (cacheClaimed
                    ? !cacheTransactionExists || !cacheTransactionExact
                    : cacheTransactionExists || cacheTransactionExact)
                return Fail("The optional E1 cache claim and its deterministic transaction are partial or inconsistent.", out error);

            int totalGold = reward.TotalGold;
            int renown = reward.Renown;
            string[] roomClaimIds = reward.RoomClaimIds;

            int accumulatedRenown;
            try { accumulatedRenown = checked(source.State.accumulatedRenown + renown); }
            catch (OverflowException) { return Fail("The E1 Renown payout exceeds the saved expedition balance.", out error); }

            RoomInstanceId roomId = ExpeditionRoomIdentity.ForNode(source.Run.RunId, ExplorationNodeId);
            string resultId = "room-result.v1:" + roomId;
            string resultJson = SerializeF10RoomResult(roomId, ExplorationNodeId, GuardianNodeId);
            ExpeditionSaveData common = source.Common.Clone();
            common.completedRoomIds = (common.completedRoomIds ?? Array.Empty<string>())
                .Concat(new[] { ExplorationNodeId }).ToArray();
            common.completedRoomResults = (common.completedRoomResults ?? Array.Empty<ExpeditionRoomCompletionSaveData>())
                .Concat(new[] { new ExpeditionRoomCompletionSaveData
                {
                    roomNodeId = ExplorationNodeId,
                    resultId = resultId,
                    resultJson = resultJson
                }}).ToArray();
            common.visitedNodeIds = (common.visitedNodeIds ?? Array.Empty<string>())
                .Concat(new[] { GuardianNodeId }).ToArray();
            common.currentNodeId = GuardianNodeId;
            common.inventorySnapshotJson = JsonUtility.ToJson(inventorySnapshot);
            common.accumulatedRenown = accumulatedRenown;
            common.claimedRewardIds = source.State.claimedRewardIds.Concat(roomClaimIds)
                .OrderBy(id => id, StringComparer.Ordinal).ToArray();
            common.roomEntryCheckpointJson = null;

            EncounterPlanPinV1 targetPin;
            try { targetPin = EncounterPlanPinV1.Append(source.Pin, reward.GuardianPlan, GuardianNodeId); }
            catch (Exception exception) when (exception is ArgumentException || exception is InvalidOperationException)
            { return Fail("The exact pinned Guardian plan could not be appended: " + exception.Message, out error); }

            ExpeditionSaveDataV7 nextState = SaveV7Clone.Clone(source.State);
            nextState.completedRoomIds = (string[])common.completedRoomIds.Clone();
            nextState.completedRoomResults = (nextState.completedRoomResults ?? Array.Empty<ExpeditionRoomCompletionSaveDataV7>())
                .Concat(new[] { new ExpeditionRoomCompletionSaveDataV7
                {
                    roomNodeId = ExplorationNodeId,
                    resultId = resultId,
                    resultJson = resultJson
                }}).ToArray();
            nextState.visitedNodeIds = (string[])common.visitedNodeIds.Clone();
            nextState.currentNodeId = GuardianNodeId;
            nextState.inventorySnapshotJson = common.inventorySnapshotJson;
            nextState.accumulatedRenown = accumulatedRenown;
            nextState.claimedRewardIds = (string[])common.claimedRewardIds.Clone();
            nextState.encounterPlanPin = SaveV7CandidateMapper.ToPinDto(targetPin);
            nextState.roomEntryCheckpointJson = null;

            prepared = CreatePrepared(confirmedSourceJson, nextState, common, source.Run,
                null, resultId, resultJson, targetPin, exactRegistry,
                PreparedOperation.AdvanceToGuardian, source.State.roomEntryCheckpointJson);
            return true;
        }

        internal static bool TrySeal(Prepared prepared, ExpeditionSaveData capturedCommonCandidate,
            out PinnedProfileCandidateV7 candidate, out F10V7ExpeditionReadProjection canonicalProjection,
            out string error)
        {
            candidate = null;
            canonicalProjection = null;
            error = string.Empty;
            if (prepared == null || capturedCommonCandidate == null || prepared._candidateRun == null ||
                prepared._candidateRun.Inventory == null || prepared._registry == null ||
                prepared._targetPin == null || string.IsNullOrWhiteSpace(prepared._sourceJson) ||
                string.IsNullOrWhiteSpace(prepared._nextStateJson) ||
                string.IsNullOrWhiteSpace(prepared._commonCandidateJson) ||
                string.IsNullOrWhiteSpace(prepared._candidateInventorySnapshotJson))
                return Fail("A complete prepared candidate and detached resource capture are required.", out error);

            if (!TryDecodeEnvelope(prepared._sourceJson, out ProfileSaveEnvelopeV7 sourceEnvelope, out error)) return false;
            if (sourceEnvelope.profile == null || sourceEnvelope.activeExpedition == null || sourceEnvelope.contentVersion != 7)
                return Fail("The prepared source is not an active authenticated V7 profile.", out error);

            ExpeditionSaveDataV7 sourceState = sourceEnvelope.activeExpedition;
            string currentCandidateInventoryJson;
            try { currentCandidateInventoryJson = JsonUtility.ToJson(prepared._candidateRun.Inventory.CreateSnapshot()); }
            catch (Exception exception)
            { return Fail("The detached candidate inventory could not be serialized: " + exception.Message, out error); }
            if (!string.Equals(currentCandidateInventoryJson, prepared._candidateInventorySnapshotJson, StringComparison.Ordinal) ||
                !string.Equals(capturedCommonCandidate.inventorySnapshotJson,
                    prepared._candidateInventorySnapshotJson, StringComparison.Ordinal))
                return Fail("The prepared inventory or captured common view changed beyond the exact candidate snapshot.", out error);

            if (!SaveV7CandidateMapper.TryValidateCommit(sourceEnvelope, prepared._candidateRun,
                    prepared._registry, out SaveV7Error sourceRunError))
                return Fail(sourceRunError.Code + ": " + sourceRunError.Message, out error);

            ExpeditionSaveData expectedCommon = JsonUtility.FromJson<ExpeditionSaveData>(prepared._commonCandidateJson);
            if (expectedCommon == null)
                return Fail("The private prepared common candidate could not be restored.", out error);
            expectedCommon.maximumHealth = capturedCommonCandidate.maximumHealth;
            expectedCommon.currentHealth = capturedCommonCandidate.currentHealth;
            expectedCommon.maximumEnergy = capturedCommonCandidate.maximumEnergy;
            expectedCommon.currentEnergy = capturedCommonCandidate.currentEnergy;
            expectedCommon.healthPotionCharges = capturedCommonCandidate.healthPotionCharges;
            if (!StatesEqual(expectedCommon, capturedCommonCandidate))
                return Fail("The captured common candidate changed fields outside live health, energy, maximums, and potion charges.", out error);

            ExpeditionSaveDataV7 nextState;
            try { nextState = JsonUtility.FromJson<ExpeditionSaveDataV7>(prepared._nextStateJson); }
            catch (Exception exception)
            { return Fail("The private prepared V7 target could not be restored: " + exception.Message, out error); }
            if (nextState == null)
                return Fail("The private prepared V7 target is missing.", out error);
            nextState.maximumHealth = capturedCommonCandidate.maximumHealth;
            nextState.currentHealth = capturedCommonCandidate.currentHealth;
            nextState.maximumEnergy = capturedCommonCandidate.maximumEnergy;
            nextState.currentEnergy = capturedCommonCandidate.currentEnergy;
            nextState.healthPotionCharges = capturedCommonCandidate.healthPotionCharges;

            try
            {
                PinnedProfileCandidateV7 preparedCandidate = SaveV7CandidateMapper.Prepare(
                    sourceEnvelope.profile, nextState, prepared._targetPin);
                ProfileSaveEnvelopeV7 candidateEnvelope = preparedCandidate.CreateEnvelope(
                    checked(sourceEnvelope.generation + 1), checked(sourceEnvelope.sequence + 1),
                    DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                if (!SaveV7CandidateMapper.TryValidateCommit(candidateEnvelope, prepared._candidateRun,
                        prepared._registry, out SaveV7Error validationError) ||
                    !SaveV7CandidateMapper.TryValidateTransition(sourceEnvelope, null, candidateEnvelope,
                        out validationError))
                    return Fail(validationError.Code + ": " + validationError.Message, out error);
                if (!SaveV7CandidateMapper.HasSameProfilePayload(sourceEnvelope.profile, candidateEnvelope.profile))
                    return Fail("The E1 candidate changed permanent profile data.", out error);

                byte[] encoded = SaveV7JsonCodec.EncodeProfile(candidateEnvelope);
                if (!SaveV7JsonCodec.TryDecodeProfile(encoded, out ProfileSaveEnvelopeV7 roundTrip,
                        out validationError) ||
                    !SaveV7CandidateMapper.TryValidateCommit(roundTrip, prepared._candidateRun,
                        prepared._registry, out validationError) ||
                    !SaveV7CandidateMapper.TryValidateTransition(sourceEnvelope, null, roundTrip,
                        out validationError))
                    return Fail(validationError.Code + ": " + validationError.Message, out error);
                if (!SaveV7CandidateMapper.HasSameProfilePayload(sourceEnvelope.profile, roundTrip.profile) ||
                    !TryValidateSealedDelta(prepared, sourceState, nextState, roundTrip.activeExpedition, out error))
                    return string.IsNullOrEmpty(error)
                        ? Fail("The encoded E1 candidate did not preserve its exact prepared delta.", out error)
                        : false;

                if (!F10V7ExpeditionReadProjector.TryCreateCurrent(roundTrip,
                        prepared._candidateRun.Inventory.Catalog, prepared._registry,
                        out canonicalProjection, out SaveV7Error projectionError))
                    return Fail(projectionError.Code + ": " + projectionError.Message, out error);
                if (canonicalProjection == null)
                    return Fail("The sealed V7 candidate has no canonical current projection.", out error);
                if (!TryValidateCanonicalCheckpoint(prepared, roundTrip.activeExpedition,
                        out error)) return false;

                candidate = preparedCandidate;
                return true;
            }
            catch (Exception exception) when (exception is ArgumentException || exception is FormatException ||
                exception is OverflowException || exception is InvalidOperationException ||
                exception is SaveV7ValidationException)
            {
                return Fail("The sealed authenticated E1 candidate is invalid: " + exception.Message, out error);
            }
        }

        private static Prepared CreatePrepared(string sourceJson, ExpeditionSaveDataV7 nextState,
            ExpeditionSaveData commonCandidate, ExpeditionRunConfiguration candidateRun,
            InventoryOperationOutcome cacheOutcome, string resultId, string resultJson,
            EncounterPlanPinV1 targetPin, EncounterCatalogRegistryV1 registry,
            PreparedOperation operation, string sourceCheckpointJson)
        {
            return new Prepared(sourceJson, nextState, commonCandidate, candidateRun,
                cacheOutcome, resultId, resultJson, targetPin, registry, operation,
                sourceCheckpointJson);
        }

        private static bool TryRestoreSource(string confirmedSourceJson,
            F10V7ExpeditionReadProjection currentProjection, ExpeditionRunConfiguration sourceRun,
            EncounterCatalogRegistryV1 exactRegistry, out SourceContext source, out string error)
        {
            source = null;
            error = string.Empty;
            if (currentProjection == null || sourceRun == null || sourceRun.Route == null ||
                sourceRun.Inventory == null || exactRegistry == null)
                return Fail("An exact current V7 projection, run/catalog, and encounter registry are required.", out error);
            if (!TryDecodeEnvelope(confirmedSourceJson, out ProfileSaveEnvelopeV7 envelope, out error)) return false;
            if (envelope.profile == null || envelope.activeExpedition == null || envelope.contentVersion != 7 ||
                !SameV7State(envelope.activeExpedition, currentProjection.SourceStateV7))
                return Fail("The current projection is not derived from the exact confirmed V7 source JSON.", out error);
            if (!SaveV7CandidateMapper.TryValidateCommit(envelope, sourceRun, exactRegistry,
                    out SaveV7Error validationError))
                return Fail(validationError.Code + ": " + validationError.Message, out error);
            if (!SaveV7CandidateMapper.TryRestoreCurrentForSettlement(envelope,
                    sourceRun.Inventory.Catalog, exactRegistry, out ExpeditionRunConfiguration restoredRun,
                    out ExpeditionSaveDataV7 restoredState, out ResolvedEncounterPlanV1 currentPlan,
                    out validationError))
                return Fail(validationError.Code + ": " + validationError.Message, out error);
            if (restoredRun == null || restoredRun.Inventory == null || restoredState == null || currentPlan == null ||
                !ReferenceEquals(restoredRun.Inventory.Catalog, sourceRun.Inventory.Catalog) ||
                !SameV7State(envelope.activeExpedition, restoredState))
                return Fail("The V7 current state could not be restored with the exact source item catalog.", out error);

            if (!F10V7ExpeditionReadProjector.TryCreateCurrent(envelope,
                    sourceRun.Inventory.Catalog, exactRegistry,
                    out F10V7ExpeditionReadProjection canonicalSourceProjection,
                    out validationError))
                return Fail(validationError.Code + ": " + validationError.Message, out error);
            if (!ProjectionEquals(currentProjection, canonicalSourceProjection))
                return Fail("The supplied read projection differs from the exact current projection of the confirmed source.", out error);

            ExpeditionSaveData common = canonicalSourceProjection.CompositionReadOnlyView;
            if (common == null)
                return Fail("The current projection has no composition read view.", out error);
            if (!TryValidateE1RouteAndPin(restoredRun, restoredState,
                    exactRegistry, currentPlan, out EncounterPlanPinV1 pin,
                    out EncounterCatalogManifest manifest, out ExpeditionRouteNode sourceNode,
                    out string routeError)) return Fail(routeError, out error);

            string restoredInventoryJson = JsonUtility.ToJson(restoredRun.Inventory.CreateSnapshot());
            if (!string.Equals(restoredInventoryJson, restoredState.inventorySnapshotJson, StringComparison.Ordinal))
                return Fail("The confirmed E1 inventory snapshot is not its exact canonical restored form.", out error);
            if (string.IsNullOrWhiteSpace(restoredState.roomEntryCheckpointJson) ||
                !TryValidateEntryCheckpoint(restoredState, pin, out error)) return false;

            // Source JSON/projection/checkpoint authenticate the durable baseline. The exact live run
            // is independently owned by App under its gate/lease and may contain later inventory actions.
            // Clone that inventory rather than rolling it back to the durable snapshot during preparation.
            ExpeditionRunConfiguration detachedLiveRun;
            try
            {
                ExpeditionInventory detachedInventory = ExpeditionInventory.Restore(
                    sourceRun.Inventory.Catalog, sourceRun.Inventory.CreateSnapshot());
                InventoryTransactionSnapshot[] durableTransactions = restoredRun.Inventory.CreateSnapshot().transactions;
                InventoryTransactionSnapshot[] liveTransactions = detachedInventory.CreateSnapshot().transactions;
                if (durableTransactions == null || liveTransactions == null)
                    return Fail("The durable/live E1 transaction history is missing.", out error);
                foreach (InventoryTransactionSnapshot durableTransaction in durableTransactions)
                {
                    if (durableTransaction == null || string.IsNullOrWhiteSpace(durableTransaction.transactionId))
                        return Fail("The durable E1 transaction history is invalid.", out error);
                    InventoryTransactionSnapshot[] matches = liveTransactions.Where(value => value != null &&
                        string.Equals(value.transactionId, durableTransaction.transactionId, StringComparison.Ordinal)).ToArray();
                    if (matches.Length != 1 || !string.Equals(JsonUtility.ToJson(matches[0]),
                            JsonUtility.ToJson(durableTransaction), StringComparison.Ordinal))
                        return Fail("The live E1 inventory lost or altered an already durable transaction.", out error);
                }
                detachedLiveRun = sourceRun.WithInventory(detachedInventory);
            }
            catch (Exception exception) when (exception is ArgumentException ||
                exception is InvalidOperationException || exception is OverflowException)
            { return Fail("The live E1 inventory could not be detached: " + exception.Message, out error); }

            source = new SourceContext(envelope, restoredState, detachedLiveRun, currentPlan,
                pin, manifest, sourceNode, common, restoredState.roomEntryCheckpointJson);
            return true;
        }

        private static bool TryValidateE1RouteAndPin(ExpeditionRunConfiguration run,
            ExpeditionSaveDataV7 state, EncounterCatalogRegistryV1 registry,
            ResolvedEncounterPlanV1 currentPlan, out EncounterPlanPinV1 pin,
            out EncounterCatalogManifest manifest, out ExpeditionRouteNode sourceNode,
            out string error)
        {
            pin = null;
            manifest = null;
            sourceNode = null;
            error = string.Empty;
            if (run == null || run.Route == null || state == null || registry == null || currentPlan == null ||
                !string.Equals(state.currentNodeId, ExplorationNodeId, StringComparison.Ordinal) ||
                !string.Equals(currentPlan.NodeId, ExplorationNodeId, StringComparison.Ordinal) ||
                !string.Equals(currentPlan.TemplateId, ExplorationTemplateId, StringComparison.Ordinal) ||
                currentPlan.NodeKind != ExpeditionRouteNodeKind.Exploration ||
                currentPlan.RunId != run.RunId || currentPlan.Seed != run.Seed ||
                currentPlan.GenerationVersion != run.Route.GenerationVersion)
                return Fail("The restored current plan is not the exact F10 E1 run/node.", out error);

            ExpeditionRouteNode[] sourceNodes = run.Route.Nodes.Where(node => node != null &&
                string.Equals(node.NodeId, ExplorationNodeId, StringComparison.Ordinal)).ToArray();
            ExpeditionRouteNode[] guardianNodes = run.Route.Nodes.Where(node => node != null &&
                string.Equals(node.NodeId, GuardianNodeId, StringComparison.Ordinal)).ToArray();
            ExpeditionRouteConnection[] outgoing = run.Route.Connections.Where(connection => connection != null &&
                string.Equals(connection.FromNodeId, ExplorationNodeId, StringComparison.Ordinal)).ToArray();
            if (sourceNodes.Length != 1 || sourceNodes[0].Kind != ExpeditionRouteNodeKind.Exploration ||
                !string.Equals(sourceNodes[0].TemplateId, ExplorationTemplateId, StringComparison.Ordinal) ||
                !string.Equals(sourceNodes[0].SectorId, "patio", StringComparison.Ordinal) ||
                guardianNodes.Length != 1 || guardianNodes[0].Kind != ExpeditionRouteNodeKind.Guardian ||
                !string.Equals(guardianNodes[0].TemplateId, GuardianTemplateId, StringComparison.Ordinal) ||
                !string.Equals(guardianNodes[0].SectorId, "patio", StringComparison.Ordinal) ||
                outgoing.Length != 1 || outgoing[0].IsOptionalBranch ||
                !string.Equals(outgoing[0].ToNodeId, GuardianNodeId, StringComparison.Ordinal))
                return Fail("The F10 E1 route must have its exact sole mandatory edge to the patio Guardian.", out error);
            sourceNode = sourceNodes[0];

            if (state.visitedNodeIds == null || state.visitedNodeIds.Length == 0 ||
                !string.Equals(state.visitedNodeIds[state.visitedNodeIds.Length - 1], ExplorationNodeId, StringComparison.Ordinal) ||
                state.completedRoomIds == null || state.completedRoomIds.Contains(ExplorationNodeId, StringComparer.Ordinal) ||
                state.completedRoomResults == null || state.completedRoomResults.Any(result => result != null &&
                    string.Equals(result.roomNodeId, ExplorationNodeId, StringComparison.Ordinal)) ||
                state.claimedRewardIds == null || state.claimedRewardIds.Any(string.IsNullOrWhiteSpace) ||
                state.claimedRewardIds.Distinct(StringComparer.Ordinal).Count() != state.claimedRewardIds.Length)
                return Fail("The current E1 route history, completion state, or claims are already completed or inconsistent.", out error);

            if (!SaveV7CandidateMapper.TryToDomainPin(state.encounterPlanPin,
                    out pin, out SaveV7Error pinError))
                return Fail(pinError.Code + ": " + pinError.Message, out error);
            if (pin.RunId != run.RunId || pin.Entry == null ||
                !string.Equals(pin.Entry.NodeId, ExplorationNodeId, StringComparison.Ordinal) ||
                !registry.TryGetExact(pin.CatalogId, pin.CatalogRevision, pin.CatalogSha256,
                    out manifest, out EncounterCatalogError catalogError))
                return Fail("The exact retained encounter catalog and E1 pin entry are required.", out error);

            EncounterPlanNodeBindingV1 e1Binding = pin.Bindings.SingleOrDefault(binding =>
                string.Equals(binding.NodeId, ExplorationNodeId, StringComparison.Ordinal));
            EncounterCatalogCache cache = currentPlan.SelectedVariant == null
                ? null
                : currentPlan.SelectedVariant.Cache;
            int cacheDescriptorRevision = cache == null || cache.CacheDescriptorRef == null
                ? 0
                : cache.CacheDescriptorRef.Revision;
            EncounterCatalogDescriptor[] cacheDescriptors = currentPlan.UsedDescriptors.Where(descriptor =>
                descriptor != null && descriptor.Kind == EncounterCatalogDescriptorKind.Cache &&
                string.Equals(descriptor.DescriptorId, CacheId, StringComparison.Ordinal) &&
                descriptor.Revision == cacheDescriptorRevision).ToArray();
            if (currentPlan.Mode != EncounterCatalogBindingMode.Encounter ||
                currentPlan.SelectedVariant == null || currentPlan.SelectedVariant.Waves.Count != 0 ||
                currentPlan.SelectedVariant.RoomDescriptorRef == null ||
                !string.Equals(currentPlan.SelectedVariant.RoomDescriptorRef.DescriptorId,
                    ExplorationTemplateId, StringComparison.Ordinal) ||
                cache == null || !string.Equals(cache.CacheId, CacheId, StringComparison.Ordinal) ||
                !string.Equals(cache.AnchorId, CacheId, StringComparison.Ordinal) ||
                cache.CacheDescriptorRef == null ||
                !string.Equals(cache.CacheDescriptorRef.DescriptorId, CacheId, StringComparison.Ordinal) ||
                cacheDescriptors.Length != 1 ||
                e1Binding == null ||
                !string.Equals(pin.Entry.ResolvedPlanSha256, e1Binding.ResolvedPlanSha256, StringComparison.Ordinal) ||
                !string.Equals(e1Binding.VariantId, currentPlan.VariantId, StringComparison.Ordinal) ||
                e1Binding.RoomInstanceId != currentPlan.RoomInstanceId ||
                e1Binding.GenerationVersion != currentPlan.GenerationVersion ||
                !string.Equals(e1Binding.ResolvedPlanSha256,
                    ResolvedEncounterPlanCanonicalV1.ComputeSha256(currentPlan), StringComparison.Ordinal))
                return Fail("The E1 pin does not resolve to its exact declared cache, anchor, room, and immutable binding.", out error);

            if (!EncounterPlanResolverV1.TryResolve(manifest, run, GuardianNodeId, state.pactIds,
                    out ResolvedEncounterPlanV1 guardianPlan,
                    out EncounterPlanResolutionErrorV1 guardianError))
                return Fail(guardianError.Code + ": " + guardianError.Message, out error);
            if (guardianPlan == null || guardianPlan.NodeKind != ExpeditionRouteNodeKind.Guardian ||
                !string.Equals(guardianPlan.TemplateId, GuardianTemplateId, StringComparison.Ordinal))
                return Fail("The exact retained catalog did not resolve the expected Guardian plan.", out error);

            return true;
        }

        private static bool TryResolvePolicy(SourceContext source, out RewardContext reward,
            out string error)
        {
            reward = null;
            error = string.Empty;
            if (source == null || source.Run == null || source.Common == null || source.SourceNode == null ||
                source.State.pactIds == null || source.State.pactIds.Any(string.IsNullOrWhiteSpace) ||
                source.State.pactIds.Any(pactId => !PactIds.IsKnown(pactId)) ||
                source.State.pactIds.Distinct(StringComparer.Ordinal).Count() != source.State.pactIds.Length)
                return Fail("The exact saved E1 pact context is invalid.", out error);

            try
            {
                bool avarice = source.State.pactIds.Contains(PactIds.Avarice, StringComparer.Ordinal);
                var request = new ExpeditionEncounterRewardRequest(source.Run.RunId, source.Run.Seed,
                    source.Run.Route.GenerationVersion, source.SourceNode.NodeId,
                    source.SourceNode.TemplateId, source.SourceNode.SectorId, source.SourceNode.Kind,
                    Array.Empty<ExpeditionEncounterRewardSpawn>(), avaricePactActive: avarice,
                    vinculoPactActive: false, hasExplorationCache: true,
                    explorationCacheKey: CacheId);
                ExpeditionEncounterRewardResolution resolution = ExpeditionEncounterRewardPolicy.Resolve(request);
                ExpeditionExplorationCacheReward savedContextReward = ApplicationBootstrapper.ResolveF10CacheRewardFromSavedContext(
                    source.Run, source.Common, source.SourceNode, CacheId);
                if (resolution == null || resolution.RoomPayout == null ||
                    resolution.EnemyOutcomes == null || resolution.EnemyOutcomes.Count != 0 ||
                    resolution.OfferRequirement != null || resolution.ExplorationCacheReward == null ||
                    savedContextReward == null ||
                    !SameCacheReward(resolution.ExplorationCacheReward, savedContextReward) ||
                    !string.Equals(savedContextReward.CacheKey, CacheId, StringComparison.Ordinal) ||
                    savedContextReward.Gold <= 0 || string.IsNullOrWhiteSpace(savedContextReward.GoldGrantId))
                    return Fail("The pure E1 reward policy did not return the exact saved-context cache and room payout.", out error);

                if (!ApplicationBootstrapper.TryCollectF10TechnicalPaymentValues(false, resolution,
                        out int totalGold, out int renown, out string[] claimIds, out string paymentError))
                    return Fail(paymentError, out error);
                if (totalGold != 0 || renown != 3 || claimIds == null || claimIds.Length != 1 ||
                    !string.Equals(claimIds[0], resolution.RoomPayout.RenownGrantId, StringComparison.Ordinal))
                    return Fail("The current Exploration policy must yield three Renown, one stable room claim, and no room gold.", out error);

                if (!EncounterPlanResolverV1.TryResolve(source.Manifest, source.Run, GuardianNodeId,
                        source.State.pactIds, out ResolvedEncounterPlanV1 guardianPlan,
                        out EncounterPlanResolutionErrorV1 guardianError))
                    return Fail(guardianError.Code + ": " + guardianError.Message, out error);
                reward = new RewardContext(resolution, savedContextReward, guardianPlan,
                    totalGold, renown, claimIds);
                return true;
            }
            catch (Exception exception) when (exception is ArgumentException || exception is InvalidOperationException ||
                exception is OverflowException || exception is FormatException)
            {
                return Fail("The exact saved E1 reward context is invalid: " + exception.Message, out error);
            }
        }

        private static bool TryValidateEntryCheckpoint(ExpeditionSaveDataV7 state,
            EncounterPlanPinV1 pin, out string error)
        {
            error = string.Empty;
            try
            {
                if (!SaveV7JsonCodec.TryDecodeCheckpoint(StrictUtf8.GetBytes(state.roomEntryCheckpointJson),
                        out ExpeditionRoomCheckpointSaveDataV7 checkpoint, out SaveV7Error decodeError))
                    return Fail(decodeError.Code + ": " + decodeError.Message, out error);
                if (checkpoint == null || checkpoint.encounterEntry == null ||
                    !string.Equals(checkpoint.roomNodeId, ExplorationNodeId, StringComparison.Ordinal) ||
                    !string.Equals(checkpoint.encounterEntry.nodeId, ExplorationNodeId, StringComparison.Ordinal) ||
                    !string.Equals(checkpoint.encounterEntry.resolvedPlanSha256,
                        pin.Entry.ResolvedPlanSha256, StringComparison.Ordinal))
                    return Fail("The exact raw E1 entry checkpoint is missing or differs from its pinned plan.", out error);
                return true;
            }
            catch (EncoderFallbackException exception)
            { return Fail("The E1 checkpoint is not strict UTF-8: " + exception.Message, out error); }
        }

        private static bool TryValidateRoomPaymentUnpaid(SourceContext source,
            RewardContext reward, out string error)
        {
            error = string.Empty;
            if (source == null || reward == null || reward.RoomClaimIds == null)
                return Fail("The exact E1 room payment context is required.", out error);
            ExpeditionInventorySnapshot snapshot = source.Run.Inventory.CreateSnapshot();
            TransactionId transactionId = ApplicationBootstrapper.CreateF10TechnicalRoomTransactionId(
                reward.Resolution.ResolutionId, reward.RoomClaimIds);
            bool transactionExists = HasTransactionId(snapshot, transactionId);
            bool exactGoldTransaction = reward.TotalGold > 0 &&
                ApplicationBootstrapper.HasSuccessfulF10RoomGoldTransaction(snapshot,
                    transactionId, reward.TotalGold);
            if (!ApplicationBootstrapper.TryClassifyF10RoomClaimState(reward.RoomClaimIds,
                    source.State.claimedRewardIds, transactionExists, reward.TotalGold > 0,
                    exactGoldTransaction, out bool alreadyPaid) || alreadyPaid)
                return Fail("The E1 room payment is already claimed or has a partial/inconsistent durable transaction.", out error);
            return true;
        }

        private static bool TryValidateSealedDelta(Prepared prepared,
            ExpeditionSaveDataV7 sourceState, ExpeditionSaveDataV7 expectedTarget,
            ExpeditionSaveDataV7 actualTarget, out string error)
        {
            error = string.Empty;
            if (sourceState == null || expectedTarget == null || actualTarget == null)
                return Fail("The sealed V7 source or target is missing.", out error);

            ExpeditionSaveDataV7 comparableExpected = SaveV7Clone.Clone(expectedTarget);
            comparableExpected.roomEntryCheckpointJson = actualTarget.roomEntryCheckpointJson;
            if (!SameV7State(comparableExpected, actualTarget))
                return Fail("The sealed V7 target changed a field outside its prepared E1 delta and resource capture.", out error);

            if (prepared._operation == PreparedOperation.CachePickup)
            {
                if (!string.Equals(actualTarget.currentNodeId, ExplorationNodeId, StringComparison.Ordinal) ||
                    !string.Equals(actualTarget.roomEntryCheckpointJson, prepared._sourceCheckpointJson, StringComparison.Ordinal) ||
                    !SameStringSequence(sourceState.visitedNodeIds, actualTarget.visitedNodeIds) ||
                    !SameStringSequence(sourceState.completedRoomIds, actualTarget.completedRoomIds) ||
                    !SameResults(sourceState.completedRoomResults, actualTarget.completedRoomResults) ||
                    sourceState.accumulatedRenown != actualTarget.accumulatedRenown)
                    return Fail("Cache pickup must retain the E1 cursor, histories, Renown, and byte-identical raw checkpoint.", out error);
            }
            else if (prepared._operation == PreparedOperation.AdvanceToGuardian)
            {
                if (!string.Equals(actualTarget.currentNodeId, GuardianNodeId, StringComparison.Ordinal) ||
                    string.IsNullOrWhiteSpace(actualTarget.roomEntryCheckpointJson) ||
                    actualTarget.visitedNodeIds == null || sourceState.visitedNodeIds == null ||
                    actualTarget.visitedNodeIds.Length != sourceState.visitedNodeIds.Length + 1 ||
                    !sourceState.visitedNodeIds.SequenceEqual(actualTarget.visitedNodeIds.Take(sourceState.visitedNodeIds.Length), StringComparer.Ordinal) ||
                    !actualTarget.visitedNodeIds.Last().Equals(GuardianNodeId, StringComparison.Ordinal) ||
                    actualTarget.completedRoomIds == null || sourceState.completedRoomIds == null ||
                    actualTarget.completedRoomIds.Length != sourceState.completedRoomIds.Length + 1 ||
                    !sourceState.completedRoomIds.SequenceEqual(actualTarget.completedRoomIds.Take(sourceState.completedRoomIds.Length), StringComparer.Ordinal) ||
                    !actualTarget.completedRoomIds.Contains(ExplorationNodeId, StringComparer.Ordinal) ||
                    actualTarget.completedRoomResults == null || sourceState.completedRoomResults == null ||
                    actualTarget.completedRoomResults.Length != sourceState.completedRoomResults.Length + 1 ||
                    !SameResults(sourceState.completedRoomResults,
                        actualTarget.completedRoomResults.Take(sourceState.completedRoomResults.Length).ToArray()))
                    return Fail("Room exit must append exactly one E1 result and Guardian cursor; Seal must create the Guardian checkpoint after capture.", out error);

                ExpeditionRoomCompletionSaveDataV7 appended = actualTarget.completedRoomResults.Last();
                RoomInstanceId roomId = ExpeditionRoomIdentity.ForNode(PreparedRunId(prepared), ExplorationNodeId);
                if (appended == null || !string.Equals(appended.roomNodeId, ExplorationNodeId, StringComparison.Ordinal) ||
                    !string.Equals(appended.resultId, "room-result.v1:" + roomId, StringComparison.Ordinal) ||
                    !string.Equals(appended.resultJson, SerializeF10RoomResult(roomId, ExplorationNodeId, GuardianNodeId), StringComparison.Ordinal))
                    return Fail("The sealed result does not match the exact canonical F10 E1 room completion layout.", out error);
            }
            else
            {
                return Fail("The prepared E1 operation kind is unsupported.", out error);
            }
            return true;
        }

        private static bool TryValidateCanonicalCheckpoint(Prepared prepared,
            ExpeditionSaveDataV7 state, out string error)
        {
            error = string.Empty;
            if (prepared._operation == PreparedOperation.CachePickup)
            {
                if (!string.Equals(state.roomEntryCheckpointJson, prepared._sourceCheckpointJson, StringComparison.Ordinal) ||
                    !string.Equals(state.currentNodeId, ExplorationNodeId, StringComparison.Ordinal) ||
                    state.encounterPlanPin.entry == null ||
                    !string.Equals(state.encounterPlanPin.entry.nodeId, ExplorationNodeId, StringComparison.Ordinal))
                    return Fail("The canonical pickup projection lost its exact E1 pin entry or raw checkpoint.", out error);
                return true;
            }

            try
            {
                if (string.IsNullOrWhiteSpace(state.roomEntryCheckpointJson))
                    return Fail("The sealed Guardian candidate has no typed entry checkpoint.", out error);
                if (!SaveV7JsonCodec.TryDecodeCheckpoint(StrictUtf8.GetBytes(state.roomEntryCheckpointJson),
                        out ExpeditionRoomCheckpointSaveDataV7 checkpoint, out SaveV7Error decodeError))
                    return Fail(decodeError.Code + ": " + decodeError.Message, out error);
                if (checkpoint == null || checkpoint.encounterEntry == null ||
                    !string.Equals(state.currentNodeId, GuardianNodeId, StringComparison.Ordinal) ||
                    state.encounterPlanPin.entry == null ||
                    !string.Equals(state.encounterPlanPin.entry.nodeId, GuardianNodeId, StringComparison.Ordinal) ||
                    !string.Equals(checkpoint.roomNodeId, GuardianNodeId, StringComparison.Ordinal) ||
                    !string.Equals(checkpoint.encounterEntry.nodeId, GuardianNodeId, StringComparison.Ordinal) ||
                    !string.Equals(checkpoint.encounterEntry.resolvedPlanSha256,
                        state.encounterPlanPin.entry.resolvedPlanSha256, StringComparison.Ordinal) ||
                    !string.Equals(checkpoint.inventorySnapshotJson, state.inventorySnapshotJson, StringComparison.Ordinal) ||
                    checkpoint.maximumHealth != state.maximumHealth || checkpoint.currentHealth != state.currentHealth ||
                    checkpoint.maximumEnergy != state.maximumEnergy || checkpoint.currentEnergy != state.currentEnergy ||
                    checkpoint.healthPotionCharges != state.healthPotionCharges ||
                    checkpoint.accumulatedRenown != state.accumulatedRenown ||
                    !SameStringSequence(checkpoint.pactIds, state.pactIds) ||
                    !SameStringSequence(checkpoint.collectedItemIds, state.collectedItemIds) ||
                    !SameStringSequence(checkpoint.claimedRewardIds, state.claimedRewardIds) ||
                    !SameJson(checkpoint.fortuneOfferBookSnapshot, state.fortuneOfferBookSnapshot))
                    return Fail("The Guardian entry checkpoint does not match the post-capture target state and pin.", out error);
                return true;
            }
            catch (EncoderFallbackException exception)
            { return Fail("The Guardian checkpoint is not strict UTF-8: " + exception.Message, out error); }
        }

        private static bool TryDecodeEnvelope(string sourceJson,
            out ProfileSaveEnvelopeV7 envelope, out string error)
        {
            envelope = null;
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(sourceJson))
                return Fail("The exact confirmed V7 source JSON is required.", out error);
            try
            {
                if (!SaveV7JsonCodec.TryDecodeProfile(StrictUtf8.GetBytes(sourceJson),
                        out envelope, out SaveV7Error decodeError))
                    return Fail(decodeError.Code + ": " + decodeError.Message, out error);
                if (envelope == null || envelope.contentVersion != 7 || envelope.profile == null ||
                    envelope.activeExpedition == null)
                    return Fail("The confirmed JSON does not contain an active V7 profile envelope.", out error);
                return true;
            }
            catch (EncoderFallbackException exception)
            { return Fail("The confirmed source JSON is not strict UTF-8: " + exception.Message, out error); }
        }

        private static bool ProjectionEquals(F10V7ExpeditionReadProjection left,
            F10V7ExpeditionReadProjection right)
        {
            return left != null && right != null &&
                SameV7State(left.SourceStateV7, right.SourceStateV7) &&
                SameV7State(left.RestoredStateV7, right.RestoredStateV7) &&
                SameJson(left.CheckpointAuthorityV7, right.CheckpointAuthorityV7) &&
                SameJson(left.CompositionReadOnlyView, right.CompositionReadOnlyView);
        }

        private static bool HasTransactionId(ExpeditionInventorySnapshot snapshot,
            TransactionId transactionId)
        {
            return snapshot != null && snapshot.transactions != null && transactionId.IsValid &&
                snapshot.transactions.Any(transaction => transaction != null &&
                    string.Equals(transaction.transactionId, transactionId.ToString(), StringComparison.Ordinal));
        }

        private static bool HasSuccessfulCacheTransaction(ExpeditionInventorySnapshot snapshot,
            TransactionId transactionId, int goldAmount)
        {
            if (snapshot == null || snapshot.transactions == null || !transactionId.IsValid || goldAmount <= 0)
                return false;
            string signature = "gold|" + goldAmount.ToString(CultureInfo.InvariantCulture);
            InventoryTransactionSnapshot[] matching = snapshot.transactions.Where(transaction => transaction != null &&
                string.Equals(transaction.transactionId, transactionId.ToString(), StringComparison.Ordinal)).ToArray();
            return matching.Length == 1 && matching[0].status == (int)InventoryOperationStatus.Succeeded &&
                string.Equals(matching[0].signature, signature, StringComparison.Ordinal) &&
                string.Equals(matching[0].itemId, "currency.gold", StringComparison.Ordinal) &&
                matching[0].craftingStatus == (int)CraftingOperationStatus.Unknown &&
                matching[0].economyStatus == 0;
        }

        private static bool SameCacheReward(ExpeditionExplorationCacheReward left,
            ExpeditionExplorationCacheReward right)
        {
            return left != null && right != null && left.Gold == right.Gold &&
                string.Equals(left.CacheKey, right.CacheKey, StringComparison.Ordinal) &&
                string.Equals(left.GoldGrantId, right.GoldGrantId, StringComparison.Ordinal);
        }

        private static bool SameV7State(ExpeditionSaveDataV7 left, ExpeditionSaveDataV7 right)
        {
            return left != null && right != null &&
                string.Equals(JsonUtility.ToJson(left), JsonUtility.ToJson(right), StringComparison.Ordinal);
        }

        private static bool SameResults(ExpeditionRoomCompletionSaveDataV7[] left,
            ExpeditionRoomCompletionSaveDataV7[] right)
        {
            return left != null && right != null && left.Length == right.Length &&
                left.Select(result => result == null ? null : JsonUtility.ToJson(result))
                    .SequenceEqual(right.Select(result => result == null ? null : JsonUtility.ToJson(result)), StringComparer.Ordinal);
        }

        private static bool SameStringSequence(string[] left, string[] right)
        {
            return left == null ? right == null : right != null && left.SequenceEqual(right, StringComparer.Ordinal);
        }

        private static bool SameJson<T>(T left, T right) where T : class
        {
            return left == null ? right == null : right != null &&
                string.Equals(JsonUtility.ToJson(left), JsonUtility.ToJson(right), StringComparison.Ordinal);
        }

        private static bool StatesEqual(ExpeditionSaveData left, ExpeditionSaveData right)
        {
            return left != null && right != null &&
                string.Equals(JsonUtility.ToJson(left), JsonUtility.ToJson(right), StringComparison.Ordinal);
        }

        private static string SerializeF10RoomResult(RoomInstanceId roomId,
            string sourceNodeId, string targetNodeId)
        {
            return "{\"schema\":1,\"outcome\":\"cleared\",\"roomInstanceId\":" +
                QuoteJson(roomId.ToString()) + ",\"sourceNodeId\":" + QuoteJson(sourceNodeId) +
                ",\"targetNodeId\":" + QuoteJson(targetNodeId) +",\"technicalPayment\":\"f10-room.v1\"}";
        }

        private static string QuoteJson(string value)
        {
            var builder = new StringBuilder((value ?? string.Empty).Length + 2).Append('"');
            foreach (char character in value ?? string.Empty)
            {
                switch (character)
                {
                    case '"': builder.Append("\\\""); break;
                    case '\\': builder.Append("\\\\"); break;
                    case '\b': builder.Append("\\b"); break;
                    case '\f': builder.Append("\\f"); break;
                    case '\n': builder.Append("\\n"); break;
                    case '\r': builder.Append("\\r"); break;
                    case '\t': builder.Append("\\t"); break;
                    default:
                        if (character < 0x20) builder.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                        else builder.Append(character);
                        break;
                }
            }
            return builder.Append('"').ToString();
        }

        private static RunId PreparedRunId(Prepared prepared) => prepared._candidateRun.RunId;

        private static bool SameJson(object left, object right)
        {
            return left == null ? right == null : right != null &&
                string.Equals(JsonUtility.ToJson(left), JsonUtility.ToJson(right), StringComparison.Ordinal);
        }

        private static bool Fail(string message, out string error)
        {
            error = message ?? "The authenticated V7 exploration candidate is invalid.";
            return false;
        }

        private sealed class SourceContext
        {
            internal SourceContext(ProfileSaveEnvelopeV7 envelope, ExpeditionSaveDataV7 state,
                ExpeditionRunConfiguration run, ResolvedEncounterPlanV1 currentPlan,
                EncounterPlanPinV1 pin, EncounterCatalogManifest manifest,
                ExpeditionRouteNode sourceNode, ExpeditionSaveData common, string sourceCheckpointJson)
            {
                Envelope = envelope;
                State = state;
                Run = run;
                CurrentPlan = currentPlan;
                Pin = pin;
                Manifest = manifest;
                SourceNode = sourceNode;
                Common = common;
                SourceCheckpointJson = sourceCheckpointJson;
            }

            internal ProfileSaveEnvelopeV7 Envelope { get; }
            internal ExpeditionSaveDataV7 State { get; }
            internal ExpeditionRunConfiguration Run { get; }
            internal ResolvedEncounterPlanV1 CurrentPlan { get; }
            internal EncounterPlanPinV1 Pin { get; }
            internal EncounterCatalogManifest Manifest { get; }
            internal ExpeditionRouteNode SourceNode { get; }
            internal ExpeditionSaveData Common { get; }
            internal string SourceCheckpointJson { get; }
        }

        private sealed class RewardContext
        {
            internal RewardContext(ExpeditionEncounterRewardResolution resolution,
                ExpeditionExplorationCacheReward cacheReward, ResolvedEncounterPlanV1 guardianPlan,
                int totalGold, int renown, string[] roomClaimIds)
            {
                Resolution = resolution;
                CacheReward = cacheReward;
                GuardianPlan = guardianPlan;
                TotalGold = totalGold;
                Renown = renown;
                RoomClaimIds = roomClaimIds == null ? null : (string[])roomClaimIds.Clone();
            }

            internal ExpeditionEncounterRewardResolution Resolution { get; }
            internal ExpeditionExplorationCacheReward CacheReward { get; }
            internal ResolvedEncounterPlanV1 GuardianPlan { get; }
            internal int TotalGold { get; }
            internal int Renown { get; }
            internal string[] RoomClaimIds { get; }
        }
    }
}
#endif
