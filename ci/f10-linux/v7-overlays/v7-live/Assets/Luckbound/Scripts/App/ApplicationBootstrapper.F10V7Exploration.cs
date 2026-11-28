#if UNITY_EDITOR
using System;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Luckbound.Content;
using Luckbound.Core.Expeditions;
using Luckbound.Core.Identifiers;
using Luckbound.Core.Inventory;
using Luckbound.Core.Saves;
using Luckbound.Core.Saves.V7;
using Luckbound.Gameplay.Inventory;
using Luckbound.Gameplay.Movement;
using Luckbound.Gameplay.Rooms;
using UnityEditor;
using UnityEngine;

namespace Luckbound.App
{
    /// <summary>App-owned E1 pickup/exit transactions over the admitted V7 session handle.</summary>
    public sealed partial class ApplicationBootstrapper
    {
        private const string F10V7ExplorationNode = "sample.patio.exploration";
        private const string F10V7ExplorationTemplate = "room.patio.e1";
        private const string F10V7ExplorationCacheId = "cache.exploration";
        private const string F10V7GuardianNode = "sample.patio.guardian";
        private const string F10V7GuardianTemplate = "room.patio.guardian";
        private const string F10V7ExplorationRoomSourcePath =
            "Assets/Resources/Luckbound/Data/Rooms/F10PatioExplorationE1Room.json";
        private const string F10V7ExplorationRoomPrefabPath =
            "Assets/Luckbound/Editor/Diagnostic/F10/F10PatioExplorationE1Diagnostic.prefab";
        private const string F10V7ExplorationCachePrefabPath =
            "Assets/Luckbound/Editor/Diagnostic/F10GoldCache/F10ExplorationGoldCacheDiagnostic.prefab";
        private const string F10V7ExplorationRoomResource =
            "Luckbound/Data/Rooms/F10PatioExplorationE1Room";
        private static readonly UTF8Encoding StrictF10V7ExplorationUtf8 = new UTF8Encoding(false, true);

        private PendingF10V7ExplorationMutation _pendingF10V7ExplorationMutation;

        /// <summary>
        /// Read-only App witness used by the E1 owner to attach to one exact current published room.
        /// This snapshot is not a repository candidate or a publication permit.
        /// </summary>
        internal bool TryValidateF10V7ExplorationAttachment(
            ExpeditionGameplayComposition owner, GameObject verifiedInactiveCachePrefab,
            out F10V7SessionInitializationBinding binding,
            out ExpeditionReadinessCompositionView view,
            out F10V7ExpeditionReadProjection projection,
            out string confirmedJson, out long revision, out string error)
        {
            binding = null;
            view = null;
            projection = null;
            confirmedJson = null;
            revision = 0;
            error = string.Empty;
            try
            {
                if (!Application.isPlaying || !ReferenceEquals(_instance, this) || owner == null ||
                    !owner.isActiveAndEnabled || !owner.IsReady)
                    return FailF10V7Exploration("A live Editor play session and ready composition are required.", out error);

                view = owner.CaptureReadinessCompositionView();
                ExpeditionSessionReadinessRegistration registration = view?.ReadinessRegistration;
                binding = registration?.V7InitializationBinding;
                if (view == null || registration == null || registration.IsDisposed ||
                    !ReferenceEquals(view.Owner, owner) || !ReferenceEquals(view.Application, this) ||
                    !ReferenceEquals(registration.Owner, owner) || !ReferenceEquals(registration.Application, this) ||
                    binding == null || !binding.IsOwnedBy(this, owner) || !binding.IsCurrentFor(this, owner) ||
                    binding.VerifiedPhysicalInputs == null || view.Run == null ||
                    !ReferenceEquals(view.Run, ActiveRun) || ActiveExpedition == null ||
                    HasPendingRoomAdvance || IsRoomAdvanceInFlight ||
                    !TryGetCurrentV7PublishedSnapshot(binding, out projection, out confirmedJson, out revision) ||
                    projection == null || string.IsNullOrWhiteSpace(confirmedJson) ||
                    revision != ActiveExpeditionRevision || !IsCurrentV7PublishedSession(binding, registration, revision) ||
                    !StatesEqual(ActiveExpedition, projection.CompositionReadOnlyView) ||
                    !string.Equals(projection.SourceStateV7?.currentNodeId, F10V7ExplorationNode, StringComparison.Ordinal) ||
                    !string.Equals(projection.CompositionReadOnlyView?.currentNodeId,
                        F10V7ExplorationNode, StringComparison.Ordinal) ||
                    !string.Equals(projection.SourceStateV7?.runId, view.Run.RunId.ToString(), StringComparison.Ordinal))
                    return FailF10V7Exploration("The current App publication is not the exact live V7 Patio E1 run.", out error);

                if (!TryValidateF10V7ReceiptAgainstExactOpening(binding.AdmittedJson,
                        binding.AdmissionRegistry, binding.VerifiedPhysicalInputs,
                        out F10V7VerifiedPhysicalInputs freshInputs, out error)) return false;
                F10V7VerifiedPhysicalInputs.AssetReference cacheAsset;
                F10V7VerifiedPhysicalInputs.AssetReference roomAsset;
                F10V7VerifiedPhysicalInputs.AssetReference roomSourceAsset;
                try
                {
                    cacheAsset = freshInputs.RequireAsset(F10V7ExplorationCachePrefabPath);
                    roomAsset = freshInputs.RequireAsset(F10V7ExplorationRoomPrefabPath);
                    roomSourceAsset = freshInputs.RequireAsset(F10V7ExplorationRoomSourcePath);
                }
                catch (Exception exception)
                { return FailF10V7Exploration("The retained receipt has no exact E1/cache asset identity: " + exception.Message, out error); }

                GameObject exactCachePrefab = cacheAsset.Asset as GameObject;
                if (exactCachePrefab == null || !ReferenceEquals(verifiedInactiveCachePrefab, exactCachePrefab) ||
                    !string.Equals(cacheAsset.AssetPath, F10V7ExplorationCachePrefabPath, StringComparison.Ordinal) ||
                    !string.Equals(AssetDatabase.GetAssetPath(exactCachePrefab), F10V7ExplorationCachePrefabPath,
                        StringComparison.Ordinal) ||
                    !IsF10V7ExplorationInactiveCachePrefab(exactCachePrefab))
                    return FailF10V7Exploration("The inactive cache prefab is not the exact retained E1 receipt asset.", out error);

                if (!TryValidateCurrentF10V7ExplorationPlan(binding, view.Run, projection, out error)) return false;
                if (!TryValidateF10V7ExplorationRoom(view, binding, freshInputs,
                        roomAsset.Asset as GameObject, roomSourceAsset.Asset as TextAsset, out error)) return false;

                ExpeditionRoomActivationRegistration activation = registration.CurrentActivation;
                ExpeditionReadinessTransitionView transition = view.RoomTransitions == null
                    ? null : view.RoomTransitions.CaptureReadinessTransitionView();
                if (activation == null || activation.State != ExpeditionRoomActivationState.Bound ||
                    !string.Equals(activation.NodeId, F10V7ExplorationNode, StringComparison.Ordinal) ||
                    !string.Equals(activation.TemplateId, F10V7ExplorationTemplate, StringComparison.Ordinal) ||
                    !ReferenceEquals(activation.Scope, transition?.ActiveScope) ||
                    !ReferenceEquals(activation.Controller, view.RoomTransitions) ||
                    !ReferenceEquals(activation.PlayerMotor, view.PlayerMotor) ||
                    !ReferenceEquals(activation.ItemCollector, view.ItemCollector) ||
                    transition.IsDisposed || transition.IsTransitioning || transition.HasPreparedTransition ||
                    !string.Equals(transition.ActiveNodeId, F10V7ExplorationNode, StringComparison.Ordinal) ||
                    !string.Equals(transition.ActiveTemplateId, F10V7ExplorationTemplate, StringComparison.Ordinal) ||
                    transition.ActiveScope == null || transition.ActiveScope.IsDisposed ||
                    !transition.ActiveScope.isActiveAndEnabled ||
                    transition.ActiveScope.RoomInstanceId != ExpeditionRoomIdentity.ForNode(view.Run.RunId,
                        F10V7ExplorationNode) || ActiveRoomInstanceId != transition.ActiveScope.RoomInstanceId ||
                    !registration.IsV7InitializationReady(requireCompositionReady: true))
                    return FailF10V7Exploration("The E1 activation, actor, or readiness witness is not the current published scope.", out error);
                return true;
            }
            catch (Exception exception)
            {
                return FailF10V7Exploration("The App could not revalidate the exact E1 attachment: " + exception.Message,
                    out error);
            }
        }

        private bool TryAcquireF10V7ExplorationPauseLease(
            ExpeditionGameplayComposition owner, F10V7SessionInitializationBinding binding,
            ExpeditionSessionReadinessRegistration registration, long expectedRevision,
            out IDisposable lease, out string error)
        {
            lease = null;
            error = string.Empty;
            if (!Application.isPlaying || !ReferenceEquals(_instance, this) ||
                !ReferenceEquals(ApplicationBootstrapper.Instance, this) || owner == null ||
                !owner.isActiveAndEnabled || !owner.IsReady || binding == null || registration == null ||
                registration.IsDisposed || !ReferenceEquals(registration.Owner, owner) ||
                !ReferenceEquals(registration.Application, this) ||
                !ReferenceEquals(registration.V7InitializationBinding, binding) ||
                !binding.IsOwnedBy(this, owner) || !binding.IsCurrentFor(this, owner) ||
                expectedRevision != ActiveExpeditionRevision ||
                !IsCurrentV7PublishedSession(binding, registration, expectedRevision) ||
                !ReferenceEquals(_expeditionSimulationPauseLeaseProviderOwner, owner) ||
                _expeditionSimulationPauseLeaseProvider == null)
            {
                error = "The exact V7 E1 App owner does not have its current simulation pause lease provider.";
                return false;
            }

            try { lease = _expeditionSimulationPauseLeaseProvider(); }
            catch (Exception exception)
            {
                error = "The V7 E1 simulation could not be paused: " + exception.Message;
                return false;
            }
            if (lease != null) return true;
            error = "The V7 E1 simulation pause provider returned no lease.";
            return false;
        }

