#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Luckbound.App;
using Luckbound.Content;
using Luckbound.Core.Expeditions;
using Luckbound.Core.Fortune;
using Luckbound.Core.Identifiers;
using Luckbound.Core.Inventory;
using Luckbound.Core.Pacts;
using Luckbound.Core.Saves;
using Luckbound.Core.Saves.V7;
using NUnit.Framework;
using UnityEngine;

namespace Luckbound.Tests.PlayMode
{
    /// <summary>
    /// Detached storage-candidate coverage for E1. Synthetic fixtures do not assert a physical
    /// cache contact, room objective, Guardian encounter, victory, or successful transition.
    /// </summary>
    public sealed class F10V7ExplorationCandidateTests
    {
        private const string PriorClaimId = "claim.fixture.before-e1";

        [Test]
        public void CachePickupUsesOnePolicyTransactionAndSealPreservesTheRawE1Checkpoint()
        {
            Fixture fixture = CreateFixture(new[] { PactIds.Avarice });
            string sourceJson = fixture.SourceJson;
            string sourceProfileJson = JsonUtility.ToJson(fixture.Envelope.profile);
            string sourceStateJson = JsonUtility.ToJson(fixture.Envelope.activeExpedition);
            int sourceGold = fixture.Run.Inventory.Gold;
            string rawCheckpoint = fixture.Envelope.activeExpedition.roomEntryCheckpointJson;
            int sourceRenown = fixture.Envelope.activeExpedition.accumulatedRenown;

            Assert.That(F10V7ExplorationCandidate.TryPrepareCachePickup(sourceJson, fixture.Projection,
                fixture.Run, fixture.Registry, out F10V7ExplorationCandidate.Prepared prepared,
                out string error), Is.True, error);
            Assert.That(prepared.CacheOutcome, Is.Not.Null);
            Assert.That(prepared.CacheOutcome.Succeeded, Is.True);
            Assert.That(prepared.CacheOutcome.WasReplay, Is.False);
            Assert.That(prepared.ResultId, Is.Empty);
            Assert.That(prepared.ResultJson, Is.Empty);

            ExpeditionSaveDataV7 firstTargetCopy = prepared.CopyNextState();
            EncounterPlanNodeBindingSaveDataV7 firstNoneBinding = firstTargetCopy.encounterPlanPin.bindings
                .First(binding => binding.mode == EncounterCatalogBindingMode.None);
            Assert.That(firstNoneBinding.encounterId, Is.Null);
            Assert.That(firstNoneBinding.definitionSha256, Is.Null);
            Assert.That(firstNoneBinding.variantId, Is.Null);
            firstNoneBinding.encounterId = "mutated.encounter";
            firstNoneBinding.definitionSha256 = "mutated.digest";
            firstNoneBinding.variantId = "mutated.variant";

            ExpeditionSaveDataV7 secondTargetCopy = prepared.CopyNextState();
            EncounterPlanNodeBindingSaveDataV7 secondNoneBinding = secondTargetCopy.encounterPlanPin.bindings
                .First(binding => binding.mode == EncounterCatalogBindingMode.None);
            Assert.That(secondNoneBinding.encounterId, Is.Null,
                "A mutated V7 target copy must not change the next detached copy.");
            Assert.That(secondNoneBinding.definitionSha256, Is.Null);
            Assert.That(secondNoneBinding.variantId, Is.Null);

            Assert.That(prepared.CandidateRun.Inventory.Gold - sourceGold,
                Is.EqualTo(ResolveCacheReward(fixture).Gold));
            Assert.That(fixture.Run.Inventory.Gold, Is.EqualTo(sourceGold), "Source run inventory must remain detached.");

            ExpeditionSaveData common = prepared.CommonCandidate;
            Assert.That(common.currentNodeId, Is.EqualTo(F10V7ExplorationCandidate.ExplorationNodeId));
            CollectionAssert.AreEqual(fixture.Envelope.activeExpedition.visitedNodeIds, common.visitedNodeIds);
            CollectionAssert.AreEqual(fixture.Envelope.activeExpedition.completedRoomIds, common.completedRoomIds);
            Assert.That(common.accumulatedRenown, Is.EqualTo(sourceRenown), "Cache gold is not a room-exit payout.");
            Assert.That(common.inventorySnapshotJson,
                Is.EqualTo(JsonUtility.ToJson(prepared.CandidateRun.Inventory.CreateSnapshot())));
            Assert.That(prepared.CacheOutcome.TransactionId,
                Is.EqualTo(ApplicationBootstrapper.CreateF10CacheTransactionId(
                    ResolveCacheReward(fixture).GoldGrantId)));

            common.currentNodeId = "tampered.detached.read";
            Assert.That(prepared.CommonCandidate.currentNodeId,
                Is.EqualTo(F10V7ExplorationCandidate.ExplorationNodeId), "CommonCandidate must clone on every read.");
            ExpeditionSaveData captured = prepared.CommonCandidate;
            captured.maximumHealth += 5;
            captured.currentHealth = Math.Min(captured.maximumHealth, captured.currentHealth + 4);
            captured.maximumEnergy += 6;
            captured.currentEnergy = Math.Min(captured.maximumEnergy, captured.currentEnergy + 3);
            captured.healthPotionCharges += 1;
            string capturedJsonBeforeSeal = JsonUtility.ToJson(captured);

            Assert.That(F10V7ExplorationCandidate.TrySeal(prepared, captured,
                out PinnedProfileCandidateV7 candidate,
                out F10V7ExpeditionReadProjection canonicalProjection, out error), Is.True, error);
            Assert.That(JsonUtility.ToJson(captured), Is.EqualTo(capturedJsonBeforeSeal),
                "Seal must not mutate the captured common object.");
            Assert.That(JsonUtility.ToJson(fixture.Envelope.profile), Is.EqualTo(sourceProfileJson));
            Assert.That(JsonUtility.ToJson(fixture.Envelope.activeExpedition), Is.EqualTo(sourceStateJson));
            Assert.That(fixture.SourceJson, Is.EqualTo(sourceJson));

            ProfileSaveEnvelopeV7 sealedEnvelope = DecodeCandidate(candidate, 2, 2);
            Assert.That(SaveV7CandidateMapper.HasSameProfilePayload(fixture.Envelope.profile,
                sealedEnvelope.profile), Is.True);
            ExpeditionSaveDataV7 sealedState = sealedEnvelope.activeExpedition;
            Assert.That(sealedState.currentNodeId, Is.EqualTo(F10V7ExplorationCandidate.ExplorationNodeId));
            CollectionAssert.AreEqual(fixture.Envelope.activeExpedition.visitedNodeIds, sealedState.visitedNodeIds);
            CollectionAssert.AreEqual(fixture.Envelope.activeExpedition.completedRoomIds, sealedState.completedRoomIds);
            Assert.That(sealedState.completedRoomResults.Length,
                Is.EqualTo(fixture.Envelope.activeExpedition.completedRoomResults.Length));
            Assert.That(sealedState.accumulatedRenown, Is.EqualTo(sourceRenown));
            Assert.That(sealedState.roomEntryCheckpointJson, Is.EqualTo(rawCheckpoint),
                "Pickup keeps the V7 E1 entry checkpoint byte-for-byte.");
            Assert.That(sealedState.inventorySnapshotJson, Is.EqualTo(captured.inventorySnapshotJson));
            Assert.That(sealedState.currentHealth, Is.EqualTo(captured.currentHealth));
            Assert.That(sealedState.currentEnergy, Is.EqualTo(captured.currentEnergy));
            Assert.That(sealedState.maximumHealth, Is.EqualTo(captured.maximumHealth));
            Assert.That(sealedState.maximumEnergy, Is.EqualTo(captured.maximumEnergy));
            Assert.That(sealedState.healthPotionCharges, Is.EqualTo(captured.healthPotionCharges));
            CollectionAssert.Contains(sealedState.claimedRewardIds, PriorClaimId);
            CollectionAssert.Contains(sealedState.claimedRewardIds, ResolveCacheReward(fixture).GoldGrantId);

            ExpeditionInventorySnapshot inventory = JsonUtility.FromJson<ExpeditionInventorySnapshot>(sealedState.inventorySnapshotJson);
            Assert.That(inventory.transactions.Count(transaction => transaction != null &&
                string.Equals(transaction.transactionId, prepared.CacheOutcome.TransactionId.ToString(),
                    StringComparison.Ordinal)), Is.EqualTo(1));
            Assert.That(canonicalProjection, Is.Not.Null);
            Assert.That(canonicalProjection.SourceStateV7.currentNodeId,
                Is.EqualTo(F10V7ExplorationCandidate.ExplorationNodeId));
            Assert.That(canonicalProjection.SourceStateV7.roomEntryCheckpointJson,
                Is.EqualTo(rawCheckpoint));
        }

