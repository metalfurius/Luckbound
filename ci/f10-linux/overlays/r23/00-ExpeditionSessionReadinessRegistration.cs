using System;
using System.Linq;
using Luckbound.Content;
using Luckbound.Core.Armor;
using Luckbound.Core.Combat;
using Luckbound.Core.Expeditions;
using Luckbound.Core.Identifiers;
using Luckbound.Core.Input;
using Luckbound.Core.Inventory;
using Luckbound.Core.Saves;
using Luckbound.Gameplay.Combat;
using Luckbound.Gameplay.Inventory;
using Luckbound.Gameplay.Movement;
using Luckbound.Gameplay.Rooms;
using Luckbound.Presentation;
using UnityEngine;

namespace Luckbound.App
{
    internal sealed class ExpeditionCheckpointBindingArguments
    {
        private readonly ExpeditionSaveData _checkpoint;

        internal ExpeditionCheckpointBindingArguments(
            ExpeditionRunConfiguration run, ExpeditionSaveData checkpoint,
            ActorId actorId, IPlayerInputSource inputSource,
            LayerMask groundLayers, LayerMask enemyLayers, int defense,
            PlayerMotor2D playerMotor, ItemCollector2D itemCollector,
            ItemCatalog itemCatalog, WeaponCatalog weaponCatalog, SkillCatalog skillCatalog,
            ProjectilePool2D projectilePool = null, RoomProjectileScope projectileScope = null,
            RoomLifetimeScope roomLifetimeScope = null,
            LootPickupDropStager2D dropStager = null,
            IPlayerFortuneBrewRuntime fortuneBrewRuntime = null, ArmorCatalog armorCatalog = null)
        {
            Run = run;
            _checkpoint = checkpoint == null ? null : checkpoint.Clone();
            ActorId = actorId;
            InputSource = inputSource;
            GroundLayers = groundLayers;
            EnemyLayers = enemyLayers;
            Defense = defense;
            PlayerMotor = playerMotor;
            ItemCollector = itemCollector;
            ItemCatalog = itemCatalog;
            WeaponCatalog = weaponCatalog;
            SkillCatalog = skillCatalog;
            ProjectilePool = projectilePool;
            ProjectileScope = projectileScope;
            RoomLifetimeScope = roomLifetimeScope;
            DropStager = dropStager;
            FortuneBrewRuntime = fortuneBrewRuntime;
            ArmorCatalog = armorCatalog;
        }

        internal ExpeditionRunConfiguration Run { get; }
        internal ExpeditionSaveData Checkpoint => _checkpoint == null ? null : _checkpoint.Clone();
        internal ActorId ActorId { get; }
        internal IPlayerInputSource InputSource { get; }
        internal LayerMask GroundLayers { get; }
        internal LayerMask EnemyLayers { get; }
        internal int Defense { get; }
        internal PlayerMotor2D PlayerMotor { get; }
        internal ItemCollector2D ItemCollector { get; }
        internal ItemCatalog ItemCatalog { get; }
        internal WeaponCatalog WeaponCatalog { get; }
        internal SkillCatalog SkillCatalog { get; }
        internal ProjectilePool2D ProjectilePool { get; }
        internal RoomProjectileScope ProjectileScope { get; }
        internal RoomLifetimeScope RoomLifetimeScope { get; }
        internal LootPickupDropStager2D DropStager { get; }
        internal IPlayerFortuneBrewRuntime FortuneBrewRuntime { get; }
        internal ArmorCatalog ArmorCatalog { get; }
    }

    internal sealed class ExpeditionReadinessRoomBindingResult
    {
        internal ExpeditionReadinessRoomBindingResult(
            ApplicationBootstrapper application,
            ExpeditionRoomTransitionController controller,
            RoomLifetimeScope scope,
            RoomCameraRig2D cameraRig,
            Collider2D cameraBounds,
            PlayerMotor2D playerMotor,
            ItemCollector2D itemCollector,
            ExpeditionRunConfiguration run,
            ProjectilePool2D projectilePool,
            RoomProjectileScope projectileScope)
        {
            Application = application ?? throw new ArgumentNullException(nameof(application));
            Controller = controller ?? throw new ArgumentNullException(nameof(controller));
            Scope = scope ?? throw new ArgumentNullException(nameof(scope));
            CameraRig = cameraRig ?? throw new ArgumentNullException(nameof(cameraRig));
            CameraBounds = cameraBounds ?? throw new ArgumentNullException(nameof(cameraBounds));
            PlayerMotor = playerMotor ?? throw new ArgumentNullException(nameof(playerMotor));
            ItemCollector = itemCollector ?? throw new ArgumentNullException(nameof(itemCollector));
            Run = run ?? throw new ArgumentNullException(nameof(run));
            ProjectilePool = projectilePool;
            ProjectileScope = projectileScope;
        }

        internal ApplicationBootstrapper Application { get; }
        internal ExpeditionRoomTransitionController Controller { get; }
        internal RoomLifetimeScope Scope { get; }
        internal RoomCameraRig2D CameraRig { get; }
        internal Collider2D CameraBounds { get; }
        internal PlayerMotor2D PlayerMotor { get; }
        internal ItemCollector2D ItemCollector { get; }
        internal ExpeditionRunConfiguration Run { get; }
        internal ProjectilePool2D ProjectilePool { get; }
        internal RoomProjectileScope ProjectileScope { get; }
    }

    internal enum ExpeditionRoomActivationState
    {
        AwaitingCheckpoint,
        Bound,
        Faulted,
        Disposed
    }

    internal sealed class ExpeditionRoomActivationRegistration : IDisposable
    {
        private readonly ExpeditionSessionReadinessRegistration _session;
        private readonly RoomLifetimeScope _scope;
        private readonly ExpeditionRoomTransitionController _controller;
        private readonly RunId _runId;
        private readonly string _nodeId;
        private readonly string _templateId;
        private readonly RoomInstanceId _roomInstanceId;
        private ExpeditionReadinessRoomBindingResult _services;
        private ExpeditionRunConfiguration _boundRun;
        private PlayerMotor2D _playerMotor;
        private ItemCollector2D _itemCollector;
        private ProjectilePool2D _projectilePool;
        private RoomProjectileScope _projectileScope;
        private RoomEncounterRuntimeContext _context;
        private ExpeditionEncounterSessionSnapshotSource _source;
        private ExpeditionRoomActivationState _state = ExpeditionRoomActivationState.AwaitingCheckpoint;

        private ExpeditionRoomActivationRegistration(ExpeditionSessionReadinessRegistration session,
            RoomLifetimeScope scope, ExpeditionRoomTransitionController controller, RunId runId,
            string nodeId, string templateId, RoomInstanceId roomInstanceId, object issuerToken)
        {
            _session = session ?? throw new ArgumentNullException(nameof(session));
            if (!session.IsActivationCreationToken(issuerToken))
                throw new InvalidOperationException("Room activation registrations can only be issued by their owning session registration.");
            _scope = scope ?? throw new ArgumentNullException(nameof(scope));
            _controller = controller ?? throw new ArgumentNullException(nameof(controller));
            if (!runId.IsValid) throw new ArgumentException("An activation requires a valid run ID.", nameof(runId));
            if (string.IsNullOrWhiteSpace(nodeId)) throw new ArgumentException("An activation requires a route node.", nameof(nodeId));
            if (string.IsNullOrWhiteSpace(templateId)) throw new ArgumentException("An activation requires a template.", nameof(templateId));
            if (!roomInstanceId.IsValid) throw new ArgumentException("An activation requires a room instance ID.", nameof(roomInstanceId));
            _runId = runId;
            _nodeId = nodeId;
            _templateId = templateId;
            _roomInstanceId = roomInstanceId;
        }

        internal static ExpeditionRoomActivationRegistration CreateFromSession(
            ExpeditionSessionReadinessRegistration session, RoomLifetimeScope scope,
            ExpeditionRoomTransitionController controller, RunId runId, string nodeId,
            string templateId, RoomInstanceId roomInstanceId, object issuerToken)
        {
            return new ExpeditionRoomActivationRegistration(session, scope, controller, runId,
                nodeId, templateId, roomInstanceId, issuerToken);
        }

        internal RoomLifetimeScope Scope => _scope;
        internal ExpeditionRoomTransitionController Controller => _controller;
        internal RunId RunId => _runId;
        internal string NodeId => _nodeId;
        internal string TemplateId => _templateId;
        internal RoomInstanceId RoomInstanceId => _roomInstanceId;
        internal ExpeditionRoomActivationState State => _state;
        internal ExpeditionReadinessRoomBindingResult Services => _services;
        internal ExpeditionRunConfiguration BoundRun => _boundRun;
        internal PlayerMotor2D PlayerMotor => _playerMotor;
        internal ItemCollector2D ItemCollector => _itemCollector;
        internal ProjectilePool2D ProjectilePool => _projectilePool;
        internal RoomProjectileScope ProjectileScope => _projectileScope;
        internal RoomEncounterRuntimeContext Context => _context;
        internal ExpeditionEncounterSessionSnapshotSource Source => _source;
        internal bool IsDisposed => _state == ExpeditionRoomActivationState.Disposed;

        internal bool MatchesContext(RoomEncounterRuntimeContext context)
        {
            return _session.IsOwnerActive && context != null && ReferenceEquals(context.Scope, _scope) &&
                ReferenceEquals(context.Controller, _controller) && context.RunId == _runId &&
                string.Equals(context.NodeId, _nodeId, StringComparison.Ordinal) &&
                string.Equals(context.TemplateId, _templateId, StringComparison.Ordinal) &&
                context.RoomInstanceId == _roomInstanceId;
        }

        internal void RecordRoomServices(ExpeditionReadinessRoomBindingResult result)
        {
            EnsureLive();
            if (result == null) throw new ArgumentNullException(nameof(result));
            if (_services != null) throw new InvalidOperationException("Room services were already recorded for this activation.");
            if (!ReferenceEquals(result.Scope, _scope) || !ReferenceEquals(result.Controller, _controller) ||
                result.Run == null || result.Run.RunId != _runId ||
                result.Run.Route.GenerationVersion != _session.RouteGenerationVersion ||
                result.PlayerMotor == null || result.ItemCollector == null)
                throw new InvalidOperationException("Room service operations returned a different activation identity.");

            _services = result;
            if (_session.CheckpointBinding == null)
                AwaitCheckpoint();
        }

        internal void AcceptInitialCheckpointBinding(ExpeditionCheckpointBindingArguments arguments)
        {
            EnsureLive();
            if (_services == null)
                throw new InvalidOperationException("The initial room services must finish before checkpoint binding is recorded.");
            if (!ReferenceEquals(arguments.RoomLifetimeScope, _scope) && RequiresProjectiles(arguments.Run))
                throw new InvalidOperationException("The initial ranged class binding must use the active room scope.");
            AcceptClassBinding(arguments.Run, arguments.PlayerMotor, arguments.ItemCollector,
                arguments.ProjectilePool, arguments.ProjectileScope);
        }

        internal void AwaitCheckpoint()
        {
            EnsureLive();
            if (_session.CheckpointBinding != null)
                throw new InvalidOperationException("A checkpoint-bound activation cannot return to its initial wait state.");
            _state = ExpeditionRoomActivationState.AwaitingCheckpoint;
        }

        internal void AcceptRoomClassBinding(ExpeditionReadinessRoomBindingResult result,
            ExpeditionRunConfiguration run)
        {
            EnsureLive();
            if (_services == null || !ReferenceEquals(_services, result) ||
                _session.CheckpointBinding == null || run == null || !ReferenceEquals(result.Run, run))
                throw new InvalidOperationException("A room class binding requires the recorded service result and checkpoint witness.");
            AcceptClassBinding(run, result.PlayerMotor, result.ItemCollector,
                result.ProjectilePool, result.ProjectileScope);
        }

        internal void AttachSourceContext(RoomEncounterRuntimeContext context,
            ExpeditionEncounterSessionSnapshotSource source)
        {
            EnsureLive();
            if (!MatchesContext(context))
                throw new InvalidOperationException("The encounter context does not belong to this exact room activation.");
            if (_source != null)
            {
                if (ReferenceEquals(_context, context) && ReferenceEquals(_source, source)) return;
                throw new InvalidOperationException("An activation can own only one encounter context and snapshot source.");
            }
            if (context.ActivationGeneration <= 0)
                throw new InvalidOperationException("The runtime context must carry its own activation generation.");
            _context = context;
            _source = source ?? throw new ArgumentNullException(nameof(source));
        }

        internal void MarkFaulted()
        {
            if (_state == ExpeditionRoomActivationState.Disposed) return;
            _state = ExpeditionRoomActivationState.Faulted;
            _source = null;
        }

        public void Dispose()
        {
            if (_state == ExpeditionRoomActivationState.Disposed) return;
            _state = ExpeditionRoomActivationState.Disposed;
            _source = null;
            _services = null;
            _boundRun = null;
            _playerMotor = null;
            _itemCollector = null;
            _projectilePool = null;
            _projectileScope = null;
        }

        private void AcceptClassBinding(ExpeditionRunConfiguration run, PlayerMotor2D playerMotor,
            ItemCollector2D itemCollector, ProjectilePool2D projectilePool, RoomProjectileScope projectileScope)
        {
            if (run == null || run.RunId != _runId || playerMotor == null || itemCollector == null ||
                !ReferenceEquals(playerMotor, _services.PlayerMotor) || !ReferenceEquals(itemCollector, _services.ItemCollector) ||
                !playerMotor.ActorId.IsValid || playerMotor.CombatStats == null ||
                !string.Equals(playerMotor.RaceId, run.RaceId, StringComparison.Ordinal) ||
                !string.Equals(itemCollector.RaceId, run.RaceId, StringComparison.Ordinal) ||
                !ReferenceEquals(itemCollector.Inventory, run.Inventory) ||
                !ReferenceEquals(itemCollector.Catalog, run.Inventory.Catalog) ||
                !playerMotor.isActiveAndEnabled || !itemCollector.isActiveAndEnabled)
                throw new InvalidOperationException("The active player and collector do not match the bound run.");

            bool classMatches = run.ClassId == "class.bellator" && playerMotor.IsBellator && !playerMotor.IsVenator && !playerMotor.IsMagus ||
                run.ClassId == "class.venator" && playerMotor.IsVenator && !playerMotor.IsBellator && !playerMotor.IsMagus ||
                run.ClassId == "class.magus" && playerMotor.IsMagus && !playerMotor.IsBellator && !playerMotor.IsVenator;
            if (!classMatches)
                throw new InvalidOperationException("The live player class does not match the bound run.");

            if (RequiresProjectiles(run))
            {
                if (projectilePool == null || !projectilePool.IsInitialized || projectileScope == null ||
                    projectileScope.IsDisposed || !ReferenceEquals(projectileScope.Pool, projectilePool) ||
                    !IsDescendantOf(projectilePool.transform, _scope.transform) ||
                    !IsDescendantOf(projectileScope.transform, _scope.transform))
                    throw new InvalidOperationException("A ranged class requires its real pool and projectile scope in the active room.");
            }
            else if (projectilePool != null || projectileScope != null)
            {
                throw new InvalidOperationException("Bellator does not require or retain a projectile binding.");
            }

            _boundRun = run;
            _playerMotor = playerMotor;
            _itemCollector = itemCollector;
            _projectilePool = projectilePool;
            _projectileScope = projectileScope;
            _state = ExpeditionRoomActivationState.Bound;
        }