        private bool TryValidateCurrentF10V7ExplorationPlan(
            F10V7SessionInitializationBinding binding, ExpeditionRunConfiguration run,
            F10V7ExpeditionReadProjection projection, out string error)
        {
            error = string.Empty;
            if (binding == null || run == null || run.Route == null || projection?.SourceStateV7 == null ||
                binding.AdmissionRegistry == null || projection.SourceStateV7.encounterPlanPin == null)
                return FailF10V7Exploration("The current E1 pin, run, and exact registry are required.", out error);
            if (!SaveV7CandidateMapper.TryToDomainPin(projection.SourceStateV7.encounterPlanPin,
                    out EncounterPlanPinV1 pin, out SaveV7Error pinError))
                return FailF10V7Exploration("The current E1 pin is invalid: " +
                    pinError.Code + ": " + pinError.Message, out error);
            if (!EncounterPlanPinRestorerV1.TryRestore(pin, run, F10V7ExplorationNode,
                    binding.AdmissionRegistry, out ResolvedEncounterPlanV1 plan,
                    out EncounterPlanPinErrorV1 restoreError))
                return FailF10V7Exploration("The current E1 pin did not restore from the exact registry: " +
                    restoreError.Code + ": " + restoreError.Message, out error);

            ExpeditionRouteNode[] e1Nodes = run.Route.Nodes.Where(node => node != null &&
                string.Equals(node.NodeId, F10V7ExplorationNode, StringComparison.Ordinal)).ToArray();
            ExpeditionRouteNode[] guardianNodes = run.Route.Nodes.Where(node => node != null &&
                string.Equals(node.NodeId, F10V7GuardianNode, StringComparison.Ordinal)).ToArray();
            ExpeditionRouteConnection[] outgoing = run.Route.Connections.Where(connection => connection != null &&
                string.Equals(connection.FromNodeId, F10V7ExplorationNode, StringComparison.Ordinal)).ToArray();
            EncounterPlanNodeBindingV1 e1Binding = pin?.Bindings?.SingleOrDefault(row =>
                string.Equals(row.NodeId, F10V7ExplorationNode, StringComparison.Ordinal));
            EncounterCatalogCache cache = plan?.SelectedVariant?.Cache;
            EncounterCatalogDescriptor[] cacheDescriptors = plan?.UsedDescriptors?.Where(row => row != null &&
                row.Kind == EncounterCatalogDescriptorKind.Cache &&
                string.Equals(row.DescriptorId, F10V7ExplorationCacheId, StringComparison.Ordinal) &&
                row.Revision == 1).ToArray() ?? Array.Empty<EncounterCatalogDescriptor>();
            if (plan == null || plan.Mode != EncounterCatalogBindingMode.Encounter ||
                !string.Equals(plan.NodeId, F10V7ExplorationNode, StringComparison.Ordinal) ||
                !string.Equals(plan.TemplateId, F10V7ExplorationTemplate, StringComparison.Ordinal) ||
                plan.NodeKind != ExpeditionRouteNodeKind.Exploration || plan.RunId != run.RunId ||
                plan.Seed != run.Seed || plan.GenerationVersion != run.Route.GenerationVersion ||
                plan.RoomInstanceId != ExpeditionRoomIdentity.ForNode(run.RunId, F10V7ExplorationNode) ||
                plan.SelectedVariant == null || plan.SelectedVariant.Waves == null ||
                plan.SelectedVariant.Waves.Count != 0 || plan.SelectedVariant.RoomDescriptorRef == null ||
                !string.Equals(plan.SelectedVariant.RoomDescriptorRef.DescriptorId,
                    F10V7ExplorationTemplate, StringComparison.Ordinal) ||
                plan.SelectedVariant.RoomDescriptorRef.Revision != 1 || cache == null ||
                !string.Equals(cache.CacheId, F10V7ExplorationCacheId, StringComparison.Ordinal) ||
                !string.Equals(cache.AnchorId, F10V7ExplorationCacheId, StringComparison.Ordinal) ||
                cache.CacheDescriptorRef == null ||
                !string.Equals(cache.CacheDescriptorRef.DescriptorId, F10V7ExplorationCacheId, StringComparison.Ordinal) ||
                cache.CacheDescriptorRef.Revision != 1 || cacheDescriptors.Length != 1 || e1Nodes.Length != 1 ||
                e1Nodes[0].Kind != ExpeditionRouteNodeKind.Exploration ||
                !string.Equals(e1Nodes[0].TemplateId, F10V7ExplorationTemplate, StringComparison.Ordinal) ||
                !string.Equals(e1Nodes[0].SectorId, "patio", StringComparison.Ordinal) ||
                guardianNodes.Length != 1 || guardianNodes[0].Kind != ExpeditionRouteNodeKind.Guardian ||
                !string.Equals(guardianNodes[0].TemplateId, F10V7GuardianTemplate, StringComparison.Ordinal) ||
                !string.Equals(guardianNodes[0].SectorId, "patio", StringComparison.Ordinal) ||
                outgoing.Length != 1 || outgoing[0].IsOptionalBranch ||
                !string.Equals(outgoing[0].ToNodeId, F10V7GuardianNode, StringComparison.Ordinal) ||
                pin.Entry == null || !string.Equals(pin.Entry.NodeId, F10V7ExplorationNode, StringComparison.Ordinal) ||
                e1Binding == null || !string.Equals(pin.Entry.ResolvedPlanSha256,
                    e1Binding.ResolvedPlanSha256, StringComparison.Ordinal) ||
                !string.Equals(e1Binding.VariantId, plan.VariantId, StringComparison.Ordinal) ||
                e1Binding.RoomInstanceId != plan.RoomInstanceId ||
                e1Binding.GenerationVersion != plan.GenerationVersion ||
                !string.Equals(e1Binding.ResolvedPlanSha256,
                    ResolvedEncounterPlanCanonicalV1.ComputeSha256(plan), StringComparison.Ordinal))
                return FailF10V7Exploration("The current pin does not describe the exact E1 cache/anchor and sole Guardian edge.", out error);
            return true;
        }

        private bool TryValidateF10V7ExplorationRoom(ExpeditionReadinessCompositionView view,
            F10V7SessionInitializationBinding binding, F10V7VerifiedPhysicalInputs inputs,
            GameObject exactRoomPrefab, TextAsset exactRoomSource, out string error)
        {
            error = string.Empty;
            ExpeditionReadinessTransitionView transition = view?.RoomTransitions == null
                ? null : view.RoomTransitions.CaptureReadinessTransitionView();
            RoomLifetimeScope scope = transition?.ActiveScope;
            if (view == null || binding == null || inputs == null || exactRoomPrefab == null ||
                exactRoomSource == null || transition == null || scope == null ||
                !string.Equals(AssetDatabase.GetAssetPath(exactRoomPrefab),
                    F10V7ExplorationRoomPrefabPath, StringComparison.Ordinal) ||
                !string.Equals(AssetDatabase.GetAssetPath(exactRoomSource),
                    F10V7ExplorationRoomSourcePath, StringComparison.Ordinal) ||
                !string.Equals(transition.ActiveNodeId, F10V7ExplorationNode, StringComparison.Ordinal) ||
                !string.Equals(transition.ActiveTemplateId, F10V7ExplorationTemplate, StringComparison.Ordinal) ||
                scope.IsDisposed || !scope.isActiveAndEnabled || !ReferenceEquals(transition.ActiveRoomRoot, scope.gameObject))
                return FailF10V7Exploration("The active room has no exact current E1 scope and retained source assets.", out error);

            RoomTemplatePrefab2D[] rooms = scope.GetComponentsInChildren<RoomTemplatePrefab2D>(true);
            if (rooms.Length != 1 || rooms[0] == null || !rooms[0].isActiveAndEnabled ||
                EditorUtility.IsPersistent(rooms[0].gameObject) ||
                !ReferenceEquals(rooms[0].SourceDefinition, exactRoomSource) ||
                !ReferenceEquals(rooms[0].transform, scope.transform) && !rooms[0].transform.IsChildOf(scope.transform) ||
                !view.RoomTransitions.TryGetActiveRoomPrefabSource(scope, rooms[0], out GameObject sourcePrefab) ||
                !ReferenceEquals(sourcePrefab, exactRoomPrefab))
                return FailF10V7Exploration("The active E1 room is not instantiated from the exact receipt prefab/source pair.", out error);

            TextAsset canonical = Resources.Load<TextAsset>(F10V7ExplorationRoomResource);
            if (canonical == null || !ReferenceEquals(canonical, exactRoomSource) ||
                !string.Equals(rooms[0].SourceDefinition.text, canonical.text, StringComparison.Ordinal))
                return FailF10V7Exploration("The live E1 source differs from the retained canonical room definition.", out error);

            RoomTemplateData data;
            try { data = RoomTemplateJsonLoader.Load(exactRoomSource.text); }
            catch (Exception exception)
            { return FailF10V7Exploration("The exact E1 source could not be loaded: " + exception.Message, out error); }
            RoomPositionMarkerData[] markerDefinitions = data?.markers?.Where(row => row != null &&
                string.Equals(row.id, F10V7ExplorationCacheId, StringComparison.Ordinal)).ToArray();
            RoomPositionMarker2D[] markers = scope.GetComponentsInChildren<RoomPositionMarker2D>(true)
                .Where(row => row != null && string.Equals(row.MarkerId, F10V7ExplorationCacheId,
                    StringComparison.Ordinal)).ToArray();
            if (data == null || !string.Equals(data.templateId, F10V7ExplorationTemplate, StringComparison.Ordinal) ||
                markerDefinitions == null || markerDefinitions.Length != 1 ||
                !string.Equals(markerDefinitions[0].kind, "treasure", StringComparison.Ordinal) ||
                markerDefinitions[0].tileX != 21 || markerDefinitions[0].tileY != 8 || markers.Length != 1)
                return FailF10V7Exploration("The retained E1 source does not contain its unique cache marker at the pinned anchor.", out error);

            RoomPositionMarker2D marker = markers[0];
            RoomPositionMarkerData definition = markerDefinitions[0];
            Vector3 expectedPose = rooms[0].transform.TransformPoint(new Vector3(
                (definition.tileX + 0.5f) * data.tileSize, definition.tileY * data.tileSize, 0f));
            if (!marker.isActiveAndEnabled || !marker.gameObject.activeInHierarchy ||
                !string.Equals(marker.Kind, "treasure", StringComparison.Ordinal) ||
                marker.TilePosition != new Vector2Int(21, 8) ||
                !IsDescendantOfF10V7Exploration(marker.transform, rooms[0].transform) ||
                (marker.transform.position - expectedPose).sqrMagnitude > 0.000001f ||
                Quaternion.Angle(marker.transform.rotation, rooms[0].transform.rotation) > 0.001f ||
                marker.GetComponentsInChildren<Collider2D>(true).Length != 0)
                return FailF10V7Exploration("The live E1 cache anchor is moved, duplicated, collider-backed, or inactive.", out error);
            return true;
        }