        [Test]
        public void OptionalUncollectedCacheCanExitForOneRoomRenownAndGuardianCheckpointUsesCapture()
        {
            Fixture fixture = CreateFixture();
            int sourceGold = fixture.Run.Inventory.Gold;
            int sourceRenown = fixture.Envelope.activeExpedition.accumulatedRenown;
            string sourceInventoryJson = fixture.Envelope.activeExpedition.inventorySnapshotJson;

            Assert.That(F10V7ExplorationCandidate.TryPrepareAdvanceToGuardian(fixture.SourceJson,
                fixture.Projection, fixture.Run, fixture.Registry,
                out F10V7ExplorationCandidate.Prepared prepared, out string error), Is.True, error);
            Assert.That(prepared.CacheOutcome, Is.Null);
            Assert.That(prepared.ResultId, Is.EqualTo("room-result.v1:" +
                ExpeditionRoomIdentity.ForNode(fixture.Run.RunId, F10V7ExplorationCandidate.ExplorationNodeId)));
            Assert.That(prepared.ResultJson, Is.EqualTo(ExpectedResultJson(fixture.Run)));
            Assert.That(prepared.CandidateRun.Inventory.Gold, Is.EqualTo(sourceGold),
                "Leaving E1 does not award cache gold.");

            ExpeditionSaveData captured = prepared.CommonCandidate;
            captured.maximumHealth += 7;
            captured.currentHealth = Math.Min(captured.maximumHealth, captured.currentHealth + 8);
            captured.maximumEnergy += 4;
            captured.currentEnergy = Math.Min(captured.maximumEnergy, captured.currentEnergy + 5);
            captured.healthPotionCharges += 1;
            string capturedJsonBeforeSeal = JsonUtility.ToJson(captured);

            Assert.That(F10V7ExplorationCandidate.TrySeal(prepared, captured,
                out PinnedProfileCandidateV7 candidate,
                out F10V7ExpeditionReadProjection canonicalProjection, out error), Is.True, error);
            Assert.That(JsonUtility.ToJson(captured), Is.EqualTo(capturedJsonBeforeSeal));
            ProfileSaveEnvelopeV7 sealedEnvelope = DecodeCandidate(candidate, 2, 2);
            ExpeditionSaveDataV7 sealedState = sealedEnvelope.activeExpedition;
            Assert.That(sealedState.currentNodeId, Is.EqualTo(F10V7ExplorationCandidate.GuardianNodeId));
            Assert.That(sealedState.completedRoomIds.Count(id =>
                id == F10V7ExplorationCandidate.ExplorationNodeId), Is.EqualTo(1));
            Assert.That(sealedState.completedRoomResults.Count(result => result != null &&
                result.roomNodeId == F10V7ExplorationCandidate.ExplorationNodeId), Is.EqualTo(1));
            Assert.That(sealedState.completedRoomResults.Last().resultId, Is.EqualTo(prepared.ResultId));
            Assert.That(sealedState.completedRoomResults.Last().resultJson, Is.EqualTo(prepared.ResultJson));
            Assert.That(sealedState.accumulatedRenown, Is.EqualTo(sourceRenown + 3));
            Assert.That(sealedState.inventorySnapshotJson, Is.EqualTo(sourceInventoryJson));
            Assert.That(sealedState.encounterPlanPin.entry.nodeId,
                Is.EqualTo(F10V7ExplorationCandidate.GuardianNodeId));
            Assert.That(canonicalProjection.SourceStateV7.currentNodeId,
                Is.EqualTo(F10V7ExplorationCandidate.GuardianNodeId));

            Assert.That(SaveV7JsonCodec.TryDecodeCheckpoint(Encoding.UTF8.GetBytes(
                    sealedState.roomEntryCheckpointJson), out ExpeditionRoomCheckpointSaveDataV7 checkpoint,
                out SaveV7Error checkpointError), Is.True, checkpointError.Message);
            Assert.That(checkpoint.roomNodeId, Is.EqualTo(F10V7ExplorationCandidate.GuardianNodeId));
            Assert.That(checkpoint.encounterEntry.nodeId, Is.EqualTo(F10V7ExplorationCandidate.GuardianNodeId));
            Assert.That(checkpoint.encounterEntry.resolvedPlanSha256,
                Is.EqualTo(sealedState.encounterPlanPin.entry.resolvedPlanSha256));
            Assert.That(checkpoint.inventorySnapshotJson, Is.EqualTo(sealedState.inventorySnapshotJson));
            Assert.That(checkpoint.maximumHealth, Is.EqualTo(captured.maximumHealth));
            Assert.That(checkpoint.currentHealth, Is.EqualTo(captured.currentHealth));
            Assert.That(checkpoint.maximumEnergy, Is.EqualTo(captured.maximumEnergy));
            Assert.That(checkpoint.currentEnergy, Is.EqualTo(captured.currentEnergy));
            Assert.That(checkpoint.healthPotionCharges, Is.EqualTo(captured.healthPotionCharges));
            Assert.That(checkpoint.accumulatedRenown, Is.EqualTo(sealedState.accumulatedRenown));
            CollectionAssert.AreEqual(sealedState.claimedRewardIds, checkpoint.claimedRewardIds);
            CollectionAssert.Contains(sealedState.claimedRewardIds, PriorClaimId);
            CollectionAssert.Contains(sealedState.claimedRewardIds,
                ResolveRoomClaim(fixture));
            CollectionAssert.DoesNotContain(sealedState.claimedRewardIds,
                ResolveCacheReward(fixture).GoldGrantId);
            Assert.That(SaveV7CandidateMapper.HasSameProfilePayload(fixture.Envelope.profile,
                sealedEnvelope.profile), Is.True);
        }