        private void EnsureLive()
        {
            if (!_session.IsOwnerActive)
                throw new InvalidOperationException("The composition owner is disabled or has been destroyed.");
            if (IsDisposed || _state == ExpeditionRoomActivationState.Faulted || _scope == null ||
                _scope.IsDisposed || !_scope.isActiveAndEnabled)
                throw new ObjectDisposedException(nameof(ExpeditionRoomActivationRegistration));
        }

        private static bool RequiresProjectiles(ExpeditionRunConfiguration run)
        {
            return run != null && (run.ClassId == "class.venator" || run.ClassId == "class.magus");
        }

        private static bool IsDescendantOf(Transform candidate, Transform root)
        {
            return candidate != null && root != null && (candidate == root || candidate.IsChildOf(root));
        }
    }

    internal sealed class ExpeditionSessionReadinessRegistration : IDisposable
    {
        private readonly object _activationCreationToken = new object();
        private readonly object _preparedPublicationCreationToken = new object();
        private readonly ApplicationBootstrapper _application;
        private readonly ExpeditionGameplayComposition _owner;
        private readonly RunId _runId;
        private readonly int _routeGenerationVersion;
        private readonly string _classId;
        private readonly string _raceId;
#if UNITY_EDITOR
        private readonly ApplicationBootstrapper.F10V7SessionInitializationBinding _v7InitializationBinding;
        private F10V7ExpeditionReadProjection _v7CurrentProjection;
        private string _v7CurrentConfirmedJson;
        private long _v7CurrentRevision;
#endif
        private ExpeditionRoomActivationRegistration _currentActivation;
        private ExpeditionCheckpointBindingWitness _checkpointBinding;
        private ExpeditionConfirmedPublicationWitness _confirmedPublication;
        private ExpeditionRunConfiguration _publishedRun;
        private ExpeditionSaveData _checkpointBindingState;
        private long _checkpointBindingRevision;
        private PendingV6CheckpointContinuation _pendingV6CheckpointContinuation;
        private bool _checkpointBindAttempted;
        private bool _checkpointBinderReturned;
        private bool _checkpointBindingValidated;
        private object _checkpointContinuationWitnessCreationToken;
        private bool _disposed;
        private bool _sourceConstructionInProgress;
        private bool _preparedPublicationConstructionInProgress;
        private bool _hasObservedActiveAuthority;

        private ExpeditionSessionReadinessRegistration(ApplicationBootstrapper application,
            ExpeditionGameplayComposition owner, ExpeditionRunConfiguration run)
        {
            _application = application;
            _owner = owner;
            _runId = run.RunId;
            _routeGenerationVersion = run.Route.GenerationVersion;
            _classId = run.ClassId;
            _raceId = run.RaceId;
        }

#if UNITY_EDITOR
        private ExpeditionSessionReadinessRegistration(ApplicationBootstrapper application,
            ExpeditionGameplayComposition owner, ExpeditionRunConfiguration run,
            ApplicationBootstrapper.F10V7SessionInitializationBinding v7InitializationBinding)
            : this(application, owner, run)
        {
            _v7InitializationBinding = v7InitializationBinding;
            _v7CurrentProjection = v7InitializationBinding.Projection;
            _v7CurrentConfirmedJson = v7InitializationBinding.AdmittedJson;
            _v7CurrentRevision = v7InitializationBinding.PublishedRevision;
        }
#endif

        internal static ExpeditionSessionReadinessRegistration Create(
            ApplicationBootstrapper application,
            ExpeditionGameplayComposition owner)
        {
            if (application == null) throw new ArgumentNullException(nameof(application));
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            if (!owner.isActiveAndEnabled)
                throw new InvalidOperationException("Readiness registration requires an active composition owner.");
            if (!ReferenceEquals(ApplicationBootstrapper.Instance, application))
                throw new InvalidOperationException("Readiness registration requires the active application singleton.");

            ExpeditionReadinessCompositionView view = owner.CaptureReadinessCompositionView();
            if (view == null || !ReferenceEquals(view.Owner, owner) || !ReferenceEquals(view.Application, application))
                throw new InvalidOperationException("The composition does not belong to the requested application.");
            if (view.ReadinessRegistration != null && !view.ReadinessRegistration.IsDisposed)
                throw new InvalidOperationException("The composition already owns a live readiness registration.");
#if UNITY_EDITOR
            ApplicationBootstrapper.F10V7SessionInitializationBinding v7Binding =
                owner.CaptureV7InitializationBinding();
            if (v7Binding != null)
            {
                if (!v7Binding.IsCurrentFor(application, owner) || view.Run == null ||
                    !ReferenceEquals(view.Run, v7Binding.Run) || view.IsReady ||
                    application.ActiveRun != null || application.ActiveExpedition != null ||
                    application.ActiveExpeditionRevision != v7Binding.AdmissionRevision)
                    throw new InvalidOperationException("V7 readiness requires the exact private initialization binding before App publication.");
                return new ExpeditionSessionReadinessRegistration(application, owner, view.Run, v7Binding);
            }
#endif
            if (!owner.isActiveAndEnabled || view.Run == null || view.Run.Route == null ||
                application.ActiveRun == null || !ReferenceEquals(application.ActiveRun, view.Run))
                throw new InvalidOperationException("Readiness registration requires the composition's active committed run.");

            ExpeditionSaveData activeExpedition = application.ActiveExpedition;
            if (!SaveIdentityMatches(activeExpedition, view.Run))
                throw new InvalidOperationException("The active save and composition run do not identify the same expedition.");

            return new ExpeditionSessionReadinessRegistration(application, owner, view.Run);
        }

        internal ApplicationBootstrapper Application => _application;
        internal ExpeditionGameplayComposition Owner => _owner;
        internal ExpeditionRoomActivationRegistration CurrentActivation => _currentActivation;
        internal ExpeditionCheckpointBindingWitness CheckpointBinding => _checkpointBinding;
        internal ExpeditionConfirmedPublicationWitness ConfirmedPublication => _confirmedPublication;
        internal ExpeditionRunConfiguration PublishedRun => _publishedRun;
        internal bool HasPendingV6CheckpointContinuation => _pendingV6CheckpointContinuation != null;
        internal bool IsDisposed => _disposed;
        internal bool IsOwnerActive => !_disposed && _owner != null && _owner.isActiveAndEnabled;
        internal RunId RunId => _runId;
        internal string ClassId => _classId;
        internal string RaceId => _raceId;
        internal int RouteGenerationVersion => _routeGenerationVersion;
        internal bool HasObservedActiveAuthority => _hasObservedActiveAuthority;
#if UNITY_EDITOR
        internal ApplicationBootstrapper.F10V7SessionInitializationBinding V7InitializationBinding =>
            _v7InitializationBinding;

        internal bool IsCurrentV7PublishedBinding(ApplicationBootstrapper.F10V7PublishedSession published)
        {
            if (_v7InitializationBinding == null || published == null ||
                !ReferenceEquals(published.Binding, _v7InitializationBinding) || _disposed ||
                !_v7InitializationBinding.IsCurrentFor(_application, _owner) ||
                !_application.IsCurrentV7PublishedSession(_v7InitializationBinding, this, published.Revision))
                return false;

            return IsV7InitializationReady(requireCompositionReady: true) &&
                _v7CurrentRevision == published.Revision &&
                ReferenceEquals(_v7CurrentProjection, published.Projection) &&
                string.Equals(_v7CurrentConfirmedJson, published.ConfirmedJson, StringComparison.Ordinal);
        }

        internal bool IsV7InitializationReady(bool requireCompositionReady)
        {
            if (_v7InitializationBinding == null || _disposed ||
                !_v7InitializationBinding.IsCurrentFor(_application, _owner))
                return false;
            ExpeditionReadinessCompositionView composition;
            try { composition = CaptureOwnerView(); }
            catch (InvalidOperationException) { return false; }
            ExpeditionRoomActivationRegistration activation = _currentActivation;
            if (!_application.TryGetCurrentV7PublishedSnapshot(_v7InitializationBinding,
                    out F10V7ExpeditionReadProjection currentProjection, out string currentJson,
                    out long currentRevision))
                return IsV7PrePublicationReady(composition, activation, requireCompositionReady);
            if (currentProjection == null || currentRevision != _v7CurrentRevision ||
                currentRevision != _application.ActiveExpeditionRevision ||
                !ReferenceEquals(currentProjection, _v7CurrentProjection) ||
                !string.Equals(currentJson, _v7CurrentConfirmedJson, StringComparison.Ordinal))
                return false;

            ExpeditionSaveData expected = currentProjection.CompositionReadOnlyView;
            ExpeditionReadinessTransitionView transition = composition.RoomTransitions == null ? null :
                composition.RoomTransitions.CaptureReadinessTransitionView();
            bool openingSnapshot = currentRevision == _v7InitializationBinding.PublishedRevision &&
                _confirmedPublication == null && _checkpointBindingRevision == currentRevision &&
                ExpeditionStatesMatch(_checkpointBindingState, expected) &&
                ExpeditionStatesMatch(expected, _v7InitializationBinding.Projection.CompositionReadOnlyView);
            bool advancedSnapshot = currentRevision > _v7InitializationBinding.PublishedRevision &&
                _confirmedPublication != null && _confirmedPublication.Revision == currentRevision &&
                _checkpointBindingRevision == _v7InitializationBinding.PublishedRevision &&
                ExpeditionStatesMatch(_confirmedPublication.ConfirmedExpedition, expected) &&
                string.Equals(_confirmedPublication.NodeId, _checkpointBinding?.NodeId,
                    StringComparison.Ordinal) &&
                ReferenceEquals(_confirmedPublication.Scope, _checkpointBinding?.Scope) &&
                string.Equals(_confirmedPublication.NodeId,
                    _v7InitializationBinding.Projection.CompositionReadOnlyView.currentNodeId,
                    StringComparison.Ordinal) &&
                _checkpointBinding != null &&
                ReferenceEquals(_confirmedPublication.PlayerMotor, _checkpointBinding.PlayerMotor) &&
                ReferenceEquals(_confirmedPublication.ItemCollector, _checkpointBinding.ItemCollector) &&
                _confirmedPublication.PlayerMotor.ActorId == _checkpointBinding.ActorId;
            return (!requireCompositionReady || composition.IsReady) &&
                ReferenceEquals(composition.Run, _v7InitializationBinding.Run) &&
                composition.PlayerMotor != null && composition.ItemCollector != null &&
                _checkpointBindAttempted && _checkpointBinderReturned && _checkpointBindingValidated &&
                _checkpointBinding != null && _checkpointBinding.Revision == _v7InitializationBinding.PublishedRevision &&
                (openingSnapshot || advancedSnapshot) && activation != null &&
                activation.State == ExpeditionRoomActivationState.Bound && activation.Scope != null &&
                !activation.Scope.IsDisposed && activation.Scope.isActiveAndEnabled &&
                transition != null && transition.IsInitialized && !transition.IsDisposed &&
                ReferenceEquals(transition.Controller, composition.RoomTransitions) &&
                ReferenceEquals(transition.ActiveScope, activation.Scope) &&
                string.Equals(transition.ActiveNodeId, activation.NodeId, StringComparison.Ordinal) &&
                ExpeditionRoomIdentity.ForNode(_runId, transition.ActiveNodeId) == activation.Scope.RoomInstanceId &&
                ReferenceEquals(activation.PlayerMotor, composition.PlayerMotor) &&
                ReferenceEquals(activation.ItemCollector, composition.ItemCollector) &&
                ActorMatchesRun(_v7InitializationBinding.Run, activation.PlayerMotor.ActorId,
                    activation.PlayerMotor, activation.ItemCollector) &&
                ReferenceEquals(_confirmedPublication == null ? activation.PlayerMotor : _confirmedPublication.PlayerMotor,
                    activation.PlayerMotor) &&
                string.Equals(expected.currentNodeId, activation.NodeId, StringComparison.Ordinal);
        }

        private bool IsV7PrePublicationReady(ExpeditionReadinessCompositionView composition,
            ExpeditionRoomActivationRegistration activation, bool requireCompositionReady)
        {
            ApplicationBootstrapper.F10V7SessionInitializationBinding binding = _v7InitializationBinding;
            if (binding == null || !binding.IsCurrentFor(_application, _owner) ||
                !ReferenceEquals(_v7CurrentProjection, binding.Projection) ||
                !string.Equals(_v7CurrentConfirmedJson, binding.AdmittedJson, StringComparison.Ordinal) ||
                _v7CurrentRevision != binding.PublishedRevision ||
                _application.ActiveRun != null || _application.ActiveExpedition != null ||
                _application.ActiveExpeditionRevision != binding.AdmissionRevision ||
                !ReferenceEquals(composition.Run, binding.Run) || composition.PlayerMotor == null ||
                composition.ItemCollector == null || (requireCompositionReady && !composition.IsReady) ||
                !_checkpointBindAttempted || !_checkpointBinderReturned || !_checkpointBindingValidated ||
                _checkpointBinding == null || _checkpointBindingRevision != binding.PublishedRevision ||
                _checkpointBinding.Revision != binding.PublishedRevision || _confirmedPublication != null ||
                _checkpointBindingState == null ||
                !ExpeditionStatesMatch(_checkpointBindingState, binding.Checkpoint) ||
                !ExpeditionStatesMatch(binding.Checkpoint, binding.Projection.CompositionReadOnlyView) ||
                !ReferenceEquals(_publishedRun, binding.Run) || activation == null ||
                activation.State != ExpeditionRoomActivationState.Bound || activation.Scope == null ||
                activation.Scope.IsDisposed || !activation.Scope.isActiveAndEnabled ||
                !ReferenceEquals(activation.Scope, _checkpointBinding.Scope) ||
                !ReferenceEquals(activation.PlayerMotor, composition.PlayerMotor) ||
                !ReferenceEquals(activation.ItemCollector, composition.ItemCollector) ||
                !ReferenceEquals(_checkpointBinding.PlayerMotor, activation.PlayerMotor) ||
                !ReferenceEquals(_checkpointBinding.ItemCollector, activation.ItemCollector) ||
                _checkpointBinding.ActorId != activation.PlayerMotor.ActorId ||
                !ActorMatchesRun(binding.Run, activation.PlayerMotor.ActorId,
                    activation.PlayerMotor, activation.ItemCollector))
                return false;

            ExpeditionReadinessTransitionView transition = composition.RoomTransitions == null ? null :
                composition.RoomTransitions.CaptureReadinessTransitionView();
            return transition != null && transition.IsInitialized && !transition.IsDisposed &&
                !transition.IsTransitioning && !transition.HasPreparedTransition &&
                ReferenceEquals(transition.Controller, composition.RoomTransitions) &&
                ReferenceEquals(transition.ActiveScope, activation.Scope) &&
                string.Equals(transition.ActiveNodeId, activation.NodeId, StringComparison.Ordinal) &&
                string.Equals(transition.ActiveNodeId, binding.Checkpoint.currentNodeId, StringComparison.Ordinal) &&
                ExpeditionRoomIdentity.ForNode(_runId, transition.ActiveNodeId) == activation.Scope.RoomInstanceId &&
                string.Equals(transition.ActiveRoomInstanceId, activation.Scope.RoomInstanceId.ToString(),
                    StringComparison.Ordinal) &&
                ReferenceEquals(_checkpointBinding.Scope, activation.Scope);
        }
#endif