        private static bool IsF10V7ExplorationInactiveCachePrefab(GameObject prefab)
        {
            if (prefab == null || !string.Equals(prefab.name, "F10ExplorationGoldCacheDiagnostic", StringComparison.Ordinal) ||
                prefab.activeSelf || prefab.activeInHierarchy || !EditorUtility.IsPersistent(prefab) ||
                !PrefabUtility.IsPartOfPrefabAsset(prefab) || prefab.GetComponent<Rigidbody2D>() != null)
                return false;
            ExplorationGoldCachePickup2D[] pickups = prefab.GetComponentsInChildren<ExplorationGoldCachePickup2D>(true);
            Collider2D[] colliders = prefab.GetComponentsInChildren<Collider2D>(true);
            BoxCollider2D box = prefab.GetComponent<BoxCollider2D>();
            return pickups.Length == 1 && ReferenceEquals(pickups[0].gameObject, prefab) &&
                colliders.Length == 1 && ReferenceEquals(colliders[0], box) && box != null &&
                box.enabled && box.isTrigger && box.size == Vector2.one && !pickups[0].HasPendingContact;
        }

        private static bool IsDescendantOfF10V7Exploration(Transform candidate, Transform root) =>
            candidate != null && root != null && (ReferenceEquals(candidate, root) || candidate.IsChildOf(root));

        internal async Task<ExpeditionMutationCommitResult<InventoryOperationOutcome>>
            CollectF10V7ExplorationCacheAsync(ExpeditionGameplayComposition owner,
                ExplorationGoldCacheContact contact)
        {
            PendingF10V7ExplorationMutation pending = _pendingF10V7ExplorationMutation;
            if (pending != null)
            {
                if (!pending.IsCachePickup || !ReferenceEquals(pending.Owner, owner) ||
                    !ReferenceEquals(pending.Contact, contact))
                    return CachePendingResult(pending, "Another exact E1 mutation owns the App gate; this contact was not substituted.");
                await ExecuteF10V7ExplorationPendingAsync(pending);
                return CacheResult(pending);
            }

            bool acquiredGate = false;
            bool retainedGate = false;
            try
            {
                await _profileMutationGate.WaitAsync();
                acquiredGate = true;
                if (_pendingF10V7ExplorationMutation != null)
                    return CachePendingResult(_pendingF10V7ExplorationMutation,
                        "An exact E1 mutation was retained while this contact waited for the App gate.");
                if (!TryPrepareF10V7ExplorationCachePending(owner, contact,
                        out pending, out string error))
                {
                    contact?.Pickup?.ReleaseRejectedContact(contact);
                    return new ExpeditionMutationCommitResult<InventoryOperationOutcome>(null, false, false, error);
                }

                // A verified durable replay is acknowledged without preparing or committing a second reward.
                if (pending.DurableCacheReplay)
                {
                    try
                    {
                        contact.Pickup.gameObject.SetActive(false);
                        pending.SimulationPauseLease?.Dispose();
                        pending.SimulationPauseLease = null;
                        return new ExpeditionMutationCommitResult<InventoryOperationOutcome>(pending.CacheOutcome,
                            true, false, "The exact E1 cache claim and successful inventory transaction were already durable; no reward was replayed.");
                    }
                    catch (Exception exception)
                    {
                        try { pending.SimulationPauseLease?.Dispose(); } catch (Exception) { }
                        pending.SimulationPauseLease = null;
                        return new ExpeditionMutationCommitResult<InventoryOperationOutcome>(pending.CacheOutcome,
                            true, true, "The exact claim and transaction remain durable; cache actor acknowledgement can retry without a new reward. " + exception.Message);
                    }
                }

                pending.MutationGateRetained = true;
                _pendingF10V7ExplorationMutation = pending;
                retainedGate = true;
                acquiredGate = false;
                await ExecuteF10V7ExplorationPendingAsync(pending);
                return CacheResult(pending);
            }
            catch (Exception exception)
            {
                if (pending != null && ReferenceEquals(_pendingF10V7ExplorationMutation, pending))
                {
                    pending.RepositoryPending = pending.RepositoryPending || pending.RepositoryConfirmed;
                    pending.LastMessage = "The exact E1 cache candidate remains retained after an App exception: " + exception.Message;
                    retainedGate = pending.MutationGateRetained;
                    return CacheResult(pending);
                }
                contact?.Pickup?.ReleaseRejectedContact(contact);
                return new ExpeditionMutationCommitResult<InventoryOperationOutcome>(null, false, false,
                    "The E1 cache attempt failed before its exact candidate was retained: " + exception.Message);
            }
            finally
            {
                if (acquiredGate && !retainedGate) _profileMutationGate.Release();
            }
        }

        internal async Task<ExpeditionEncounterAdvanceOutcome> CommitF10V7ExplorationAdvanceAsync(
            ExpeditionGameplayComposition owner, F10V7ExplorationCoordinator coordinator)
        {
            PendingF10V7ExplorationMutation pending = _pendingF10V7ExplorationMutation;
            if (pending != null)
            {
                if (pending.IsCachePickup || !ReferenceEquals(pending.Owner, owner) ||
                    !ReferenceEquals(pending.Coordinator, coordinator) ||
                    !coordinator.TryGetAcceptedObservationForApp(this, owner, out F10ObjectiveObservation retained) ||
                    !ReferenceEquals(retained, pending.Observation))
                    return AdvancePendingResult(pending,
                        "A cache transaction or different genuine E1 handoff owns the retained App gate.");
                await ExecuteF10V7ExplorationPendingAsync(pending);
                return AdvanceResult(pending);
            }

            bool acquiredGate = false;
            bool retainedGate = false;
            try
            {
                await _profileMutationGate.WaitAsync();
                acquiredGate = true;
                if (_pendingF10V7ExplorationMutation != null)
                    return AdvancePendingResult(_pendingF10V7ExplorationMutation,
                        "An exact E1 mutation was retained while this handoff waited for the App gate.");
                if (!TryPrepareF10V7ExplorationAdvancePending(owner, coordinator,
                        out pending, out string error))
                    return ExpeditionEncounterAdvanceOutcome.Failure(false, error);

                pending.MutationGateRetained = true;
                _pendingF10V7ExplorationMutation = pending;
                retainedGate = true;
                acquiredGate = false;
                await ExecuteF10V7ExplorationPendingAsync(pending);
                return AdvanceResult(pending);
            }
            catch (Exception exception)
            {
                if (pending != null && ReferenceEquals(_pendingF10V7ExplorationMutation, pending))
                {
                    pending.RepositoryPending = pending.RepositoryPending || pending.RepositoryConfirmed;
                    pending.LastMessage = "The exact E1 exit candidate remains retained after an App exception: " + exception.Message;
                    retainedGate = pending.MutationGateRetained;
                    return AdvanceResult(pending);
                }
                return ExpeditionEncounterAdvanceOutcome.Failure(false,
                    "The E1 exit failed before retaining its exact App candidate: " + exception.Message);
            }
            finally
            {
                if (acquiredGate && !retainedGate) _profileMutationGate.Release();
            }
        }

