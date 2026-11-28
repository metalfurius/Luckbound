#if UNITY_EDITOR
using System;
using System.Threading.Tasks;
using Luckbound.Gameplay.Rooms;
using UnityEngine;

namespace Luckbound.App
{
    /// <summary>Retains real E1 observations. Only App authenticates, commits and publishes V7 state.</summary>
    [DisallowMultipleComponent]
    internal sealed class F10V7ExplorationCoordinator : MonoBehaviour, IF10ObjectiveObservationHandoff
    {
        private const string NodeId = "sample.patio.exploration";
        private const string TemplateId = "room.patio.e1";
        private ApplicationBootstrapper _application;
        private ExpeditionGameplayComposition _composition;
        private ExpeditionSessionReadinessRegistration _registration;
        private ApplicationBootstrapper.F10V7SessionInitializationBinding _binding;
        private RoomLifetimeScope _scope;
        private RoomEncounterRuntimeContext _context;
        private ExpeditionEncounterSessionSnapshotSource _snapshotSource;
        private F10ObjectiveDriver2D _driver;
        private F10V7ExplorationGoldCacheBinding2D _cache;
        private GameObject _cachePrefab;
        private F10ObjectiveObservation _acceptedObservation;
        private Task _attemptTask;
        private Task _cacheRetryTask;
        private ExpeditionEncounterAdvanceOutcome _lastOutcome;
        private string _error = string.Empty;
        private bool _setupComplete;
        private bool _advanceAttempted;
        private bool _advanceInFlight;
        private bool _advancePending;
        private bool _handoffCaptured;
        private bool _cacheRetryInFlight;
        private bool _destroyed;
        private bool _persisted;
        private bool _activated;

        internal bool IsInFlight => _advanceInFlight || _cacheRetryInFlight ||
            (_cache != null && _cache.IsRequestInFlight);
        internal bool HasPending => _advancePending || (!_activated && (!_setupComplete ||
            (_cache != null && (_cache.HasRetainedContact || _cache.IsRequestInFlight ||
                (_cache.Pickup != null && _cache.Pickup.HasPendingContact)))));
        internal bool Persisted => _persisted;
        internal bool Activated => _activated;
        internal string Error => !string.IsNullOrEmpty(_error) ? _error : _cache?.LastError ?? string.Empty;
        internal ExpeditionEncounterAdvanceOutcome LastOutcome => _lastOutcome;
        internal RoomEncounterRuntimeContext Context => _context;
        internal F10V7ExplorationGoldCacheBinding2D CacheBinding => _cache;
        internal GameObject RetainedInactiveCachePrefab => _cachePrefab;

        internal static F10V7ExplorationCoordinator AttachV7(ApplicationBootstrapper application,
            ExpeditionGameplayComposition composition, GameObject verifiedInactiveCachePrefab)
        {
            if (application == null) throw new ArgumentNullException(nameof(application));
            if (composition == null) throw new ArgumentNullException(nameof(composition));
            if (verifiedInactiveCachePrefab == null)
                throw new ArgumentNullException(nameof(verifiedInactiveCachePrefab));
            if (!Application.isPlaying || !ReferenceEquals(ApplicationBootstrapper.Instance, application))
                throw new InvalidOperationException("V7 E1 setup requires the active App in Editor Play Mode.");

            RoomLifetimeScope scope = composition.RoomTransitions?.ActiveScope;
            F10V7ExplorationCoordinator existing = composition.GetComponent<F10V7ExplorationCoordinator>();
            if (existing != null)
            {
                if (!ReferenceEquals(existing._application, application) ||
                    !ReferenceEquals(existing._composition, composition) ||
                    !ReferenceEquals(existing._cachePrefab, verifiedInactiveCachePrefab))
                    throw new InvalidOperationException("The composition already has another V7 E1 owner.");
                return existing;
            }

            if (!application.TryValidateF10V7ExplorationAttachment(composition, verifiedInactiveCachePrefab,
                    out ApplicationBootstrapper.F10V7SessionInitializationBinding binding,
                    out ExpeditionReadinessCompositionView view, out _, out _, out _, out string error))
                throw new InvalidOperationException(error);
            ValidateBoundE1View(application, composition, binding, view);
            scope = view.RoomTransitions.ActiveScope;
            // The coordinator must survive source-room disposal while App reconciles Guardian publication.
            F10V7ExplorationCoordinator coordinator = composition.gameObject.AddComponent<F10V7ExplorationCoordinator>();
            coordinator._application = application;
            coordinator._composition = composition;
            coordinator._registration = view.ReadinessRegistration;
            coordinator._binding = binding;
            coordinator._scope = scope;
            coordinator._cachePrefab = verifiedInactiveCachePrefab;
            coordinator.TrySetup(view);
            return coordinator;
        }