        [Test]
        public void AdvancePreservesAPreviouslyDurableCacheAndRejectsPickupReplay()
        {
            Fixture fixture = CreateFixture();
            Assert.That(F10V7ExplorationCandidate.TryPrepareCachePickup(fixture.SourceJson,
                fixture.Projection, fixture.Run, fixture.Registry,
                out F10V7ExplorationCandidate.Prepared pickup, out string error), Is.True, error);
            Assert.That(F10V7ExplorationCandidate.TrySeal(pickup, pickup.CommonCandidate,
                out PinnedProfileCandidateV7 pickupCandidate, out _, out error), Is.True, error);
            ProfileSaveEnvelopeV7 pickedEnvelope = DecodeCandidate(pickupCandidate, 2, 2);
            string pickedJson = Encoding.UTF8.GetString(SaveV7JsonCodec.EncodeProfile(pickedEnvelope));
            Assert.That(F10V7ExpeditionReadProjector.TryCreateCurrent(pickedEnvelope,
                fixture.Run.Inventory.Catalog, fixture.Registry,
                out F10V7ExpeditionReadProjection pickedProjection, out SaveV7Error projectionError),
                Is.True, projectionError.Message);

            Assert.That(F10V7ExplorationCandidate.TryPrepareCachePickup(pickedJson,
                pickedProjection, pickup.CandidateRun, fixture.Registry, out _, out _), Is.False,
                "An already durable pickup is not prepared a second time.");
            Assert.That(F10V7ExplorationCandidate.TryPrepareAdvanceToGuardian(pickedJson,
                pickedProjection, pickup.CandidateRun, fixture.Registry,
                out F10V7ExplorationCandidate.Prepared advance, out error), Is.True, error);
            Assert.That(advance.CacheOutcome, Is.Null);
            Assert.That(advance.CandidateRun.Inventory.Gold, Is.EqualTo(pickup.CandidateRun.Inventory.Gold));
            CollectionAssert.Contains(advance.CommonCandidate.claimedRewardIds,
                ResolveCacheReward(fixture).GoldGrantId);
            Assert.That(F10V7ExplorationCandidate.TrySeal(advance, advance.CommonCandidate,
                out PinnedProfileCandidateV7 advanceCandidate, out _, out error), Is.True, error);
            ProfileSaveEnvelopeV7 advancedEnvelope = DecodeCandidate(advanceCandidate, 3, 3);
            Assert.That(advancedEnvelope.activeExpedition.accumulatedRenown,
                Is.EqualTo(pickedEnvelope.activeExpedition.accumulatedRenown + 3));
            CollectionAssert.Contains(advancedEnvelope.activeExpedition.claimedRewardIds,
                ResolveCacheReward(fixture).GoldGrantId);
            CollectionAssert.Contains(advancedEnvelope.activeExpedition.claimedRewardIds,
                ResolveRoomClaim(fixture));
            ExpeditionInventorySnapshot inventory = JsonUtility.FromJson<ExpeditionInventorySnapshot>(
                advancedEnvelope.activeExpedition.inventorySnapshotJson);
            Assert.That(inventory.transactions.Count(transaction => transaction != null &&
                transaction.transactionId == pickup.CacheOutcome.TransactionId.ToString()), Is.EqualTo(1));
        }