        internal ExpeditionRoomActivationRegistration BindActivatedRoom(RoomLifetimeScope scope)
        {
            EnsureLive();
            if (scope == null) throw new ArgumentNullException(nameof(scope));

            ExpeditionReadinessCompositionView composition = CaptureOwnerView();
            ExpeditionReadinessTransitionView transition = composition.RoomTransitions == null
                ? null
                : composition.RoomTransitions.CaptureReadinessTransitionView();
            if (transition == null || !ReferenceEquals(transition.Controller, composition.RoomTransitions) ||
                !ReferenceEquals(transition.ActiveScope, scope) || transition.ActiveRoomRoot == null ||
                !ReferenceEquals(scope, transition.ActiveScope) || scope.IsDisposed || !scope.isActiveAndEnabled ||
                !string.Equals(transition.ActiveRoomInstanceId, scope.RoomInstanceId.ToString(), StringComparison.Ordinal) ||
                !string.Equals(transition.ActiveTemplateId, scope.TemplateId, StringComparison.Ordinal) ||
                !string.Equals(transition.ActiveNodeId, CurrentExpectedExpedition()?.currentNodeId, StringComparison.Ordinal) ||
                ExpeditionRoomIdentity.ForNode(_runId, transition.ActiveNodeId) != scope.RoomInstanceId)
                throw new InvalidOperationException("Only the exact active controller scope can receive a readiness registration.");

            if (_currentActivation != null && ReferenceEquals(_currentActivation.Scope, scope))
            {
                if (_currentActivation.State == ExpeditionRoomActivationState.Faulted)
                    throw new InvalidOperationException("A faulted activation cannot be rehabilitated by repeating its bind.");
                if (_currentActivation.IsDisposed)
                    throw new ObjectDisposedException(nameof(ExpeditionRoomActivationRegistration));
                return _currentActivation;
            }

            _currentActivation?.Dispose();
            ExpeditionRoomActivationRegistration activation = ExpeditionRoomActivationRegistration.CreateFromSession(
                this, scope, transition.Controller, _runId, transition.ActiveNodeId,
                transition.ActiveTemplateId, scope.RoomInstanceId, _activationCreationToken);
            _currentActivation = activation;
            try
            {
                scope.OwnResource(activation);
                ExpeditionReadinessRoomBindingResult result = _owner.BindReadinessRoomServices(scope);
                ValidateRoomBindingResult(result, composition, transition, scope);
                activation.RecordRoomServices(result);
                if (_checkpointBinding == null)
                {
                    activation.AwaitCheckpoint();
                }
                else
                {
#if UNITY_EDITOR
                    if (_v7InitializationBinding != null)
                    {
                        long currentRevision = _application.ActiveExpeditionRevision;
                        if (!_application.IsCurrentV7PublishedSession(_v7InitializationBinding, this,
                                currentRevision))
                            throw new InvalidOperationException("A V7 room activation requires the exact published session owner.");
                        ExpeditionRunConfiguration v7Run = _v7InitializationBinding.Run;
                        activation.AcceptRoomClassBinding(result, v7Run);
                        _publishedRun = v7Run;
                        if (!IsV7InitializationReady(requireCompositionReady: false))
                            throw new InvalidOperationException("The V7 room activation has no current opening or confirmed-publication witness.");
                        return activation;
                    }
#endif
                    ExpeditionRunConfiguration committedRun = _application.ActiveRun;
                    if (committedRun == null || !SaveIdentityMatches(_application.ActiveExpedition, committedRun) ||
                        !ReferenceEquals(result.Run, committedRun))
                        throw new InvalidOperationException("The active room binding did not synchronize the confirmed run.");
                    activation.AcceptRoomClassBinding(result, committedRun);
                    _publishedRun = committedRun;
                }
                return activation;
            }
            catch
            {
                activation.MarkFaulted();
                throw;
            }
        }

        internal ExpeditionCheckpointBindingWitness BindFromCheckpoint(
            ExpeditionCheckpointBindingArguments arguments)
        {
            EnsureLive();
            if (arguments == null) throw new ArgumentNullException(nameof(arguments));
            if (_checkpointBindAttempted)
                throw new InvalidOperationException("Checkpoint binding is a one-shot operation for this session.");
            _checkpointBindAttempted = true;
            ExpeditionRoomActivationRegistration activation = _currentActivation;
            try
            {
                ValidateCheckpointArguments(arguments, activation);
                ExpeditionSaveData checkpoint = arguments.Checkpoint;
#if UNITY_EDITOR
                long revision;
                long appRevisionBeforeBind;
                ExpeditionSaveData confirmedBefore;
                if (_v7InitializationBinding != null)
                {
                    if (!_v7InitializationBinding.IsCurrentFor(_application, _owner) ||
                        _application.ActiveExpeditionRevision != _v7InitializationBinding.AdmissionRevision ||
                        _application.ActiveRun != null || _application.ActiveExpedition != null)
                        throw new InvalidOperationException("The App V7 admission changed during its private checkpoint bind.");
                    revision = _v7InitializationBinding.PublishedRevision;
                    appRevisionBeforeBind = _v7InitializationBinding.AdmissionRevision;
                    confirmedBefore = _v7InitializationBinding.Checkpoint;
                }
                else
                {
                    revision = _application.ActiveExpeditionRevision;
                    appRevisionBeforeBind = revision;
                    confirmedBefore = _application.ActiveExpedition;
                }
#else
                long revision = _application.ActiveExpeditionRevision;
                long appRevisionBeforeBind = revision;
                ExpeditionSaveData confirmedBefore = _application.ActiveExpedition;
#endif
                bool runMatchesAuthority;
#if UNITY_EDITOR
                runMatchesAuthority = _v7InitializationBinding == null
                    ? ReferenceEquals(_application.ActiveRun, arguments.Run)
                    : _v7InitializationBinding.IsCurrentFor(_application, _owner) &&
                      ReferenceEquals(_v7InitializationBinding.Run, arguments.Run);
#else
                runMatchesAuthority = ReferenceEquals(_application.ActiveRun, arguments.Run);
#endif
                if (!ExpeditionStatesMatch(confirmedBefore, checkpoint) || !runMatchesAuthority)
                    throw new InvalidOperationException("The checkpoint is not the exact currently confirmed session state.");

                ExpeditionPlayerRunBinder.BindFromCheckpoint(
                    arguments.Run, checkpoint, arguments.ActorId, arguments.InputSource,
                    arguments.GroundLayers, arguments.EnemyLayers, arguments.Defense,
                    arguments.PlayerMotor, arguments.ItemCollector, arguments.ItemCatalog,
                    arguments.WeaponCatalog, arguments.SkillCatalog, arguments.ProjectilePool,
                    arguments.ProjectileScope, arguments.RoomLifetimeScope, arguments.DropStager,
                    arguments.FortuneBrewRuntime, arguments.ArmorCatalog);
                _checkpointBinderReturned = true;

                ExpeditionSaveData confirmedAfter;
#if UNITY_EDITOR
                if (_v7InitializationBinding != null)
                {
                    if (!_v7InitializationBinding.IsCurrentFor(_application, _owner) ||
                        _application.ActiveExpeditionRevision != _v7InitializationBinding.AdmissionRevision ||
                        _application.ActiveRun != null || _application.ActiveExpedition != null)
                        throw new InvalidOperationException("The App V7 admission changed during the actor bind.");
                    confirmedAfter = _v7InitializationBinding.Checkpoint;
                }
                else
#endif
                    confirmedAfter = _application.ActiveExpedition;
                bool confirmedSnapshotUnchanged;
#if UNITY_EDITOR
                confirmedSnapshotUnchanged = _v7InitializationBinding != null ||
                    ExpeditionStatesMatch(confirmedBefore, confirmedAfter);
#else
                confirmedSnapshotUnchanged = ExpeditionStatesMatch(confirmedBefore, confirmedAfter);
#endif
                if (_application.ActiveExpeditionRevision != appRevisionBeforeBind ||
                    !confirmedSnapshotUnchanged ||
                    !ExpeditionStatesMatch(checkpoint, confirmedAfter) ||
                    !ActorMatchesRun(arguments.Run, arguments.ActorId, arguments.PlayerMotor, arguments.ItemCollector))
                    throw new InvalidOperationException("The binder returned but its actor or confirmed checkpoint identity changed.");

                activation.AcceptInitialCheckpointBinding(arguments);
                _checkpointBindingState = checkpoint.Clone();
                _checkpointBindingRevision = revision;
                _checkpointBindingValidated = true;
                _publishedRun = arguments.Run;
                _checkpointBinding = ExpeditionCheckpointBindingWitness.CreateAfterSuccessfulBinder(this);
                return _checkpointBinding;
            }
            catch
            {
                activation?.MarkFaulted();
                _checkpointBinding = null;
                _checkpointBindingValidated = false;
                _checkpointBindingState = null;
                _publishedRun = null;
                throw;
            }
        }