        private bool TryPrepareF10V7ExplorationCachePending(ExpeditionGameplayComposition owner,
            ExplorationGoldCacheContact contact, out PendingF10V7ExplorationMutation pending, out string error)
        {
            pending = null;
            error = string.Empty;
            IDisposable lease = null;
            try
            {
                F10V7ExplorationCoordinator coordinator = owner == null
                    ? null : owner.GetComponent<F10V7ExplorationCoordinator>();
                if (contact == null || contact.Pickup == null || coordinator == null ||
                    coordinator.CacheBinding == null ||
                    !ReferenceEquals(coordinator.CacheBinding.PendingContact, contact) ||
                    !ReferenceEquals(coordinator.CacheBinding.Pickup, contact.Pickup) ||
                    !contact.Pickup.IsPendingContactCurrent(contact))
                    return FailF10V7Exploration("Only the exact live sensor contact retained by this E1 owner can enter the V7 cache transaction.", out error);

                GameObject cachePrefab = coordinator.RetainedInactiveCachePrefab;
                if (!TryValidateF10V7ExplorationAttachment(owner, cachePrefab,
                        out F10V7SessionInitializationBinding binding,
                        out ExpeditionReadinessCompositionView view,
                        out F10V7ExpeditionReadProjection projection,
                        out string sourceJson, out long revision, out error)) return false;
                ExpeditionSessionReadinessRegistration registration = view.ReadinessRegistration;
                ExpeditionRoomActivationRegistration activation = registration.CurrentActivation;
                RoomEncounterRuntimeContext context = coordinator.Context;
                Collider2D exactPlayerCollider = contact.PlayerCollider;
                if (context == null || !ReferenceEquals(context, activation.Context) ||
                    !ReferenceEquals(context.Scope, contact.Scope) || !ReferenceEquals(context.Player, view.PlayerMotor) ||
                    !ReferenceEquals(context.Controller, view.RoomTransitions) ||
                    !ReferenceEquals(context, activation.Context) ||
                    !string.Equals(context.NodeId, F10V7ExplorationNode, StringComparison.Ordinal) ||
                    !string.Equals(context.TemplateId, F10V7ExplorationTemplate, StringComparison.Ordinal) ||
                    contact.ActivationGeneration != context.ActivationGeneration ||
                    contact.RoomInstanceId != context.RoomInstanceId ||
                    !ReferenceEquals(contact.Player, view.PlayerMotor) || exactPlayerCollider == null ||
                    !exactPlayerCollider.isActiveAndEnabled ||
                    !ReferenceEquals(exactPlayerCollider.GetComponentInParent<PlayerMotor2D>(), view.PlayerMotor) ||
                    !ReferenceEquals(contact.PlayerCollider.attachedRigidbody, view.PlayerMotor.GetComponent<Rigidbody2D>()) ||
                    !ReferenceEquals(contact.Pickup.transform.parent, contact.Scope.transform) ||
                    contact.Marker == null || contact.Marker.GetComponentsInChildren<Collider2D>(true).Length != 0 ||
                    !ReferenceEquals(cachePrefab,
                        binding.VerifiedPhysicalInputs.RequireAsset(F10V7ExplorationCachePrefabPath).Asset) ||
                    !ReferenceEquals(_expeditionSimulationPauseLeaseProviderOwner, owner) ||
                    _expeditionSimulationPauseLeaseProvider == null)
                    return FailF10V7Exploration("The contact does not match the exact current E1 actor, scope, marker, activation, and measured prefab.", out error);

                // Physical contact is proven before the pause lease. The exact identity is retained after pause;
                // the sensor's live-contact predicate is intentionally not rerun while time is stopped.
                registration = view.ReadinessRegistration;
                ExpeditionRunConfiguration sourceRun = view.Run;
                if (!TryResolveF10V7CachePolicy(sourceRun, projection, contact.CacheId,
                        out ExpeditionExplorationCacheReward reward, out string rewardError))
                    return FailF10V7Exploration(rewardError, out error);

                TransactionId transactionId = CreateF10CacheTransactionId(reward.GoldGrantId);
                ExpeditionInventorySnapshot sourceInventory = sourceRun.Inventory.CreateSnapshot();
                bool hasClaim = (projection.SourceStateV7.claimedRewardIds ?? Array.Empty<string>())
                    .Contains(reward.GoldGrantId, StringComparer.Ordinal);
                bool transactionPresent = sourceInventory.transactions != null &&
                    sourceInventory.transactions.Any(row => row != null &&
                        string.Equals(row.transactionId, transactionId.ToString(), StringComparison.Ordinal));
                bool exactTransaction = HasSuccessfulF10CacheTransaction(sourceInventory, transactionId, reward.Gold);
                if (hasClaim && transactionPresent && exactTransaction)
                {
                    pending = new PendingF10V7ExplorationMutation(owner, binding, registration, sourceRun,
                        projection, sourceJson, revision, context.Scope, activation, view.PlayerMotor,
                        view.ItemCollector, lease, contact, coordinator, null, null, null, null, null, null)
                    {
                        DurableCacheReplay = true,
                        CacheOutcome = new InventoryOperationOutcome(transactionId,
                            InventoryOperationStatus.Succeeded, null, "currency.gold", wasReplay: true),
                        LastMessage = "The exact cache grant and transaction are already durable."
                    };
                    lease = null;
                    return true;
                }
                if (hasClaim || transactionPresent || exactTransaction)
                    return FailF10V7Exploration("The saved cache claim and deterministic inventory transaction are partial or inconsistent.", out error);

                if (!TryAcquireF10V7ExplorationPauseLease(owner, binding, registration, revision,
                        out lease, out error)) return false;
                if (!TryValidateF10V7ExplorationAttachment(owner, cachePrefab,
                        out F10V7SessionInitializationBinding pausedBinding,
                        out ExpeditionReadinessCompositionView pausedView,
                        out F10V7ExpeditionReadProjection pausedProjection,
                        out string pausedJson, out long pausedRevision, out error)) return false;
                if (!ReferenceEquals(binding, pausedBinding) ||
                    !ReferenceEquals(registration, pausedView.ReadinessRegistration) ||
                    !ReferenceEquals(projection, pausedProjection) || !ReferenceEquals(sourceRun, pausedView.Run) ||
                    !string.Equals(sourceJson, pausedJson, StringComparison.Ordinal) || revision != pausedRevision ||
                    !ReferenceEquals(activation, registration.CurrentActivation) ||
                    !ReferenceEquals(context.Scope, registration.CurrentActivation?.Scope))
                    return FailF10V7Exploration("The exact E1 source tuple changed while its simulation pause lease was acquired.", out error);
                view = pausedView;

                if (!F10V7ExplorationCandidate.TryPrepareCachePickup(sourceJson, projection,
                        sourceRun, binding.AdmissionRegistry,
                        out F10V7ExplorationCandidate.Prepared prepared, out error)) return false;
                ExpeditionSaveData candidateCommon = prepared.CommonCandidate;
                if (!owner.TryPrepareF10V7ExplorationCachePublication(binding, sourceRun,
                        prepared.CandidateRun, candidateCommon, revision,
                        out ExpeditionReadinessPreparedPublication publication,
                        out ExpeditionSaveData capturedCommon, out error)) return false;
                if (!F10V7ExplorationCandidate.TrySeal(prepared, capturedCommon,
                        out PinnedProfileCandidateV7 candidate,
                        out F10V7ExpeditionReadProjection sealedProjection, out error)) return false;
                if (candidate == null || sealedProjection == null ||
                    !StatesEqual(capturedCommon, sealedProjection.CompositionReadOnlyView) ||
                    !string.Equals(sealedProjection.SourceStateV7?.currentNodeId,
                        F10V7ExplorationNode, StringComparison.Ordinal) ||
                    !string.Equals(sealedProjection.SourceStateV7?.roomEntryCheckpointJson,
                        projection.SourceStateV7?.roomEntryCheckpointJson, StringComparison.Ordinal))
                    return FailF10V7Exploration("The sealed cache candidate changed its exact E1 checkpoint or binder state.", out error);

                pending = new PendingF10V7ExplorationMutation(owner, binding, registration, sourceRun,
                    projection, sourceJson, revision, context.Scope, activation, view.PlayerMotor,
                    view.ItemCollector, lease, contact, coordinator, null, prepared, candidate,
                    publication, capturedCommon, sealedProjection)
                {
                    CacheOutcome = prepared.CacheOutcome,
                    LastMessage = "The exact physical E1 cache candidate is prepared for its one V7 session commit."
                };
                lease = null;
                return true;
            }
            catch (Exception exception)
            {
                return FailF10V7Exploration("The exact E1 cache candidate could not be prepared: " + exception.Message, out error);
            }
            finally
            {
                if (lease != null)
                {
                    try { lease.Dispose(); }
                    catch (Exception exception)
                    {
                        error = string.IsNullOrEmpty(error) ? "The pre-write simulation lease cleanup failed: " + exception.Message :
                            error + " The simulation lease cleanup also failed: " + exception.Message;
                    }
                }
            }
        }

        private bool TryPrepareF10V7ExplorationAdvancePending(ExpeditionGameplayComposition owner,
            F10V7ExplorationCoordinator coordinator, out PendingF10V7ExplorationMutation pending,
            out string error)
        {
            pending = null;
            error = string.Empty;
            IDisposable lease = null;
            ExpeditionRoomTransitionController.PreparedRoomTransition preparedTransition = null;
            try
            {
                if (owner == null || coordinator == null ||
                    !ReferenceEquals(owner.GetComponent<F10V7ExplorationCoordinator>(), coordinator) ||
                    !coordinator.TryGetAcceptedObservationForApp(this, owner, out F10ObjectiveObservation observation))
                    return FailF10V7Exploration("The exact E1 coordinator has no synchronously accepted real exit observation.", out error);
                RoomEncounterRuntimeContext context = coordinator.Context;
                GameObject cachePrefab = null;
                ExpeditionReadinessCompositionView initialView = owner.CaptureReadinessCompositionView();
                F10V7SessionInitializationBinding initialBinding = initialView?.ReadinessRegistration?.V7InitializationBinding;
                cachePrefab = initialBinding?.VerifiedPhysicalInputs?.RequireAsset(F10V7ExplorationCachePrefabPath).Asset as GameObject;
                if (!TryValidateF10V7ExplorationAttachment(owner, cachePrefab,
                        out F10V7SessionInitializationBinding binding,
                        out ExpeditionReadinessCompositionView view,
                        out F10V7ExpeditionReadProjection projection,
                        out string sourceJson, out long revision, out error)) return false;

                ExpeditionSessionReadinessRegistration registration = view.ReadinessRegistration;
                ExpeditionRoomActivationRegistration activation = registration.CurrentActivation;
                if (context == null || observation == null ||
                    observation.Kind != F10ObjectiveObservationKind.ExplorationExitTouched ||
                    observation.RunId != view.Run.RunId ||
                    !string.Equals(observation.NodeId, F10V7ExplorationNode, StringComparison.Ordinal) ||
                    !string.Equals(observation.TemplateId, F10V7ExplorationTemplate, StringComparison.Ordinal) ||
                    observation.RoomInstanceId != context.RoomInstanceId ||
                    !ReferenceEquals(observation.Scope, context.Scope) ||
                    !ReferenceEquals(observation.Controller, context.Controller) ||
                    !ReferenceEquals(observation.Player, context.Player) ||
                    observation.ActivationGeneration != context.ActivationGeneration ||
                    !ReferenceEquals(context, activation.Context) ||
                    !ReferenceEquals(activation.Scope, context.Scope) ||
                    !ReferenceEquals(context.Player, view.PlayerMotor) ||
                    !ReferenceEquals(context.Controller, view.RoomTransitions))
                    return FailF10V7Exploration("The retained handoff does not belong to the current exact E1 driver/context/scope.", out error);

                F10V7ExplorationGoldCacheBinding2D cacheBinding = coordinator.CacheBinding;
                if (cacheBinding != null && (cacheBinding.IsRequestInFlight || cacheBinding.HasRetainedContact ||
                    cacheBinding.Pickup != null && cacheBinding.Pickup.HasPendingContact))
                    return FailF10V7Exploration("An unresolved exact cache contact/write must settle before the E1 exit can commit.", out error);
                if (!ReferenceEquals(_expeditionSimulationPauseLeaseProviderOwner, owner) ||
                    _expeditionSimulationPauseLeaseProvider == null)
                    return FailF10V7Exploration("The exact E1 composition does not own the simulation pause provider.", out error);
                if (!TryAcquireF10V7ExplorationPauseLease(owner, binding, registration, revision,
                        out lease, out error)) return false;
                if (!TryValidateF10V7ExplorationAttachment(owner, cachePrefab,
                        out binding, out view, out projection, out sourceJson, out revision, out error)) return false;

                ExpeditionRunConfiguration sourceRun = view.Run;
                if (!F10V7ExplorationCandidate.TryPrepareAdvanceToGuardian(sourceJson, projection,
                        sourceRun, binding.AdmissionRegistry,
                        out F10V7ExplorationCandidate.Prepared prepared, out error)) return false;
                ExpeditionSaveData candidateCommon = prepared.CommonCandidate;
                if (!owner.TryPrepareF10V7ExplorationAdvancePublication(binding, sourceRun,
                        prepared.CandidateRun, candidateCommon, revision,
                        out ExpeditionReadinessPreparedPublication publication,
                        out ExpeditionSaveData capturedCommon, out error)) return false;
                if (!F10V7ExplorationCandidate.TrySeal(prepared, capturedCommon,
                        out PinnedProfileCandidateV7 candidate,
                        out F10V7ExpeditionReadProjection sealedProjection, out error)) return false;
                if (candidate == null || sealedProjection == null || publication == null ||
                    !CompleteF10V7GuardianCheckpointBeforeIo(capturedCommon, publication,
                        sealedProjection, out error)) return false;

                ExpeditionSaveData expectedCommon = sealedProjection.CompositionReadOnlyView;
                if (!StatesEqual(capturedCommon, expectedCommon) ||
                    !string.Equals(sealedProjection.SourceStateV7?.currentNodeId,
                        F10V7GuardianNode, StringComparison.Ordinal) ||
                    !string.Equals(sealedProjection.SourceStateV7?.encounterPlanPin?.entry?.nodeId,
                        F10V7GuardianNode, StringComparison.Ordinal))
                    return FailF10V7Exploration("The Guardian checkpoint completion did not equal A's exact sealed projection.", out error);

                if (!view.RoomTransitions.TryPrepareTransition(observation.RoomInstanceId,
                        F10V7GuardianNode, out preparedTransition))
                    return FailF10V7Exploration("A single exact E1-to-Guardian room transition could not be reserved: " +
                        view.RoomTransitions.LastTransitionError, out error);

                pending = new PendingF10V7ExplorationMutation(owner, binding, registration, sourceRun,
                    projection, sourceJson, revision, context.Scope, activation, view.PlayerMotor,
                    view.ItemCollector, lease, null, coordinator, observation, prepared, candidate,
                    publication, capturedCommon, sealedProjection)
                {
                    PreparedTransition = preparedTransition,
                    LastMessage = "The genuine E1 exit, retained actor publication and one Guardian transition are prepared."
                };
                lease = null;
                preparedTransition = null;
                return true;
            }
            catch (Exception exception)
            {
                return FailF10V7Exploration("The E1 exit candidate could not be prepared: " + exception.Message, out error);
            }
            finally
            {
                if (preparedTransition != null)
                {
                    try { if (preparedTransition.IsPending) preparedTransition.Dispose(); }
                    catch (Exception exception)
                    { error = string.IsNullOrEmpty(error) ? "The pre-write Guardian reservation cleanup failed: " + exception.Message : error + " Reservation cleanup failed: " + exception.Message; }
                }
                if (lease != null)
                {
                    try { lease.Dispose(); }
                    catch (Exception exception)
                    { error = string.IsNullOrEmpty(error) ? "The pre-write simulation lease cleanup failed: " + exception.Message : error + " Lease cleanup failed: " + exception.Message; }
                }
            }
        }