        [TestCase(false, TestName = "LiveInventorySurvivesRoomExit")]
        [TestCase(true, TestName = "LiveInventorySurvivesCachePickup")]
        public void PreparationKeepsDetachedLiveInventoryChangesBeyondTheDurableBaseline(bool pickup)
        {
            Fixture fixture = CreateFixture();
            string durableSourceJson = fixture.SourceJson;
            string durableInventoryJson = fixture.Envelope.activeExpedition.inventorySnapshotJson;
            var earlierTransaction = new TransactionId(Guid.ParseExact("f10e1000000000000000000000000001", "N"));
            Assert.That(fixture.Run.Inventory.TryAddGold(7, earlierTransaction).Succeeded, Is.True);
            string liveInventoryJson = JsonUtility.ToJson(fixture.Run.Inventory.CreateSnapshot());
            Assert.That(liveInventoryJson, Is.Not.EqualTo(durableInventoryJson));
            int liveGold = fixture.Run.Inventory.Gold;
            F10V7ExplorationCandidate.Prepared prepared;
            string error;
            bool success = pickup
                ? F10V7ExplorationCandidate.TryPrepareCachePickup(fixture.SourceJson, fixture.Projection,
                    fixture.Run, fixture.Registry, out prepared, out error)
                : F10V7ExplorationCandidate.TryPrepareAdvanceToGuardian(fixture.SourceJson, fixture.Projection,
                    fixture.Run, fixture.Registry, out prepared, out error);
            Assert.That(success, Is.True, error);
            Assert.That(prepared.CandidateRun, Is.Not.SameAs(fixture.Run));
            Assert.That(prepared.CandidateRun.Inventory, Is.Not.SameAs(fixture.Run.Inventory));
            Assert.That(prepared.CandidateRun.Inventory.Gold,
                Is.EqualTo(liveGold + (pickup ? ResolveCacheReward(fixture).Gold : 0)));
            Assert.That(prepared.CandidateRun.Inventory.CreateSnapshot().transactions.Any(value =>
                value != null && value.transactionId == earlierTransaction.ToString()), Is.True);
            Assert.That(JsonUtility.ToJson(fixture.Run.Inventory.CreateSnapshot()), Is.EqualTo(liveInventoryJson));
            Assert.That(fixture.SourceJson, Is.EqualTo(durableSourceJson));
            Assert.That(fixture.Envelope.activeExpedition.inventorySnapshotJson, Is.EqualTo(durableInventoryJson));
            Assert.That(F10V7ExplorationCandidate.TrySeal(prepared, prepared.CommonCandidate,
                out PinnedProfileCandidateV7 candidate, out F10V7ExpeditionReadProjection projection,
                out error), Is.True, error);
            ProfileSaveEnvelopeV7 sealedEnvelope = DecodeCandidate(candidate, 2, 2);
            string expectedInventory = JsonUtility.ToJson(prepared.CandidateRun.Inventory.CreateSnapshot());
            Assert.That(sealedEnvelope.activeExpedition.inventorySnapshotJson, Is.EqualTo(expectedInventory));
            Assert.That(projection.CompositionReadOnlyView.inventorySnapshotJson, Is.EqualTo(expectedInventory));
            if (pickup)
                Assert.That(sealedEnvelope.activeExpedition.roomEntryCheckpointJson,
                    Is.EqualTo(fixture.Envelope.activeExpedition.roomEntryCheckpointJson));
            else
            {
                var checkpoint = JsonUtility.FromJson<ExpeditionRoomCheckpointSaveDataV7>(
                    sealedEnvelope.activeExpedition.roomEntryCheckpointJson);
                Assert.That(checkpoint.inventorySnapshotJson, Is.EqualTo(expectedInventory));
            }
        }

        [TestCase(false, TestName = "RoomExitRejectsLostOrAlteredDurableTransaction")]
        [TestCase(true, TestName = "CachePickupRejectsLostOrAlteredDurableTransaction")]
        public void PreparationRejectsLostOrAlteredDurableTransactions(bool pickup)
        {
            Fixture original = CreateFixture();
            var durableTransaction = new TransactionId(Guid.ParseExact("f10e1000000000000000000000000002", "N"));
            Fixture durable = RewriteSource(original, state =>
            {
                ExpeditionInventory inventory = ExpeditionInventory.Restore(original.Run.Inventory.Catalog,
                    JsonUtility.FromJson<ExpeditionInventorySnapshot>(state.inventorySnapshotJson));
                Assert.That(inventory.TryAddGold(7, durableTransaction).Succeeded, Is.True);
                state.inventorySnapshotJson = JsonUtility.ToJson(inventory.CreateSnapshot());
            });
            ExpeditionInventory alteredInventory = ExpeditionInventory.Restore(original.Run.Inventory.Catalog,
                original.Run.Inventory.CreateSnapshot());
            Assert.That(alteredInventory.TryAddGold(8, durableTransaction).Succeeded, Is.True);
            ExpeditionRunConfiguration alteredRun = original.Run.WithInventory(alteredInventory);
            foreach (ExpeditionRunConfiguration staleRun in new[] { original.Run, alteredRun })
            {
                F10V7ExplorationCandidate.Prepared rejected;
                string error;
                bool success = pickup
                    ? F10V7ExplorationCandidate.TryPrepareCachePickup(durable.SourceJson, durable.Projection,
                        staleRun, durable.Registry, out rejected, out error)
                    : F10V7ExplorationCandidate.TryPrepareAdvanceToGuardian(durable.SourceJson, durable.Projection,
                        staleRun, durable.Registry, out rejected, out error);
                Assert.That(success, Is.False, "A durable transaction cannot disappear or change during preparation.");
                Assert.That(rejected, Is.Null);
                StringAssert.Contains("transaction", error.ToLowerInvariant());
            }
        }