        internal ExpeditionCheckpointBindingWitness ContinueV6CheckpointAfterConfirmedActivation()
        {
            CapturePendingRoomChangeV6ContinuationBeforeOwnerCheck();
            EnsureLive();
#if UNITY_EDITOR
            if (_v7InitializationBinding != null)
                throw new InvalidOperationException("V7 checkpoint continuity must stay on its separate admission path.");
#endif
            if (!IsOwnerActive || !_checkpointBindAttempted || !_checkpointBinderReturned ||
                !_checkpointBindingValidated || _checkpointBinding == null || _checkpointBindingState == null)
                throw new InvalidOperationException("V6 checkpoint continuity requires the original successful real binder witness.");

            ExpeditionCheckpointBindingWitness previous = _checkpointBinding;
            if (!ReferenceEquals(previous.Application, _application) ||
                !ReferenceEquals(previous.Owner, _owner) || previous.RunId != _runId ||
                previous.RouteGenerationVersion != _routeGenerationVersion ||
                !string.Equals(previous.ClassId, _classId, StringComparison.Ordinal) ||
                !string.Equals(previous.RaceId, _raceId, StringComparison.Ordinal) ||
                ReferenceEquals(previous.Run, null) || ReferenceEquals(previous.Activation, null) ||
                ReferenceEquals(previous.ActivationBoundRun, null) || !previous.RoomInstanceId.IsValid ||
                previous.Revision != _checkpointBindingRevision ||
                !ExpeditionStatesMatch(previous.Checkpoint, _checkpointBindingState) ||
                !string.Equals(previous.NodeId, previous.Checkpoint.currentNodeId, StringComparison.Ordinal) ||
                ReferenceEquals(previous.Scope, null) ||
                previous.RoomInstanceId != ExpeditionRoomIdentity.ForNode(_runId, previous.NodeId) ||
                previous.PlayerMotor == null || previous.ItemCollector == null ||
                !previous.ActorId.IsValid || previous.PlayerMotor.ActorId != previous.ActorId)
                throw new InvalidOperationException("The prior checkpoint witness no longer identifies its original real bind.");

            ExpeditionReadinessCompositionView composition = CaptureOwnerView();
            ExpeditionReadinessAuthorityCapture authority = _application.CaptureEncounterReadinessAuthority(this);
            ExpeditionRoomActivationRegistration activation = _currentActivation;
            ExpeditionReadinessTransitionView transition = composition == null || composition.RoomTransitions == null
                ? null
                : composition.RoomTransitions.CaptureReadinessTransitionView();
            ExpeditionRunConfiguration run = authority == null ? null : authority.ActiveRun;
            ExpeditionSaveData checkpoint = authority == null ? null : authority.ActiveExpedition;
            PlayerMotor2D player = composition == null ? null : composition.PlayerMotor;
            ItemCollector2D collector = composition == null ? null : composition.ItemCollector;
            RoomLifetimeScope scope = activation == null ? null : activation.Scope;

            if (composition == null || !composition.IsReady || !ReferenceEquals(composition.Owner, _owner) ||
                !ReferenceEquals(composition.Application, _application) ||
                !ReferenceEquals(composition.ReadinessRegistration, this) ||
                authority == null || !ReferenceEquals(composition.Run, run) || !ReferenceEquals(_publishedRun, run) ||
                authority.State != ExpeditionReadinessAuthorityState.Active || run == null || checkpoint == null ||
                run.RunId != _runId || run.Route == null || run.Route.GenerationVersion != _routeGenerationVersion ||
                !string.Equals(run.ClassId, _classId, StringComparison.Ordinal) ||
                !string.Equals(run.RaceId, _raceId, StringComparison.Ordinal) ||
                !SaveIdentityMatches(checkpoint, run) ||
                authority.ActiveExpeditionRevision != _application.ActiveExpeditionRevision ||
                !ReferenceEquals(run, _application.ActiveRun) ||
                !ExpeditionStatesMatch(checkpoint, _application.ActiveExpedition) ||
                authority.HasPendingPublication || authority.HasPendingRoomAdvance || authority.IsRoomAdvanceInFlight ||
                authority.HasPendingSessionMutation || !authority.HasSimulationPauseLeaseProvider ||
                !authority.HasSessionMutationPublication ||
                !ReferenceEquals(authority.SimulationPauseLeaseOwner, _owner) ||
                !ReferenceEquals(authority.SessionMutationPublicationOwner, _owner) ||
                _application.HasPendingRoomAdvance || _application.IsRoomAdvanceInFlight ||
                _application.HasPendingSessionMutation || composition.PauseController == null ||
                composition.PauseController.IsSimulationPaused || activation == null ||
                activation.State != ExpeditionRoomActivationState.Bound || !ReferenceEquals(activation, _currentActivation) ||
                activation.RunId != _runId || !ReferenceEquals(activation.Controller, composition.RoomTransitions) ||
                ReferenceEquals(activation.BoundRun, null) || activation.Services == null ||
                !ReferenceEquals(activation.PlayerMotor, player) || !ReferenceEquals(activation.ItemCollector, collector) ||
                player == null || collector == null || !ReferenceEquals(previous.PlayerMotor, player) ||
                !ReferenceEquals(previous.ItemCollector, collector) || player.ActorId != previous.ActorId ||
                !ActorMatchesRun(run, previous.ActorId, player, collector) ||
                !ReferenceEquals(collector.Inventory, run.Inventory) ||
                !ReferenceEquals(collector.Catalog, composition.ItemCatalog) ||
                scope == null || scope.IsDisposed || !scope.isActiveAndEnabled || !scope.gameObject.activeInHierarchy ||
                transition == null || !transition.IsInitialized || transition.IsDisposed ||
                transition.IsTransitioning || transition.HasPreparedTransition ||
                !ReferenceEquals(transition.Controller, composition.RoomTransitions) ||
                !ReferenceEquals(transition.ActiveScope, scope) ||
                !ReferenceEquals(transition.ActiveRoomRoot, scope.gameObject) ||
                !scope.RoomInstanceId.IsValid || scope.RoomInstanceId != ExpeditionRoomIdentity.ForNode(_runId, activation.NodeId) ||
                _application.ActiveRoomInstanceId != scope.RoomInstanceId ||
                !string.Equals(transition.ActiveNodeId, activation.NodeId, StringComparison.Ordinal) ||
                !string.Equals(transition.ActiveTemplateId, activation.TemplateId, StringComparison.Ordinal) ||
                !string.Equals(transition.ActiveRoomInstanceId, scope.RoomInstanceId.ToString(), StringComparison.Ordinal) ||
                !string.Equals(checkpoint.currentNodeId, activation.NodeId, StringComparison.Ordinal))
                throw new InvalidOperationException("V6 checkpoint continuity requires the exact settled active room, actor, run, and checkpoint.");

            bool sameActivation = ReferenceEquals(activation, previous.Activation);
            bool sameScope = ReferenceEquals(scope, previous.Scope);
            bool sameNode = string.Equals(activation.NodeId, previous.NodeId, StringComparison.Ordinal);
            bool sameRoomIdentity = activation.RoomInstanceId == previous.RoomInstanceId;
            bool sameRoom = sameActivation && sameScope && sameNode && sameRoomIdentity &&
                ReferenceEquals(activation.BoundRun, previous.ActivationBoundRun) &&
                ReferenceEquals(activation.Services.Run, previous.ActivationBoundRun);
            bool roomChanged = !sameActivation && !sameScope &&
                ReferenceEquals(activation.BoundRun, run) && ReferenceEquals(activation.Services.Run, run);
            if (!sameRoom && !roomChanged)
                throw new InvalidOperationException("V6 checkpoint continuity requires the captured source activation or the exact newly bound target activation.");

            // A successful continuation is idempotent even though its publication now names the prior witness as source.
            if (IsCheckpointWitnessCurrent(previous, composition, authority) &&
                previous.Revision == authority.ActiveExpeditionRevision && ReferenceEquals(previous.Run, run) &&
                sameRoom && ReferenceEquals(previous.Activation, activation) &&
                ReferenceEquals(previous.Scope, scope) && sameNode && sameRoomIdentity &&
                ReferenceEquals(activation.BoundRun, previous.ActivationBoundRun) &&
                ReferenceEquals(activation.Services.Run, previous.ActivationBoundRun)) return previous;

            ExpeditionConfirmedPublicationWitness publication = _confirmedPublication;
            ExpeditionSaveData publishedCheckpoint = publication == null ? null : publication.ConfirmedExpedition;
            if (publication == null || !ReferenceEquals(publication, _confirmedPublication) ||
                !IsConfirmedPublicationCurrent(publication, composition, authority) ||
                publication.Revision <= previous.Revision ||
                !ReferenceEquals(publication.Application, _application) ||
                !ReferenceEquals(publication.Owner, _owner) || !ReferenceEquals(publication.Run, run) ||
                !ReferenceEquals(publication.PlayerMotor, previous.PlayerMotor) ||
                !ReferenceEquals(publication.ItemCollector, previous.ItemCollector) ||
                publication.PlayerMotor.ActorId != previous.ActorId || !publication.HasV6SourceLineage ||
                !ReferenceEquals(publication.SourceCheckpointWitness, previous) ||
                !ReferenceEquals(publication.SourceRun, previous.Run) ||
                publication.PreparedAtRevision != previous.Revision ||
                !ReferenceEquals(publication.SourceActivation, previous.Activation) ||
                !ReferenceEquals(publication.SourceActivationBoundRun, previous.ActivationBoundRun) ||
                !ReferenceEquals(publication.SourceScope, previous.Scope) ||
                publication.SourceRoomInstanceId != previous.RoomInstanceId ||
                !string.Equals(publication.SourceNodeId, previous.NodeId, StringComparison.Ordinal) ||
                publishedCheckpoint == null || !ExpeditionStatesMatch(publishedCheckpoint, checkpoint) ||
                !string.Equals(publishedCheckpoint.currentNodeId, activation.NodeId, StringComparison.Ordinal))
                throw new InvalidOperationException("No exact V6 confirmed publication connects the captured source to this activated checkpoint.");

            ValidatePendingRoomChangeV6Continuation(previous, publication, activation, scope, run,
                authority.ActiveExpeditionRevision, checkpoint);

            ExpeditionSaveData priorCheckpointState = _checkpointBindingState;
            long priorCheckpointRevision = _checkpointBindingRevision;
            object creationToken = new object();
            _checkpointContinuationWitnessCreationToken = creationToken;
            try
            {
                _checkpointBindingState = checkpoint.Clone();
                _checkpointBindingRevision = authority.ActiveExpeditionRevision;
                ExpeditionCheckpointBindingWitness continued =
                    ExpeditionCheckpointBindingWitness.CreateAfterConfirmedV6Continuation(this, creationToken);
                if (!ReferenceEquals(continued.Application, _application) ||
                    !ReferenceEquals(continued.Owner, _owner) || continued.RunId != _runId ||
                    continued.RouteGenerationVersion != _routeGenerationVersion ||
                    !string.Equals(continued.ClassId, _classId, StringComparison.Ordinal) ||
                    !string.Equals(continued.RaceId, _raceId, StringComparison.Ordinal) ||
                    !ReferenceEquals(continued.Run, run) || !ReferenceEquals(continued.Activation, activation) ||
                    !ReferenceEquals(continued.ActivationBoundRun, activation.BoundRun) ||
                    continued.RoomInstanceId != activation.RoomInstanceId ||
                    continued.Revision != authority.ActiveExpeditionRevision ||
                    !ExpeditionStatesMatch(continued.Checkpoint, checkpoint) ||
                    !string.Equals(continued.NodeId, activation.NodeId, StringComparison.Ordinal) ||
                    !ReferenceEquals(continued.Scope, scope) || !ReferenceEquals(continued.PlayerMotor, player) ||
                    !ReferenceEquals(continued.ItemCollector, collector) || continued.ActorId != previous.ActorId)
                    throw new InvalidOperationException("The continued V6 witness did not retain the exact active checkpoint, run, activation and actor.");

                _checkpointBinding = continued;
                _pendingV6CheckpointContinuation = null;
                return continued;
            }
            catch
            {
                _checkpointBindingState = priorCheckpointState;
                _checkpointBindingRevision = priorCheckpointRevision;
                _checkpointBinding = previous;
                throw;
            }
            finally
            {
                _checkpointContinuationWitnessCreationToken = null;
            }
        }

        private void CapturePendingRoomChangeV6ContinuationBeforeOwnerCheck()
        {
            if (_pendingV6CheckpointContinuation != null || _disposed ||
                !_checkpointBindAttempted || !_checkpointBinderReturned || !_checkpointBindingValidated ||
                _checkpointBinding == null || _checkpointBindingState == null)
                return;
#if UNITY_EDITOR
            if (_v7InitializationBinding != null) return;
#endif
            ExpeditionCheckpointBindingWitness previous = _checkpointBinding;
            ExpeditionConfirmedPublicationWitness publication = _confirmedPublication;
            ExpeditionRoomActivationRegistration targetActivation = _currentActivation;
            if (previous == null || publication == null || targetActivation == null ||
                !publication.HasV6SourceLineage || !ReferenceEquals(publication.SourceCheckpointWitness, previous) ||
                !ReferenceEquals(publication.SourceRun, previous.Run) ||
                publication.PreparedAtRevision != previous.Revision ||
                !ReferenceEquals(publication.SourceActivation, previous.Activation) ||
                !ReferenceEquals(publication.SourceActivationBoundRun, previous.ActivationBoundRun) ||
                !ReferenceEquals(publication.SourceScope, previous.Scope) ||
                publication.SourceRoomInstanceId != previous.RoomInstanceId ||
                !string.Equals(publication.SourceNodeId, previous.NodeId, StringComparison.Ordinal) ||
                previous.Revision != _checkpointBindingRevision ||
                !ExpeditionStatesMatch(previous.Checkpoint, _checkpointBindingState))
                return;

            ExpeditionRunConfiguration targetRun = _application == null ? null : _application.ActiveRun;
            ExpeditionSaveData targetCheckpoint = _application == null ? null : _application.ActiveExpedition;
            long targetRevision = _application == null ? -1 : _application.ActiveExpeditionRevision;
            RoomLifetimeScope targetScope = targetActivation.Scope;
            if (targetRun == null || targetCheckpoint == null || !ReferenceEquals(publication.Run, targetRun) ||
                !ReferenceEquals(targetRun, _publishedRun) || publication.Revision != targetRevision ||
                !ExpeditionStatesMatch(publication.ConfirmedExpedition, targetCheckpoint) ||
                !string.Equals(targetCheckpoint.currentNodeId, targetActivation.NodeId, StringComparison.Ordinal) ||
                !string.Equals(targetRun.RunId.ToString(), _runId.ToString(), StringComparison.Ordinal) ||
                targetRevision <= previous.Revision || targetActivation.State != ExpeditionRoomActivationState.Bound ||
                targetActivation.RunId != _runId || ReferenceEquals(targetScope, null) ||
                ReferenceEquals(targetActivation, previous.Activation) || ReferenceEquals(targetScope, previous.Scope) ||
                !ReferenceEquals(targetActivation.BoundRun, targetRun) || targetActivation.Services == null ||
                !ReferenceEquals(targetActivation.Services.Run, targetRun) ||
                targetActivation.RoomInstanceId != _application.ActiveRoomInstanceId ||
                targetActivation.RoomInstanceId != ExpeditionRoomIdentity.ForNode(_runId, targetActivation.NodeId))
                return;

            _pendingV6CheckpointContinuation = new PendingV6CheckpointContinuation(
                previous, publication, targetActivation, targetScope, targetRun, targetRevision,
                targetCheckpoint, targetActivation.NodeId, targetActivation.RoomInstanceId);
        }

        private void ValidatePendingRoomChangeV6Continuation(ExpeditionCheckpointBindingWitness previous,
            ExpeditionConfirmedPublicationWitness publication, ExpeditionRoomActivationRegistration activation,
            RoomLifetimeScope scope, ExpeditionRunConfiguration run, long revision, ExpeditionSaveData checkpoint)
        {
            PendingV6CheckpointContinuation pending = _pendingV6CheckpointContinuation;
            if (pending == null) return;
            if (!ReferenceEquals(pending.SourceCheckpointWitness, previous) ||
                !ReferenceEquals(pending.ConfirmedPublication, publication) ||
                !ReferenceEquals(pending.TargetActivation, activation) ||
                !ReferenceEquals(pending.TargetScope, scope) || !ReferenceEquals(pending.TargetRun, run) ||
                pending.TargetRevision != revision || pending.TargetRoomInstanceId != activation.RoomInstanceId ||
                !string.Equals(pending.TargetNodeId, activation.NodeId, StringComparison.Ordinal) ||
                !ExpeditionStatesMatch(pending.TargetCheckpoint, checkpoint))
                throw new InvalidOperationException("The pending V6 room-change continuation no longer matches its exact durable activation tuple.");
        }