        private void TrySetup(ExpeditionReadinessCompositionView view = null)
        {
            if (_setupComplete || _destroyed) return;
            try
            {
                if (view == null)
                {
                    if (!_application.TryValidateF10V7ExplorationAttachment(_composition, _cachePrefab,
                            out ApplicationBootstrapper.F10V7SessionInitializationBinding binding,
                            out view, out _, out _, out _, out string error))
                        throw new InvalidOperationException(error);
                    if (!ReferenceEquals(binding, _binding))
                        throw new InvalidOperationException("The V7 E1 setup binding changed.");
                }
                ValidateBoundE1View(_application, _composition, _binding, view);
                ExpeditionRoomActivationRegistration activation = _registration.CurrentActivation;
                if (!ReferenceEquals(view.ReadinessRegistration, _registration) ||
                    !ReferenceEquals(activation.Scope, _scope))
                    throw new InvalidOperationException("E1 setup must retain its original registration and activation.");

                if (_context == null)
                {
                    if (activation.Context != null)
                        _context = activation.Context;
                    else
                    {
                        if (activation.Source != null)
                            throw new InvalidOperationException("E1 has an existing source without its context.");
                        // This is the noncombat handoff context. App alone retains/restores the pinned cache plan.
                        _context = RoomEncounterRuntimeContext.Create(view.Run.RunId, NodeId, TemplateId,
                            activation.RoomInstanceId, _scope, view.RoomTransitions, view.PlayerMotor,
                            plan: null, routeGenerationVersion: _registration.RouteGenerationVersion);
                    }
                }
                if (!MatchesContext(view, activation))
                    throw new InvalidOperationException("E1 setup cannot replace a context, actor or room epoch.");
                _snapshotSource = _registration.CreateSnapshotSource(_context);
                if (!ReferenceEquals(activation.Context, _context) ||
                    !ReferenceEquals(activation.Source, _snapshotSource))
                    throw new InvalidOperationException("E1 setup requires its real activation-owned snapshot source.");
                if (_cache == null)
                    _cache = F10V7ExplorationGoldCacheBinding2D.Attach(_application, _composition, _context, _cachePrefab);
                if (_driver == null)
                    _driver = F10ObjectiveSetupDemo.Attach(_context, _snapshotSource,
                        view.PlayerObject.GetComponent<Collider2D>(), this);
                _setupComplete = true;
                _error = string.Empty;
            }
            catch (Exception exception)
            {
                _error = "V7 E1 setup needs explicit retry: " + exception.Message;
            }
        }

        public F10ObjectiveHandoffResult TryAcceptLocalObservation(F10ObjectiveObservation observation)
        {
            if (_destroyed || !_setupComplete || _driver == null ||
                !_driver.IsDeliveringTo(this, observation) || !IsExactObservation(observation))
                return F10ObjectiveHandoffResult.RetryLater;
            if (_acceptedObservation != null && !ReferenceEquals(_acceptedObservation, observation))
                return F10ObjectiveHandoffResult.RetryLater;
            _acceptedObservation = observation;
            if (_handoffCaptured && _advanceAttempted)
                return F10ObjectiveHandoffResult.AcceptedLocalObservation;
            if (IsCacheUnsettled() || _advanceInFlight || _application.HasPendingRoomAdvance ||
                _application.HasPendingSessionMutation || !IsCurrentSource())
                return F10ObjectiveHandoffResult.RetryLater;

            // Capture genuine synchronous delivery before App awaits. Later retries use only this exact fact.
            _handoffCaptured = true;
            StartAdvance();
            return F10ObjectiveHandoffResult.AcceptedLocalObservation;
        }