        [Test]
        public void PartialCacheAndRoomPaymentStatesAreRejected()
        {
            Fixture fixture = CreateFixture();
            ExpeditionExplorationCacheReward cacheReward = ResolveCacheReward(fixture);
            TransactionId cacheTransactionId = ApplicationBootstrapper.CreateF10CacheTransactionId(
                cacheReward.GoldGrantId);

            Fixture claimWithoutTransaction = RewriteSource(fixture, state =>
            {
                state.claimedRewardIds = state.claimedRewardIds.Concat(new[] { cacheReward.GoldGrantId })
                    .OrderBy(id => id, StringComparer.Ordinal).ToArray();
            });
            Assert.That(F10V7ExplorationCandidate.TryPrepareAdvanceToGuardian(
                claimWithoutTransaction.SourceJson, claimWithoutTransaction.Projection,
                claimWithoutTransaction.Run, claimWithoutTransaction.Registry, out _, out _), Is.False);
            Assert.That(F10V7ExplorationCandidate.TryPrepareCachePickup(
                claimWithoutTransaction.SourceJson, claimWithoutTransaction.Projection,
                claimWithoutTransaction.Run, claimWithoutTransaction.Registry, out _, out _), Is.False);

            Fixture transactionWithoutClaim = RewriteSource(fixture, state =>
            {
                ExpeditionInventory inventory = ExpeditionInventory.Restore(fixture.Run.Inventory.Catalog,
                    JsonUtility.FromJson<ExpeditionInventorySnapshot>(state.inventorySnapshotJson));
                InventoryOperationOutcome outcome = inventory.TryAddGold(cacheReward.Gold,
                    cacheTransactionId);
                Assert.That(outcome.Succeeded, Is.True);
                state.inventorySnapshotJson = JsonUtility.ToJson(inventory.CreateSnapshot());
            });
            Assert.That(F10V7ExplorationCandidate.TryPrepareAdvanceToGuardian(
                transactionWithoutClaim.SourceJson, transactionWithoutClaim.Projection,
                transactionWithoutClaim.Run, transactionWithoutClaim.Registry, out _, out _), Is.False);

            Fixture mismatchedCacheTransaction = RewriteSource(fixture, state =>
            {
                ExpeditionInventory inventory = ExpeditionInventory.Restore(fixture.Run.Inventory.Catalog,
                    JsonUtility.FromJson<ExpeditionInventorySnapshot>(state.inventorySnapshotJson));
                InventoryOperationOutcome outcome = inventory.TryAddGold(cacheReward.Gold + 1,
                    cacheTransactionId);
                Assert.That(outcome.Succeeded, Is.True);
                state.inventorySnapshotJson = JsonUtility.ToJson(inventory.CreateSnapshot());
                state.claimedRewardIds = state.claimedRewardIds.Concat(new[] { cacheReward.GoldGrantId })
                    .OrderBy(id => id, StringComparer.Ordinal).ToArray();
            });
            Assert.That(F10V7ExplorationCandidate.TryPrepareAdvanceToGuardian(
                mismatchedCacheTransaction.SourceJson, mismatchedCacheTransaction.Projection,
                mismatchedCacheTransaction.Run, mismatchedCacheTransaction.Registry, out _, out _), Is.False);

            string roomClaim = ResolveRoomClaim(fixture);
            Fixture roomAlreadyPaid = RewriteSource(fixture, state =>
            {
                state.claimedRewardIds = state.claimedRewardIds.Concat(new[] { roomClaim })
                    .OrderBy(id => id, StringComparer.Ordinal).ToArray();
            });
            Assert.That(F10V7ExplorationCandidate.TryPrepareAdvanceToGuardian(
                roomAlreadyPaid.SourceJson, roomAlreadyPaid.Projection,
                roomAlreadyPaid.Run, roomAlreadyPaid.Registry, out _, out _), Is.False);
        }

        [Test]
        public void SealRejectsInventoryAndUnrelatedCapturedFieldDrift()
        {
            Fixture fixture = CreateFixture();
            Assert.That(F10V7ExplorationCandidate.TryPrepareCachePickup(fixture.SourceJson,
                fixture.Projection, fixture.Run, fixture.Registry,
                out F10V7ExplorationCandidate.Prepared unrelated, out string error), Is.True, error);
            ExpeditionSaveData changedClaim = unrelated.CommonCandidate;
            changedClaim.claimedRewardIds = changedClaim.claimedRewardIds.Concat(new[] { "claim.forged" }).ToArray();
            Assert.That(F10V7ExplorationCandidate.TrySeal(unrelated, changedClaim,
                out PinnedProfileCandidateV7 rejected, out _, out _), Is.False);
            Assert.That(rejected, Is.Null);

            Assert.That(F10V7ExplorationCandidate.TryPrepareCachePickup(fixture.SourceJson,
                fixture.Projection, fixture.Run, fixture.Registry,
                out F10V7ExplorationCandidate.Prepared changedInventory, out error), Is.True, error);
            InventoryOperationOutcome extra = changedInventory.CandidateRun.Inventory.TryAddGold(1,
                TransactionId.New());
            Assert.That(extra.Succeeded, Is.True);
            Assert.That(F10V7ExplorationCandidate.TrySeal(changedInventory,
                changedInventory.CommonCandidate, out rejected, out _, out _), Is.False);
            Assert.That(rejected, Is.Null);
        }

        [Test]
        public void MalformedForeignRunRegistryProjectionAndWrongCacheAnchorAreRejected()
        {
            Fixture fixture = CreateFixture();
            Assert.That(F10V7ExplorationCandidate.TryPrepareAdvanceToGuardian("{broken",
                fixture.Projection, fixture.Run, fixture.Registry, out _, out _), Is.False);

            ExpeditionRunConfiguration foreignRun = GetFixture<ExpeditionRunConfiguration>(
                "CreateRun", 0x61f0au);
            Assert.That(F10V7ExplorationCandidate.TryPrepareAdvanceToGuardian(fixture.SourceJson,
                fixture.Projection, foreignRun, fixture.Registry, out _, out _), Is.False);

            EncounterCatalogManifest otherManifest = CreateManifest(fixture.Run, 2,
                F10V7ExplorationCandidate.CacheId);
            EncounterCatalogRegistryV1 otherRegistry = CreateRegistry(otherManifest);
            Assert.That(F10V7ExplorationCandidate.TryPrepareAdvanceToGuardian(fixture.SourceJson,
                fixture.Projection, fixture.Run, otherRegistry, out _, out _), Is.False);

            Fixture otherProjection = CreateFixture(cacheAnchorId: "anchor.foreign");
            Assert.That(F10V7ExplorationCandidate.TryPrepareAdvanceToGuardian(fixture.SourceJson,
                otherProjection.Projection, fixture.Run, fixture.Registry, out _, out _), Is.False);

            Fixture wrongAnchor = CreateFixture(cacheAnchorId: "anchor.foreign");
            Assert.That(F10V7ExplorationCandidate.TryPrepareCachePickup(wrongAnchor.SourceJson,
                wrongAnchor.Projection, wrongAnchor.Run, wrongAnchor.Registry, out _, out _), Is.False);
            Assert.That(F10V7ExplorationCandidate.TryPrepareAdvanceToGuardian(wrongAnchor.SourceJson,
                wrongAnchor.Projection, wrongAnchor.Run, wrongAnchor.Registry, out _, out _), Is.False);
        }