        internal ExpeditionReadinessPreparedPublication PrepareCommittedPublication(
            ExpeditionRunConfiguration run,
            ExpeditionSaveData candidateSave,
            WeaponCatalog weaponCatalog,
            ArmorCatalog armorCatalog)
        {
            EnsureLive();
#if UNITY_EDITOR
            if (_v7InitializationBinding != null)
                throw new InvalidOperationException("An admitted V7 session must use its V7 commit owner, never a V6 publication.");
#endif
            if (run == null) throw new ArgumentNullException(nameof(run));
            if (candidateSave == null) throw new ArgumentNullException(nameof(candidateSave));
            ExpeditionReadinessCompositionView view = CaptureOwnerView();
            ExpeditionRoomActivationRegistration activation = _currentActivation;
            if (activation == null || activation.State != ExpeditionRoomActivationState.Bound ||
                !view.IsReady || !ReferenceEquals(view.PlayerMotor, activation.PlayerMotor) ||
                !ReferenceEquals(view.ItemCollector, activation.ItemCollector) ||
                !ReferenceEquals(view.WeaponCatalog, weaponCatalog) || !ReferenceEquals(view.ArmorCatalog, armorCatalog) ||
                view.PlayerMotor == null || view.ItemCollector == null || _checkpointBinding == null ||
                !run.RunId.Equals(_runId) || !string.Equals(run.ClassId, _classId, StringComparison.Ordinal) ||
                !string.Equals(run.RaceId, _raceId, StringComparison.Ordinal) ||
                !ReferenceEquals(run.Inventory.Catalog, view.ItemCatalog) ||
                !ReferenceEquals(_application.ActiveRun, run) && !run.RunId.Equals(_application.ActiveRun?.RunId ?? default))
                throw new InvalidOperationException("Only the live bound session can prepare a committed publication.");

            if (!string.Equals(candidateSave.runId, _runId.ToString(), StringComparison.Ordinal) ||
                !string.Equals(candidateSave.classId, _classId, StringComparison.Ordinal) ||
                !string.Equals(candidateSave.raceId, _raceId, StringComparison.Ordinal) ||
                candidateSave.generationVersion != _routeGenerationVersion)
                throw new InvalidOperationException("The candidate save belongs to another run or route.");

            long observedRevision = _application.ActiveExpeditionRevision;
            ExpeditionPlayerRunBinder.PreparedCommittedRunPublication prepared =
                ExpeditionPlayerRunBinder.PrepareCommittedRunPublication(
                    run, candidateSave, view.PlayerMotor, view.ItemCollector, weaponCatalog, armorCatalog);
            _preparedPublicationConstructionInProgress = true;
            try
            {
                return ExpeditionReadinessPreparedPublication.CreateFromRegistration(this, activation,
                    prepared, candidateSave, observedRevision, _preparedPublicationCreationToken);
            }
            finally
            {
                _preparedPublicationConstructionInProgress = false;
            }
        }

#if UNITY_EDITOR
        internal ExpeditionReadinessPreparedPublication PrepareCommittedV7Publication(
            ApplicationBootstrapper.F10V7SessionInitializationBinding binding,
            ExpeditionSaveData candidateCommon, WeaponCatalog weaponCatalog, ArmorCatalog armorCatalog,
            long expectedRevision, out ExpeditionSaveData capturedCommonCandidate, out string error)
        {
            capturedCommonCandidate = null;
            error = string.Empty;
            EnsureLive();
            if (_v7InitializationBinding == null || !ReferenceEquals(binding, _v7InitializationBinding) ||
                !binding.IsCurrentFor(_application, _owner) || expectedRevision != _v7CurrentRevision ||
                expectedRevision != _application.ActiveExpeditionRevision ||
                !_application.IsCurrentV7PublishedSession(binding, this, expectedRevision) ||
                candidateCommon == null || weaponCatalog == null || armorCatalog == null)
            {
                error = "The V7 binder preparation requires this exact current admitted session and revision.";
                return null;
            }

            ExpeditionReadinessCompositionView view = CaptureOwnerView();
            ExpeditionRoomActivationRegistration activation = _currentActivation;
            ExpeditionSaveData currentState = _application.ActiveExpedition;
            if (activation == null || activation.State != ExpeditionRoomActivationState.Bound ||
                !view.IsReady || !ReferenceEquals(view.Run, binding.Run) ||
                !ReferenceEquals(_application.ActiveRun, binding.Run) || currentState == null ||
                !ExpeditionStatesMatch(currentState, _v7CurrentProjection.CompositionReadOnlyView) ||
                !ReferenceEquals(view.PlayerMotor, activation.PlayerMotor) ||
                !ReferenceEquals(view.ItemCollector, activation.ItemCollector) ||
                !ReferenceEquals(view.WeaponCatalog, weaponCatalog) ||
                !ReferenceEquals(view.ArmorCatalog, armorCatalog) || view.PlayerMotor == null ||
                view.ItemCollector == null || _checkpointBinding == null ||
                !string.Equals(currentState.currentNodeId, F10V7TutorialAdvanceCandidate.TutorialNodeId,
                    StringComparison.Ordinal) ||
                !string.Equals(candidateCommon.currentNodeId, F10V7TutorialAdvanceCandidate.C1NodeId,
                    StringComparison.Ordinal) ||
                !SaveIdentityMatches(candidateCommon, binding.Run) ||
                !ReferenceEquals(binding.Run.Inventory.Catalog, view.ItemCatalog) ||
                !ReferenceEquals(view.ItemCollector.Inventory, binding.Run.Inventory) ||
                !string.Equals(candidateCommon.inventorySnapshotJson,
                    JsonUtility.ToJson(binding.Run.Inventory.CreateSnapshot()), StringComparison.Ordinal))
            {
                error = "The live Tutorial actor, route, inventory, or candidate does not match the exact V7 binder owner.";
                return null;
            }

            ExpeditionSaveData captured = candidateCommon.Clone();
            try
            {
                captured.inventorySnapshotJson = JsonUtility.ToJson(binding.Run.Inventory.CreateSnapshot());
                captured.healthPotionCharges = ExpeditionSaveMapper.GetHealthPotionCharges(binding.Run.Inventory);
                captured.maximumHealth = view.PlayerMotor.CombatStats.MaximumHealth;
                captured.currentHealth = view.PlayerMotor.CurrentHealth;
                captured.maximumEnergy = view.PlayerMotor.MaximumEnergy;
                captured.currentEnergy = view.PlayerMotor.CurrentEnergy;

                ExpeditionPlayerRunBinder.PreparedCommittedRunPublication prepared =
                    ExpeditionPlayerRunBinder.PrepareCommittedRunPublication(binding.Run, captured,
                        view.PlayerMotor, view.ItemCollector, weaponCatalog, armorCatalog);
                if (!ReferenceEquals(prepared.Run, binding.Run))
                    throw new InvalidOperationException("The binder prepared a different expedition run.");

                _preparedPublicationConstructionInProgress = true;
                try
                {
                    ExpeditionReadinessPreparedPublication publication =
                        ExpeditionReadinessPreparedPublication.CreateFromRegistration(this, activation,
                            prepared, captured, expectedRevision, _preparedPublicationCreationToken);
                    publication.ApplyToSave(captured);
                    if (expectedRevision != _application.ActiveExpeditionRevision ||
                        !_application.IsCurrentV7PublishedSession(binding, this, expectedRevision) ||
                        !IsCurrentActivation(activation) || activation.State != ExpeditionRoomActivationState.Bound)
                        throw new InvalidOperationException("The V7 App or actor binding changed during live snapshot capture.");
                    capturedCommonCandidate = captured;
                    return publication;
                }
                finally { _preparedPublicationConstructionInProgress = false; }
            }
            catch (Exception exception)
            {
                capturedCommonCandidate = null;
                error = "The real V7 actor snapshot could not be prepared: " + exception.Message;
                return null;
            }
        }

        internal bool CanPromoteAdmittedV7Snapshot(
            ApplicationBootstrapper.F10V7SessionInitializationBinding binding,
            string confirmedJson, F10V7ExpeditionReadProjection confirmedProjection,
            long expectedRevision, long nextRevision)
        {
            ExpeditionRoomActivationRegistration activation = _currentActivation;
            return !_disposed && _v7InitializationBinding != null &&
                ReferenceEquals(binding, _v7InitializationBinding) && binding.IsCurrentFor(_application, _owner) &&
                confirmedProjection != null && !string.IsNullOrWhiteSpace(confirmedJson) &&
                nextRevision == expectedRevision + 1 && _v7CurrentRevision == expectedRevision &&
                _v7CurrentRevision == _application.ActiveExpeditionRevision &&
                _confirmedPublication == null && _checkpointBinding != null &&
                _checkpointBinding.Revision == binding.PublishedRevision &&
                _checkpointBindingRevision == binding.PublishedRevision &&
                activation != null && activation.State == ExpeditionRoomActivationState.Bound &&
                string.Equals(activation.NodeId, F10V7TutorialAdvanceCandidate.TutorialNodeId,
                    StringComparison.Ordinal) &&
                string.Equals(confirmedProjection.SourceStateV7.currentNodeId,
                    F10V7TutorialAdvanceCandidate.C1NodeId, StringComparison.Ordinal) &&
                confirmedProjection.CheckpointAuthorityV7 != null &&
                string.Equals(confirmedProjection.CheckpointAuthorityV7.roomNodeId,
                    F10V7TutorialAdvanceCandidate.C1NodeId, StringComparison.Ordinal);
        }

        internal bool CanCompleteAdmittedV7SnapshotPromotion(
            ApplicationBootstrapper.F10V7SessionInitializationBinding binding,
            string confirmedJson, F10V7ExpeditionReadProjection confirmedProjection,
            long expectedRevision, long nextRevision)
        {
            ExpeditionRoomActivationRegistration activation = _currentActivation;
            return !_disposed && _v7InitializationBinding != null &&
                ReferenceEquals(binding, _v7InitializationBinding) && binding.IsCurrentFor(_application, _owner) &&
                confirmedProjection != null && !string.IsNullOrWhiteSpace(confirmedJson) &&
                nextRevision == expectedRevision + 1 && _v7CurrentRevision == expectedRevision &&
                _application.ActiveExpeditionRevision == nextRevision &&
                _application.TryGetCurrentV7PublishedSnapshot(binding,
                    out F10V7ExpeditionReadProjection currentProjection, out string currentJson,
                    out long currentRevision) && currentRevision == nextRevision &&
                ReferenceEquals(currentProjection, confirmedProjection) &&
                string.Equals(currentJson, confirmedJson, StringComparison.Ordinal) &&
                ExpeditionStatesMatch(_application.ActiveExpedition, confirmedProjection.CompositionReadOnlyView) &&
                _confirmedPublication == null && _checkpointBinding != null &&
                _checkpointBinding.Revision == binding.PublishedRevision &&
                _checkpointBindingRevision == binding.PublishedRevision &&
                activation != null && activation.State == ExpeditionRoomActivationState.Bound &&
                string.Equals(activation.NodeId, F10V7TutorialAdvanceCandidate.TutorialNodeId,
                    StringComparison.Ordinal) &&
                string.Equals(confirmedProjection.SourceStateV7.currentNodeId,
                    F10V7TutorialAdvanceCandidate.C1NodeId, StringComparison.Ordinal);
        }

        internal bool IsAdmittedV7SnapshotCurrent(
            ApplicationBootstrapper.F10V7SessionInitializationBinding binding,
            string confirmedJson, F10V7ExpeditionReadProjection confirmedProjection, long revision)
        {
            return !_disposed && ReferenceEquals(binding, _v7InitializationBinding) &&
                _v7CurrentRevision == revision && ReferenceEquals(_v7CurrentProjection, confirmedProjection) &&
                string.Equals(_v7CurrentConfirmedJson, confirmedJson, StringComparison.Ordinal) &&
                _application.TryGetCurrentV7PublishedSnapshot(binding,
                    out F10V7ExpeditionReadProjection currentProjection, out string currentJson,
                    out long currentRevision) && currentRevision == revision &&
                ReferenceEquals(currentProjection, confirmedProjection) &&
                string.Equals(currentJson, confirmedJson, StringComparison.Ordinal) &&
                _application.ActiveExpeditionRevision == revision &&
                ExpeditionStatesMatch(_application.ActiveExpedition, confirmedProjection.CompositionReadOnlyView);
        }

        internal void RecordPromotedAdmittedV7Snapshot(string confirmedJson,
            F10V7ExpeditionReadProjection confirmedProjection, long revision)
        {
            if (IsAdmittedV7SnapshotCurrent(_v7InitializationBinding, confirmedJson,
                    confirmedProjection, revision)) return;
            if (confirmedProjection == null || revision != checked(_v7CurrentRevision + 1) ||
                !_application.TryGetCurrentV7PublishedSnapshot(_v7InitializationBinding,
                    out F10V7ExpeditionReadProjection currentProjection, out string currentJson,
                    out long currentRevision) || !ReferenceEquals(currentProjection, confirmedProjection) ||
                !string.Equals(currentJson, confirmedJson, StringComparison.Ordinal) ||
                currentRevision != revision || _application.ActiveExpeditionRevision != revision ||
                !ExpeditionStatesMatch(_application.ActiveExpedition, confirmedProjection.CompositionReadOnlyView))
                throw new InvalidOperationException("Only the App's exact current promoted V7 readback may update readiness state.");
            _v7CurrentConfirmedJson = confirmedJson;
            _v7CurrentProjection = confirmedProjection;
            _v7CurrentRevision = revision;
        }
#endif

        internal ExpeditionEncounterSessionSnapshotSource CreateSnapshotSource(RoomEncounterRuntimeContext context)
        {
            EnsureLive();
            if (context == null) throw new ArgumentNullException(nameof(context));
            ExpeditionRoomActivationRegistration activation = _currentActivation;
            if (activation == null || !activation.MatchesContext(context) || !context.IsCurrentRoomScope())
                throw new InvalidOperationException("The context must belong to the current exact room activation.");
            if (activation.Source != null)
            {
                if (ReferenceEquals(activation.Context, context) &&
                    activation.Context.ActivationGeneration == context.ActivationGeneration)
                    return activation.Source;
                throw new InvalidOperationException("A different context or epoch is already bound to this activation.");
            }

            _sourceConstructionInProgress = true;
            try
            {
                var source = new ExpeditionEncounterSessionSnapshotSource(this, context);
                activation.AttachSourceContext(context, source);
                return source;
            }
            finally
            {
                _sourceConstructionInProgress = false;
            }
        }

        internal long ValidateSnapshotSourceConstruction(RoomEncounterRuntimeContext context)
        {
            if (!IsOwnerActive || !_sourceConstructionInProgress || _disposed || context == null || _currentActivation == null ||
                !_currentActivation.MatchesContext(context) || _currentActivation.Source != null ||
                _currentActivation.Context != null)
                throw new InvalidOperationException("Snapshot sources are created only by the active registration.");
            return context.ActivationGeneration;
        }

        internal bool IsBoundSource(ExpeditionEncounterSessionSnapshotSource source,
            RoomEncounterRuntimeContext context, long activationGeneration)
        {
            ExpeditionRoomActivationRegistration activation = _currentActivation;
            return IsOwnerActive && source != null && activation != null &&
                activation.State != ExpeditionRoomActivationState.Disposed &&
                ReferenceEquals(activation.Source, source) && ReferenceEquals(activation.Context, context) &&
                activation.MatchesContext(context) && activationGeneration == context.ActivationGeneration;
        }

        internal CheckpointBindingWitnessData GetCheckpointBindingWitnessData()
        {
            EnsureLive();
            if (!_checkpointBindAttempted || !_checkpointBinderReturned || !_checkpointBindingValidated ||
                _checkpointBindingState == null || _currentActivation == null ||
                _currentActivation.State != ExpeditionRoomActivationState.Bound)
                throw new InvalidOperationException("No successful real binder operation is available for a checkpoint witness.");
            return new CheckpointBindingWitnessData(_application, _owner, _runId, _routeGenerationVersion,
                _classId, _raceId, _publishedRun, _currentActivation, _currentActivation.BoundRun,
                _currentActivation.RoomInstanceId, _checkpointBindingState.Clone(), _checkpointBindingRevision,
                _currentActivation.NodeId, _currentActivation.Scope, _currentActivation.PlayerMotor,
                _currentActivation.ItemCollector, _currentActivation.PlayerMotor.ActorId);
        }

        internal CheckpointBindingWitnessData GetCheckpointBindingWitnessDataForConfirmedV6Continuation(
            object creationToken)
        {
            EnsureLive();
            if (creationToken == null || !ReferenceEquals(_checkpointContinuationWitnessCreationToken, creationToken) ||
                !_checkpointBindAttempted || !_checkpointBinderReturned || !_checkpointBindingValidated ||
                _checkpointBindingState == null || _currentActivation == null ||
                _currentActivation.State != ExpeditionRoomActivationState.Bound)
                throw new InvalidOperationException("Only a validated V6 continuation may renew the original binder witness.");
#if UNITY_EDITOR
            if (_v7InitializationBinding != null)
                throw new InvalidOperationException("A V7 session cannot create a V6 checkpoint continuation witness.");
#endif
            return new CheckpointBindingWitnessData(_application, _owner, _runId, _routeGenerationVersion,
                _classId, _raceId, _publishedRun, _currentActivation, _currentActivation.BoundRun,
                _currentActivation.RoomInstanceId, _checkpointBindingState.Clone(), _checkpointBindingRevision,
                _currentActivation.NodeId, _currentActivation.Scope, _currentActivation.PlayerMotor,
                _currentActivation.ItemCollector, _currentActivation.PlayerMotor.ActorId);
        }