        private bool CompleteF10V7GuardianCheckpointBeforeIo(ExpeditionSaveData capturedCommon,
            ExpeditionReadinessPreparedPublication publication,
            F10V7ExpeditionReadProjection sealedProjection, out string error)
        {
            error = string.Empty;
            ExpeditionSaveData expected = sealedProjection?.CompositionReadOnlyView;
            if (capturedCommon == null || publication == null ||
                !ReferenceEquals(publication.CandidateSave, capturedCommon) || expected == null ||
                string.IsNullOrWhiteSpace(expected.roomEntryCheckpointJson))
                return FailF10V7Exploration("The exact captured Guardian candidate or canonical checkpoint is missing.", out error);
            ExpeditionSaveData checkpointOmitted = expected.Clone();
            checkpointOmitted.roomEntryCheckpointJson = null;
            ExpeditionSaveData completed = capturedCommon.Clone();
            completed.roomEntryCheckpointJson = expected.roomEntryCheckpointJson;
            if (!StatesEqual(checkpointOmitted, capturedCommon) || !StatesEqual(completed, expected))
                return FailF10V7Exploration("The Guardian projection differs from its binder candidate outside its single new checkpoint field.", out error);
            capturedCommon.roomEntryCheckpointJson = expected.roomEntryCheckpointJson;
            if (!ReferenceEquals(publication.CandidateSave, capturedCommon) ||
                !StatesEqual(capturedCommon, expected))
                return FailF10V7Exploration("The retained prepared publication did not receive the exact canonical Guardian checkpoint before IO.", out error);
            return true;
        }

        private bool TryResolveF10V7CachePolicy(ExpeditionRunConfiguration run,
            F10V7ExpeditionReadProjection projection, string cacheId,
            out ExpeditionExplorationCacheReward reward, out string error)
        {
            reward = null;
            error = string.Empty;
            if (run == null || projection?.CompositionReadOnlyView == null || run.Route == null ||
                !string.Equals(cacheId, F10V7ExplorationCacheId, StringComparison.Ordinal))
                return FailF10V7Exploration("The exact saved E1 run and cache identity are required for policy resolution.", out error);
            ExpeditionRouteNode[] nodes = run.Route.Nodes.Where(node => node != null &&
                string.Equals(node.NodeId, F10V7ExplorationNode, StringComparison.Ordinal)).ToArray();
            if (nodes.Length != 1) return FailF10V7Exploration("The E1 route node is missing or ambiguous.", out error);
            try
            {
                reward = ResolveF10CacheRewardFromSavedContext(run,
                    projection.CompositionReadOnlyView, nodes[0], cacheId);
            }
            catch (Exception exception)
            { return FailF10V7Exploration("The exact saved E1 cache policy could not be resolved: " + exception.Message, out error); }
            if (reward == null || reward.Gold <= 0 || string.IsNullOrWhiteSpace(reward.GoldGrantId) ||
                !string.Equals(reward.CacheKey, F10V7ExplorationCacheId, StringComparison.Ordinal))
                return FailF10V7Exploration("The exact pinned E1 policy has no valid cache grant.", out error);
            return true;
        }

        private async Task ExecuteF10V7ExplorationPendingAsync(PendingF10V7ExplorationMutation pending)
        {
            if (pending == null || !pending.TryAcquireOperation(out object operationToken))
            {
                if (pending != null) pending.LastMessage = "The exact E1 operation is already committing or reconciling.";
                return;
            }
            try
            {
                if (!IsExactF10V7ExplorationPendingOwner(pending, operationToken, out string ownerError))
                {
                    pending.LastMessage = ownerError;
                    return;
                }

                F10V7SessionCommitResult commit = pending.RepositoryPending || pending.RepositoryConfirmed
                    ? await _saveRepository.RetryF10V7SessionForPreproductionAsync(pending.Binding.SessionHandle)
                    : await _saveRepository.CommitF10V7SessionForPreproductionAsync(
                        pending.Binding.SessionHandle, pending.Candidate);
                pending.CaptureRepositoryResult(commit);

                if (!IsExactF10V7ExplorationPendingOwner(pending, operationToken, out ownerError))
                {
                    pending.LastMessage = "The exact repository result was retained, but the App owner/revision changed: " + ownerError;
                    pending.RepositoryPending = true;
                    return;
                }
                if (commit == null)
                {
                    pending.RepositoryPending = true;
                    pending.LastMessage = "The V7 repository returned no exact result; the same E1 candidate remains pending.";
                    return;
                }
                if (!commit.Persisted)
                {
                    if (commit.Pending || pending.RepositoryPending || pending.RepositoryConfirmed)
                    {
                        pending.RepositoryPending = true;
                        pending.LastMessage = commit.Message;
                        return;
                    }
                    FinishUnwrittenF10V7ExplorationPending(pending, commit.Message);
                    return;
                }
                if (commit.Pending || string.IsNullOrWhiteSpace(commit.ConfirmedJson) ||
                    pending.ConfirmedJson != null && !string.Equals(pending.ConfirmedJson,
                        commit.ConfirmedJson, StringComparison.Ordinal))
                {
                    pending.RepositoryPending = true;
                    pending.LastMessage = "The repository write/readback is uncertain or changed; retry keeps the original candidate.";
                    return;
                }

                pending.ConfirmedJson = commit.ConfirmedJson;
                pending.RepositoryConfirmed = true;
                pending.RepositoryPending = false;
                if (!TryValidateConfirmedF10V7ExplorationCandidate(pending, out string validationError))
                {
                    pending.RepositoryPending = true;
                    pending.LastMessage = "ConfirmedJson was retained but failed exact E1 candidate validation: " + validationError;
                    return;
                }
                pending.Persisted = true;
                if (!TryPromoteConfirmedF10V7ExplorationCandidate(pending, out string promotionError))
                {
                    pending.LastMessage = "The authenticated E1 readback remains retained while App promotion reconciles: " + promotionError;
                    return;
                }

                string targetNode = pending.IsCachePickup ? F10V7ExplorationNode : F10V7GuardianNode;
                bool actorPublished = pending.ActorPublished || IsExactF10V7ExplorationActorPublished(pending);
                string publishError = string.Empty;
                if (!actorPublished && pending.IsCachePickup)
                    actorPublished = pending.Owner.PublishF10V7ExplorationCacheRun(pending.Binding,
                        pending.SourceRun, pending.Publication, pending.ConfirmedJson,
                        pending.ConfirmedProjection, pending.ExpectedRevision,
                        pending.ConfirmedRevision, out publishError);
                else if (!actorPublished)
                    actorPublished = pending.Owner.PublishF10V7ExplorationAdvanceRun(pending.Binding,
                        pending.SourceRun, pending.Publication, pending.ConfirmedJson,
                        pending.ConfirmedProjection, pending.ExpectedRevision,
                        pending.ConfirmedRevision, out publishError);
                if (!actorPublished)
                {
                    pending.LastMessage = "The durable " + targetNode + " candidate remains retained while actor/readiness publication retries: " +
                        publishError;
                    return;
                }
                pending.ActorPublished = true;

                if (pending.IsCachePickup)
                {
                    if (!pending.CacheConsumed)
                    {
                        try
                        {
                            if (pending.Contact.Pickup != null && pending.Contact.Pickup.gameObject != null)
                                pending.Contact.Pickup.gameObject.SetActive(false);
                            pending.CacheConsumed = true;
                        }
                        catch (Exception exception)
                        {
                            pending.LastMessage = "The cache claim is durable and published; exact cache actor acknowledgement remains pending: " + exception.Message;
                            return;
                        }
                    }
                    pending.LastMessage = "The exact E1 cache contact is paid once, read back, published, and consumed.";
                    CompleteF10V7ExplorationPending(pending);
                    pending.Completed = true;
                    return;
                }

                if (!pending.TransitionActivated)
                {
                    if (IsExactF10V7ExplorationGuardianActivation(pending))
                        pending.TransitionActivated = true;
                    else if (pending.PreparedTransition == null || !pending.PreparedTransition.IsPending)
                    {
                        pending.LastMessage = "The durable Guardian candidate remains retained; its one prepared transition was consumed without exact activation and will not replay.";
                        return;
                    }
                    else
                    {
                        bool activated = false;
                        try { activated = pending.TransitionController.TryCommitPreparedTransition(pending.PreparedTransition); }
                        catch (Exception exception)
                        {
                            activated = IsExactF10V7ExplorationGuardianActivation(pending);
                            if (!activated)
                            {
                                pending.LastMessage = "The durable Guardian candidate remains retained after transition activation threw: " + exception.Message;
                                return;
                            }
                        }
                        pending.TransitionActivated = activated && IsExactF10V7ExplorationGuardianActivation(pending);
                    }
                }
                if (!pending.TransitionActivated || !IsExactF10V7ExplorationGuardianActivation(pending))
                {
                    pending.LastMessage = "The exact E1 exit result is durable, but its Guardian scope/readiness is not yet confirmed.";
                    return;
                }
                pending.Activated = true;
                pending.LastMessage = "The real E1 exit paid only its room Renown, was read back and published, then activated Guardian once.";
                CompleteF10V7ExplorationPending(pending);
                pending.Completed = true;
            }
            catch (Exception exception)
            {
                if (pending != null)
                {
                    pending.RepositoryPending = true;
                    pending.LastMessage = "The exact E1 transaction remains retained for explicit retry: " + exception.Message;
                }
            }
            finally { pending.ReleaseOperation(operationToken); }
        }