        private static Fixture CreateFixture(string[] pacts = null, int catalogRevision = 1,
            string cacheAnchorId = F10V7ExplorationCandidate.CacheId)
        {
            ExpeditionRunConfiguration run = GetFixture<ExpeditionRunConfiguration>("CreateRun", 0x61f09u);
            string[] pactIds = (pacts ?? Array.Empty<string>()).OrderBy(id => id, StringComparer.Ordinal).ToArray();
            EncounterCatalogManifest manifest = CreateManifest(run, catalogRevision, cacheAnchorId);
            EncounterCatalogRegistryV1 registry = CreateRegistry(manifest);
            var plans = new List<ResolvedEncounterPlanV1>();
            foreach (ExpeditionRouteNode node in run.Route.Nodes)
            {
                Assert.That(EncounterPlanResolverV1.TryResolve(manifest, run, node.NodeId, pactIds,
                    out ResolvedEncounterPlanV1 plan, out EncounterPlanResolutionErrorV1 resolveError),
                    Is.True, resolveError.Message);
                plans.Add(plan);
            }
            EncounterPlanPinV1 pin = EncounterPlanPinV1.Capture(manifest, run, plans,
                F10V7ExplorationCandidate.ExplorationNodeId);
            string[] visited = { "sample.tutorial", "sample.patio.combat", F10V7ExplorationCandidate.ExplorationNodeId };
            string[] completed = { "sample.tutorial", "sample.patio.combat" };
            ExpeditionSaveDataV7 state = new ExpeditionSaveDataV7
            {
                runId = run.RunId.ToString(),
                seed = run.Seed,
                generationVersion = run.Route.GenerationVersion,
                contentVersion = 7,
                classId = run.ClassId,
                raceId = run.RaceId,
                selectedSkillIds = run.SkillIds.ToArray(),
                startingEquipmentInstanceIds = run.StartingEquipmentInstanceIds.Select(id => id.ToString()).ToArray(),
                routeSnapshotJson = run.Route.CanonicalForm,
                currentNodeId = F10V7ExplorationCandidate.ExplorationNodeId,
                visitedNodeIds = visited,
                completedRoomIds = completed,
                completedRoomResults = completed.Select(nodeId => new ExpeditionRoomCompletionSaveDataV7
                {
                    roomNodeId = nodeId,
                    resultId = "room-result.v1:" + ExpeditionRoomIdentity.ForNode(run.RunId, nodeId),
                    resultJson = "{}"
                }).ToArray(),
                inventorySnapshotJson = JsonUtility.ToJson(run.Inventory.CreateSnapshot()),
                maximumHealth = run.StartingHealth,
                currentHealth = run.StartingHealth - 12,
                maximumEnergy = run.StartingEnergy,
                currentEnergy = run.StartingEnergy - 8,
                healthPotionCharges = 0,
                frozenPermanentUpgrades = new ExpeditionPermanentUpgradeSnapshotSaveDataV7
                {
                    healthUpgradeLevel = run.HealthUpgradeLevel,
                    energyUpgradeLevel = run.EnergyUpgradeLevel,
                    additionalPotionUpgradeLevel = run.AdditionalPotionUpgradeLevel
                },
                hasFrozenPermanentUpgrades = true,
                accumulatedRenown = 11,
                pactIds = pactIds,
                fortuneOfferBookSnapshot = SaveV7CandidateMapper.ToV7(
                    new FortuneOfferBook(run.Route.GenerationVersion, run.Seed, run.RaceId).CreateSnapshot()),
                collectedItemIds = Array.Empty<string>(),
                claimedRewardIds = new[] { PriorClaimId },
                encounterPlanPin = SaveV7CandidateMapper.ToPinDto(pin)
            };
            ProfileSaveDataV7 profile = SaveV7CandidateMapper.ToV7(ProfileSaveData.CreateNewProfile());
            profile.processedSettlementRunIds = new[] { "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa" };
            PinnedProfileCandidateV7 initial = SaveV7CandidateMapper.Prepare(profile, state, pin);
            ProfileSaveEnvelopeV7 envelope = initial.CreateEnvelope(1, 1,
                "2026-11-28T00:00:00.0000000Z");
            string sourceJson = Encoding.UTF8.GetString(SaveV7JsonCodec.EncodeProfile(envelope));
            Assert.That(SaveV7JsonCodec.TryDecodeProfile(Encoding.UTF8.GetBytes(sourceJson),
                out ProfileSaveEnvelopeV7 authenticated, out SaveV7Error decodeError), Is.True,
                decodeError.Message);
            Assert.That(F10V7ExpeditionReadProjector.TryCreateCurrent(authenticated,
                run.Inventory.Catalog, registry, out F10V7ExpeditionReadProjection projection,
                out decodeError), Is.True, decodeError.Message);
            return new Fixture(run, manifest, registry, authenticated, sourceJson, projection);
        }

        private static Fixture RewriteSource(Fixture source, Action<ExpeditionSaveDataV7> mutate)
        {
            ExpeditionSaveDataV7 state = SaveV7Clone.Clone(source.Envelope.activeExpedition);
            mutate(state);
            Assert.That(SaveV7CandidateMapper.TryToDomainPin(state.encounterPlanPin,
                out EncounterPlanPinV1 pin, out SaveV7Error pinError), Is.True, pinError.Message);
            PinnedProfileCandidateV7 rewritten = SaveV7CandidateMapper.Prepare(
                source.Envelope.profile, state, pin);
            ProfileSaveEnvelopeV7 envelope = rewritten.CreateEnvelope(source.Envelope.generation,
                source.Envelope.sequence, source.Envelope.savedAtUtc);
            string sourceJson = Encoding.UTF8.GetString(SaveV7JsonCodec.EncodeProfile(envelope));
            Assert.That(SaveV7JsonCodec.TryDecodeProfile(Encoding.UTF8.GetBytes(sourceJson),
                out ProfileSaveEnvelopeV7 authenticated, out SaveV7Error decodeError), Is.True,
                decodeError.Message);
            Assert.That(F10V7ExpeditionReadProjector.TryCreateCurrent(authenticated,
                source.Run.Inventory.Catalog, source.Registry,
                out F10V7ExpeditionReadProjection projection, out decodeError), Is.True,
                decodeError.Message);
            ExpeditionInventory rewrittenInventory = ExpeditionInventory.Restore(source.Run.Inventory.Catalog,
                JsonUtility.FromJson<ExpeditionInventorySnapshot>(authenticated.activeExpedition.inventorySnapshotJson));
            return new Fixture(source.Run.WithInventory(rewrittenInventory), source.Manifest, source.Registry, authenticated,
                sourceJson, projection);
        }