        internal PreparedPublicationSourceLineage CapturePreparedPublicationSourceLineage(
            ExpeditionRoomActivationRegistration activation,
            ExpeditionPlayerRunBinder.PreparedCommittedRunPublication prepared,
            ExpeditionSaveData candidateSave, long preparedAtRevision, object creationToken)
        {
            EnsureLive();
            if (!IsPreparedPublicationCreationToken(creationToken) || activation == null || prepared == null ||
                candidateSave == null || prepared.Run == null)
                throw new InvalidOperationException("Prepared publication source lineage is registration-owned.");
#if UNITY_EDITOR
            if (_v7InitializationBinding != null) return default;
#endif
            if (_pendingV6CheckpointContinuation != null)
                throw new InvalidOperationException("A pending durable room-change continuation must finish before another V6 publication can begin.");
            ExpeditionCheckpointBindingWitness source = _checkpointBinding;
            ExpeditionReadinessCompositionView view = CaptureOwnerView();
            ExpeditionReadinessAuthorityCapture authority = _application.CaptureEncounterReadinessAuthority(this);
            ExpeditionRunConfiguration sourceRun = authority == null ? null : authority.ActiveRun;
            ExpeditionSaveData sourceCheckpoint = authority == null ? null : authority.ActiveExpedition;
            RoomLifetimeScope sourceScope = activation.Scope;
            if (source == null || !ReferenceEquals(source, _checkpointBinding) ||
                !ReferenceEquals(source.Application, _application) || !ReferenceEquals(source.Owner, _owner) ||
                !ReferenceEquals(source.Activation, activation) || !ReferenceEquals(source.Scope, sourceScope) ||
                !ReferenceEquals(source.Run, sourceRun) || !ReferenceEquals(sourceRun, _publishedRun) ||
                !ReferenceEquals(sourceRun, _application.ActiveRun) || view == null || !view.IsReady ||
                !ReferenceEquals(view.Owner, _owner) || !ReferenceEquals(view.Application, _application) ||
                !ReferenceEquals(view.ReadinessRegistration, this) || !ReferenceEquals(view.Run, sourceRun) ||
                authority == null || authority.State != ExpeditionReadinessAuthorityState.Active ||
                authority.ActiveExpeditionRevision != preparedAtRevision ||
                _application.ActiveExpeditionRevision != preparedAtRevision || source.Revision != preparedAtRevision ||
                source.Revision != _checkpointBindingRevision || sourceCheckpoint == null ||
                !ExpeditionStatesMatch(source.Checkpoint, sourceCheckpoint) ||
                !ExpeditionStatesMatch(_checkpointBindingState, sourceCheckpoint) ||
                !string.Equals(source.NodeId, sourceCheckpoint.currentNodeId, StringComparison.Ordinal) ||
                !source.RoomInstanceId.IsValid || activation.State != ExpeditionRoomActivationState.Bound ||
                !ReferenceEquals(activation, _currentActivation) ||
                !ReferenceEquals(activation.PlayerMotor, view.PlayerMotor) ||
                !ReferenceEquals(activation.ItemCollector, view.ItemCollector) ||
                !ReferenceEquals(activation.BoundRun, source.ActivationBoundRun) ||
                activation.Services == null || !ReferenceEquals(activation.Services.Run, source.ActivationBoundRun) ||
                activation.RoomInstanceId != source.RoomInstanceId || sourceScope == null || sourceScope.IsDisposed ||
                !sourceScope.isActiveAndEnabled || sourceScope.RoomInstanceId != source.RoomInstanceId ||
                !string.Equals(activation.NodeId, source.NodeId, StringComparison.Ordinal) ||
                !string.Equals(sourceCheckpoint.currentNodeId, activation.NodeId, StringComparison.Ordinal) ||
                !string.Equals(prepared.Run.RunId.ToString(), source.Run.RunId.ToString(), StringComparison.Ordinal) ||
                !string.Equals(prepared.Run.ClassId, _classId, StringComparison.Ordinal) ||
                !string.Equals(prepared.Run.RaceId, _raceId, StringComparison.Ordinal))
                throw new InvalidOperationException("V6 publication preparation no longer has the exact current checkpoint source lineage.");

            return new PreparedPublicationSourceLineage(source, sourceRun, activation, preparedAtRevision);
        }

        internal ConfirmedPublicationWitnessData GetConfirmedPublicationWitnessData(
            ExpeditionReadinessPreparedPublication publication, ExpeditionReadinessPublicationCheck check)
        {
            EnsureLive();
            if (publication == null || check == null || check.Status != ExpeditionReadinessPublicationStatus.Confirmed ||
                !ReferenceEquals(publication.Registration, this) || !ReferenceEquals(publication.Activation, _currentActivation) ||
                _disposed || _currentActivation == null || _currentActivation.State != ExpeditionRoomActivationState.Bound ||
                _checkpointBinding == null || publication.Run == null || !publication.ActorPublishReturned ||
                !publication.Run.RunId.Equals(_runId) || check.ConfirmedExpedition == null ||
                check.ConfirmedRevision <= publication.PreparedAtRevision)
                throw new InvalidOperationException("The confirmed publication is not owned by this live bound session.");
#if UNITY_EDITOR
            if (_v7InitializationBinding != null)
            {
                ExpeditionReadinessPublicationCheck exact = _application.CheckConfirmedEncounterPublication(this, publication);
                if (exact.Status != ExpeditionReadinessPublicationStatus.Confirmed ||
                    exact.ConfirmedRevision != check.ConfirmedRevision || exact.ConfirmedExpedition == null ||
                    !ExpeditionStatesMatch(exact.ConfirmedExpedition, check.ConfirmedExpedition))
                    throw new InvalidOperationException("The V7 binder witness lacks the exact App pending repository receipt.");
            }
#endif
            PreparedPublicationSourceLineage sourceLineage = publication.SourceLineage;
#if UNITY_EDITOR
            bool requiresV6Lineage = _v7InitializationBinding == null;
#else
            bool requiresV6Lineage = true;
#endif
            if (requiresV6Lineage && (!sourceLineage.IsV6 || sourceLineage.SourceCheckpointWitness == null ||
                sourceLineage.SourceRun == null || sourceLineage.SourceActivation == null ||
                sourceLineage.PreparedAtRevision != publication.PreparedAtRevision))
                throw new InvalidOperationException("The confirmed V6 publication lacks its captured source checkpoint lineage.");
            return new ConfirmedPublicationWitnessData(_application, _owner, _runId, _routeGenerationVersion,
                check.ConfirmedRevision, check.ConfirmedExpedition, publication.Run,
                _currentActivation.PlayerMotor, _currentActivation.ItemCollector,
                _currentActivation.Scope, _currentActivation.NodeId, sourceLineage);
        }

        internal void RecordConfirmedPublication(ExpeditionReadinessPreparedPublication publication,
            ExpeditionReadinessPublicationCheck check)
        {
            if (_pendingV6CheckpointContinuation != null)
                throw new InvalidOperationException("A pending durable room-change continuation cannot be replaced by another publication.");
            ConfirmedPublicationWitnessData data = GetConfirmedPublicationWitnessData(publication, check);
            _confirmedPublication = ExpeditionConfirmedPublicationWitness.CreateAfterConfirmedPublish(this, publication, check);
            _publishedRun = data.Run;
        }

        internal void RecordActiveAuthorityObserved()
        {
            EnsureLive();
            _hasObservedActiveAuthority = true;
        }

        internal bool IsActivationCreationToken(object token)
        {
            return IsOwnerActive && ReferenceEquals(_activationCreationToken, token);
        }

        internal bool IsPreparedPublicationCreationToken(object token)
        {
            return IsOwnerActive && _preparedPublicationConstructionInProgress &&
                ReferenceEquals(_preparedPublicationCreationToken, token);
        }

        internal bool IsCurrentActivation(ExpeditionRoomActivationRegistration activation)
        {
            return IsOwnerActive && activation != null && ReferenceEquals(_currentActivation, activation) &&
                activation.State != ExpeditionRoomActivationState.Faulted &&
                activation.State != ExpeditionRoomActivationState.Disposed;
        }

        internal bool IsCheckpointWitnessCurrent(ExpeditionCheckpointBindingWitness witness,
            ExpeditionReadinessCompositionView composition, ExpeditionReadinessAuthorityCapture authority)
        {
            bool openingWitnessCurrent = IsOwnerActive && witness != null && !IsDisposed && composition != null && authority != null &&
                ReferenceEquals(witness.Application, _application) &&
                ReferenceEquals(witness.Owner, _owner) && witness.RunId == _runId &&
                witness.RouteGenerationVersion == _routeGenerationVersion &&
                string.Equals(witness.ClassId, _classId, StringComparison.Ordinal) &&
                string.Equals(witness.RaceId, _raceId, StringComparison.Ordinal) &&
                witness.Revision == authority.ActiveExpeditionRevision &&
                ExpeditionStatesMatch(witness.Checkpoint, authority.ActiveExpedition) &&
                ReferenceEquals(witness.PlayerMotor, composition.PlayerMotor) &&
                ReferenceEquals(witness.ItemCollector, composition.ItemCollector) &&
                composition.PlayerMotor != null && composition.PlayerMotor.ActorId == witness.ActorId &&
                authority.ActiveRun != null && authority.ActiveRun.RunId == _runId &&
                authority.ActiveExpedition != null && SaveIdentityMatches(authority.ActiveExpedition, authority.ActiveRun);
#if UNITY_EDITOR
            if (openingWitnessCurrent) return true;
            if (_v7InitializationBinding == null || witness == null || !ReferenceEquals(witness, _checkpointBinding) ||
                composition == null || authority == null || authority.State != ExpeditionReadinessAuthorityState.Active ||
                _confirmedPublication == null || _currentActivation == null ||
                _currentActivation.State != ExpeditionRoomActivationState.Bound ||
                _currentActivation.Scope == null || _currentActivation.Scope.IsDisposed ||
                !_currentActivation.Scope.isActiveAndEnabled ||
                _confirmedPublication.Revision != authority.ActiveExpeditionRevision ||
                _v7CurrentRevision != authority.ActiveExpeditionRevision ||
                !ExpeditionStatesMatch(_confirmedPublication.ConfirmedExpedition, authority.ActiveExpedition) ||
                !ReferenceEquals(_confirmedPublication.Application, _application) ||
                !ReferenceEquals(_confirmedPublication.Owner, _owner) ||
                !ReferenceEquals(_confirmedPublication.Run, authority.ActiveRun) ||
                !ReferenceEquals(_confirmedPublication.PlayerMotor, composition.PlayerMotor) ||
                !ReferenceEquals(_confirmedPublication.ItemCollector, composition.ItemCollector) ||
                !ReferenceEquals(witness.PlayerMotor, composition.PlayerMotor) ||
                !ReferenceEquals(witness.ItemCollector, composition.ItemCollector) ||
                witness.RunId != _runId || witness.RouteGenerationVersion != _routeGenerationVersion ||
                witness.Revision != _v7InitializationBinding.PublishedRevision ||
                !string.Equals(witness.NodeId, _v7InitializationBinding.Checkpoint.currentNodeId,
                    StringComparison.Ordinal) || !ReferenceEquals(_confirmedPublication.Scope, witness.Scope) ||
                !string.Equals(_confirmedPublication.NodeId, witness.NodeId, StringComparison.Ordinal) ||
                _confirmedPublication.PlayerMotor.ActorId != witness.ActorId ||
                !string.Equals(authority.ActiveExpedition.currentNodeId,
                    F10V7TutorialAdvanceCandidate.C1NodeId, StringComparison.Ordinal) ||
                !string.Equals(_currentActivation.NodeId, F10V7TutorialAdvanceCandidate.C1NodeId,
                    StringComparison.Ordinal) || !ReferenceEquals(_currentActivation.PlayerMotor, witness.PlayerMotor) ||
                !ReferenceEquals(_currentActivation.ItemCollector, witness.ItemCollector))
                return false;
            return _application.IsCurrentV7PublishedSession(_v7InitializationBinding, this,
                authority.ActiveExpeditionRevision);
#else
            return openingWitnessCurrent;
#endif
        }

        internal bool IsConfirmedPublicationCurrent(ExpeditionConfirmedPublicationWitness witness,
            ExpeditionReadinessCompositionView composition, ExpeditionReadinessAuthorityCapture authority)
        {
            return IsOwnerActive && witness != null && !IsDisposed && composition != null && authority != null &&
                ReferenceEquals(witness.Application, _application) &&
                ReferenceEquals(witness.Owner, _owner) && witness.RunId == _runId &&
                witness.RouteGenerationVersion == _routeGenerationVersion &&
                ReferenceEquals(witness.PlayerMotor, composition.PlayerMotor) &&
                ReferenceEquals(witness.ItemCollector, composition.ItemCollector) &&
                authority.ActiveRun != null && authority.ActiveRun.RunId == _runId &&
                authority.ActiveExpedition != null && witness.Revision == authority.ActiveExpeditionRevision &&
                ReferenceEquals(witness.Run, authority.ActiveRun) &&
                ExpeditionStatesMatch(witness.ConfirmedExpedition, authority.ActiveExpedition);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _pendingV6CheckpointContinuation = null;
            _checkpointBinding = null;
            _confirmedPublication = null;
            _checkpointBindingState = null;
            _checkpointContinuationWitnessCreationToken = null;
            _publishedRun = null;
            _currentActivation?.Dispose();
        }