        private bool IsExactF10V7ExplorationPendingOwner(PendingF10V7ExplorationMutation pending,
            object operationToken, out string error)
        {
            error = string.Empty;
            if (pending == null || !ReferenceEquals(_pendingF10V7ExplorationMutation, pending) ||
                !pending.MutationGateRetained || _profileMutationGate.CurrentCount != 0 ||
                pending.OperationInFlight != 1 || !ReferenceEquals(pending.ActiveOperationToken, operationToken) ||
                pending.SimulationPauseLease == null ||
                !ReferenceEquals(_expeditionSimulationPauseLeaseProviderOwner, pending.Owner) ||
                pending.Owner == null || !pending.Owner.isActiveAndEnabled || !pending.Owner.IsReady ||
                pending.Registration == null || pending.Registration.IsDisposed ||
                !ReferenceEquals(pending.Registration.Owner, pending.Owner) ||
                !ReferenceEquals(pending.Registration.V7InitializationBinding, pending.Binding) ||
                !pending.Binding.IsCurrentFor(this, pending.Owner) ||
                pending.Candidate == null || pending.Publication == null ||
                pending.CandidateRun == null || pending.CandidateCommon == null ||
                pending.Binding.SessionHandle == null)
            {
                error = "The retained E1 transaction no longer owns the exact App gate, lease, owner, and candidate.";
                return false;
            }

            bool exactBase = _f10V7PublishedSession != null &&
                ReferenceEquals(_f10V7PublishedSession.Binding, pending.Binding) &&
                _f10V7PublishedSession.Revision == pending.ExpectedRevision &&
                string.Equals(_f10V7PublishedSession.ConfirmedJson, pending.SourceJson, StringComparison.Ordinal) &&
                ReferenceEquals(_f10V7PublishedSession.Projection, pending.SourceProjection) &&
                ActiveExpeditionRevision == pending.ExpectedRevision &&
                StatesEqual(ActiveExpedition, pending.SourceProjection.CompositionReadOnlyView) &&
                ReferenceEquals(ActiveRun, pending.SourceRun);
            bool exactTarget = pending.RepositoryConfirmed && pending.ConfirmedProjection != null &&
                _f10V7PublishedSession != null && ReferenceEquals(_f10V7PublishedSession.Binding, pending.Binding) &&
                _f10V7PublishedSession.Revision == pending.ConfirmedRevision &&
                string.Equals(_f10V7PublishedSession.ConfirmedJson, pending.ConfirmedJson, StringComparison.Ordinal) &&
                ReferenceEquals(_f10V7PublishedSession.Projection, pending.ConfirmedProjection) &&
                ActiveExpeditionRevision == pending.ConfirmedRevision &&
                StatesEqual(ActiveExpedition, pending.ConfirmedProjection.CompositionReadOnlyView) &&
                ReferenceEquals(ActiveRun, pending.CandidateRun);
            if (!exactBase && !exactTarget)
            {
                error = "The App state is neither the retained exact E1 source nor this transaction's promoted readback.";
                return false;
            }

            if (exactBase && (!IsCurrentV7PublishedSession(pending.Binding, pending.Registration,
                    pending.ExpectedRevision) ||
                !TryGetCurrentV7PublishedSnapshot(pending.Binding,
                    out F10V7ExpeditionReadProjection projection, out string json, out long revision) ||
                !ReferenceEquals(projection, pending.SourceProjection) ||
                !string.Equals(json, pending.SourceJson, StringComparison.Ordinal) ||
                revision != pending.ExpectedRevision))
            {
                error = "The source E1 JSON, projection, or revision changed before the exact write was retained.";
                return false;
            }
            return true;
        }

        private bool TryValidateConfirmedF10V7ExplorationCandidate(
            PendingF10V7ExplorationMutation pending, out string error)
        {
            error = string.Empty;
            try
            {
                if (pending == null || !pending.RepositoryConfirmed || pending.CommitResult == null ||
                    !pending.CommitResult.Persisted || pending.CommitResult.Pending ||
                    !string.Equals(pending.CommitResult.ConfirmedJson, pending.ConfirmedJson, StringComparison.Ordinal) ||
                    !SaveV7JsonCodec.TryDecodeProfile(StrictF10V7ExplorationUtf8.GetBytes(pending.SourceJson),
                        out ProfileSaveEnvelopeV7 source, out SaveV7Error validationError) ||
                    !SaveV7JsonCodec.TryDecodeProfile(StrictF10V7ExplorationUtf8.GetBytes(pending.ConfirmedJson),
                        out ProfileSaveEnvelopeV7 confirmed, out validationError))
                    return FailF10V7Exploration("The exact source and repository-emitted ConfirmedJson are required.", out error);
                if (source == null || confirmed == null || source.activeExpedition == null ||
                    confirmed.activeExpedition == null ||
                    confirmed.generation != checked(source.generation + 1) ||
                    confirmed.sequence != checked(source.sequence + 1) ||
                    !SaveV7CandidateMapper.TryValidateCommit(confirmed, pending.CandidateRun,
                        pending.Binding.AdmissionRegistry, out validationError) ||
                    !SaveV7CandidateMapper.TryValidateTransition(source, null, confirmed, out validationError) ||
                    !SaveV7CandidateMapper.HasSameProfilePayload(source.profile, confirmed.profile))
                    return FailF10V7Exploration(validationError.Code == SaveV7ErrorCode.None
                        ? "The readback is not one exact profile-preserving E1 candidate transition."
                        : validationError.Code + ": " + validationError.Message, out error);

                ProfileSaveEnvelopeV7 expectedCandidate = pending.Candidate.CreateEnvelope(
                    confirmed.generation, confirmed.sequence, confirmed.savedAtUtc);
                string expectedTargetNode = pending.IsCachePickup ? F10V7ExplorationNode : F10V7GuardianNode;
                if (!SaveV7CandidateMapper.HasSameProfilePayload(expectedCandidate.profile, confirmed.profile) ||
                    !string.Equals(JsonUtility.ToJson(expectedCandidate.activeExpedition),
                        JsonUtility.ToJson(confirmed.activeExpedition), StringComparison.Ordinal) ||
                    !string.Equals(confirmed.activeExpedition.currentNodeId, expectedTargetNode, StringComparison.Ordinal))
                    return FailF10V7Exploration("ConfirmedJson differs from the retained full-profile candidate or fixed E1/Guardian target.", out error);

                if (!F10V7ExpeditionReadProjector.TryCreateCurrent(confirmed,
                        pending.Binding.AdmissionItemCatalog, pending.Binding.AdmissionRegistry,
                        out F10V7ExpeditionReadProjection projection, out validationError) ||
                    projection == null || projection.CheckpointAuthorityV7 == null ||
                    !string.Equals(projection.SourceStateV7?.currentNodeId, expectedTargetNode, StringComparison.Ordinal) ||
                    !string.Equals(projection.CheckpointAuthorityV7.roomNodeId, expectedTargetNode, StringComparison.Ordinal) ||
                    !string.Equals(projection.SourceStateV7?.encounterPlanPin?.entry?.nodeId,
                        expectedTargetNode, StringComparison.Ordinal) ||
                    !StatesEqual(projection.CompositionReadOnlyView, pending.CandidateCommon) ||
                    !V7ProjectionsEqual(projection, pending.SealedProjection))
                    return FailF10V7Exploration(validationError.Code == SaveV7ErrorCode.None
                        ? "The authenticated projection/checkpoint differs from A's exact sealed binder candidate."
                        : validationError.Code + ": " + validationError.Message, out error);
                if (pending.ConfirmedProjection == null)
                {
                    pending.ConfirmedProjection = projection;
                    pending.ConfirmedRevision = checked(pending.ExpectedRevision + 1);
                }
                else if (!V7ProjectionsEqual(pending.ConfirmedProjection, projection) ||
                         pending.ConfirmedRevision != checked(pending.ExpectedRevision + 1))
                    return FailF10V7Exploration("The same ConfirmedJson restored to a different V7 target projection.", out error);
                return true;
            }
            catch (Exception exception) when (exception is EncoderFallbackException ||
                exception is ArgumentException || exception is FormatException || exception is OverflowException ||
                exception is InvalidOperationException || exception is SaveV7ValidationException)
            { return FailF10V7Exploration("Exact V7 E1 readback validation failed: " + exception.Message, out error); }
        }