        internal Task RetryAsync()
        {
            if (_activated && !_advancePending) return Task.CompletedTask;
            if (_advanceInFlight) return _attemptTask ?? Task.CompletedTask;
            if (_cacheRetryInFlight) return _cacheRetryTask ?? Task.CompletedTask;
            if (!_setupComplete)
            {
                TrySetup();
                return Task.CompletedTask;
            }
            if (_cache != null && _cache.CanRetry)
            {
                _cacheRetryInFlight = true;
                _cacheRetryTask = RetryCacheAsync();
                return _cacheRetryTask;
            }
            if (_handoffCaptured && _advanceAttempted && _acceptedObservation != null)
                return StartAdvance();
            // An unaccepted local fact remains in the driver's real handoff queue; do not deliver it here.
            return Task.CompletedTask;
        }

        private async Task RetryCacheAsync()
        {
            try
            {
                await _cache.RetryAsync();
            }
            finally { _cacheRetryInFlight = false; }
        }

        private Task StartAdvance()
        {
            if (_advanceInFlight) return _attemptTask ?? Task.CompletedTask;
            _advanceAttempted = true;
            _advanceInFlight = true;
            _advancePending = true;
            _error = string.Empty;
            _attemptTask = CommitAdvanceAsync();
            return _attemptTask;
        }

        private async Task CommitAdvanceAsync()
        {
            try
            {
                ExpeditionEncounterAdvanceOutcome outcome =
                    await _application.CommitF10V7ExplorationAdvanceAsync(_composition, this);
                // Retain App's result before checking any Unity lifetime or current-room state.
                _lastOutcome = outcome;
                if (outcome == null)
                    throw new InvalidOperationException("App returned no V7 E1 advance result.");
                _persisted = _persisted || outcome.Persisted;
                _activated = _activated || outcome.Activated;
                // Guardian activation can precede final lease/operation closure. Preserve that exact
                // pending operation even after its source scope has been destroyed.
                bool completed = outcome.Activated && outcome.Persisted && !outcome.Pending;
                _advancePending = !completed;
                _error = completed ? string.Empty : outcome.Message;
            }
            catch (Exception exception)
            {
                _advancePending = true;
                _error = "The retained V7 E1 exit needs reconciliation: " + exception.Message;
            }
            finally { _advanceInFlight = false; }
        }

        internal bool TryGetAcceptedObservationForApp(ApplicationBootstrapper application,
            ExpeditionGameplayComposition owner, out F10ObjectiveObservation observation)
        {
            observation = null;
            // This proves retained intent only. App recaptures current authority or reconciles its private tuple.
            // Do not query IsDeliveringTo or a destroyed source scope after asynchronous handoff.
            if (!ReferenceEquals(application, _application) || !ReferenceEquals(owner, _composition) ||
                !_handoffCaptured || !_advanceAttempted || !_advanceInFlight || _acceptedObservation == null ||
                _context == null || !ReferenceEquals(_acceptedObservation.Scope, _context.Scope) ||
                !ReferenceEquals(_acceptedObservation.Controller, _context.Controller) ||
                !ReferenceEquals(_acceptedObservation.Player, _context.Player)) return false;
            observation = _acceptedObservation;
            return true;
        }

        private bool IsCacheUnsettled() => _cache != null && (_cache.IsRequestInFlight ||
            _cache.HasRetainedContact || (_cache.Pickup != null && _cache.Pickup.HasPendingContact));

        private bool IsCurrentSource()
        {
            if (_application == null || _composition == null || _registration == null || _binding == null ||
                _context == null || _snapshotSource == null || _scope == null ||
                !_application.TryGetCurrentV7PublishedSnapshot(_binding, out _, out _, out long revision) ||
                !_application.IsCurrentV7PublishedSession(_binding, _registration, revision)) return false;
            ExpeditionReadinessCompositionView view = _composition.CaptureReadinessCompositionView();
            ExpeditionRoomActivationRegistration activation = _registration.CurrentActivation;
            return view != null && view.IsReady && ReferenceEquals(view.ReadinessRegistration, _registration) &&
                ReferenceEquals(view.Run, _application.ActiveRun) && MatchesContext(view, activation) &&
                ReferenceEquals(activation.Context, _context) && ReferenceEquals(activation.Source, _snapshotSource) &&
                _snapshotSource.TryCapture(_context, out var snapshot) && snapshot.CanArmOrDrain;
        }