        private void ValidateCheckpointArguments(ExpeditionCheckpointBindingArguments arguments,
            ExpeditionRoomActivationRegistration activation)
        {
            ExpeditionReadinessCompositionView view = CaptureOwnerView();
#if UNITY_EDITOR
            bool v7BindingCurrent = _v7InitializationBinding != null &&
                _v7InitializationBinding.IsCurrentFor(_application, _owner) &&
                _application.ActiveExpeditionRevision == _v7InitializationBinding.AdmissionRevision &&
                _application.ActiveRun == null && _application.ActiveExpedition == null;
            ExpeditionSaveData expectedSave = _v7InitializationBinding == null
                ? _application.ActiveExpedition
                : _v7InitializationBinding.Checkpoint;
            bool runAuthorityMatches = _v7InitializationBinding == null
                ? ReferenceEquals(arguments.Run, _application.ActiveRun)
                : v7BindingCurrent && ReferenceEquals(arguments.Run, _v7InitializationBinding.Run);
#else
            ExpeditionSaveData expectedSave = _application.ActiveExpedition;
            bool runAuthorityMatches = ReferenceEquals(arguments.Run, _application.ActiveRun);
#endif
            if (activation == null || activation.State == ExpeditionRoomActivationState.Faulted ||
                activation.State == ExpeditionRoomActivationState.Disposed || activation.Services == null ||
                arguments.Run == null || arguments.Checkpoint == null ||
                arguments.Run.RunId != _runId || arguments.Run.Route.GenerationVersion != _routeGenerationVersion ||
                !string.Equals(arguments.Run.ClassId, _classId, StringComparison.Ordinal) ||
                !string.Equals(arguments.Run.RaceId, _raceId, StringComparison.Ordinal) ||
                !ReferenceEquals(arguments.Run, view.Run) || !runAuthorityMatches ||
                !ReferenceEquals(arguments.PlayerMotor, view.PlayerMotor) ||
                !ReferenceEquals(arguments.ItemCollector, view.ItemCollector) ||
                !ReferenceEquals(arguments.InputSource, view.InputSource) ||
                !ReferenceEquals(arguments.ItemCatalog, view.ItemCatalog) ||
                !ReferenceEquals(arguments.WeaponCatalog, view.WeaponCatalog) ||
                !ReferenceEquals(arguments.SkillCatalog, view.SkillCatalog) ||
                !ReferenceEquals(arguments.ArmorCatalog, view.ArmorCatalog) ||
                arguments.GroundLayers.value != LayerMask.GetMask("Ground") ||
                arguments.EnemyLayers.value != LayerMask.GetMask("Enemies") || arguments.Defense != 0 ||
                arguments.DropStager != null ||
                !ReferenceEquals(arguments.FortuneBrewRuntime, _application as IPlayerFortuneBrewRuntime) ||
                (arguments.Run.ClassId == "class.venator" || arguments.Run.ClassId == "class.magus") &&
                    !ReferenceEquals(arguments.RoomLifetimeScope, activation.Scope) ||
                !ReferenceEquals(arguments.PlayerMotor, activation.Services.PlayerMotor) ||
                !ReferenceEquals(arguments.ItemCollector, activation.Services.ItemCollector) ||
                !arguments.ActorId.IsValid || arguments.PlayerMotor == null || arguments.ItemCollector == null ||
                arguments.PlayerMotor.ActorId.IsValid || arguments.ItemCollector.Inventory != null ||
                view.PlayerObject == null || arguments.PlayerMotor.gameObject != view.PlayerObject ||
                arguments.ItemCollector.gameObject != view.PlayerObject)
                throw new InvalidOperationException("Checkpoint binding arguments must be the live composition's exact unbound actor references.");

            ExpeditionSaveData checkpoint = arguments.Checkpoint;
            if (!SaveIdentityMatches(checkpoint, arguments.Run) ||
                !string.Equals(checkpoint.currentNodeId, activation.NodeId, StringComparison.Ordinal) ||
                !ExpeditionStatesMatch(expectedSave, checkpoint) ||
                arguments.PlayerMotor.gameObject != arguments.ItemCollector.gameObject ||
                arguments.ItemCatalog == null || arguments.WeaponCatalog == null || arguments.SkillCatalog == null ||
                arguments.ArmorCatalog == null)
                throw new InvalidOperationException("The initial checkpoint and actor bindings do not match the active room/run.");

            if (arguments.Run.ClassId == "class.bellator")
            {
                if (arguments.ProjectilePool != null || arguments.ProjectileScope != null)
                    throw new InvalidOperationException("Bellator checkpoint binding must not require projectile resources.");
            }
            else if (arguments.ProjectilePool == null || !arguments.ProjectilePool.IsInitialized ||
                arguments.ProjectileScope == null || arguments.ProjectileScope.IsDisposed ||
                !ReferenceEquals(arguments.ProjectileScope.Pool, arguments.ProjectilePool) ||
                !IsDescendantOf(arguments.ProjectilePool.transform, activation.Scope.transform) ||
                !IsDescendantOf(arguments.ProjectileScope.transform, activation.Scope.transform))
                throw new InvalidOperationException("The initial ranged checkpoint bind must use real resources owned by its room.");
        }

        private ExpeditionReadinessCompositionView CaptureOwnerView()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ExpeditionSessionReadinessRegistration));
            if (_owner == null)
                throw new ObjectDisposedException(nameof(ExpeditionGameplayComposition));
            if (!_owner.isActiveAndEnabled)
                throw new InvalidOperationException("The composition owner is temporarily disabled.");
            ExpeditionReadinessCompositionView view = _owner.CaptureReadinessCompositionView();
            if (view == null || !ReferenceEquals(view.Owner, _owner) || !ReferenceEquals(view.Application, _application) ||
                !ReferenceEquals(view.ReadinessRegistration, this))
                throw new InvalidOperationException("The readiness registration is no longer the composition's active owner.");
            return view;
        }

        private ExpeditionSaveData CurrentExpectedExpedition()
        {
#if UNITY_EDITOR
            if (_v7InitializationBinding != null)
            {
                if (!_v7InitializationBinding.IsCurrentFor(_application, _owner))
                    return null;
                if (_application.TryGetCurrentV7PublishedSnapshot(_v7InitializationBinding,
                        out F10V7ExpeditionReadProjection projection, out _, out _))
                    return projection.CompositionReadOnlyView;

                // The first room activation precedes App publication. Permit only this exact,
                // still-empty admission state to bind its opening Tutorial checkpoint.
                return _application.ActiveRun == null && _application.ActiveExpedition == null &&
                    _application.ActiveExpeditionRevision == _v7InitializationBinding.AdmissionRevision
                    ? _v7InitializationBinding.Checkpoint
                    : null;
            }
#endif
            return _application.ActiveExpedition;
        }

        private void EnsureLive()
        {
            CaptureOwnerView();
        }

        private void ValidateRoomBindingResult(ExpeditionReadinessRoomBindingResult result,
            ExpeditionReadinessCompositionView composition, ExpeditionReadinessTransitionView transition,
            RoomLifetimeScope scope)
        {
            if (result == null || !ReferenceEquals(result.Application, _application) ||
                !ReferenceEquals(result.Controller, transition.Controller) || !ReferenceEquals(result.Scope, scope) ||
                !ReferenceEquals(result.CameraRig, composition.CameraRig) || result.CameraBounds == null ||
                !IsDescendantOf(result.CameraBounds.transform, transition.ActiveRoomRoot.transform) ||
                !ReferenceEquals(result.PlayerMotor, composition.PlayerMotor) ||
                !ReferenceEquals(result.ItemCollector, composition.ItemCollector) || result.Run == null ||
                result.Run.RunId != _runId || result.Run.Route.GenerationVersion != _routeGenerationVersion ||
#if UNITY_EDITOR
                (_v7InitializationBinding == null && !ReferenceEquals(result.Run, _application.ActiveRun)) ||
                (_v7InitializationBinding != null &&
                    (!_v7InitializationBinding.IsCurrentFor(_application, _owner) ||
                     !ReferenceEquals(result.Run, _v7InitializationBinding.Run))))
#else
                !ReferenceEquals(result.Run, _application.ActiveRun))