        private bool TryPromoteConfirmedF10V7ExplorationCandidate(
            PendingF10V7ExplorationMutation pending, out string error)
        {
            error = string.Empty;
            if (pending?.ConfirmedProjection == null || pending.ConfirmedRevision != pending.ExpectedRevision + 1 ||
                !pending.RepositoryConfirmed)
                return FailF10V7Exploration("The retained E1 mutation has no exact authenticated readback to promote.", out error);
            F10V7PublishedSession published = _f10V7PublishedSession;
            if (published == null || !ReferenceEquals(published.Binding, pending.Binding))
                return FailF10V7Exploration("The App no longer retains the exact V7 E1 session owner.", out error);
            bool exactBase = published.Revision == pending.ExpectedRevision &&
                string.Equals(published.ConfirmedJson, pending.SourceJson, StringComparison.Ordinal) &&
                ReferenceEquals(published.Projection, pending.SourceProjection) &&
                ActiveExpeditionRevision == pending.ExpectedRevision &&
                StatesEqual(ActiveExpedition, pending.SourceProjection.CompositionReadOnlyView) &&
                ReferenceEquals(ActiveRun, pending.SourceRun);
            bool exactTarget = published.Revision == pending.ConfirmedRevision &&
                string.Equals(published.ConfirmedJson, pending.ConfirmedJson, StringComparison.Ordinal) &&
                ReferenceEquals(published.Projection, pending.ConfirmedProjection) &&
                ActiveExpeditionRevision == pending.ConfirmedRevision &&
                StatesEqual(ActiveExpedition, pending.ConfirmedProjection.CompositionReadOnlyView) &&
                ReferenceEquals(ActiveRun, pending.CandidateRun);
            if (!exactBase && !exactTarget)
                return FailF10V7Exploration("The current App state is neither the exact E1 base nor this readback promotion.", out error);
            if (exactBase && !published.TryPromote(pending.ConfirmedJson,
                    pending.ConfirmedProjection, pending.CandidateRun, pending.ConfirmedRevision))
                return FailF10V7Exploration("The App could not retain the exact E1 JSON, projection, run, and next revision.", out error);
            ActiveRun = pending.CandidateRun;
            _activeExpedition = pending.ConfirmedProjection.CompositionReadOnlyView.Clone();
            _activeExpeditionRevision = pending.ConfirmedRevision;
            try
            {
                pending.Registration.RecordPromotedAdmittedV7Snapshot(
                    pending.ConfirmedJson, pending.ConfirmedProjection, pending.ConfirmedRevision);
            }
            catch (Exception exception)
            { return FailF10V7Exploration("The V7 projection is promoted but readiness reconciliation remains pending: " + exception.Message, out error); }
            pending.Promoted = true;
            return true;
        }

        internal bool IsExactF10V7ExplorationPublicationForComposition(
            F10V7SessionInitializationBinding binding, ExpeditionSessionReadinessRegistration registration,
            ExpeditionRunConfiguration sourceRun, ExpeditionRunConfiguration candidateRun,
            ExpeditionReadinessPreparedPublication publication, string confirmedJson,
            F10V7ExpeditionReadProjection projection, long expectedRevision, long nextRevision)
        {
            PendingF10V7ExplorationMutation pending = _pendingF10V7ExplorationMutation;
            string exactTargetNode = pending?.IsCachePickup == true
                ? F10V7ExplorationNode : F10V7GuardianNode;
            return pending != null && pending.MutationGateRetained && pending.OperationInFlight == 1 &&
                pending.ActiveOperationToken != null && ReferenceEquals(pending.Binding, binding) &&
                ReferenceEquals(pending.Registration, registration) &&
                ReferenceEquals(pending.SourceRun, sourceRun) && ReferenceEquals(pending.CandidateRun, candidateRun) &&
                ReferenceEquals(pending.Publication, publication) && ReferenceEquals(pending.ConfirmedProjection, projection) &&
                string.Equals(pending.ConfirmedJson, confirmedJson, StringComparison.Ordinal) &&
                pending.ExpectedRevision == expectedRevision && pending.ConfirmedRevision == nextRevision &&
                nextRevision == expectedRevision + 1 && pending.RepositoryConfirmed && pending.Promoted &&
                pending.CommitResult != null && pending.CommitResult.Persisted && !pending.CommitResult.Pending &&
                string.Equals(pending.CommitResult.ConfirmedJson, confirmedJson, StringComparison.Ordinal) &&
                string.Equals(projection.SourceStateV7?.currentNodeId, exactTargetNode, StringComparison.Ordinal) &&
                (pending.IsCachePickup
                    ? string.Equals(exactTargetNode, F10V7ExplorationNode, StringComparison.Ordinal)
                    : string.Equals(exactTargetNode, F10V7GuardianNode, StringComparison.Ordinal)) &&
                ReferenceEquals(publication.CandidateSave, pending.CandidateCommon) &&
                StatesEqual(publication.CandidateSave, projection.CompositionReadOnlyView) &&
                TryGetCurrentV7PublishedSnapshot(binding, out F10V7ExpeditionReadProjection currentProjection,
                    out string currentJson, out long currentRevision) &&
                ReferenceEquals(currentProjection, projection) && string.Equals(currentJson, confirmedJson, StringComparison.Ordinal) &&
                currentRevision == nextRevision && ActiveExpeditionRevision == nextRevision &&
                ReferenceEquals(ActiveRun, candidateRun) &&
                StatesEqual(ActiveExpedition, projection.CompositionReadOnlyView) &&
                ReferenceEquals(publication.Registration, registration) &&
                ReferenceEquals(publication.Activation, registration.CurrentActivation) &&
                ReferenceEquals(publication.Run, candidateRun) && publication.PreparedAtRevision == expectedRevision;
        }

        private bool IsExactF10V7ExplorationReadinessPublication(
            PendingF10V7ExplorationMutation pending,
            ExpeditionSessionReadinessRegistration registration,
            ExpeditionReadinessPreparedPublication publication)
        {
            return pending != null && pending.MutationGateRetained && pending.OperationInFlight == 1 &&
                pending.ActiveOperationToken != null && ReferenceEquals(_pendingF10V7ExplorationMutation, pending) &&
                ReferenceEquals(pending.Registration, registration) && ReferenceEquals(pending.Publication, publication) &&
                pending.RepositoryConfirmed && pending.Promoted && pending.ConfirmedProjection != null &&
                pending.CommitResult != null && pending.CommitResult.Persisted && !pending.CommitResult.Pending &&
                string.Equals(pending.CommitResult.ConfirmedJson, pending.ConfirmedJson, StringComparison.Ordinal) &&
                pending.ConfirmedRevision == pending.ExpectedRevision + 1 &&
                ReferenceEquals(publication.CandidateSave, pending.CandidateCommon) &&
                ReferenceEquals(publication.Run, pending.CandidateRun) &&
                ReferenceEquals(publication.Activation, registration.CurrentActivation) &&
                TryGetCurrentV7PublishedSnapshot(pending.Binding,
                    out F10V7ExpeditionReadProjection currentProjection,
                    out string currentJson, out long currentRevision) &&
                ReferenceEquals(currentProjection, pending.ConfirmedProjection) &&
                string.Equals(currentJson, pending.ConfirmedJson, StringComparison.Ordinal) &&
                currentRevision == pending.ConfirmedRevision && currentRevision == ActiveExpeditionRevision &&
                ReferenceEquals(ActiveRun, pending.CandidateRun) &&
                StatesEqual(ActiveExpedition, pending.ConfirmedProjection.CompositionReadOnlyView);
        }

        private bool IsExactF10V7ExplorationActorPublished(PendingF10V7ExplorationMutation pending)
        {
            ExpeditionConfirmedPublicationWitness witness = pending?.Publication?.ConfirmedWitness;
            return pending != null && pending.Promoted && pending.ConfirmedProjection != null &&
                pending.Publication.ActorPublishReturned && witness != null &&
                ReferenceEquals(witness.Application, this) && ReferenceEquals(witness.Owner, pending.Owner) &&
                ReferenceEquals(witness.Run, pending.CandidateRun) &&
                ReferenceEquals(witness.PlayerMotor, pending.Player) &&
                ReferenceEquals(witness.ItemCollector, pending.ItemCollector) &&
                ReferenceEquals(witness.Scope, pending.SourceScope) &&
                string.Equals(witness.NodeId, F10V7ExplorationNode, StringComparison.Ordinal) &&
                witness.Revision == pending.ConfirmedRevision &&
                StatesEqual(witness.ConfirmedExpedition,
                    pending.ConfirmedProjection.CompositionReadOnlyView) &&
                pending.Registration.IsAdmittedV7SnapshotCurrent(pending.Binding,
                    pending.ConfirmedJson, pending.ConfirmedProjection, pending.ConfirmedRevision);
        }