        private static EncounterCatalogManifest CreateManifest(ExpeditionRunConfiguration run,
            int revision, string cacheAnchorId)
        {
            var descriptors = new List<EncounterCatalogDescriptor>();
            EncounterCatalogDescriptor roomC1 = Descriptor("room.patio.c1", EncounterCatalogDescriptorKind.Room, 'a');
            EncounterCatalogDescriptor enemyC1 = Descriptor("enemy.f10.c1", EncounterCatalogDescriptorKind.Enemy, 'b');
            EncounterCatalogDescriptor roomE1 = Descriptor("room.patio.e1", EncounterCatalogDescriptorKind.Room, 'c');
            EncounterCatalogDescriptor cache = Descriptor(F10V7ExplorationCandidate.CacheId,
                EncounterCatalogDescriptorKind.Cache, 'd');
            EncounterCatalogDescriptor roomGuardian = Descriptor("room.patio.guardian",
                EncounterCatalogDescriptorKind.Room, 'e');
            EncounterCatalogDescriptor enemyGuardian = Descriptor("enemy.f10.guardian",
                EncounterCatalogDescriptorKind.Enemy, 'f');
            descriptors.AddRange(new[] { roomC1, enemyC1, roomE1, cache, roomGuardian, enemyGuardian });

            EncounterCatalogDescriptorRef c1RoomRef = Ref(roomC1);
            EncounterCatalogDescriptorRef c1EnemyRef = Ref(enemyC1);
            EncounterCatalogDescriptorRef e1RoomRef = Ref(roomE1);
            EncounterCatalogDescriptorRef cacheRef = Ref(cache);
            EncounterCatalogDescriptorRef guardianRoomRef = Ref(roomGuardian);
            EncounterCatalogDescriptorRef guardianEnemyRef = Ref(enemyGuardian);

            EncounterCatalogSpawn c1Spawn = Spawn("spawn.f10.c1", "enemy.f10.c1", c1EnemyRef,
                "anchor.f10.c1", ExpeditionEncounterRewardEnemyKind.Normal);
            EncounterCatalogSpawn guardianSpawn = Spawn("spawn.f10.guardian", "enemy.f10.guardian",
                guardianEnemyRef, "anchor.f10.guardian", ExpeditionEncounterRewardEnemyKind.Guardian);
            EncounterCatalogVariant c1Variant = Variant("variant.f10.c1.fixture", c1RoomRef,
                new[] { Wave("wave.f10.c1", c1Spawn) }, null);
            EncounterCatalogCache e1Cache = Cache(F10V7ExplorationCandidate.CacheId,
                cacheRef, cacheAnchorId);
            EncounterCatalogVariant e1Variant = Variant("variant.f10.e1.fixture", e1RoomRef,
                Array.Empty<EncounterCatalogWave>(), e1Cache);
            EncounterCatalogVariant guardianVariant = Variant("variant.f10.guardian.fixture",
                guardianRoomRef, new[] { Wave("wave.f10.guardian", guardianSpawn) }, null);

            EncounterCatalogDefinition c1Definition = Definition("encounter.f10.c1.fixture", c1Variant);
            EncounterCatalogDefinition e1Definition = Definition("encounter.f10.e1.fixture", e1Variant);
            EncounterCatalogDefinition guardianDefinition = Definition("encounter.f10.guardian.fixture", guardianVariant);
            var definitions = new[] { c1Definition, e1Definition, guardianDefinition };
            var bindings = new List<EncounterCatalogBinding>();
            foreach (ExpeditionRouteNode node in run.Route.Nodes)
            {
                EncounterCatalogBindingMode mode;
                string encounterId = null;
                int definitionRevision = 0;
                switch (node.Kind)
                {
                    case ExpeditionRouteNodeKind.Tutorial:
                    case ExpeditionRouteNodeKind.SafeExtraction:
                        mode = EncounterCatalogBindingMode.None;
                        break;
                    case ExpeditionRouteNodeKind.Combat:
                        mode = EncounterCatalogBindingMode.Encounter;
                        encounterId = c1Definition.EncounterId;
                        definitionRevision = 1;
                        break;
                    case ExpeditionRouteNodeKind.Exploration:
                        mode = EncounterCatalogBindingMode.Encounter;
                        encounterId = e1Definition.EncounterId;
                        definitionRevision = 1;
                        break;
                    case ExpeditionRouteNodeKind.Guardian:
                        mode = EncounterCatalogBindingMode.Encounter;
                        encounterId = guardianDefinition.EncounterId;
                        definitionRevision = 1;
                        break;
                    default:
                        Assert.Fail("Unexpected route node kind in E1 fixture: " + node.Kind);
                        return null;
                }
                Assert.That(EncounterCatalogFactoryV1.TryCreateBinding(run.Route.GenerationVersion,
                    node.TemplateId, node.Kind, mode, encounterId, definitionRevision,
                    out EncounterCatalogBinding binding, out EncounterCatalogError bindingError),
                    Is.True, bindingError.Message);
                bindings.Add(binding);
            }

            Assert.That(EncounterCatalogFactoryV1.TryCreateManifest(1, "catalog.f10-e1-fixture",
                revision, "encounter-spawn.v1", EncounterPlanResolverV1.SupportedResolverId,
                EncounterPlanResolverV1.SupportedResolverRevision,
                new[] { run.Route.GenerationVersion }, descriptors, bindings, definitions,
                out EncounterCatalogManifest manifest, out EncounterCatalogError manifestError),
                Is.True, manifestError.Message);
            return manifest;
        }

        private static EncounterCatalogDescriptor Descriptor(string id,
            EncounterCatalogDescriptorKind kind, char digestCharacter)
        {
            Assert.That(EncounterCatalogFactoryV1.TryCreateDescriptor(id, 1, kind,
                new string(digestCharacter, 64), out EncounterCatalogDescriptor descriptor,
                out EncounterCatalogError error), Is.True, error.Message);
            return descriptor;
        }

        private static EncounterCatalogDescriptorRef Ref(EncounterCatalogDescriptor descriptor)
        {
            Assert.That(EncounterCatalogFactoryV1.TryCreateDescriptorRef(descriptor.DescriptorId,
                descriptor.Revision, out EncounterCatalogDescriptorRef descriptorRef,
                out EncounterCatalogError error), Is.True, error.Message);
            return descriptorRef;
        }

        private static EncounterCatalogSpawn Spawn(string spawnId, string enemyId,
            EncounterCatalogDescriptorRef enemyRef, string anchor,
            ExpeditionEncounterRewardEnemyKind kind)
        {
            Assert.That(EncounterCatalogFactoryV1.TryCreateSpawn(spawnId, enemyId, enemyRef,
                anchor, kind, 0, out EncounterCatalogSpawn spawn,
                out EncounterCatalogError error), Is.True, error.Message);
            return spawn;
        }