#endif
                throw new InvalidOperationException("The room services did not return evidence for the exact active composition.");

            if (_checkpointBinding != null)
                ValidateClassResources(result.Run, result.PlayerMotor, result.ItemCollector,
                    result.ProjectilePool, result.ProjectileScope, scope);
        }

        private void ValidateClassResources(ExpeditionRunConfiguration run, PlayerMotor2D playerMotor,
            ItemCollector2D itemCollector, ProjectilePool2D pool, RoomProjectileScope projectileScope,
            RoomLifetimeScope roomScope)
        {
            if (run == null || playerMotor == null || itemCollector == null ||
                !ReferenceEquals(itemCollector.Inventory, run.Inventory) ||
                !string.Equals(playerMotor.RaceId, run.RaceId, StringComparison.Ordinal) ||
                !string.Equals(itemCollector.RaceId, run.RaceId, StringComparison.Ordinal))
                throw new InvalidOperationException("The room's committed inventory/run identity did not bind to the live actor.");
            if (run.ClassId == "class.bellator")
            {
                if (!playerMotor.IsBellator || pool != null || projectileScope != null)
                    throw new InvalidOperationException("Bellator bindings must be real and must not require projectiles.");
                return;
            }
            if (run.ClassId == "class.venator" && !playerMotor.IsVenator ||
                run.ClassId == "class.magus" && !playerMotor.IsMagus ||
                (run.ClassId != "class.venator" && run.ClassId != "class.magus") ||
                pool == null || !pool.IsInitialized || projectileScope == null || projectileScope.IsDisposed ||
                !ReferenceEquals(projectileScope.Pool, pool) ||
                !IsDescendantOf(pool.transform, roomScope.transform) ||
                !IsDescendantOf(projectileScope.transform, roomScope.transform))
                throw new InvalidOperationException("Ranged bindings require the exact live class and room-owned projectile resources.");
        }

        private static bool ActorMatchesRun(ExpeditionRunConfiguration run, ActorId actorId,
            PlayerMotor2D playerMotor, ItemCollector2D itemCollector)
        {
            if (run == null || playerMotor == null || itemCollector == null ||
                !playerMotor.isActiveAndEnabled || !itemCollector.isActiveAndEnabled ||
                playerMotor.ActorId != actorId || !actorId.IsValid || playerMotor.CombatStats == null ||
                !string.Equals(playerMotor.RaceId, run.RaceId, StringComparison.Ordinal) ||
                !string.Equals(itemCollector.RaceId, run.RaceId, StringComparison.Ordinal) ||
                !ReferenceEquals(itemCollector.Inventory, run.Inventory) ||
                !ReferenceEquals(itemCollector.Catalog, run.Inventory.Catalog)) return false;
            return run.ClassId == "class.bellator" && playerMotor.IsBellator && !playerMotor.IsVenator && !playerMotor.IsMagus ||
                run.ClassId == "class.venator" && playerMotor.IsVenator && !playerMotor.IsBellator && !playerMotor.IsMagus ||
                run.ClassId == "class.magus" && playerMotor.IsMagus && !playerMotor.IsBellator && !playerMotor.IsVenator;
        }

        private static bool SaveIdentityMatches(ExpeditionSaveData save, ExpeditionRunConfiguration run)
        {
            return save != null && run != null &&
                string.Equals(save.runId, run.RunId.ToString(), StringComparison.Ordinal) &&
                save.seed == run.Seed && save.generationVersion == run.Route.GenerationVersion &&
                string.Equals(save.classId, run.ClassId, StringComparison.Ordinal) &&
                string.Equals(save.raceId, run.RaceId, StringComparison.Ordinal);
        }

        private static bool ExpeditionStatesMatch(ExpeditionSaveData left, ExpeditionSaveData right)
        {
            return left != null && right != null &&
                string.Equals(JsonUtility.ToJson(left), JsonUtility.ToJson(right), StringComparison.Ordinal);
        }

        private static bool IsDescendantOf(Transform candidate, Transform root)
        {
            return candidate != null && root != null && (candidate == root || candidate.IsChildOf(root));
        }

        private sealed class PendingV6CheckpointContinuation
        {
            internal PendingV6CheckpointContinuation(ExpeditionCheckpointBindingWitness sourceCheckpointWitness,
                ExpeditionConfirmedPublicationWitness confirmedPublication,
                ExpeditionRoomActivationRegistration targetActivation, RoomLifetimeScope targetScope,
                ExpeditionRunConfiguration targetRun, long targetRevision, ExpeditionSaveData targetCheckpoint,
                string targetNodeId, RoomInstanceId targetRoomInstanceId)
            {
                SourceCheckpointWitness = sourceCheckpointWitness;
                ConfirmedPublication = confirmedPublication;
                TargetActivation = targetActivation;
                TargetScope = targetScope;
                TargetRun = targetRun;
                TargetRevision = targetRevision;
                TargetCheckpoint = targetCheckpoint == null ? null : targetCheckpoint.Clone();
                TargetNodeId = targetNodeId;
                TargetRoomInstanceId = targetRoomInstanceId;
            }

            internal ExpeditionCheckpointBindingWitness SourceCheckpointWitness { get; }
            internal ExpeditionConfirmedPublicationWitness ConfirmedPublication { get; }
            internal ExpeditionRoomActivationRegistration TargetActivation { get; }
            internal RoomLifetimeScope TargetScope { get; }
            internal ExpeditionRunConfiguration TargetRun { get; }
            internal long TargetRevision { get; }
            internal ExpeditionSaveData TargetCheckpoint { get; }
            internal string TargetNodeId { get; }
            internal RoomInstanceId TargetRoomInstanceId { get; }
        }

        internal readonly struct CheckpointBindingWitnessData
        {
            internal CheckpointBindingWitnessData(ApplicationBootstrapper application, ExpeditionGameplayComposition owner,
                RunId runId, int routeGenerationVersion, string classId, string raceId,
                ExpeditionRunConfiguration run, ExpeditionRoomActivationRegistration activation,
                ExpeditionRunConfiguration activationBoundRun, RoomInstanceId roomInstanceId,
                ExpeditionSaveData checkpoint, long revision, string nodeId, RoomLifetimeScope scope,
                PlayerMotor2D playerMotor, ItemCollector2D itemCollector, ActorId actorId)
            {
                Application = application;
                Owner = owner;
                RunId = runId;
                RouteGenerationVersion = routeGenerationVersion;
                ClassId = classId;
                RaceId = raceId;
                Run = run;
                Activation = activation;
                ActivationBoundRun = activationBoundRun;
                RoomInstanceId = roomInstanceId;
                Checkpoint = checkpoint;
                Revision = revision;
                NodeId = nodeId;
                Scope = scope;
                PlayerMotor = playerMotor;
                ItemCollector = itemCollector;
                ActorId = actorId;
            }
            internal ApplicationBootstrapper Application { get; }
            internal ExpeditionGameplayComposition Owner { get; }
            internal RunId RunId { get; }
            internal int RouteGenerationVersion { get; }
            internal string ClassId { get; }
            internal string RaceId { get; }
            internal ExpeditionRunConfiguration Run { get; }
            internal ExpeditionRoomActivationRegistration Activation { get; }
            internal ExpeditionRunConfiguration ActivationBoundRun { get; }
            internal RoomInstanceId RoomInstanceId { get; }
            internal ExpeditionSaveData Checkpoint { get; }
            internal long Revision { get; }
            internal string NodeId { get; }
            internal RoomLifetimeScope Scope { get; }
            internal PlayerMotor2D PlayerMotor { get; }
            internal ItemCollector2D ItemCollector { get; }
            internal ActorId ActorId { get; }
        }

        internal readonly struct PreparedPublicationSourceLineage
        {
            internal PreparedPublicationSourceLineage(ExpeditionCheckpointBindingWitness sourceCheckpointWitness,
                ExpeditionRunConfiguration sourceRun, ExpeditionRoomActivationRegistration sourceActivation,
                long preparedAtRevision)
            {
                IsV6 = true;
                SourceCheckpointWitness = sourceCheckpointWitness ?? throw new ArgumentNullException(nameof(sourceCheckpointWitness));
                SourceRun = sourceRun ?? throw new ArgumentNullException(nameof(sourceRun));
                SourceActivation = sourceActivation ?? throw new ArgumentNullException(nameof(sourceActivation));
                PreparedAtRevision = preparedAtRevision;
                SourceActivationBoundRun = sourceCheckpointWitness.ActivationBoundRun;
                SourceScope = sourceCheckpointWitness.Scope;
                SourceNodeId = sourceCheckpointWitness.NodeId;
                SourceRoomInstanceId = sourceCheckpointWitness.RoomInstanceId;
            }

            internal bool IsV6 { get; }
            internal ExpeditionCheckpointBindingWitness SourceCheckpointWitness { get; }
            internal ExpeditionRunConfiguration SourceRun { get; }
            internal ExpeditionRoomActivationRegistration SourceActivation { get; }
            internal ExpeditionRunConfiguration SourceActivationBoundRun { get; }
            internal long PreparedAtRevision { get; }
            internal RoomLifetimeScope SourceScope { get; }
            internal string SourceNodeId { get; }
            internal RoomInstanceId SourceRoomInstanceId { get; }
        }

        internal readonly struct ConfirmedPublicationWitnessData
        {
            internal ConfirmedPublicationWitnessData(ApplicationBootstrapper application,
                ExpeditionGameplayComposition owner, RunId runId, int routeGenerationVersion,
                long revision, ExpeditionSaveData confirmedExpedition, ExpeditionRunConfiguration run,
                PlayerMotor2D playerMotor, ItemCollector2D itemCollector,
                RoomLifetimeScope scope, string nodeId, PreparedPublicationSourceLineage sourceLineage)
            {
                Application = application;
                Owner = owner;
                RunId = runId;
                RouteGenerationVersion = routeGenerationVersion;
                Revision = revision;
                ConfirmedExpedition = confirmedExpedition;
                Run = run;
                PlayerMotor = playerMotor;
                ItemCollector = itemCollector;
                Scope = scope;
                NodeId = nodeId;
                SourceLineage = sourceLineage;
            }
            internal ApplicationBootstrapper Application { get; }
            internal ExpeditionGameplayComposition Owner { get; }
            internal RunId RunId { get; }
            internal int RouteGenerationVersion { get; }
            internal long Revision { get; }
            internal ExpeditionSaveData ConfirmedExpedition { get; }
            internal ExpeditionRunConfiguration Run { get; }
            internal PlayerMotor2D PlayerMotor { get; }
            internal ItemCollector2D ItemCollector { get; }
            internal RoomLifetimeScope Scope { get; }
            internal string NodeId { get; }
            internal PreparedPublicationSourceLineage SourceLineage { get; }
        }
    }

    internal sealed class ExpeditionCheckpointBindingWitness
    {
        private readonly ExpeditionSaveData _checkpoint;

        private ExpeditionCheckpointBindingWitness(
            ExpeditionSessionReadinessRegistration.CheckpointBindingWitnessData data)
        {
            Application = data.Application;
            Owner = data.Owner;
            RunId = data.RunId;
            RouteGenerationVersion = data.RouteGenerationVersion;
            ClassId = data.ClassId;
            RaceId = data.RaceId;
            Run = data.Run;
            Activation = data.Activation;
            ActivationBoundRun = data.ActivationBoundRun;
            RoomInstanceId = data.RoomInstanceId;
            _checkpoint = data.Checkpoint == null ? null : data.Checkpoint.Clone();
            Revision = data.Revision;
            NodeId = data.NodeId;
            Scope = data.Scope;
            PlayerMotor = data.PlayerMotor;
            ItemCollector = data.ItemCollector;
            ActorId = data.ActorId;
        }

        internal ApplicationBootstrapper Application { get; }
        internal ExpeditionGameplayComposition Owner { get; }
        internal RunId RunId { get; }
        internal int RouteGenerationVersion { get; }
        internal string ClassId { get; }
        internal string RaceId { get; }
        internal ExpeditionRunConfiguration Run { get; }
        internal ExpeditionRoomActivationRegistration Activation { get; }
        internal ExpeditionRunConfiguration ActivationBoundRun { get; }
        internal RoomInstanceId RoomInstanceId { get; }
        internal ExpeditionSaveData Checkpoint => _checkpoint == null ? null : _checkpoint.Clone();
        internal long Revision { get; }
        internal string NodeId { get; }
        internal RoomLifetimeScope Scope { get; }
        internal PlayerMotor2D PlayerMotor { get; }
        internal ItemCollector2D ItemCollector { get; }
        internal ActorId ActorId { get; }

        internal static ExpeditionCheckpointBindingWitness CreateAfterSuccessfulBinder(
            ExpeditionSessionReadinessRegistration producer)
        {
            if (producer == null) throw new ArgumentNullException(nameof(producer));
            return new ExpeditionCheckpointBindingWitness(producer.GetCheckpointBindingWitnessData());
        }

        internal static ExpeditionCheckpointBindingWitness CreateAfterConfirmedV6Continuation(
            ExpeditionSessionReadinessRegistration producer, object creationToken)
        {
            if (producer == null) throw new ArgumentNullException(nameof(producer));
            return new ExpeditionCheckpointBindingWitness(
                producer.GetCheckpointBindingWitnessDataForConfirmedV6Continuation(creationToken));
        }
    }

    internal sealed class ExpeditionConfirmedPublicationWitness
    {
        private readonly ExpeditionSaveData _confirmedExpedition;

        private ExpeditionConfirmedPublicationWitness(
            ExpeditionSessionReadinessRegistration.ConfirmedPublicationWitnessData data)
        {
            Application = data.Application;
            Owner = data.Owner;
            RunId = data.RunId;
            RouteGenerationVersion = data.RouteGenerationVersion;
            Revision = data.Revision;
            _confirmedExpedition = data.ConfirmedExpedition == null ? null : data.ConfirmedExpedition.Clone();
            Run = data.Run;
            PlayerMotor = data.PlayerMotor;
            ItemCollector = data.ItemCollector;
            Scope = data.Scope;
            NodeId = data.NodeId;
            PreparedAtRevision = data.SourceLineage.PreparedAtRevision;
            HasV6SourceLineage = data.SourceLineage.IsV6;
            SourceCheckpointWitness = data.SourceLineage.SourceCheckpointWitness;
            SourceRun = data.SourceLineage.SourceRun;
            SourceActivation = data.SourceLineage.SourceActivation;
            SourceActivationBoundRun = data.SourceLineage.SourceActivationBoundRun;
            SourceScope = data.SourceLineage.SourceScope;
            SourceNodeId = data.SourceLineage.SourceNodeId;
            SourceRoomInstanceId = data.SourceLineage.SourceRoomInstanceId;
        }

        internal ApplicationBootstrapper Application { get; }
        internal ExpeditionGameplayComposition Owner { get; }
        internal RunId RunId { get; }
        internal int RouteGenerationVersion { get; }
        internal long Revision { get; }
        internal ExpeditionSaveData ConfirmedExpedition => _confirmedExpedition == null ? null : _confirmedExpedition.Clone();
        internal long ConfirmedRevision => Revision;
        internal RunId ConfirmedRunId => RunId;
        internal string ConfirmedNodeId => _confirmedExpedition?.currentNodeId ?? string.Empty;
        internal PlayerMotor2D PlayerMotor { get; }
        internal ItemCollector2D ItemCollector { get; }
        internal RoomLifetimeScope Scope { get; }
        internal string NodeId { get; }
        internal ExpeditionRunConfiguration Run { get; }
        internal bool HasV6SourceLineage { get; }
        internal ExpeditionCheckpointBindingWitness SourceCheckpointWitness { get; }
        internal ExpeditionRunConfiguration SourceRun { get; }
        internal ExpeditionRoomActivationRegistration SourceActivation { get; }
        internal ExpeditionRunConfiguration SourceActivationBoundRun { get; }
        internal long PreparedAtRevision { get; }
        internal RoomLifetimeScope SourceScope { get; }
        internal string SourceNodeId { get; }
        internal RoomInstanceId SourceRoomInstanceId { get; }

        internal static ExpeditionConfirmedPublicationWitness CreateAfterConfirmedPublish(
            ExpeditionSessionReadinessRegistration producer,
            ExpeditionReadinessPreparedPublication publication,
            ExpeditionReadinessPublicationCheck check)
        {
            if (producer == null) throw new ArgumentNullException(nameof(producer));
            return new ExpeditionConfirmedPublicationWitness(
                producer.GetConfirmedPublicationWitnessData(publication, check));
        }
    }

    internal sealed class ExpeditionReadinessPreparedPublication
    {
        private readonly ExpeditionSessionReadinessRegistration _registration;
        private readonly ExpeditionRoomActivationRegistration _activation;
        private readonly ExpeditionPlayerRunBinder.PreparedCommittedRunPublication _prepared;
        private readonly ExpeditionSaveData _candidateSave;
        private readonly long _preparedAtRevision;
        private readonly ExpeditionSessionReadinessRegistration.PreparedPublicationSourceLineage _sourceLineage;
        private ExpeditionConfirmedPublicationWitness _confirmedWitness;
        private bool _actorPublishReturned;

        private ExpeditionReadinessPreparedPublication(ExpeditionSessionReadinessRegistration registration,
            ExpeditionRoomActivationRegistration activation,
            ExpeditionPlayerRunBinder.PreparedCommittedRunPublication prepared,
            ExpeditionSaveData candidateSave, long preparedAtRevision, object creationToken)
        {
            _registration = registration ?? throw new ArgumentNullException(nameof(registration));
            if (!registration.IsPreparedPublicationCreationToken(creationToken))
                throw new InvalidOperationException("Prepared publications can only be created by a completed binder preparation.");
            _activation = activation ?? throw new ArgumentNullException(nameof(activation));
            _prepared = prepared ?? throw new ArgumentNullException(nameof(prepared));
            _candidateSave = candidateSave ?? throw new ArgumentNullException(nameof(candidateSave));
            _preparedAtRevision = preparedAtRevision;
            _sourceLineage = registration.CapturePreparedPublicationSourceLineage(
                activation, prepared, candidateSave, preparedAtRevision, creationToken);
        }

        internal static ExpeditionReadinessPreparedPublication CreateFromRegistration(
            ExpeditionSessionReadinessRegistration registration,
            ExpeditionRoomActivationRegistration activation,
            ExpeditionPlayerRunBinder.PreparedCommittedRunPublication prepared,
            ExpeditionSaveData candidateSave, long preparedAtRevision, object creationToken)
        {
            return new ExpeditionReadinessPreparedPublication(registration, activation,
                prepared, candidateSave, preparedAtRevision, creationToken);
        }

        internal ExpeditionRunConfiguration Run => _prepared.Run;
        internal ExpeditionSessionReadinessRegistration Registration => _registration;
        internal ExpeditionRoomActivationRegistration Activation => _activation;
        internal ExpeditionSaveData CandidateSave => _candidateSave;
        internal long PreparedAtRevision => _preparedAtRevision;
        internal ExpeditionSessionReadinessRegistration.PreparedPublicationSourceLineage SourceLineage => _sourceLineage;
        internal ExpeditionConfirmedPublicationWitness ConfirmedWitness => _confirmedWitness;
        internal bool ActorPublishReturned => _actorPublishReturned;

        internal void ApplyToSave(ExpeditionSaveData candidateSave)
        {
            EnsureCurrentOwner();
            if (!ReferenceEquals(candidateSave, _candidateSave))
                throw new InvalidOperationException("The prepared publication can only update its exact candidate object.");
            _prepared.ApplyToSave(candidateSave);
        }

        internal ExpeditionConfirmedPublicationWitness PublishConfirmed()
        {
            EnsureCurrentOwner();
            if (_confirmedWitness != null)
            {
                ExpeditionReadinessAuthorityCapture current = _registration.Application
                    .CaptureEncounterReadinessAuthority(_registration);
                ExpeditionConfirmedPublicationWitness witness = _confirmedWitness;
                if (current.State != ExpeditionReadinessAuthorityState.Active ||
                    !MatchesConfirmedReplaySnapshot(witness, _registration.ConfirmedPublication,
                        Run, current.ActiveRun, witness.Revision, current.ActiveExpeditionRevision,
                        witness.ConfirmedExpedition, current.ActiveExpedition) ||
                    !ReferenceEquals(witness.Application, _registration.Application) ||
                    !ReferenceEquals(witness.Owner, _registration.Owner) ||
                    !ReferenceEquals(witness.Run, Run) || witness.RunId != Run.RunId ||
                    witness.RouteGenerationVersion != _registration.RouteGenerationVersion ||
                    witness.ConfirmedRevision != witness.Revision ||
                    !ReferenceEquals(witness.PlayerMotor, _activation.PlayerMotor) ||
                    !ReferenceEquals(witness.ItemCollector, _activation.ItemCollector) ||
                    !ReferenceEquals(witness.Scope, _activation.Scope) ||
                    !string.Equals(witness.NodeId, _activation.NodeId, StringComparison.Ordinal))
                    throw new InvalidOperationException("The confirmed publication no longer belongs to a live session.");
                return witness;
            }

            ExpeditionReadinessPublicationCheck before = _registration.Application
                .CheckConfirmedEncounterPublication(_registration, this);
            if (before.Status != ExpeditionReadinessPublicationStatus.Confirmed ||
                before.ConfirmedRevision <= _preparedAtRevision)
                throw new InvalidOperationException("The candidate save is not yet durably confirmed by App.");

            _prepared.Publish();
            _actorPublishReturned = true;

            ExpeditionReadinessPublicationCheck after = _registration.Application
                .CheckConfirmedEncounterPublication(_registration, this);
            if (after.Status != ExpeditionReadinessPublicationStatus.Confirmed ||
                after.ConfirmedRevision != before.ConfirmedRevision ||
                after.ConfirmedExpedition == null || before.ConfirmedExpedition == null ||
                !string.Equals(JsonUtility.ToJson(after.ConfirmedExpedition),
                    JsonUtility.ToJson(before.ConfirmedExpedition), StringComparison.Ordinal))
                throw new InvalidOperationException("The confirmed state changed while the prepared actor publication ran.");

            _registration.RecordConfirmedPublication(this, after);
            _confirmedWitness = _registration.ConfirmedPublication;
            return _confirmedWitness;
        }

        private void EnsureCurrentOwner()
        {
            if (_registration.IsDisposed || !_registration.IsCurrentActivation(_activation) ||
                _activation.State != ExpeditionRoomActivationState.Bound)
                throw new InvalidOperationException("The prepared publication belongs to an ended or replaced activation.");
            ExpeditionReadinessCompositionView view = _registration.Owner.CaptureReadinessCompositionView();
            if (view == null || !ReferenceEquals(view.Owner, _registration.Owner) ||
                !ReferenceEquals(view.Application, _registration.Application) ||
                !ReferenceEquals(view.ReadinessRegistration, _registration) ||
                !ReferenceEquals(view.PlayerMotor, _activation.PlayerMotor) ||
                !ReferenceEquals(view.ItemCollector, _activation.ItemCollector))
                throw new InvalidOperationException("The prepared publication's live composition ownership changed.");
        }

        internal static bool MatchesConfirmedReplaySnapshot(object witness, object registeredWitness,
            object expectedRun, object activeRun, long witnessRevision, long activeRevision,
            ExpeditionSaveData witnessState, ExpeditionSaveData activeState)
        {
            return witness != null && ReferenceEquals(witness, registeredWitness) &&
                expectedRun != null && ReferenceEquals(expectedRun, activeRun) &&
                witnessRevision == activeRevision && witnessState != null && activeState != null &&
                string.Equals(JsonUtility.ToJson(witnessState), JsonUtility.ToJson(activeState), StringComparison.Ordinal);
        }
    }
}