        private bool MatchesContext(ExpeditionReadinessCompositionView view,
            ExpeditionRoomActivationRegistration activation) =>
            _context != null && _context.Plan == null && _context.IsCurrentRoomScope() &&
            activation != null && activation.State == ExpeditionRoomActivationState.Bound &&
            ReferenceEquals(activation.Scope, _scope) && ReferenceEquals(_context.Scope, _scope) &&
            ReferenceEquals(_context.Controller, view.RoomTransitions) &&
            ReferenceEquals(_context.Player, view.PlayerMotor) && _context.RunId == view.Run.RunId &&
            _context.RoomInstanceId == activation.RoomInstanceId &&
            _context.RouteGenerationVersion == _registration.RouteGenerationVersion &&
            _context.NodeId == NodeId && _context.TemplateId == TemplateId;

        private bool IsExactObservation(F10ObjectiveObservation observation) =>
            observation != null && _context != null && observation.Kind == F10ObjectiveObservationKind.ExplorationExitTouched &&
            observation.RunId == _context.RunId && observation.RoomInstanceId == _context.RoomInstanceId &&
            observation.NodeId == NodeId && observation.TemplateId == TemplateId &&
            ReferenceEquals(observation.Scope, _context.Scope) &&
            ReferenceEquals(observation.Controller, _context.Controller) &&
            ReferenceEquals(observation.Player, _context.Player) && _context.Player != null &&
            observation.ActorId == _context.Player.ActorId && observation.ActorId.IsValid &&
            observation.ActivationGeneration == _context.ActivationGeneration && observation.Tick >= 0 &&
            !string.IsNullOrWhiteSpace(observation.ObservationId);

        private static void ValidateBoundE1View(ApplicationBootstrapper application,
            ExpeditionGameplayComposition composition,
            ApplicationBootstrapper.F10V7SessionInitializationBinding binding,
            ExpeditionReadinessCompositionView view)
        {
            ExpeditionRoomActivationRegistration activation = view?.ReadinessRegistration?.CurrentActivation;
            ExpeditionRoomTransitionController transitions = view?.RoomTransitions;
            if (binding == null || view == null || !view.IsReady || !composition.IsReady ||
                !composition.isActiveAndEnabled || !ReferenceEquals(view.Owner, composition) ||
                !ReferenceEquals(view.Application, application) || !ReferenceEquals(view.Run, application.ActiveRun) ||
                !ReferenceEquals(view.ReadinessRegistration?.V7InitializationBinding, binding) ||
                !binding.IsCurrentFor(application, composition) || view.Run == null || view.PlayerMotor == null ||
                !ReferenceEquals(view.PlayerObject, view.PlayerMotor.gameObject) ||
                view.PlayerObject.GetComponent<Collider2D>() == null || !view.PlayerMotor.ActorId.IsValid ||
                transitions == null || !ReferenceEquals(transitions, composition.RoomTransitions) ||
                transitions.IsDisposed || transitions.CurrentNodeId != NodeId ||
                transitions.CurrentRoomId != application.ActiveRoomInstanceId ||
                activation == null || activation.State != ExpeditionRoomActivationState.Bound ||
                activation.NodeId != NodeId || activation.TemplateId != TemplateId ||
                !ReferenceEquals(activation.Scope, transitions.ActiveScope) ||
                !ReferenceEquals(activation.Controller, transitions) || activation.Scope == null ||
                !activation.Scope.isActiveAndEnabled || activation.Scope.IsDisposed ||
                application.ActiveExpedition?.currentNodeId != NodeId)
                throw new InvalidOperationException("The exact current V7 E1 actor/registration/activation is required.");
            // Same-room cache publication can replace Run while BoundRun/services retain their original anchor.
            // The App helper and derived registration prove that lineage; do not rebind the checkpoint here.
        }

        private void OnDestroy()
        {
            _destroyed = true;
            // Async App may already have persisted. Retain managed identities/result/observation for reconciliation.
        }
    }
}
#endif