        private bool IsExactF10V7ExplorationGuardianActivation(PendingF10V7ExplorationMutation pending)
        {
            if (pending == null || pending.IsCachePickup || pending.Completed ||
                pending.ConfirmedProjection == null || !pending.ActorPublished || !pending.Promoted ||
                pending.ConfirmedRevision != pending.ExpectedRevision + 1 ||
                !ReferenceEquals(pending.Owner.RoomTransitions, pending.TransitionController) ||
                !ReferenceEquals(ActiveRun, pending.CandidateRun) || ActiveExpeditionRevision != pending.ConfirmedRevision ||
                !TryGetCurrentV7PublishedSnapshot(pending.Binding,
                    out F10V7ExpeditionReadProjection projection, out string json, out long revision) ||
                !ReferenceEquals(projection, pending.ConfirmedProjection) ||
                !string.Equals(json, pending.ConfirmedJson, StringComparison.Ordinal) ||
                revision != pending.ConfirmedRevision ||
                !pending.Registration.IsAdmittedV7SnapshotCurrent(pending.Binding,
                    pending.ConfirmedJson, pending.ConfirmedProjection, pending.ConfirmedRevision)) return false;
            ExpeditionRoomTransitionController transitions = pending.TransitionController;
            ExpeditionRoomActivationRegistration activation = pending.Registration.CurrentActivation;
            RoomInstanceId expectedRoom = ExpeditionRoomIdentity.ForNode(pending.CandidateRun.RunId, F10V7GuardianNode);
            return transitions != null && !transitions.IsDisposed && transitions.CurrentRoomId == expectedRoom &&
                string.Equals(transitions.CurrentNodeId, F10V7GuardianNode, StringComparison.Ordinal) &&
                ActiveRoomInstanceId == expectedRoom && activation != null &&
                activation.State == ExpeditionRoomActivationState.Bound && ReferenceEquals(activation.Controller, transitions) &&
                ReferenceEquals(activation.Scope, transitions.ActiveScope) &&
                string.Equals(activation.NodeId, F10V7GuardianNode, StringComparison.Ordinal) &&
                string.Equals(activation.TemplateId, F10V7GuardianTemplate, StringComparison.Ordinal) &&
                ReferenceEquals(activation.BoundRun, pending.CandidateRun) &&
                pending.Registration.IsV7InitializationReady(requireCompositionReady: true);
        }

        private void FinishUnwrittenF10V7ExplorationPending(
            PendingF10V7ExplorationMutation pending, string message)
        {
            try
            {
                if (pending.PreparedTransition != null && pending.PreparedTransition.IsPending)
                    pending.PreparedTransition.Dispose();
                if (pending.IsCachePickup) pending.Contact?.Pickup?.ReleaseRejectedContact(pending.Contact);
                pending.LastMessage = "The repository rejected the exact E1 candidate before confirming a write: " + message;
                CompleteF10V7ExplorationPending(pending);
                pending.Completed = true;
            }
            catch (Exception exception)
            {
                pending.LastMessage = "The unwritten candidate cleanup failed; its App gate and pause lease remain retained: " + exception.Message;
                pending.RepositoryPending = false;
            }
        }

        private void CompleteF10V7ExplorationPending(PendingF10V7ExplorationMutation pending)
        {
            if (pending == null || !ReferenceEquals(_pendingF10V7ExplorationMutation, pending) ||
                !pending.MutationGateRetained || _profileMutationGate.CurrentCount != 0)
                throw new InvalidOperationException("Only the exact retained E1 operation may release the App gate.");
            pending.SimulationPauseLease?.Dispose();
            pending.SimulationPauseLease = null;
            pending.MutationGateRetained = false;
            _pendingF10V7ExplorationMutation = null;
            _profileMutationGate.Release();
        }

        private void ReleaseF10V7ExplorationLeaseAndGate(PendingF10V7ExplorationMutation pending)
        {
            if (pending == null) return;
            pending.SimulationPauseLease?.Dispose();
            pending.SimulationPauseLease = null;
            pending.MutationGateRetained = false;
            _profileMutationGate.Release();
        }

        private ExpeditionMutationCommitResult<InventoryOperationOutcome> CacheResult(
            PendingF10V7ExplorationMutation pending)
        {
            return new ExpeditionMutationCommitResult<InventoryOperationOutcome>(pending?.CacheOutcome,
                pending != null && pending.Persisted, pending != null && !pending.Completed,
                pending?.LastMessage ?? "The E1 cache transaction is unavailable.");
        }

        private ExpeditionMutationCommitResult<InventoryOperationOutcome> CachePendingResult(
            PendingF10V7ExplorationMutation pending, string message)
        {
            return new ExpeditionMutationCommitResult<InventoryOperationOutcome>(pending?.CacheOutcome,
                false, true, message ?? pending?.LastMessage);
        }

        private ExpeditionEncounterAdvanceOutcome AdvanceResult(PendingF10V7ExplorationMutation pending)
        {
            return new ExpeditionEncounterAdvanceOutcome(pending != null && pending.Persisted,
                pending != null && !pending.Completed, false,
                pending != null && pending.Activated, pending?.LastMessage ?? "The E1 exit is unavailable.");
        }

        private ExpeditionEncounterAdvanceOutcome AdvancePendingResult(
            PendingF10V7ExplorationMutation pending, string message)
        {
            return ExpeditionEncounterAdvanceOutcome.Failure(true,
                message ?? pending?.LastMessage ?? "An exact V7 E1 mutation remains pending.");
        }

        private static bool FailF10V7Exploration(string message, out string error)
        {
            error = message ?? "The exact V7 E1 operation was rejected.";
            return false;
        }

        private sealed class PendingF10V7ExplorationMutation
        {
            private F10V7SessionCommitResult _commitResult;
            private F10V7SessionCommitResult _confirmedCommitResult;
            private object _activeOperationToken;
            private int _operationInFlight;

            internal PendingF10V7ExplorationMutation(ExpeditionGameplayComposition owner,
                F10V7SessionInitializationBinding binding,
                ExpeditionSessionReadinessRegistration registration,
                ExpeditionRunConfiguration sourceRun,
                F10V7ExpeditionReadProjection sourceProjection, string sourceJson, long expectedRevision,
                RoomLifetimeScope sourceScope, ExpeditionRoomActivationRegistration sourceActivation,
                PlayerMotor2D player, ItemCollector2D itemCollector, IDisposable simulationPauseLease,
                ExplorationGoldCacheContact contact, F10V7ExplorationCoordinator coordinator,
                F10ObjectiveObservation observation, F10V7ExplorationCandidate.Prepared prepared,
                PinnedProfileCandidateV7 candidate, ExpeditionReadinessPreparedPublication publication,
                ExpeditionSaveData candidateCommon, F10V7ExpeditionReadProjection sealedProjection)
            {
                Owner = owner;
                Binding = binding;
                Registration = registration;
                SourceRun = sourceRun;
                SourceProjection = sourceProjection;
                SourceJson = sourceJson;
                ExpectedRevision = expectedRevision;
                SourceScope = sourceScope;
                SourceActivation = sourceActivation;
                Player = player;
                ItemCollector = itemCollector;
                SimulationPauseLease = simulationPauseLease;
                Contact = contact;
                Coordinator = coordinator;
                Observation = observation;
                Prepared = prepared;
                Candidate = candidate;
                CandidateRun = prepared?.CandidateRun;
                Publication = publication;
                CandidateCommon = candidateCommon;
                SealedProjection = sealedProjection;
                TransitionController = owner == null ? null : owner.RoomTransitions;
            }

            internal ExpeditionGameplayComposition Owner { get; }
            internal F10V7SessionInitializationBinding Binding { get; }
            internal ExpeditionSessionReadinessRegistration Registration { get; }
            internal ExpeditionRunConfiguration SourceRun { get; }
            internal F10V7ExpeditionReadProjection SourceProjection { get; }
            internal string SourceJson { get; }
            internal long ExpectedRevision { get; }
            internal RoomLifetimeScope SourceScope { get; }
            internal ExpeditionRoomActivationRegistration SourceActivation { get; }
            internal PlayerMotor2D Player { get; }
            internal ItemCollector2D ItemCollector { get; }
            internal IDisposable SimulationPauseLease;
            internal ExplorationGoldCacheContact Contact { get; }
            internal F10V7ExplorationCoordinator Coordinator { get; }
            internal F10ObjectiveObservation Observation { get; }
            internal F10V7ExplorationCandidate.Prepared Prepared { get; }
            internal PinnedProfileCandidateV7 Candidate { get; }
            internal ExpeditionRunConfiguration CandidateRun { get; }
            internal ExpeditionReadinessPreparedPublication Publication { get; }
            internal ExpeditionSaveData CandidateCommon { get; }
            internal F10V7ExpeditionReadProjection SealedProjection { get; }
            internal ExpeditionRoomTransitionController TransitionController { get; }
            internal ExpeditionRoomTransitionController.PreparedRoomTransition PreparedTransition;
            internal InventoryOperationOutcome CacheOutcome;
            internal bool IsCachePickup => Contact != null;
            internal bool DurableCacheReplay;
            internal bool MutationGateRetained;
            internal bool RepositoryPending;
            internal bool RepositoryConfirmed;
            internal bool Promoted;
            internal bool ActorPublished;
            internal bool CacheConsumed;
            internal bool TransitionActivated;
            internal bool Persisted;
            internal bool Activated;
            internal bool Completed;
            internal string ConfirmedJson;
            internal F10V7ExpeditionReadProjection ConfirmedProjection;
            internal long ConfirmedRevision;
            internal string LastMessage = string.Empty;
            internal F10V7SessionCommitResult CommitResult => _commitResult;
            internal F10V7SessionCommitResult ConfirmedCommitResult => _confirmedCommitResult;
            internal object ActiveOperationToken => _activeOperationToken;
            internal int OperationInFlight => Volatile.Read(ref _operationInFlight);

            internal void CaptureRepositoryResult(F10V7SessionCommitResult result)
            {
                _commitResult = result;
                if (_confirmedCommitResult == null && result != null && result.Persisted && !result.Pending &&
                    !string.IsNullOrWhiteSpace(result.ConfirmedJson)) _confirmedCommitResult = result;
                if (result == null || result.Pending) RepositoryPending = true;
                else if (result.Persisted) RepositoryPending = false;
            }

            internal bool TryAcquireOperation(out object token)
            {
                token = null;
                if (Interlocked.CompareExchange(ref _operationInFlight, 1, 0) != 0) return false;
                _commitResult = null;
                _activeOperationToken = new object();
                token = _activeOperationToken;
                return true;
            }

            internal void ReleaseOperation(object token)
            {
                if (token == null || !ReferenceEquals(token, _activeOperationToken)) return;
                _activeOperationToken = null;
                Interlocked.Exchange(ref _operationInFlight, 0);
            }
        }
    }
}
#endif