        private static EncounterCatalogWave Wave(string waveId, EncounterCatalogSpawn spawn)
        {
            Assert.That(EncounterCatalogFactoryV1.TryCreateWave(waveId, new[] { spawn },
                out EncounterCatalogWave wave, out EncounterCatalogError error), Is.True, error.Message);
            return wave;
        }

        private static EncounterCatalogCache Cache(string cacheId,
            EncounterCatalogDescriptorRef cacheRef, string anchorId)
        {
            Assert.That(EncounterCatalogFactoryV1.TryCreateCache(cacheId, cacheRef, anchorId,
                out EncounterCatalogCache cache, out EncounterCatalogError error), Is.True, error.Message);
            return cache;
        }

        private static EncounterCatalogVariant Variant(string variantId,
            EncounterCatalogDescriptorRef roomRef, IEnumerable<EncounterCatalogWave> waves,
            EncounterCatalogCache cache)
        {
            Assert.That(EncounterCatalogFactoryV1.TryCreateVariant(variantId,
                Array.Empty<string>(), Array.Empty<string>(), 0, roomRef, waves, cache,
                out EncounterCatalogVariant variant, out EncounterCatalogError error), Is.True,
                error.Message);
            return variant;
        }

        private static EncounterCatalogDefinition Definition(string encounterId,
            EncounterCatalogVariant variant)
        {
            Assert.That(EncounterCatalogFactoryV1.TryCreateDefinition(encounterId, 1,
                new[] { variant }, out EncounterCatalogDefinition definition,
                out EncounterCatalogError error), Is.True, error.Message);
            return definition;
        }

        private static EncounterCatalogRegistryV1 CreateRegistry(EncounterCatalogManifest manifest)
        {
            Assert.That(EncounterCatalogRegistryV1.TryCreate(new[] { manifest },
                out EncounterCatalogRegistryV1 registry, out EncounterCatalogError error), Is.True,
                error.Message);
            return registry;
        }

        private static ExpeditionExplorationCacheReward ResolveCacheReward(Fixture fixture)
        {
            ExpeditionRouteNode node = fixture.Run.Route.Nodes.Single(item =>
                item.NodeId == F10V7ExplorationCandidate.ExplorationNodeId);
            return ApplicationBootstrapper.ResolveF10CacheRewardFromSavedContext(fixture.Run,
                fixture.Projection.CompositionReadOnlyView, node,
                F10V7ExplorationCandidate.CacheId);
        }

        private static string ResolveRoomClaim(Fixture fixture)
        {
            EncounterPlanPinSaveDataV7 pinDto = fixture.Envelope.activeExpedition.encounterPlanPin;
            Assert.That(SaveV7CandidateMapper.TryToDomainPin(pinDto,
                out EncounterPlanPinV1 pin, out SaveV7Error error), Is.True, error.Message);
            Assert.That(EncounterPlanPinRestorerV1.TryRestore(pin, fixture.Run,
                F10V7ExplorationCandidate.ExplorationNodeId, fixture.Registry,
                out ResolvedEncounterPlanV1 plan, out EncounterPlanPinErrorV1 pinError), Is.True,
                pinError.Message);
            ExpeditionRouteNode node = fixture.Run.Route.Nodes.Single(item =>
                item.NodeId == F10V7ExplorationCandidate.ExplorationNodeId);
            ExpeditionEncounterRewardResolution resolution = ExpeditionEncounterRewardPolicy.Resolve(
                new ExpeditionEncounterRewardRequest(fixture.Run.RunId, fixture.Run.Seed,
                    fixture.Run.Route.GenerationVersion, node.NodeId, node.TemplateId, node.SectorId,
                    node.Kind, Array.Empty<ExpeditionEncounterRewardSpawn>(),
                    avaricePactActive: fixture.Envelope.activeExpedition.pactIds.Contains(PactIds.Avarice),
                    vinculoPactActive: false, hasExplorationCache: true,
                    explorationCacheKey: F10V7ExplorationCandidate.CacheId));
            Assert.That(ApplicationBootstrapper.TryCollectF10TechnicalPaymentValues(false, resolution,
                out _, out _, out string[] claims, out string paymentError), Is.True, paymentError);
            return claims.Single();
        }

        private static string ExpectedResultJson(ExpeditionRunConfiguration run)
        {
            RoomInstanceId roomId = ExpeditionRoomIdentity.ForNode(run.RunId,
                F10V7ExplorationCandidate.ExplorationNodeId);
            return "{\"schema\":1,\"outcome\":\"cleared\",\"roomInstanceId\":\"" + roomId +
                "\",\"sourceNodeId\":\"sample.patio.exploration\",\"targetNodeId\":\"sample.patio.guardian\",\"technicalPayment\":\"f10-room.v1\"}";
        }

        private static ProfileSaveEnvelopeV7 DecodeCandidate(PinnedProfileCandidateV7 candidate,
            int generation, long sequence)
        {
            ProfileSaveEnvelopeV7 envelope = candidate.CreateEnvelope(generation, sequence,
                "2026-11-28T00:00:01.0000000Z");
            Assert.That(SaveV7JsonCodec.TryDecodeProfile(SaveV7JsonCodec.EncodeProfile(envelope),
                out ProfileSaveEnvelopeV7 decoded, out SaveV7Error error), Is.True, error.Message);
            return decoded;
        }

        private static T GetFixture<T>(string methodName, params object[] arguments)
        {
            MethodInfo method = typeof(SaveV7AtomicRepositoryTests).GetMethod(methodName,
                BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null, "Existing V7 fixture helper was not found: " + methodName);
            return (T)method.Invoke(null, arguments);
        }

        private sealed class Fixture
        {
            internal Fixture(ExpeditionRunConfiguration run, EncounterCatalogManifest manifest,
                EncounterCatalogRegistryV1 registry, ProfileSaveEnvelopeV7 envelope,
                string sourceJson, F10V7ExpeditionReadProjection projection)
            {
                Run = run;
                Manifest = manifest;
                Registry = registry;
                Envelope = envelope;
                SourceJson = sourceJson;
                Projection = projection;
            }

            internal ExpeditionRunConfiguration Run { get; }
            internal EncounterCatalogManifest Manifest { get; }
            internal EncounterCatalogRegistryV1 Registry { get; }
            internal ProfileSaveEnvelopeV7 Envelope { get; }
            internal string SourceJson { get; }
            internal F10V7ExpeditionReadProjection Projection { get; }
        }
    }
}
#endif
