#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Luckbound.App;
using Luckbound.Content;
using Luckbound.Core.Combat;
using Luckbound.Core.Expeditions;
using Luckbound.Core.Identifiers;
using Luckbound.Core.Inventory;
using Luckbound.Core.Saves;
using Luckbound.Gameplay.Enemies;
using Luckbound.Gameplay.Input;
using Luckbound.Gameplay.Inventory;
using Luckbound.Gameplay.Movement;
using Luckbound.Gameplay.Rooms;
using NUnit.Framework;
using NUnit.Framework.Interfaces;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Luckbound.Tests.PlayMode
{
    public sealed class F10V6LinuxBootstrapEvidenceSetup : IPrebuildSetupWithTestData
    {
        internal const string ProcessASelector = "process-a";
        internal const string ProcessBSelector = "process-b";

        public void Setup(TestData testData)
        {
            if (testData == null || testData.TestMode != TestMode.PlayMode ||
                testData.TestPlatform != RuntimePlatform.LinuxEditor)
                throw new InvalidOperationException("The F10 Linux bootstrap receipt requires exactly the Linux Editor PlayMode test run.");

            ITest[] selectedLeaves = testData.TestList == null
                ? Array.Empty<ITest>()
                : testData.TestList.ToArray();
            if (selectedLeaves.Length != 1 || selectedLeaves[0] == null)
                throw new InvalidOperationException("Select exactly one F10 V6 acceptance leaf for each Linux Editor process.");

            string processA = typeof(F10V6ResumeAcceptanceTests).FullName + "." +
                nameof(F10V6ResumeAcceptanceTests.ProcessA_BeginsNewRunClearsC1AndWritesReadOnlyReceipt);
            string processB = typeof(F10V6ResumeAcceptanceTests).FullName + "." +
                nameof(F10V6ResumeAcceptanceTests.ProcessB_ResumesSameC1CheckpointWithoutRepayAndExtracts);
            string selectedName = selectedLeaves[0].FullName;
            string selector;
            if (string.Equals(selectedName, processA, StringComparison.Ordinal))
                selector = ProcessASelector;
            else if (string.Equals(selectedName, processB, StringComparison.Ordinal))
                selector = ProcessBSelector;
            else
                throw new InvalidOperationException("The F10 Linux bootstrap setup rejects any selected test outside the exact Process A or Process B leaf.");

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            F10DiagnosticLinuxRuntimeEvidenceReader.CaptureCurrentBootstrapReceipt(projectRoot, selector, selectedName);
        }
    }

    /// <summary>
    /// Disposable Editor-only two-process acceptance. The two tests must run in fresh Unity processes
    /// against one verified project copy. All progress comes from virtual keyboard input and real physics.
    /// </summary>
    [PrebuildSetupWithTestData(typeof(F10V6LinuxBootstrapEvidenceSetup))]
    public sealed class F10V6ResumeAcceptanceTests
    {
        private const string ScenePath = "Assets/Luckbound/Editor/Diagnostic/F10Diagnostic.unity";
        private const string TutorialNode = "sample.tutorial";
        private const string C1Node = "sample.patio.combat";
        private const string E1Node = "sample.patio.exploration";
        private const string GuardianNode = "sample.patio.guardian";
        private const string ExtractionNode = "sample.safe_extraction";
        private const int StalledFrameLimit = 600;

        private const string ResumeRootRelative = "Logs/F10V6Resume-20261120";
        private const string SessionManifestRelative = ResumeRootRelative + "/session-manifest.json";
        private const string LinuxRuntimeReceiptRelative = ResumeRootRelative + "/ci-linux-diagnostic.json";
        private const string LinuxMaterializationReceiptRelative = ResumeRootRelative + "/materialization-linux-diagnostic.json";
        private const string TestReceiptRelative = ResumeRootRelative + "/acceptance/process-a-receipt.json";

        [UnityTest]
        public IEnumerator ProcessA_BeginsNewRunClearsC1AndWritesReadOnlyReceipt()
        {
            Assert.That(ApplicationBootstrapper.Instance, Is.Null,
                "Process A must start in a fresh Unity Editor process with no live application.");

            string projectRoot = ProjectRoot;
            LinuxDiagnosticReceipt linuxEvidence = ReadLinuxDiagnosticReceipt(projectRoot);
            AssertLinuxDiagnosticReceipt(linuxEvidence, projectRoot, F10V6LinuxBootstrapEvidenceSetup.ProcessASelector);
            Assert.That(File.Exists(Absolute(projectRoot, SessionManifestRelative)), Is.False,
                "Process A refuses to replace an existing session manifest.");
            Assert.That(File.Exists(Absolute(projectRoot, TestReceiptRelative)), Is.False,
                "Process A refuses to replace prior test evidence.");

            var context = new RouteContext();
            try
            {
                yield return OpenDiagnostic(context, F10DiagnosticSessionMode.BeginNew);
                AssertNode(context, TutorialNode, "Process A startup");

                int initialProfileRenown = context.App.Profile.availableRenown;
                string runId = context.App.ActiveRun.RunId.ToString();
                AssertValidRunId(runId);
                Assert.That(context.App.Profile.processedSettlementRunIds ?? Array.Empty<string>(),
                    Does.Not.Contain(runId), "A new run must not already be settled.");
                Assert.That(context.App.HasPendingSettlement, Is.False);

                var evidence = new C1Evidence
                {
                    RunId = runId,
                    InitialProfileRenown = initialProfileRenown
                };

                yield return CompleteTutorialWithPausedCheckpointContinuation(context);
                yield return ClearC1Physically(context, evidence);

                AssertNode(context, E1Node, "Process A durable C1 checkpoint");
                Assert.That(context.App.ActiveRun, Is.Not.Null);
                Assert.That(context.App.ActiveExpedition, Is.Not.Null);
                Assert.That(context.App.HasPendingSettlement, Is.False);
                Assert.That(context.App.ActiveExpedition.currentNodeId, Is.EqualTo(E1Node));
                Assert.That(context.App.Profile.availableRenown, Is.EqualTo(initialProfileRenown),
                    "The Profile V6 must retain its original Renown before terminal extraction.");

                ProfileSnapshot saved = ReadV6Profile(context, runId);
                AssertSavedC1Checkpoint(saved, evidence, requireC1CurrentRoute: false);
                SessionManifest manifest = ReadAndValidateManifest(projectRoot, runId);
                var receipt = MakeReceipt(projectRoot, saved, manifest, evidence);
                WriteReadOnlyReceipt(projectRoot, receipt);

                TestContext.WriteLine("Process A receipt: " + TestReceiptRelative +
                    "; RunId=" + runId + "; profile SHA-256=" + receipt.profileSha256 +
                    "; C1 claims=" + receipt.c1ClaimedRewardIds.Length +
                    "; gold=" + receipt.c1GoldBefore + "→" + receipt.c1GoldAfter +
                    "; Renown=" + receipt.c1RenownBefore + "→" + receipt.c1RenownAfter + ".");
            }
            finally
            {
                CloseDiagnostic(context);
            }
        }

        [UnityTest]
        public IEnumerator ProcessB_ResumesSameC1CheckpointWithoutRepayAndExtracts()
        {
            Assert.That(ApplicationBootstrapper.Instance, Is.Null,
                "Process B must start in a new Unity Editor process.");

            string projectRoot = ProjectRoot;
            LinuxDiagnosticReceipt linuxEvidence = ReadLinuxDiagnosticReceipt(projectRoot);
            AssertLinuxDiagnosticReceipt(linuxEvidence, projectRoot, F10V6LinuxBootstrapEvidenceSetup.ProcessBSelector);
            string testReceiptPath = Absolute(projectRoot, TestReceiptRelative);
            Assert.That(File.Exists(testReceiptPath), Is.True,
                "Process B requires Process A's read-only test receipt.");
            Assert.That((File.GetAttributes(testReceiptPath) & FileAttributes.ReadOnly) != 0, Is.True,
                "Process A's evidence receipt must remain read-only.");
            string receiptHashBefore = HashFile(testReceiptPath);
            F10V6ResumeTestReceipt receipt = ReadTestReceipt(testReceiptPath);
            CurrentProcessIdentity(out int processId, out long processStartUtcTicks);
            Assert.That(processId != receipt.processId || processStartUtcTicks != receipt.processStartUtcTicks,
                Is.True, "Process B must run in a different Editor process from Process A.");

            var context = new RouteContext();
            try
            {
                // This selects the runner's explicit phase. The session API itself receives no path or RunId.
                yield return OpenDiagnostic(context, F10DiagnosticSessionMode.ResumeExisting);

                string actualRunId = context.App.ActiveRun.RunId.ToString();
                Assert.That(actualRunId, Is.EqualTo(receipt.runId),
                    "The API-selected session must match Process A's evidence RunId.");
                AssertValidRunId(actualRunId);
                AssertNode(context, E1Node, "Process B resumed startup");

                SessionManifest manifest = ReadAndValidateManifest(projectRoot, actualRunId);
                AssertManifestMatchesReceipt(manifest, receipt);
                string expectedProfilePath = SessionProfilePath(projectRoot, actualRunId);
                ProfileSnapshot restoredProfile = ReadV6Profile(context, actualRunId);
                Assert.That(PathEquals(restoredProfile.Path, expectedProfilePath), Is.True,
                    "The resumed profile must be the RunId-scoped profile under this copy.");
                Assert.That(restoredProfile.Sha256, Is.EqualTo(receipt.profileSha256),
                    "Process B must reopen the exact genuine Profile V6 bytes saved by A.");
                AssertSavedC1Checkpoint(restoredProfile, receipt, requireC1CurrentRoute: true);

                Assert.That(context.App.ActiveExpedition.currentNodeId, Is.EqualTo(E1Node));
                Assert.That(context.App.ActiveRun.Inventory.Gold, Is.EqualTo(receipt.c1GoldAfter),
                    "C1 gold must not be paid a second time during restore.");
                Assert.That(context.App.ActiveExpedition.accumulatedRenown, Is.EqualTo(receipt.c1RenownAfter),
                    "C1 Renown must not be paid a second time during restore.");
                CollectionAssert.AreEqual(receipt.c1ClaimedRewardIds,
                    context.App.ActiveExpedition.claimedRewardIds,
                    "The restored C1 claim set must match the durable receipt exactly.");
                Assert.That(context.App.HasPendingSettlement, Is.False);

                // At this point only read/compare operations have occurred; physical route continuation starts below.
                yield return TraverseE1AndExit(context);
                yield return DefeatCustodianPhysically(context);
                yield return ExtractPhysically(context, receipt);

                Assert.That(HashFile(testReceiptPath), Is.EqualTo(receiptHashBefore),
                    "Process B must not rewrite Process A's read-only evidence.");
                Assert.That((File.GetAttributes(testReceiptPath) & FileAttributes.ReadOnly) != 0, Is.True);
            }
            finally
            {
                CloseDiagnostic(context);
            }
        }

        private static IEnumerator OpenDiagnostic(RouteContext context, F10DiagnosticSessionMode mode)
        {
            Assert.That(context, Is.Not.Null);
            Assert.That(ApplicationBootstrapper.Instance, Is.Null);
            context.PreviousScene = SceneManager.GetActiveScene();
            context.PreviousCaptureDelta = Time.captureDeltaTime;
            context.PreviousAudioListenerVolume = AudioListener.volume;
            context.PreviousAudioListenerPause = AudioListener.pause;
            context.RestoreAudioListenerGlobals = true;
            AudioListener.volume = 0f;
            AudioListener.pause = true;
            context.PreviousInputSettings = InputSystem.settings;
            context.PreviousBackgroundBehavior = context.PreviousInputSettings.backgroundBehavior;
            context.PreviousEditorInputBehavior = context.PreviousInputSettings.editorInputBehaviorInPlayMode;
            context.RestoreInputSettings = true;
            context.PreviousInputSettings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            context.PreviousInputSettings.editorInputBehaviorInPlayMode =
                InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            context.Keyboard = InputSystem.AddDevice<Keyboard>();
            InputSystem.EnableDevice(context.Keyboard);
            Assert.That(context.Keyboard.enabled, Is.True, "The owned virtual test keyboard must be enabled.");

            // Fixed frame duration only; health, damage, collision, physics and win conditions stay real.
            Time.captureDeltaTime = 1f / 30f;
            F10DiagnosticSceneRunner.SetSessionModeForNextStart(mode);
            context.DiagnosticScene = EditorSceneManager.LoadSceneInPlayMode(ScenePath,
                new LoadSceneParameters(LoadSceneMode.Additive));
            double sceneLoadDeadline = Time.realtimeSinceStartupAsDouble + 45d;
            for (int frame = 0; frame < 2400 && Time.realtimeSinceStartupAsDouble < sceneLoadDeadline &&
                (!context.DiagnosticScene.IsValid() || !context.DiagnosticScene.isLoaded); frame++)
            {
                yield return null;
                context.DiagnosticScene = SceneManager.GetSceneByPath(ScenePath);
            }
            Assert.That(context.DiagnosticScene.IsValid() && context.DiagnosticScene.isLoaded, Is.True,
                "The canonical diagnostic scene did not finish loading within the bounded wait; handle=" +
                context.DiagnosticScene.handle + ", loadedScenes=" + SceneManager.sceneCount + ".");
            Assert.That(context.DiagnosticScene.path, Is.EqualTo(ScenePath));
            Assert.That(context.DiagnosticScene.name, Is.EqualTo("F10Diagnostic"));
            if (SceneManager.GetActiveScene() != context.DiagnosticScene)
                SceneManager.SetActiveScene(context.DiagnosticScene);
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(context.DiagnosticScene),
                "The canonical diagnostic scene must be active before waiting for its runner.");
            AudioListener[] loadedListeners = Resources.FindObjectsOfTypeAll<AudioListener>();
            Assert.That(loadedListeners.Any(listener => listener != null && listener.enabled &&
                listener.gameObject.activeInHierarchy && listener.gameObject.scene.IsValid() &&
                listener.gameObject.scene.isLoaded), Is.False,
                "The diagnostic route requires one harness-owned AudioListener and no other active listener.");
            context.SilentListenerObject = new GameObject("F10 harness silent AudioListener");
            SceneManager.MoveGameObjectToScene(context.SilentListenerObject, context.DiagnosticScene);
            context.SilentListener = context.SilentListenerObject.AddComponent<AudioListener>();

            double deadline = Time.realtimeSinceStartupAsDouble + 45d;
            for (int frame = 0; frame < 2400 && Time.realtimeSinceStartupAsDouble < deadline; frame++)
            {
                yield return null;
                context.Runner = FindRunner(context.DiagnosticScene);
                if (context.Runner != null &&
                    ((context.Runner.Composition != null && context.Runner.Composition.IsReady) ||
                     !string.IsNullOrEmpty(context.Runner.LastError))) break;
            }

            Assert.That(context.Runner, Is.Not.Null, "The diagnostic runner did not appear within the bounded wait.");
            Assert.That(context.Runner.LastError, Is.Empty);
            Assert.That(context.Runner.Composition, Is.Not.Null);
            Assert.That(context.Runner.Composition.IsReady, Is.True);
            context.App = ApplicationBootstrapper.Instance;
            Assert.That(context.App, Is.Not.Null);
            Assert.That(context.App.ActiveRun, Is.Not.Null);
            Assert.That(context.App.ActiveExpedition, Is.Not.Null);
            context.Player = context.Runner.Composition.PlayerMotor;
            Assert.That(context.Player, Is.Not.Null);
        }

        private static IEnumerator CompleteTutorial(RouteContext context)
        {
            AssertNode(context, TutorialNode, "tutorial start");
            Vector3 initialPosition = context.Player.transform.position;
            float minX = initialPosition.x, maxX = initialPosition.x;
            float minY = initialPosition.y, maxY = initialPosition.y;
            long initialTick = context.Player.SimulationTick;
            int observedFrames = 0, movingCommandFrames = 0, groundedFrames = 0;
            long lastTick = -1;
            long jumpUntil = -1;
            long interactUntil = -1;
            bool interactionRequested = false;
            int stalledFrames = 0;
            double deadline = Time.realtimeSinceStartupAsDouble + 90d;
            for (int frame = 0; frame < 9000 && Time.realtimeSinceStartupAsDouble < deadline &&
                CurrentNode(context) == TutorialNode; frame++)
            {
                yield return null;
                observedFrames++;
                Vector3 position = context.Player.transform.position;
                minX = Mathf.Min(minX, position.x); maxX = Mathf.Max(maxX, position.x);
                minY = Mathf.Min(minY, position.y); maxY = Mathf.Max(maxY, position.y);
                if (context.Player.IsGrounded) groundedFrames++;
                if (context.Player.HasConsumedCommand && Mathf.Abs(context.Player.LastConsumedCommand.MoveX) > 0.1f)
                    movingCommandFrames++;
                long tick = context.Player.SimulationTick;
                if (tick == lastTick)
                {
                    if (!interactionRequested && ++stalledFrames > StalledFrameLimit) break;
                    continue;
                }
                stalledFrames = 0;
                lastTick = tick;
                Assert.That(context.Player.IsDead, Is.False, "The player died in the tutorial.");
                float x = context.Player.transform.position.x;
                if (!interactionRequested)
                {
                    SetKey(context, Key.D, x < 13f);
                    if (x > 5f && x < 8.5f && context.Player.IsGrounded && tick >= jumpUntil)
                        jumpUntil = tick + 8;
                    SetKey(context, Key.Space, tick < jumpUntil);
                    if (x >= 13f)
                    {
                        interactionRequested = true;
                        interactUntil = tick + 3;
                    }
                }
                SetKey(context, Key.E, interactionRequested && tick < interactUntil);
            }
            Rigidbody2D body = context.Player.GetComponent<Rigidbody2D>();
            string tutorialState = "Tutorial observation: frames=" + observedFrames +
                "; tick=" + initialTick + "->" + context.Player.SimulationTick +
                "; initial=" + initialPosition + "; final=" + context.Player.transform.position +
                "; xRange=" + minX + ".." + maxX + "; yRange=" + minY + ".." + maxY +
                "; groundedFrames=" + groundedFrames + "; movingCommandFrames=" + movingCommandFrames +
                "; consumed=" + context.Player.HasConsumedCommand +
                "; commandMove=" + context.Player.LastConsumedCommand.MoveX +
                "; commandPressed=" + context.Player.LastConsumedCommand.Pressed +
                "; velocity=" + (body == null ? "missing" : body.linearVelocity.ToString()) +
                "; timeScale=" + Time.timeScale + "; fixedDelta=" + Time.fixedDeltaTime +
                "; active=" + context.Player.isActiveAndEnabled +
                "; keyboardEnabled=" + context.Keyboard.enabled + "; dKey=" + context.Keyboard.dKey.isPressed +
                "; focused=" + Application.isFocused + "; runInBackground=" + Application.runInBackground +
                "; inputUpdate=" + InputSystem.settings.updateMode +
                "; background=" + InputSystem.settings.backgroundBehavior +
                "; node=" + CurrentNode(context);
            TestContext.WriteLine(tutorialState);
            ReleaseAll(context);
            Assert.That(interactionRequested, Is.True,
                "The player did not reach the physical tutorial interaction. " + tutorialState);
            yield return WaitForNode(context, C1Node, 60d, 3600);
        }

        private static IEnumerator CompleteTutorialWithPausedCheckpointContinuation(RouteContext context)
        {
            AssertNode(context, TutorialNode, "tutorial start before checkpoint-pause acceptance");
            ExpeditionGameplayComposition composition = context.Runner.Composition;
            ExpeditionReadinessCompositionView initialView = composition.CaptureReadinessCompositionView();
            ExpeditionRoomTransitionController transitions = composition.RoomTransitions;
            ExpeditionSessionReadinessRegistration registration = initialView.ReadinessRegistration;
            ExpeditionPauseController pauseController = initialView.PauseController;
            Assert.That(initialView.IsReady, Is.True);
            Assert.That(registration, Is.Not.Null);
            Assert.That(pauseController, Is.Not.Null);
            Assert.That(pauseController.IsPaused, Is.False,
                "The test must begin the real Tutorial-to-C1 commit without a preexisting pause.");

            ExpeditionCheckpointBindingWitness sourceWitness = registration.CheckpointBinding;
            ExpeditionRoomActivationRegistration sourceActivation = registration.CurrentActivation;
            RoomLifetimeScope sourceScope = sourceWitness == null ? null : sourceWitness.Scope;
            ExpeditionRunConfiguration sourceRun = sourceWitness == null ? null : sourceWitness.Run;
            long sourceRevision = sourceWitness == null ? -1L : sourceWitness.Revision;
            ActorId sourceActorId = sourceWitness == null ? default : sourceWitness.ActorId;
            PlayerMotor2D sourcePlayerMotor = sourceWitness == null ? null : sourceWitness.PlayerMotor;
            ItemCollector2D sourceItemCollector = sourceWitness == null ? null : sourceWitness.ItemCollector;
            string sourceCheckpointJson = sourceWitness == null ? string.Empty : JsonUtility.ToJson(sourceWitness.Checkpoint);
            Assert.That(sourceWitness, Is.Not.Null);
            Assert.That(sourceActivation, Is.Not.Null);
            Assert.That(sourceScope, Is.Not.Null);
            Assert.That(sourcePlayerMotor, Is.Not.Null);
            Assert.That(sourceItemCollector, Is.Not.Null);
            Assert.That(sourceActivation.State, Is.EqualTo(ExpeditionRoomActivationState.Bound));
            Assert.That(sourceWitness.RoomInstanceId.IsValid, Is.True);
            Assert.That(sourceWitness.NodeId, Is.EqualTo(TutorialNode));
            Assert.That(sourceActorId.IsValid, Is.True);
            Assert.That(ReferenceEquals(sourceWitness.Activation, sourceActivation), Is.True);
            Assert.That(ReferenceEquals(sourcePlayerMotor, context.Player), Is.True);
            Assert.That(ReferenceEquals(sourceRun, context.App.ActiveRun), Is.True);
            Assert.That(sourceRevision, Is.EqualTo(context.App.ActiveExpeditionRevision));

            F10TutorialAdvanceCoordinator tutorial = composition.GetComponent<F10TutorialAdvanceCoordinator>();
            Assert.That(tutorial, Is.Not.Null);
            int c1ActivationEventCount = 0;
            RoomLifetimeScope activatedC1Scope = null;
            ExpeditionRoomActivationRegistration activatedC1Registration = null;
            ExpeditionRunConfiguration activatedC1BoundRun = null;
            bool pauseRequestedByRoomActivation = false;
            Action<RoomLifetimeScope> pauseOnC1Activation = scope =>
            {
                if (ReferenceEquals(scope, null) || !ReferenceEquals(scope, transitions.ActiveScope) ||
                    !string.Equals(transitions.CurrentNodeId, C1Node, StringComparison.Ordinal))
                    return;

                c1ActivationEventCount++;
                if (c1ActivationEventCount != 1) return;
                activatedC1Scope = scope;
                ExpeditionReadinessCompositionView activatedView = composition.CaptureReadinessCompositionView();
                activatedC1Registration = activatedView == null || activatedView.ReadinessRegistration == null
                    ? null
                    : activatedView.ReadinessRegistration.CurrentActivation;
                activatedC1BoundRun = activatedC1Registration == null
                    ? null
                    : activatedC1Registration.BoundRun;
                if (activatedView != null && activatedView.PauseController != null)
                {
                    activatedView.PauseController.SetPaused(true);
                    pauseRequestedByRoomActivation = activatedView.PauseController.IsPaused;
                }
            };

            transitions.RoomActivated += pauseOnC1Activation;
            try
            {
                yield return CompleteTutorial(context);

                bool hasRealPausedOutcome = false;
                for (int frame = 0; frame < 30; frame++)
                {
                    ExpeditionEncounterAdvanceOutcome outcome = tutorial.LastOutcome;
                    if (c1ActivationEventCount == 1 && pauseRequestedByRoomActivation &&
                        outcome != null && outcome.Persisted && !outcome.Pending && outcome.Activated &&
                        registration.HasPendingV6CheckpointContinuation)
                    {
                        hasRealPausedOutcome = true;
                        break;
                    }
                    yield return null;
                }

                ExpeditionEncounterAdvanceOutcome tutorialOutcome = tutorial.LastOutcome;
                Assert.That(c1ActivationEventCount, Is.EqualTo(1),
                    "The actual Tutorial-to-C1 room activation event must request the pause exactly once.");
                Assert.That(pauseRequestedByRoomActivation, Is.True,
                    "The active pause controller did not accept the real pause request from RoomActivated.");
                Assert.That(hasRealPausedOutcome, Is.True,
                    "The real Tutorial result and captured pending continuation did not settle within 30 frames.");
                Assert.That(tutorialOutcome, Is.Not.Null);
                Assert.That(tutorialOutcome.Persisted && !tutorialOutcome.Pending && tutorialOutcome.Activated, Is.True,
                    "Only the actual durable activated Tutorial outcome is accepted.");
                Assert.That(pauseController.IsPaused, Is.True);

                AssertPendingC1CheckpointContinuation(context, composition, transitions, registration, sourceWitness,
                    sourceActivation, sourceScope, sourceRun, sourceRevision, sourceActorId, sourcePlayerMotor,
                    sourceItemCollector, sourceCheckpointJson, activatedC1Scope,
                    activatedC1Registration, activatedC1BoundRun);
                for (int frame = 0; frame < 3; frame++) yield return null;
                Assert.That(pauseController.IsPaused, Is.True);
                AssertPendingC1CheckpointContinuation(context, composition, transitions, registration, sourceWitness,
                    sourceActivation, sourceScope, sourceRun, sourceRevision, sourceActorId, sourcePlayerMotor,
                    sourceItemCollector, sourceCheckpointJson, activatedC1Scope,
                    activatedC1Registration, activatedC1BoundRun);

                // This is the explicit resume action through the actual pause controller.
                pauseController.SetPaused(false);
                Assert.That(pauseController.IsPaused, Is.False);
                for (int frame = 0; frame < 3; frame++) yield return null;
                AssertPendingC1CheckpointContinuation(context, composition, transitions, registration, sourceWitness,
                    sourceActivation, sourceScope, sourceRun, sourceRevision, sourceActorId, sourcePlayerMotor,
                    sourceItemCollector, sourceCheckpointJson, activatedC1Scope,
                    activatedC1Registration, activatedC1BoundRun);

                UnityEngine.UI.Button retryButton = context.Runner
                    .GetComponentsInChildren<UnityEngine.UI.Button>(true)
                    .Single(button => button != null && string.Equals(
                        button.gameObject.name, "Retry tutorial save", StringComparison.Ordinal));
                Assert.That(retryButton, Is.Not.Null);
                Assert.That(retryButton.gameObject.activeInHierarchy, Is.True,
                    "The real continuation retry action must be visible and enabled by the runner's pending phase.");
                Assert.That(retryButton.interactable && retryButton.IsInteractable(), Is.True);

                CheckpointRetrySnapshot beforeRetry = CaptureCheckpointRetrySnapshot(context, composition);
                retryButton.onClick.Invoke();
                CheckpointRetrySnapshot afterRetry = CaptureCheckpointRetrySnapshot(context, composition);
                AssertCheckpointRetryPreserved(beforeRetry, afterRetry);

                Assert.That(registration.HasPendingV6CheckpointContinuation, Is.False);
                ExpeditionCheckpointBindingWitness continuedWitness = registration.CheckpointBinding;
                Assert.That(continuedWitness, Is.Not.Null);
                Assert.That(ReferenceEquals(continuedWitness, sourceWitness), Is.False);
                Assert.That(ReferenceEquals(registration.CurrentActivation, activatedC1Registration), Is.True);
                Assert.That(ReferenceEquals(composition.RoomTransitions, transitions), Is.True);
                Assert.That(continuedWitness.NodeId, Is.EqualTo(C1Node));
                Assert.That(ReferenceEquals(continuedWitness.Run, context.App.ActiveRun), Is.True);
                Assert.That(continuedWitness.Revision, Is.EqualTo(context.App.ActiveExpeditionRevision));
                Assert.That(ReferenceEquals(continuedWitness.Scope, activatedC1Scope), Is.True);
                Assert.That(ReferenceEquals(continuedWitness.PlayerMotor, sourcePlayerMotor), Is.True);
                Assert.That(ReferenceEquals(continuedWitness.ItemCollector, sourceItemCollector), Is.True);
                Assert.That(continuedWitness.RoomInstanceId, Is.EqualTo(activatedC1Registration.RoomInstanceId));
                Assert.That(continuedWitness.ActorId, Is.EqualTo(sourceActorId));
                Assert.That(JsonUtility.ToJson(continuedWitness.Checkpoint),
                    Is.EqualTo(JsonUtility.ToJson(context.App.ActiveExpedition)));
                Assert.That(ReferenceEquals(tutorial.LastOutcome, tutorialOutcome), Is.True);
                Assert.That(tutorialOutcome.Persisted && !tutorialOutcome.Pending && tutorialOutcome.Activated, Is.True);
                Assert.That(tutorial.State, Is.EqualTo(F10TutorialAdvanceState.Completed));
                AssertNode(context, C1Node, "checkpoint continuation retry after real pause");
            }
            finally
            {
                transitions.RoomActivated -= pauseOnC1Activation;
            }
        }

        private static void AssertPendingC1CheckpointContinuation(RouteContext context,
            ExpeditionGameplayComposition composition, ExpeditionRoomTransitionController transitions,
            ExpeditionSessionReadinessRegistration registration,
            ExpeditionCheckpointBindingWitness sourceWitness, ExpeditionRoomActivationRegistration sourceActivation,
            RoomLifetimeScope sourceScope, ExpeditionRunConfiguration sourceRun, long sourceRevision,
            ActorId sourceActorId, PlayerMotor2D sourcePlayerMotor, ItemCollector2D sourceItemCollector,
            string sourceCheckpointJson,
            RoomLifetimeScope targetScope, ExpeditionRoomActivationRegistration targetActivation,
            ExpeditionRunConfiguration targetBoundRun)
        {
            Assert.That(registration.HasPendingV6CheckpointContinuation, Is.True);
            Assert.That(ReferenceEquals(registration.CheckpointBinding, sourceWitness), Is.True);
            Assert.That(sourceWitness.Revision, Is.EqualTo(sourceRevision));
            Assert.That(ReferenceEquals(sourceWitness.Run, sourceRun), Is.True);
            Assert.That(ReferenceEquals(sourceWitness.Activation, sourceActivation), Is.True);
            Assert.That(ReferenceEquals(sourceWitness.Scope, sourceScope), Is.True);
            Assert.That(sourceWitness.ActorId, Is.EqualTo(sourceActorId));
            Assert.That(ReferenceEquals(sourceWitness.PlayerMotor, sourcePlayerMotor), Is.True);
            Assert.That(ReferenceEquals(sourceWitness.ItemCollector, sourceItemCollector), Is.True);
            Assert.That(JsonUtility.ToJson(sourceWitness.Checkpoint), Is.EqualTo(sourceCheckpointJson));

            ExpeditionConfirmedPublicationWitness confirmed = registration.ConfirmedPublication;
            Assert.That(confirmed, Is.Not.Null);
            Assert.That(confirmed.HasV6SourceLineage, Is.True);
            Assert.That(ReferenceEquals(confirmed.SourceCheckpointWitness, sourceWitness), Is.True);
            Assert.That(ReferenceEquals(confirmed.SourceRun, sourceRun), Is.True);
            Assert.That(confirmed.PreparedAtRevision, Is.EqualTo(sourceRevision));
            Assert.That(ReferenceEquals(confirmed.SourceActivation, sourceActivation), Is.True);
            Assert.That(ReferenceEquals(confirmed.SourceScope, sourceScope), Is.True);
            Assert.That(confirmed.SourceRoomInstanceId, Is.EqualTo(sourceWitness.RoomInstanceId));
            Assert.That(confirmed.SourceNodeId, Is.EqualTo(sourceWitness.NodeId));

            ExpeditionReadinessCompositionView view = composition.CaptureReadinessCompositionView();
            ExpeditionSaveData activeCheckpoint = context.App.ActiveExpedition;
            Assert.That(view.IsReady, Is.True);
            Assert.That(ReferenceEquals(composition.RoomTransitions, transitions), Is.True);
            Assert.That(ReferenceEquals(view.ReadinessRegistration, registration), Is.True);
            Assert.That(ReferenceEquals(view.PlayerMotor, sourcePlayerMotor), Is.True);
            Assert.That(ReferenceEquals(view.ItemCollector, sourceItemCollector), Is.True);
            Assert.That(view.PlayerMotor.ActorId, Is.EqualTo(sourceActorId));
            Assert.That(ReferenceEquals(registration.CurrentActivation, targetActivation), Is.True);
            Assert.That(targetActivation, Is.Not.Null);
            Assert.That(targetActivation.State, Is.EqualTo(ExpeditionRoomActivationState.Bound));
            Assert.That(ReferenceEquals(targetActivation.Scope, targetScope), Is.True);
            Assert.That(ReferenceEquals(composition.RoomTransitions.ActiveScope, targetScope), Is.True);
            Assert.That(ReferenceEquals(targetActivation.BoundRun, targetBoundRun), Is.True);
            Assert.That(ReferenceEquals(targetBoundRun, context.App.ActiveRun), Is.True);
            Assert.That(targetActivation.NodeId, Is.EqualTo(C1Node));
            Assert.That(confirmed.NodeId, Is.EqualTo(sourceWitness.NodeId));
            Assert.That(confirmed.ConfirmedNodeId, Is.EqualTo(C1Node));
            Assert.That(ReferenceEquals(confirmed.Scope, sourceScope), Is.True);
            Assert.That(ReferenceEquals(confirmed.Run, context.App.ActiveRun), Is.True);
            Assert.That(confirmed.Revision, Is.EqualTo(context.App.ActiveExpeditionRevision));
            Assert.That(confirmed.ConfirmedRevision, Is.EqualTo(context.App.ActiveExpeditionRevision));
            Assert.That(context.App.ActiveRoomInstanceId, Is.EqualTo(targetActivation.RoomInstanceId));
            Assert.That(activeCheckpoint.currentNodeId, Is.EqualTo(C1Node));
            Assert.That(JsonUtility.ToJson(confirmed.ConfirmedExpedition), Is.EqualTo(JsonUtility.ToJson(activeCheckpoint)));
        }

        private static CheckpointRetrySnapshot CaptureCheckpointRetrySnapshot(RouteContext context,
            ExpeditionGameplayComposition composition)
        {
            ExpeditionReadinessCompositionView view = composition.CaptureReadinessCompositionView();
            ExpeditionRunConfiguration run = context.App.ActiveRun;
            ExpeditionSaveData checkpoint = context.App.ActiveExpedition;
            ExpeditionInventory inventory = view.ItemCollector.Inventory;
            ProfileSnapshot profile = ReadV6Profile(context, run.RunId.ToString());
            return new CheckpointRetrySnapshot
            {
                Run = run,
                Revision = context.App.ActiveExpeditionRevision,
                CheckpointJson = JsonUtility.ToJson(checkpoint),
                PlayerObject = composition.PlayerObject,
                PlayerMotor = view.PlayerMotor,
                ActorId = view.PlayerMotor.ActorId,
                ItemCollector = view.ItemCollector,
                Inventory = inventory,
                InventorySnapshotJson = JsonUtility.ToJson(inventory.CreateSnapshot()),
                CurrentHealth = view.PlayerMotor.CurrentHealth,
                CurrentEnergy = view.PlayerMotor.CurrentEnergy,
                HealthPotionCharges = view.PlayerMotor.HealthPotionCharges,
                DodgeCooldownRemaining = view.PlayerMotor.DodgeCooldownRemaining,
                SimulationTick = view.PlayerMotor.SimulationTick,
                ProfilePath = profile.Path,
                ProfileSha256 = profile.Sha256
            };
        }

        private static void AssertCheckpointRetryPreserved(CheckpointRetrySnapshot before,
            CheckpointRetrySnapshot after)
        {
            Assert.That(ReferenceEquals(after.Run, before.Run), Is.True);
            Assert.That(after.Revision, Is.EqualTo(before.Revision));
            Assert.That(after.CheckpointJson, Is.EqualTo(before.CheckpointJson));
            Assert.That(ReferenceEquals(after.PlayerObject, before.PlayerObject), Is.True);
            Assert.That(ReferenceEquals(after.PlayerMotor, before.PlayerMotor), Is.True);
            Assert.That(after.ActorId, Is.EqualTo(before.ActorId));
            Assert.That(ReferenceEquals(after.ItemCollector, before.ItemCollector), Is.True);
            Assert.That(ReferenceEquals(after.Inventory, before.Inventory), Is.True);
            Assert.That(after.InventorySnapshotJson, Is.EqualTo(before.InventorySnapshotJson));
            Assert.That(after.CurrentHealth, Is.EqualTo(before.CurrentHealth));
            Assert.That(after.CurrentEnergy, Is.EqualTo(before.CurrentEnergy));
            Assert.That(after.HealthPotionCharges, Is.EqualTo(before.HealthPotionCharges));
            Assert.That(after.DodgeCooldownRemaining, Is.EqualTo(before.DodgeCooldownRemaining));
            Assert.That(after.SimulationTick, Is.EqualTo(before.SimulationTick));
            Assert.That(PathEquals(after.ProfilePath, before.ProfilePath), Is.True);
            Assert.That(after.ProfileSha256, Is.EqualTo(before.ProfileSha256));
        }

        private static IEnumerator ClearC1Physically(RouteContext context, C1Evidence evidence)
        {
            evidence.C1GoldBefore = context.App.ActiveRun.Inventory.Gold;
            evidence.C1RenownBefore = context.App.ActiveExpedition.accumulatedRenown;
            evidence.C1ClaimsBefore = Copy(context.App.ActiveExpedition.claimedRewardIds);
            Assert.That(evidence.C1ClaimsBefore.Length, Is.EqualTo(0),
                "A new diagnostic run must have no pre-existing reward claims before C1.");

            var seenSlimes = new HashSet<ActorId>();
            var seenBoneguards = new HashSet<ActorId>();
            var impactTotals = new Dictionary<ActorId, int>();
            var observedWaves = new HashSet<int>();
            F10C1RuntimeCoordinator lastCoordinator = null;
            long c1ActivationGeneration = 0;
            long lastAttack = -1000, lastDodge = -1000, lastPotion = -1000;
            long attackUntil = -1, dodgeUntil = -1, potionUntil = -1, jumpUntil = -1, lastJump = -1000;
            long combatTick = -1;
            int stalledFrames = 0, stalledMotionFrames = 0;
            int facingTurnInputs = 0;
            float previousX = context.Player.transform.position.x;
            double observationStart = Time.realtimeSinceStartupAsDouble;
            double nextObservation = observationStart;
            int observationCount = 0;
            double deadline = Time.realtimeSinceStartupAsDouble + 600d;

            for (int frame = 0; frame < 72000 && Time.realtimeSinceStartupAsDouble < deadline &&
                CurrentNode(context) == C1Node; frame++)
            {
                yield return null;
                if (CurrentNode(context) != C1Node) break;
                RoomLifetimeScope scope = context.Runner.Composition.RoomTransitions.ActiveScope;
                F10C1RuntimeCoordinator coordinator = scope == null ? null : scope.GetComponent<F10C1RuntimeCoordinator>();
                bool reportObservation = observationCount < 16 && Time.realtimeSinceStartupAsDouble >= nextObservation;
                if (reportObservation)
                {
                    observationCount++;
                    nextObservation = Time.realtimeSinceStartupAsDouble + 8d;
                    TestContext.WriteLine("C1 periodic: sample=" + observationCount + "; frame=" + frame +
                        "; elapsed=" + (Time.realtimeSinceStartupAsDouble - observationStart) +
                        "; tick=" + context.Player.SimulationTick + "; position=" + context.Player.transform.position.ToString("F3") +
                        "; health=" + context.Player.CurrentHealth + "; grounded=" + context.Player.IsGrounded +
                        "; facing=" + context.Player.FacingDirection + "; facingTurnInputs=" + facingTurnInputs +
                        "; commandMove=" + context.Player.LastConsumedCommand.MoveX +
                        "; commandPressed=" + context.Player.LastConsumedCommand.Pressed +
                        "; attackInputs=" + evidence.AttackInputs + "; keyboardEnabled=" + context.Keyboard.enabled +
                        "; runnerError=" + context.Runner.LastError);
                    TestContext.WriteLine(DescribeLastC1Confirmation(context, coordinator));
                }
                if (coordinator == null)
                {
                    UnityEngine.UI.Text statusLabel = context.Runner == null ? null :
                        context.Runner.GetComponentsInChildren<UnityEngine.UI.Text>(true)
                            .FirstOrDefault(label => label != null && label.gameObject.name == "Tutorial status");
                    string statusText = statusLabel == null ? "<Tutorial status missing>" : statusLabel.text ?? string.Empty;
                    if (statusText.StartsWith("NO SE PUDO INICIAR EL COMBATE", StringComparison.Ordinal))
                    {
                        string appState = context.App == null ? "<null>" :
                            "HasPendingSessionMutation=" + context.App.HasPendingSessionMutation +
                            "; IsRoomAdvanceInFlight=" + context.App.IsRoomAdvanceInFlight;
                        string runnerError = context.Runner == null ? "<null>" : context.Runner.LastError;
                        string playerTick = context.Player == null ? "<null>" : context.Player.SimulationTick.ToString();
                        string playerPosition = context.Player == null ? "<null>" :
                            context.Player.transform.position.ToString("F3");
                        Assert.Fail("C1 has no F10C1RuntimeCoordinator. Tutorial status: " + statusText +
                            "; App state: " + appState + "; Runner.LastError: " + runnerError +
                            "; PlayerTick: " + playerTick + "; PlayerPosition: " + playerPosition +
                            "; ActiveScope: " + (scope == null ? "<null>" : scope.name));
                    }
                    continue;
                }
                lastCoordinator = coordinator;
                ExpeditionReadinessCompositionView view = context.Runner.Composition.CaptureReadinessCompositionView();
                RoomEncounterRuntimeContext activeContext = view == null || view.ReadinessRegistration == null ||
                    view.ReadinessRegistration.CurrentActivation == null
                    ? null : view.ReadinessRegistration.CurrentActivation.Context;
                if (activeContext != null)
                {
                    Assert.That(activeContext.NodeId, Is.EqualTo(C1Node));
                    if (c1ActivationGeneration == 0) c1ActivationGeneration = activeContext.ActivationGeneration;
                    else Assert.That(activeContext.ActivationGeneration, Is.EqualTo(c1ActivationGeneration));
                }
                RoomEncounterRuntime runtime = coordinator.Runtime;
                if (coordinator.IsSetupFailed || coordinator.RuntimeStatus == RoomEncounterRuntimeStatus.Faulted)
                    Assert.Fail("C1 runtime fault: " + coordinator.StatusMessage);
                if (runtime == null) continue;

                Slime2D[] slimes = scope.GetComponentsInChildren<Slime2D>(true);
                Huesoguardia2D[] bones = scope.GetComponentsInChildren<Huesoguardia2D>(true);
                if (reportObservation)
                {
                    TestContext.WriteLine("C1 roster: slimes=" + string.Join(" | ", slimes.Where(enemy => enemy != null)
                        .Select(enemy => enemy.ActorId + ":" + enemy.State + ":hp=" + enemy.CurrentHealth +
                            ":pos=" + enemy.transform.position.ToString("F3") + ":active=" + enemy.gameObject.activeInHierarchy +
                            ":impacts=" + (enemy.MeleeImpactCount + enemy.ProjectileImpactCount))) +
                        "; bones=" + string.Join(" | ", bones.Where(enemy => enemy != null)
                        .Select(enemy => enemy.ActorId + ":" + enemy.State + ":hp=" + enemy.CurrentHealth +
                            ":pos=" + enemy.transform.position.ToString("F3") + ":active=" + enemy.gameObject.activeInHierarchy +
                            ":impacts=" + (enemy.MeleeImpactCount + enemy.ProjectileImpactCount))));
                }
                foreach (Slime2D slime in slimes)
                {
                    if (slime == null) continue;
                    ActorId id = slime.ActorId;
                    Assert.That(id.IsValid, Is.True);
                    seenSlimes.Add(id);
                    impactTotals[id] = slime.MeleeImpactCount + slime.ProjectileImpactCount;
                }
                foreach (Huesoguardia2D bone in bones)
                {
                    if (bone == null) continue;
                    ActorId id = bone.ActorId;
                    Assert.That(id.IsValid, Is.True);
                    seenBoneguards.Add(id);
                    impactTotals[id] = bone.MeleeImpactCount + bone.ProjectileImpactCount;
                }
                if (coordinator.CurrentWaveNumber > 0) observedWaves.Add(coordinator.CurrentWaveNumber);
                if (runtime.Status != RoomEncounterRuntimeStatus.Armed)
                {
                    stalledFrames = 0;
                    continue;
                }

                long tick = context.Player.SimulationTick;
                if (tick == combatTick)
                {
                    if (++stalledFrames > StalledFrameLimit) break;
                    continue;
                }
                stalledFrames = 0;
                combatTick = tick;
                Assert.That(context.Player.IsDead, Is.False, "The player died during C1 combat.");
                Transform target = slimes.Where(enemy => enemy != null && enemy.gameObject.activeInHierarchy && !enemy.IsDead)
                    .Select(enemy => enemy.transform)
                    .Concat(bones.Where(enemy => enemy != null && enemy.gameObject.activeInHierarchy && !enemy.IsDead)
                        .Select(enemy => enemy.transform))
                    .OrderBy(enemy => Mathf.Abs(enemy.position.x - context.Player.transform.position.x)).FirstOrDefault();
                float dx = target == null ? 0f : target.position.x - context.Player.transform.position.x;
                bool imminent = slimes.Any(enemy => enemy != null && enemy.gameObject.activeInHierarchy && !enemy.IsDead &&
                    (enemy.State == SlimeBehaviorState.Attack || enemy.State == SlimeBehaviorState.Telegraph &&
                     enemy.TelegraphTicksRemaining <= 3) && Mathf.Abs(enemy.transform.position.x - context.Player.transform.position.x) < 3.4f) ||
                    bones.Any(enemy => enemy != null && enemy.gameObject.activeInHierarchy && !enemy.IsDead &&
                    (enemy.State == HuesoguardiaBehaviorState.Attack || enemy.State == HuesoguardiaBehaviorState.Telegraph &&
                     enemy.TelegraphTicksRemaining <= 3) && Mathf.Abs(enemy.transform.position.x - context.Player.transform.position.x) < 3.5f);
                if (imminent && context.Player.IsDodgeReady && tick - lastDodge >= 48)
                {
                    lastDodge = tick;
                    dodgeUntil = tick + 1;
                }
                float move = target == null ? 0f : tick < dodgeUntil ? (dx >= 0f ? -1f : 1f) :
                    Mathf.Abs(dx) > 1.35f ? (dx > 0f ? 1f : -1f) : 0f;
                bool turnTowardTarget = target != null && tick >= dodgeUntil && move == 0f &&
                    (dx > 0f && context.Player.FacingDirection < 0f ||
                     dx < 0f && context.Player.FacingDirection > 0f);
                if (turnTowardTarget)
                {
                    move = dx > 0f ? 1f : -1f;
                    facingTurnInputs++;
                }
                stalledMotionFrames = move != 0f && context.Player.IsGrounded &&
                    Mathf.Abs(context.Player.transform.position.x - previousX) < 0.02f
                    ? stalledMotionFrames + 1 : 0;
                previousX = context.Player.transform.position.x;
                if (stalledMotionFrames >= 10 && tick - lastJump >= 35)
                {
                    lastJump = tick;
                    jumpUntil = tick + 8;
                    stalledMotionFrames = 0;
                    evidence.JumpInputs++;
                }
                SetKey(context, Key.A, move < 0f);
                SetKey(context, Key.D, move > 0f);
                SetKey(context, Key.Space, tick < jumpUntil);
                SetKey(context, Key.LeftShift, tick < dodgeUntil);
                if (target != null && Mathf.Abs(dx) <= 1.55f && tick - lastAttack >= 29)
                {
                    lastAttack = tick;
                    attackUntil = tick + 1;
                    evidence.AttackInputs++;
                }
                SetKey(context, Key.J, tick < attackUntil);
                if (imminent && tick >= dodgeUntil) evidence.DodgeObservations++;
                if (context.Player.CurrentHealth <= 55 && context.Player.HealthPotionCharges > 0 &&
                    !context.Player.IsPreparingHealthPotion && tick - lastPotion >= 60)
                {
                    lastPotion = tick;
                    potionUntil = tick + 1;
                }
                SetKey(context, Key.F, tick < potionUntil);
            }

            ReleaseAll(context);
            TestContext.WriteLine(DescribeLastC1Confirmation(context, lastCoordinator));
            RoomLifetimeScope finalScope = context.Runner == null || context.Runner.Composition == null
                ? null : context.Runner.Composition.RoomTransitions.ActiveScope;
            F10C1RuntimeCoordinator finalCoordinator = finalScope == null ? null :
                finalScope.GetComponent<F10C1RuntimeCoordinator>();
            UnityEngine.UI.Text finalStatusLabel = context.Runner == null ? null :
                context.Runner.GetComponentsInChildren<UnityEngine.UI.Text>(true)
                    .FirstOrDefault(label => label != null && label.gameObject.name == "Tutorial status");
            string finalStatusText = finalStatusLabel == null ? "<Tutorial status missing>" :
                finalStatusLabel.text ?? string.Empty;
            TestContext.WriteLine("C1 state before E1 wait: node=" + CurrentNode(context) +
                "; coordinator=" + (finalCoordinator != null) + "; Tutorial status=" + finalStatusText +
                "; App.HasPendingSessionMutation=" + (context.App == null ? "<null>" :
                    context.App.HasPendingSessionMutation.ToString()) +
                "; App.IsRoomAdvanceInFlight=" + (context.App == null ? "<null>" :
                    context.App.IsRoomAdvanceInFlight.ToString()) +
                "; Runner.LastError=" + (context.Runner == null ? "<null>" : context.Runner.LastError) +
                "; PlayerTick=" + (context.Player == null ? "<null>" : context.Player.SimulationTick.ToString()) +
                "; PlayerPosition=" + (context.Player == null ? "<null>" :
                    context.Player.transform.position.ToString("F3")) +
                "; ActiveScope=" + (finalScope == null ? "<null>" : finalScope.name));
            yield return WaitForNode(context, E1Node, 90d, 5400);
            // The coordinator retains its immutable physical clear even if its Unity object was
            // destroyed during the transition. Do not depend on a transient roster counter.
            RoomEncounterClearObservation clear = ReferenceEquals(lastCoordinator, null)
                ? null : lastCoordinator.PhysicalClearObservation;
            Assert.That(clear, Is.Not.Null, "C1 must retain its physical roster-clear observation.");
            Assert.That(clear.RunId, Is.EqualTo(context.App.ActiveRun.RunId));
            Assert.That(clear.NodeId, Is.EqualTo(C1Node));
            Assert.That(clear.TemplateId, Is.EqualTo("room.patio.c1"));
            Assert.That(clear.RoomInstanceId, Is.EqualTo(ExpeditionRoomIdentity.ForNode(clear.RunId, C1Node)));
            Assert.That(c1ActivationGeneration, Is.GreaterThan(0));
            Assert.That(clear.ActivationGeneration, Is.EqualTo(c1ActivationGeneration));
            Assert.That(clear.Actors, Has.Count.EqualTo(4));
            CollectionAssert.AreEqual(new[] { 1, 1, 2, 2 },
                clear.Actors.Select(actor => actor.WaveNumber).OrderBy(number => number));
            var defeatedActors = new HashSet<ActorId>(clear.Actors.Select(actor => actor.ActorId));
            Assert.That(defeatedActors.Count, Is.EqualTo(4));
            CollectionAssert.AreEquivalent(seenSlimes.Concat(seenBoneguards), defeatedActors,
                "The physically defeated roster must match the actors observed in C1.");
            evidence.CompletedWaveCount = clear.Actors.Select(actor => actor.WaveNumber).Distinct().Count();
            evidence.SeenSlimeCount = seenSlimes.Count;
            evidence.SeenBoneguardCount = seenBoneguards.Count;
            evidence.AllSlimesDied = seenSlimes.All(defeatedActors.Contains);
            evidence.AllBoneguardsDied = seenBoneguards.All(defeatedActors.Contains);
            evidence.TotalCombatImpacts = impactTotals.Values.Sum();
            evidence.WavesObserved = observedWaves.OrderBy(value => value).ToArray();

            Assert.That(evidence.CompletedWaveCount, Is.EqualTo(2), "C1 must physically clear both waves.");
            CollectionAssert.AreEqual(new[] { 1, 2 }, evidence.WavesObserved,
                "Both physical C1 waves must be observed in the active runtime.");
            Assert.That(evidence.SeenSlimeCount, Is.EqualTo(2));
            Assert.That(evidence.SeenBoneguardCount, Is.EqualTo(2));
            Assert.That(evidence.AllSlimesDied, Is.True, "Every observed Slime must die from real combat.");
            Assert.That(evidence.AllBoneguardsDied, Is.True, "Every observed Huesoguardia must die from real combat.");
            Assert.That(evidence.TotalCombatImpacts, Is.GreaterThan(0));
            Assert.That(evidence.AttackInputs, Is.GreaterThan(0), "The test must issue real attack input.");

            Assert.That(context.App.ActiveRun.Inventory.Gold, Is.EqualTo(evidence.C1GoldBefore + 24));
            Assert.That(context.App.ActiveExpedition.accumulatedRenown, Is.EqualTo(evidence.C1RenownBefore + 5));
            Assert.That(context.App.ActiveExpedition.completedRoomIds, Does.Contain(C1Node));
            evidence.C1GoldAfter = context.App.ActiveRun.Inventory.Gold;
            evidence.C1RenownAfter = context.App.ActiveExpedition.accumulatedRenown;
            evidence.C1ClaimsAfter = Copy(context.App.ActiveExpedition.claimedRewardIds);
            Assert.That(evidence.C1ClaimsAfter.Length, Is.GreaterThan(0));
            Assert.That(evidence.C1ClaimsAfter.All(string.IsNullOrWhiteSpace), Is.False);
            Assert.That(evidence.C1ClaimsAfter.Distinct(StringComparer.Ordinal).Count(),
                Is.EqualTo(evidence.C1ClaimsAfter.Length), "C1 reward claims must be unique.");

            TestContext.WriteLine("C1 physical proof: waves=1,2; Slimes=" + evidence.SeenSlimeCount +
                "; Huesoguardias=" + evidence.SeenBoneguardCount + "; impact count=" +
                evidence.TotalCombatImpacts + "; claims=" + evidence.C1ClaimsAfter.Length + ".");
        }

        private static string DescribeLastC1Confirmation(RouteContext context, F10C1RuntimeCoordinator coordinator)
        {
            if (coordinator == null) return "C1 last confirmation: no live coordinator.";
            RoomEncounterRuntime runtime = coordinator.Runtime;
            string state = "C1 last confirmation: runtime=" + coordinator.RuntimeStatus +
                "; message=" + coordinator.StatusMessage + "; enabled=" + coordinator.isActiveAndEnabled +
                "; setupFailed=" + coordinator.IsSetupFailed + "; disposed=" + coordinator.IsDisposed +
                "; wave=" + coordinator.CurrentWaveNumber + "; physics=" + Physics2D.simulationMode +
                "; timeScale=" + Time.timeScale + "; playerHealth=" + context.Player.CurrentHealth +
                "; playerDead=" + context.Player.IsDead +
                "; App.HasPendingRoomAdvance=" + context.App.HasPendingRoomAdvance +
                "; runnerActive=" + context.Runner.isActiveAndEnabled;
            if (runtime == null) return state + "; no runtime.";
            state += "; observed=" + runtime.HasLastConfirmationRead + "; read=" + runtime.LastConfirmationReadStatus;
            if (!runtime.HasLastConfirmationRead) return state;
            RoomEncounterRuntimeSessionSnapshot snapshot = runtime.LastConfirmationSnapshot;
            return state + "; initialized=" + snapshot.IsInitialized + "; matches=" + snapshot.Matches(coordinator.Context) +
                "; SessionActive=" + snapshot.IsSessionActive + "; BoundPlayer=" + snapshot.HasBoundPlayer +
                "; Checkpoint=" + snapshot.HasCheckpointBinding + "; Published=" + snapshot.HasPublishedSession +
                "; GameplayBindings=" + snapshot.HasRequiredGameplayBindings +
                "; CommitActivation=" + snapshot.RoomCommitAndActivationComplete +
                "; PendingMutation=" + snapshot.HasPendingSessionMutation +
                "; AdvanceInFlight=" + snapshot.IsRoomAdvanceInFlight +
                "; PendingCommitActivation=" + snapshot.HasPendingCommitOrActivation +
                "; PendingSimulationGate=" + snapshot.HasPendingSimulationLeaseOrGate +
                "; SimulationPaused=" + snapshot.IsSimulationPaused + "; CanArm=" + snapshot.CanArmOrDrain;
        }

        private static IEnumerator TraverseE1AndExit(RouteContext context)
        {
            AssertNode(context, E1Node, "Process B resumed E1");
            int renownBefore = context.App.ActiveExpedition.accumulatedRenown;
            string[] claimsBefore = Copy(context.App.ActiveExpedition.claimedRewardIds);
            ExpeditionRunConfiguration run = context.App.ActiveRun;
            ExpeditionRouteNode e1 = run.Route.Nodes.Single(node => node.NodeId == E1Node);
            bool avarice = context.App.ActiveExpedition.pactIds.Contains("pact.avarice", StringComparer.Ordinal);
            ExpeditionEncounterRewardResolution rewards = ExpeditionEncounterRewardPolicy.Resolve(
                new ExpeditionEncounterRewardRequest(run.RunId, run.Seed, run.Route.GenerationVersion,
                    e1.NodeId, e1.TemplateId, e1.SectorId, e1.Kind,
                    Array.Empty<ExpeditionEncounterRewardSpawn>(), avaricePactActive: avarice,
                    hasExplorationCache: true, explorationCacheKey: "cache.exploration"));
            string e1RenownClaim = rewards.RoomPayout.RenownGrantId;
            Assert.That(e1RenownClaim, Is.Not.Null.And.Not.Empty);
            Assert.That(claimsBefore, Does.Not.Contain(e1RenownClaim));
            RoomLifetimeScope scope = context.Runner.Composition.RoomTransitions.ActiveScope;
            Assert.That(scope, Is.Not.Null);
            RoomPositionMarker2D exitMarker = scope.GetComponentsInChildren<RoomPositionMarker2D>(true)
                .Single(marker => marker.MarkerId == "exit.trigger");
            long lastTick = -1, lastJump = -1000, jumpUntil = -1;
            int jumpCount = 0, stalledFrames = 0;
            F10ExplorationAdvanceCoordinator coordinator = null;
            double deadline = Time.realtimeSinceStartupAsDouble + 360d;
            for (int frame = 0; frame < 48000 && Time.realtimeSinceStartupAsDouble < deadline &&
                CurrentNode(context) == E1Node; frame++)
            {
                yield return null;
                if (CurrentNode(context) != E1Node) break;
                coordinator = scope.GetComponent<F10ExplorationAdvanceCoordinator>();
                if (coordinator != null && (coordinator.State == F10ExplorationAdvanceState.SetupFailed ||
                    coordinator.State == F10ExplorationAdvanceState.Failed))
                    Assert.Fail("E1 coordinator failed: " + coordinator.Error);
                if (coordinator != null && (coordinator.State == F10ExplorationAdvanceState.Resolving ||
                    coordinator.State == F10ExplorationAdvanceState.PendingRetry ||
                    coordinator.State == F10ExplorationAdvanceState.Completed))
                {
                    SetKey(context, Key.A, false);
                    SetKey(context, Key.D, false);
                    SetKey(context, Key.Space, false);
                    continue;
                }
                long tick = context.Player.SimulationTick;
                if (tick == lastTick)
                {
                    if (++stalledFrames > StalledFrameLimit) break;
                    continue;
                }
                stalledFrames = 0;
                lastTick = tick;
                Assert.That(context.Player.IsDead, Is.False, "The player died during E1 traversal.");
                float dx = exitMarker.transform.position.x - context.Player.transform.position.x;
                SetKey(context, Key.A, false);
                SetKey(context, Key.D, dx > 0.65f);
                if (dx > 0.65f && context.Player.IsGrounded && tick - lastJump >= 22)
                {
                    lastJump = tick;
                    jumpUntil = tick + 7;
                    jumpCount++;
                }
                SetKey(context, Key.Space, tick < jumpUntil);
            }
            ReleaseAll(context);
            yield return WaitForNode(context, GuardianNode, 90d, 5400);
            Assert.That(jumpCount, Is.GreaterThan(0), "E1 must be traversed with real jump input.");
            for (int frame = 0; frame < 300 && context.App.HasPendingSessionMutation; frame++) yield return null;
            Assert.That(context.App.HasPendingSessionMutation, Is.False);
            Assert.That(context.App.ActiveExpedition.accumulatedRenown, Is.EqualTo(renownBefore + 3));
            Assert.That(context.App.HasPendingSettlement, Is.False);
            ProfileSnapshot saved = ReadV6Profile(context, context.App.ActiveRun.RunId.ToString());
            Assert.That(saved.Envelope.hasActiveExpedition, Is.True);
            Assert.That(saved.Envelope.activeExpedition.currentNodeId, Is.EqualTo(GuardianNode));
            Assert.That(saved.Envelope.activeExpedition.completedRoomIds, Does.Contain(C1Node));
            Assert.That(saved.Envelope.activeExpedition.completedRoomIds, Does.Contain(E1Node));
            ExpeditionRoomCompletionSaveData[] results = saved.Envelope.activeExpedition.completedRoomResults
                .Where(result => result != null && result.roomNodeId == E1Node).ToArray();
            Assert.That(results, Has.Length.EqualTo(1));
            string roomId = ExpeditionRoomIdentity.ForNode(run.RunId, E1Node).ToString();
            Assert.That(results[0].resultId, Is.EqualTo("room-result.v1:" + roomId));
            F10DurableRoomResult result = JsonUtility.FromJson<F10DurableRoomResult>(results[0].resultJson);
            Assert.That(result, Is.Not.Null);
            Assert.That(result.schema, Is.EqualTo(1));
            Assert.That(result.outcome, Is.EqualTo("cleared"));
            Assert.That(result.roomInstanceId, Is.EqualTo(roomId));
            Assert.That(result.sourceNodeId, Is.EqualTo(E1Node));
            Assert.That(result.targetNodeId, Is.EqualTo(GuardianNode));
            Assert.That(result.technicalPayment, Is.EqualTo("f10-room.v1"));
            string[] claimsAfter = saved.Envelope.activeExpedition.claimedRewardIds;
            Assert.That(claimsAfter.Count(id => id == e1RenownClaim), Is.EqualTo(1));
            Assert.That(claimsAfter.Distinct(StringComparer.Ordinal).Count(), Is.EqualTo(claimsAfter.Length));
            CollectionAssert.IsSubsetOf(claimsBefore, claimsAfter);
        }

        private static IEnumerator DefeatCustodianPhysically(RouteContext context)
        {
            AssertNode(context, GuardianNode, "Custodian entry");
            RoomLifetimeScope scope = context.Runner.Composition.RoomTransitions.ActiveScope;
            Collider2D playerCollider = RequireSingleRootActorCollider(context.Player.gameObject, "player");
            float entryX = playerCollider.bounds.center.x;
            float supportVelocityThreshold = CalculateGuardianSupportVelocityThreshold();
            var escape = new GuardianEscapeState();
            GuardianBellatorSkillPlan skillPlan = ValidateGuardianBellatorSkillPlan(context);
            var skillState = new GuardianBellatorSkillState();
            GuardianEscapeGeometry geometry = null;
            F10GuardianRuntimeCoordinator coordinator = null;
            CustodianBoss2D boss = null;
            Collider2D bossCollider = null;
            double observationStart = Time.realtimeSinceStartupAsDouble;
            double nextObservation = observationStart;
            int observations = 0, facingTurnInputs = 0;
            double setupDeadline = Time.realtimeSinceStartupAsDouble + 60d;
            for (int frame = 0; frame < 3600 && Time.realtimeSinceStartupAsDouble < setupDeadline; frame++)
            {
                yield return null;
                if (CurrentNode(context) != GuardianNode) break;
                coordinator = scope == null ? null : scope.GetComponent<F10GuardianRuntimeCoordinator>();
                if (coordinator != null && (coordinator.IsSetupFailed ||
                    coordinator.RuntimeStatus == RoomEncounterRuntimeStatus.Faulted))
                    Assert.Fail("Guardian runtime failed: " + coordinator.StatusMessage);
                if (coordinator != null && coordinator.RuntimeStatus == RoomEncounterRuntimeStatus.Armed)
                {
                    RoomEncounterActorBinding[] bindings = coordinator.Runtime.RegisteredBindings.ToArray();
                    boss = bindings.SingleOrDefault(binding => binding.CustodianBoss != null)?.CustodianBoss;
                    if (boss != null)
                    {
                        bossCollider = RequireSingleRootActorCollider(boss.gameObject, "Custodian");
                        geometry = CaptureGuardianEscapeGeometry(scope, playerCollider, entryX);
                        MaybeReportGuardian(context, coordinator, boss, "setup", frame, facingTurnInputs,
                            observationStart, ref nextObservation, ref observations, geometry, escape, skillPlan, skillState,
                            supportVelocityThreshold);
                        break;
                    }
                }
                MaybeReportGuardian(context, coordinator, boss, "setup", frame, facingTurnInputs,
                    observationStart, ref nextObservation, ref observations, geometry, escape, skillPlan, skillState,
                    supportVelocityThreshold);
            }
            Assert.That(coordinator, Is.Not.Null);
            Assert.That(coordinator.RuntimeStatus, Is.EqualTo(RoomEncounterRuntimeStatus.Armed));
            Assert.That(boss, Is.Not.Null);
            Assert.That(bossCollider, Is.Not.Null);
            Assert.That(geometry, Is.Not.Null);
            Assert.That(boss.IsDead, Is.False);

            long lastTick = -1, lastAttack = -1000, lastJump = -1000, lastDodge = -1000, lastPotion = -1000;
            long attackUntil = -1, jumpUntil = -1, dodgeUntil = -1, potionUntil = -1;
            int stalledFrames = 0, jumpInputs = 0, receivedHits = 0;
            bool physicallyDefeated = false;
            double deadline = Time.realtimeSinceStartupAsDouble + 720d;
            for (int frame = 0; frame < 60000 && Time.realtimeSinceStartupAsDouble < deadline &&
                CurrentNode(context) == GuardianNode; frame++)
            {
                yield return null;
                if (boss != null) physicallyDefeated |= boss.IsDead && boss.CurrentHealth == 0 && boss.MeleeImpactCount > 0;
                if (CurrentNode(context) != GuardianNode) break;
                MaybeReportGuardian(context, coordinator, boss, "combat", frame, facingTurnInputs,
                    observationStart, ref nextObservation, ref observations, geometry, escape, skillPlan, skillState,
                    supportVelocityThreshold);
                if (coordinator.RuntimeStatus != RoomEncounterRuntimeStatus.Armed || boss == null)
                {
                    stalledFrames = 0;
                    continue;
                }
                long tick = context.Player.SimulationTick;
                if (tick == lastTick)
                {
                    if (++stalledFrames > StalledFrameLimit) break;
                    continue;
                }
                stalledFrames = 0;
                lastTick = tick;
                bool skillKeyReleasedThisTick = false;
                if (skillState.KeyNeedsRelease)
                {
                    SetKey(context, skillState.PendingKey, false);
                    skillState.KeyNeedsRelease = false;
                    skillState.LastKeyUpTick = tick;
                    skillKeyReleasedThisTick = true;
                }
                Assert.That(context.Player.IsDead, Is.False, "The player died during Custodian combat." +
                    (context.Player.IsDead ? " " + DescribeGuardianState(context, coordinator, boss,
                        geometry, escape, skillPlan, skillState, supportVelocityThreshold) : string.Empty));
                receivedHits = boss.SuccessfulPlayerHitCount;
                if (boss.IsDead)
                {
                    escape.SupportSinceTick = -1;
                    continue;
                }

                Bounds playerBounds = playerCollider.bounds;
                Bounds bossBounds = bossCollider.bounds;
                Vector2 playerVelocity = context.Player.Velocity;
                bool horizontalBoundsOverlap = playerBounds.min.x < bossBounds.max.x &&
                    playerBounds.max.x > bossBounds.min.x;
                bool supportBand = playerBounds.min.y >= bossBounds.center.y &&
                    playerBounds.min.y <= bossBounds.max.y + geometry.ContactMargin;
                bool lowVelocity = Mathf.Abs(playerVelocity.x) <= supportVelocityThreshold &&
                    Mathf.Abs(playerVelocity.y) <= supportVelocityThreshold;
                bool supportCandidate = !context.Player.IsGrounded && horizontalBoundsOverlap &&
                    supportBand && lowVelocity;
                if (supportCandidate)
                {
                    if (escape.SupportSinceTick < 0)
                    {
                        escape.SupportSinceTick = tick;
                        if (!escape.IsLatched) escape.Phase = "SupportCandidate";
                    }

                    long supportTicks = tick - escape.SupportSinceTick;
                    if (!escape.IsLatched && supportTicks >= 6)
                    {
                        escape.Direction = ChooseGuardianEscapeDirection(playerBounds, bossBounds, geometry);
                        escape.IsLatched = true;
                        escape.EscapeStartedTick = tick;
                        escape.Phase = escape.Direction < 0 ? "ReturningToEntryLeft" : "ReturningToEntryRight";
                        attackUntil = -1;
                        jumpUntil = -1;
                    }
                }
                else
                {
                    escape.SupportSinceTick = -1;
                    if (!escape.IsLatched && escape.Phase == "SupportCandidate")
                        escape.Phase = "Idle";
                }

                if (escape.IsLatched && context.Player.IsGrounded)
                {
                    escape.IsLatched = false;
                    escape.Phase = "Recovered";
                }

                float dx = boss.transform.position.x - context.Player.transform.position.x;
                if (!escape.IsLatched && boss.State == CustodianBehaviorState.Telegraphing && boss.TelegraphTicksRemaining <= 10 &&
                    context.Player.IsGrounded && tick - lastJump >= 45)
                {
                    lastJump = tick;
                    jumpUntil = tick + 12;
                    jumpInputs++;
                }
                bool imminent = boss.State == CustodianBehaviorState.Telegraphing &&
                    boss.TelegraphTicksRemaining <= 3 && Mathf.Abs(dx) < 3.5f;
                if (imminent && context.Player.IsDodgeReady && tick - lastDodge >= 48)
                {
                    lastDodge = tick;
                    dodgeUntil = tick + 1;
                }
                bool dodgeCommandActive = tick < dodgeUntil;
                float move = dodgeCommandActive ? (dx >= 0f ? -1f : 1f) :
                    escape.IsLatched ? escape.Direction :
                    Mathf.Abs(dx) > 1.4f ? (dx > 0f ? 1f : -1f) : 0f;
                if (!dodgeCommandActive && !escape.IsLatched && move == 0f &&
                    context.Player.FacingDirection * dx < 0f)
                {
                    move = dx > 0f ? 1f : -1f;
                    facingTurnInputs++;
                }
                SetKey(context, Key.A, move < 0f);
                SetKey(context, Key.D, move > 0f);
                SetKey(context, Key.Space, !escape.IsLatched && tick < jumpUntil);
                SetKey(context, Key.LeftShift, tick < dodgeUntil);

                bool newPotionRequest = context.Player.CurrentHealth <= 55 && context.Player.HealthPotionCharges > 0 &&
                    !context.Player.IsPreparingHealthPotion && tick - lastPotion >= 60;
                if (newPotionRequest)
                {
                    lastPotion = tick;
                    potionUntil = tick + 1;
                }

                SkillDefinition requestedSkill = null;
                if (!skillKeyReleasedThisTick && CanRequestGuardianBellatorSkill(context.Player, boss,
                    bossCollider, escape, skillState, tick, jumpUntil, attackUntil, dodgeUntil, potionUntil))
                    requestedSkill = SelectGuardianBellatorSkill(context.Player, boss, bossCollider, skillPlan);

                bool skillRequestThisTick = requestedSkill != null;
                if (skillRequestThisTick)
                {
                    Key skillKey = string.Equals(requestedSkill.Id, BellatorSkillLoadout.GuardId, StringComparison.Ordinal)
                        ? Key.L
                        : Key.K;
                    SetKey(context, skillKey, true);
                    skillState.PendingKey = skillKey;
                    skillState.KeyNeedsRelease = true;
                    skillState.LastSkillRequestTick = tick;
                    skillState.LastSkillPreparationTicks = requestedSkill.PreparationTicks;
                    skillState.LastRequestedSkillId = requestedSkill.Id;
                    if (string.Equals(requestedSkill.Id, BellatorSkillLoadout.GuardId, StringComparison.Ordinal))
                        skillState.GuardRequests++;
                    else
                        skillState.CircularCutRequests++;
                    attackUntil = -1;
                }

                bool skillPreparationActive = context.Player.SkillUses != null && context.Player.SkillUses.IsPreparing ||
                    context.Player.IsPreparingBellatorSkill;
                bool skillOwnsInput = skillRequestThisTick || skillPreparationActive;
                if (skillPreparationActive) attackUntil = -1;
                if (!escape.IsLatched && !skillOwnsInput && Mathf.Abs(dx) <= 1.9f && tick - lastAttack >= 27)
                {
                    lastAttack = tick;
                    attackUntil = tick + 1;
                }
                SetKey(context, Key.J, !escape.IsLatched && !skillOwnsInput && tick < attackUntil);
                SetKey(context, Key.F, tick < potionUntil);
            }
            ReleaseAll(context);
            yield return WaitForNode(context, ExtractionNode, 120d, 7200);
            Assert.That(physicallyDefeated, Is.True,
                "Custodian must die from a real player combat impact; no victory may be forced.");
            Assert.That(context.Player.IsDead, Is.False);
            Assert.That(jumpInputs, Is.GreaterThan(0), "The Custodian fight must include real jump input.");
            TestContext.WriteLine("Custodian physical result: jump inputs=" + jumpInputs + "; successful hits received=" +
                receivedHits + "; facing turn inputs=" + facingTurnInputs + DescribeGuardianBellatorSkillState(context.Player,
                    skillPlan, skillState) + ".");
        }

        private static GuardianBellatorSkillPlan ValidateGuardianBellatorSkillPlan(RouteContext context)
        {
            Assert.That(context?.App?.ActiveRun, Is.Not.Null,
                "Guardian Bellator inputs require the exact active V6 expedition run.");
            Assert.That(context.Player, Is.Not.Null);
            Assert.That(context.Player.IsBellator, Is.True,
                "Guardian Bellator inputs require the real active Bellator motor.");
            ExpeditionRunConfiguration run = context.App.ActiveRun;
            CollectionAssert.AreEqual(new[] { BellatorSkillLoadout.CircularCutId, BellatorSkillLoadout.GuardId },
                run.SkillIds, "The real diagnostic run must retain the canonical CircularCut, Guard slot order.");

            TextAsset skillSource = Resources.Load<TextAsset>("Luckbound/Data/Skills");
            Assert.That(skillSource, Is.Not.Null,
                "Guardian Bellator planning requires the existing Skills.json resource.");
            if (skillSource == null) return null;
            SkillCatalog catalog = SkillCatalogJsonLoader.Load(skillSource.text);
            var loadout = new BellatorSkillLoadout(catalog, run.SkillIds);
            CollectionAssert.AreEqual(run.SkillIds, loadout.SelectedSkillIds);

            InputActionAsset actions = Resources.Load<InputActionAsset>(PlayerInputSource.DefaultResourcePath);
            Assert.That(actions, Is.Not.Null,
                "Guardian Bellator planning requires the existing runtime Player Input Actions resource.");
            if (actions == null) return null;
            InputActionMap playerMap = actions.FindActionMap("Player", false);
            InputAction skill1 = playerMap == null ? null : playerMap.FindAction("Skill1", false);
            InputAction skill2 = playerMap == null ? null : playerMap.FindAction("Skill2", false);
            Assert.That(skill1 != null && skill1.bindings.Any(binding =>
                string.Equals(binding.path, "<Keyboard>/k", StringComparison.OrdinalIgnoreCase)), Is.True,
                "The real Skill1 input must retain its documented K keyboard binding.");
            Assert.That(skill2 != null && skill2.bindings.Any(binding =>
                string.Equals(binding.path, "<Keyboard>/l", StringComparison.OrdinalIgnoreCase)), Is.True,
                "The real Skill2 input must retain its documented L keyboard binding.");

            return new GuardianBellatorSkillPlan
            {
                CircularCut = loadout.Skill1,
                Guard = loadout.Skill2
            };
        }

        private static bool CanRequestGuardianBellatorSkill(PlayerMotor2D player, CustodianBoss2D boss,
            Collider2D bossCollider, GuardianEscapeState escape, GuardianBellatorSkillState skillState,
            long tick, long jumpUntil, long attackUntil, long dodgeUntil, long potionUntil)
        {
            if (player == null || boss == null || bossCollider == null || escape == null || skillState == null ||
                boss.IsDead || player.IsDead || !player.IsBellator || player.IsStunned || escape.IsLatched ||
                escape.SupportSinceTick >= 0 || tick < dodgeUntil || tick < potionUntil || tick < jumpUntil ||
                tick < attackUntil || player.IsDodging || player.IsPreparingHealthPotion || player.IsCharging ||
                player.IsPreparingBellatorCharge || player.IsPreparingBellatorSkill || player.IsAttacking ||
                (player.SkillUses != null && player.SkillUses.IsPreparing) || skillState.KeyNeedsRelease ||
                tick <= skillState.LastKeyUpTick)
                return false;

            long debounceTicks = Math.Max(0, skillState.LastSkillPreparationTicks) + 2L;
            return tick - skillState.LastSkillRequestTick >= debounceTicks;
        }

        private static SkillDefinition SelectGuardianBellatorSkill(PlayerMotor2D player, CustodianBoss2D boss,
            Collider2D bossCollider, GuardianBellatorSkillPlan skillPlan)
        {
            if (player == null || boss == null || bossCollider == null || skillPlan == null || boss.IsDead)
                return null;

            SkillDefinition guard = skillPlan.Guard;
            if (boss.State == CustodianBehaviorState.Telegraphing && !player.IsBellatorGuardActive &&
                boss.TelegraphTicksRemaining >= guard.PreparationTicks + 2 &&
                player.IsBellatorSkillReady(guard.Id) && player.CurrentEnergy >= guard.EnergyCost)
                return guard;

            SkillDefinition circularCut = skillPlan.CircularCut;
            if (!player.IsBellatorSkillReady(circularCut.Id) || player.CurrentEnergy < circularCut.EnergyCost)
                return null;
            Vector2 closestPoint = bossCollider.ClosestPoint(player.transform.position);
            float radius = (float)circularCut.AreaRadius;
            return Vector2.Distance(player.transform.position, closestPoint) <= radius ? circularCut : null;
        }

        private sealed class GuardianBellatorSkillPlan
        {
            public SkillDefinition CircularCut;
            public SkillDefinition Guard;
        }

        private sealed class GuardianBellatorSkillState
        {
            public int CircularCutRequests;
            public int GuardRequests;
            public long LastSkillRequestTick = long.MinValue / 4;
            public int LastSkillPreparationTicks;
            public long LastKeyUpTick = -1;
            public string LastRequestedSkillId = string.Empty;
            public Key PendingKey;
            public bool KeyNeedsRelease;
        }

        private sealed class GuardianEscapeGeometry
        {
            public float EntryX;
            public float InnerLeftX;
            public float InnerRightX;
            public float MinimumPlayerCenterX;
            public float MaximumPlayerCenterX;
            public float ContactMargin;
        }

        private sealed class GuardianEscapeState
        {
            public long SupportSinceTick = -1;
            public long EscapeStartedTick = -1;
            public int Direction;
            public bool IsLatched;
            public string Phase = "Idle";
        }

        private static Collider2D RequireSingleRootActorCollider(GameObject actor, string actorName)
        {
            Assert.That(actor, Is.Not.Null, actorName + " actor root is required for Guardian geometry.");
            Collider2D[] colliders = actor.GetComponents<Collider2D>();
            Assert.That(colliders.Length, Is.EqualTo(1),
                actorName + " must expose exactly one real root collider for Guardian geometry.");
            Collider2D collider = colliders[0];
            Assert.That(collider, Is.TypeOf<CapsuleCollider2D>(),
                actorName + " root collider must match the exact V6 capsule prefab shape.");
            Assert.That(collider.enabled && !collider.isTrigger, Is.True,
                actorName + " root collider must be enabled and solid during the physical fight.");
            return collider;
        }

        private static float CalculateGuardianSupportVelocityThreshold()
        {
            float fixedDeltaTime = Time.fixedDeltaTime;
            float contactOffset = Physics2D.defaultContactOffset;
            Assert.That(IsFinite(fixedDeltaTime) && fixedDeltaTime > 0f, Is.True,
                "Guardian support detection requires a finite positive fixed timestep; fixedDeltaTime=" + fixedDeltaTime + ".");
            Assert.That(IsFinite(contactOffset) && contactOffset >= 0f, Is.True,
                "Guardian support detection requires a finite nonnegative Physics2D contact offset; defaultContactOffset=" + contactOffset + ".");

            float threshold = 4f * Mathf.Max(contactOffset, Mathf.Epsilon) / fixedDeltaTime;
            Assert.That(IsFinite(threshold) && threshold > 0f, Is.True,
                "Guardian support velocity threshold is not finite and positive.");
            return threshold;
        }

        private static GuardianEscapeGeometry CaptureGuardianEscapeGeometry(RoomLifetimeScope scope,
            Collider2D playerCollider, float entryX)
        {
            Assert.That(scope, Is.Not.Null, "Guardian escape geometry requires the active room scope.");
            BoxCollider2D leftWall = RequireGuardianBoundary(scope, F10GuardianPhysicalBoundaryInstaller.LeftWallName);
            BoxCollider2D rightWall = RequireGuardianBoundary(scope, F10GuardianPhysicalBoundaryInstaller.RightWallName);
            Bounds leftBounds = leftWall.bounds;
            Bounds rightBounds = rightWall.bounds;
            Assert.That(AreFinite(leftBounds) && AreFinite(rightBounds), Is.True,
                "Guardian side-wall bounds must be finite before selecting a real escape direction.");

            float innerLeft = leftBounds.max.x;
            float innerRight = rightBounds.min.x;
            Assert.That(innerLeft < innerRight, Is.True,
                "Guardian physical side walls have no ordered interior interval: leftInner=" + innerLeft + "; rightInner=" + innerRight + ".");

            float contactMargin = Mathf.Max(Physics2D.defaultContactOffset, Mathf.Epsilon);
            float halfWidth = playerCollider.bounds.extents.x;
            float minimumPlayerCenterX = innerLeft + halfWidth + contactMargin;
            float maximumPlayerCenterX = innerRight - halfWidth - contactMargin;
            Assert.That(IsFinite(contactMargin) && IsFinite(halfWidth) && halfWidth > 0f &&
                IsFinite(minimumPlayerCenterX) && IsFinite(maximumPlayerCenterX) &&
                minimumPlayerCenterX <= maximumPlayerCenterX, Is.True,
                "Guardian arena has no finite player-center interval using actual wall and capsule bounds.");
            Assert.That(IsFinite(entryX) && entryX >= minimumPlayerCenterX && entryX <= maximumPlayerCenterX,
                Is.True, "Captured Guardian entry X is outside the actual player-fit interval: entryX=" + entryX +
                    "; validCenterX=" + minimumPlayerCenterX + ".." + maximumPlayerCenterX + ".");

            return new GuardianEscapeGeometry
            {
                EntryX = entryX,
                InnerLeftX = innerLeft,
                InnerRightX = innerRight,
                MinimumPlayerCenterX = minimumPlayerCenterX,
                MaximumPlayerCenterX = maximumPlayerCenterX,
                ContactMargin = contactMargin
            };
        }

        private static BoxCollider2D RequireGuardianBoundary(RoomLifetimeScope scope, string name)
        {
            Transform wallTransform = scope.transform.Find(name);
            Assert.That(wallTransform, Is.Not.Null,
                "Guardian escape requires the actual scope-owned boundary " + name + ".");
            if (wallTransform == null) return null;

            BoxCollider2D[] boxColliders = wallTransform.GetComponents<BoxCollider2D>();
            Collider2D[] colliders = wallTransform.GetComponents<Collider2D>();
            int groundLayer = LayerMask.NameToLayer("Ground");
            Assert.That(ReferenceEquals(wallTransform.parent, scope.transform) &&
                boxColliders.Length == 1 && colliders.Length == 1 &&
                boxColliders[0].enabled && !boxColliders[0].isTrigger && wallTransform.gameObject.layer == groundLayer,
                Is.True, "Guardian boundary " + name + " must be one enabled solid Ground-layer BoxCollider2D directly owned by the active scope.");
            return boxColliders[0];
        }

        private static int ChooseGuardianEscapeDirection(Bounds playerBounds, Bounds bossBounds,
            GuardianEscapeGeometry geometry)
        {
            float halfWidth = playerBounds.extents.x;
            float leftReleaseCenter = bossBounds.min.x - halfWidth - geometry.ContactMargin;
            float rightReleaseCenter = bossBounds.max.x + halfWidth + geometry.ContactMargin;
            bool leftFits = IsFinite(leftReleaseCenter) && leftReleaseCenter >= geometry.MinimumPlayerCenterX &&
                leftReleaseCenter <= geometry.MaximumPlayerCenterX;
            bool rightFits = IsFinite(rightReleaseCenter) && rightReleaseCenter >= geometry.MinimumPlayerCenterX &&
                rightReleaseCenter <= geometry.MaximumPlayerCenterX;
            float entryDelta = geometry.EntryX - playerBounds.center.x;

            if (entryDelta < 0f && leftFits) return -1;
            if (entryDelta > 0f && rightFits) return 1;
            if (entryDelta < 0f && rightFits) return 1;
            if (entryDelta > 0f && leftFits) return -1;
            if (entryDelta == 0f && leftFits && rightFits)
            {
                float leftFreeSpace = leftReleaseCenter - geometry.MinimumPlayerCenterX;
                float rightFreeSpace = geometry.MaximumPlayerCenterX - rightReleaseCenter;
                return leftFreeSpace >= rightFreeSpace ? -1 : 1;
            }
            if (entryDelta == 0f && leftFits) return -1;
            if (entryDelta == 0f && rightFits) return 1;

            Assert.Fail("Guardian tactical escape cannot free the boss bounds inside the real arena. " +
                "entryX=" + geometry.EntryX + "; playerBounds=" + DescribeBounds(playerBounds) +
                "; bossBounds=" + DescribeBounds(bossBounds) + "; innerWalls=" + geometry.InnerLeftX + ".." +
                geometry.InnerRightX + "; validCenterX=" + geometry.MinimumPlayerCenterX + ".." +
                geometry.MaximumPlayerCenterX + "; leftReleaseCenter=" + leftReleaseCenter +
                "; rightReleaseCenter=" + rightReleaseCenter + ".");
            return 0;
        }

        private static bool AreFinite(Bounds bounds)
        {
            return IsFinite(bounds.min.x) && IsFinite(bounds.min.y) && IsFinite(bounds.min.z) &&
                IsFinite(bounds.max.x) && IsFinite(bounds.max.y) && IsFinite(bounds.max.z);
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        private static string DescribeBounds(Collider2D collider)
        {
            return collider == null ? "<none>" : DescribeBounds(collider.bounds);
        }

        private static string DescribeBounds(Bounds bounds)
        {
            return "min=" + bounds.min.ToString("F3") + ",max=" + bounds.max.ToString("F3");
        }

        private static void MaybeReportGuardian(RouteContext context, F10GuardianRuntimeCoordinator coordinator,
            CustodianBoss2D boss, string stage, int frame, int facingTurnInputs, double started,
            ref double next, ref int count, GuardianEscapeGeometry geometry, GuardianEscapeState escape,
            GuardianBellatorSkillPlan skillPlan, GuardianBellatorSkillState skillState,
            float supportVelocityThreshold)
        {
            double now = Time.realtimeSinceStartupAsDouble;
            if (count >= 16 || now < next) return;
            count++;
            next = now + 8d;
            TestContext.WriteLine("Guardian periodic: sample=" + count + "; stage=" + stage + "; frame=" + frame +
                "; elapsed=" + (now - started) + "; facingTurnInputs=" + facingTurnInputs + "; " +
                DescribeGuardianState(context, coordinator, boss, geometry, escape, skillPlan, skillState,
                    supportVelocityThreshold));
        }

        private static string DescribeGuardianState(RouteContext context, F10GuardianRuntimeCoordinator coordinator,
            CustodianBoss2D boss, GuardianEscapeGeometry geometry, GuardianEscapeState escape,
            GuardianBellatorSkillPlan skillPlan, GuardianBellatorSkillState skillState,
            float supportVelocityThreshold)
        {
            try
            {
                Collider2D playerCollider = context.Player == null ? null : context.Player.GetComponent<Collider2D>();
                Collider2D bossCollider = boss == null ? null : boss.GetComponent<Collider2D>();
                long supportTicks = escape == null || escape.SupportSinceTick < 0 ? 0 :
                    Math.Max(0L, context.Player.SimulationTick - escape.SupportSinceTick);
                string escapeDirection = escape == null || escape.Direction == 0 ? "None" :
                    escape.Direction < 0 ? "Left" : "Right";
                bool touchingBoss = playerCollider != null && bossCollider != null &&
                    playerCollider.enabled && bossCollider.enabled && playerCollider.IsTouching(bossCollider);
                string entry = geometry == null ? "<unavailable>" : geometry.EntryX.ToString("F3");
                string arenaBounds = geometry == null ? "<unavailable>" :
                    geometry.InnerLeftX.ToString("F3") + ".." + geometry.InnerRightX.ToString("F3");
                string allowedCenterBounds = geometry == null ? "<unavailable>" :
                    geometry.MinimumPlayerCenterX.ToString("F3") + ".." + geometry.MaximumPlayerCenterX.ToString("F3");
                string state = "runtime=" + (coordinator == null ? "<none>" : coordinator.RuntimeStatus.ToString()) +
                    "; playerTick=" + context.Player.SimulationTick + "; playerHP=" + context.Player.CurrentHealth +
                    "; playerPosition=" + context.Player.transform.position.ToString("F3") +
                    "; playerFacing=" + context.Player.FacingDirection + "; grounded=" + context.Player.IsGrounded +
                    "; dodgeReady=" + context.Player.IsDodgeReady + "; potions=" + context.Player.HealthPotionCharges +
                    "; commandMove=" + context.Player.LastConsumedCommand.MoveX +
                    "; commandPressed=" + context.Player.LastConsumedCommand.Pressed;
                state += "; playerVelocity=" + context.Player.Velocity.ToString("F3") +
                    "; playerBodyBounds=" + DescribeBounds(playerCollider) +
                    "; bossBodyBounds=" + DescribeBounds(bossCollider) +
                    "; touchingBoss=" + touchingBoss + "; entryX=" + entry +
                    "; innerWallX=" + arenaBounds + "; allowedPlayerCenterX=" + allowedCenterBounds +
                    "; escapeContactMargin=" + (geometry == null ? "<unavailable>" : geometry.ContactMargin.ToString("F3")) +
                    "; fixedDeltaTime=" + Time.fixedDeltaTime.ToString("F6") +
                    "; defaultContactOffset=" + Physics2D.defaultContactOffset.ToString("F3") +
                    "; supportSinceTick=" + (escape == null ? -1 : escape.SupportSinceTick) +
                    "; supportTicks=" + supportTicks + "; supportVelocityThreshold=" + supportVelocityThreshold.ToString("F3") +
                    "; escapePhase=" + (escape == null ? "<none>" : escape.Phase) +
                    "; escapeLatched=" + (escape != null && escape.IsLatched) +
                    "; escapeDirection=" + escapeDirection +
                    "; escapeStartedTick=" + (escape == null ? -1 : escape.EscapeStartedTick) +
                    DescribeGuardianBellatorSkillState(context.Player, skillPlan, skillState);
                if (boss == null) return state + "; boss=<none>";
                return state + "; bossHP=" + boss.CurrentHealth + "; bossState=" + boss.State +
                    "; bossPhase=" + boss.Phase + "; bossPosition=" + boss.transform.position.ToString("F3") +
                    "; meleeImpacts=" + boss.MeleeImpactCount + "; playerHitsReceived=" + boss.SuccessfulPlayerHitCount;
            }
            catch (Exception exception)
            {
                return "diagnosticUnavailable=" + exception.GetType().Name;
            }
        }

        private static string DescribeGuardianBellatorSkillState(PlayerMotor2D player,
            GuardianBellatorSkillPlan skillPlan, GuardianBellatorSkillState skillState)
        {
            if (player == null) return "; bellatorSkillState=<player-unavailable>";
            bool circularReady = skillPlan != null && player.IsBellatorSkillReady(skillPlan.CircularCut.Id);
            bool guardReady = skillPlan != null && player.IsBellatorSkillReady(skillPlan.Guard.Id);
            SkillUseOutcome outcome = player.LastBellatorCombatResult.SkillOutcome;
            return "; skillRequests(circularCut=" + (skillState == null ? 0 : skillState.CircularCutRequests) +
                ",guard=" + (skillState == null ? 0 : skillState.GuardRequests) + ")" +
                "; skillLastRequest=" + (skillState == null ? "<none>" : skillState.LastRequestedSkillId) +
                "; energy=" + player.CurrentEnergy + "/" + player.MaximumEnergy +
                "; skillReady(circularCut=" + circularReady + ",guard=" + guardReady + ")" +
                "; skillPreparing=" + (player.SkillUses != null && player.SkillUses.IsPreparing) +
                "; preparingSkillId=" + (player.SkillUses == null ? string.Empty : player.SkillUses.PreparingSkillId) +
                "; bellatorSkillPreparing=" + player.IsPreparingBellatorSkill +
                "; guardActive=" + player.IsBellatorGuardActive +
                "; skillActivations(circularCut=" + player.BellatorCircularCutActivationCount +
                ",guard=" + player.BellatorGuardActivationCount + ",total=" + player.BellatorSkillActivationCount + ")" +
                "; skillOutcome(status=" + outcome.Status + ",id=" + outcome.SkillId +
                ",energySpent=" + outcome.EnergySpent + ",readyAtTick=" + outcome.ReadyAtTick + ")";
        }

        private static IEnumerator ExtractPhysically(RouteContext context, F10V6ResumeTestReceipt receipt)
        {
            AssertNode(context, ExtractionNode, "safe extraction entry");
            ProfileSnapshot guardianSaved = ReadV6Profile(context, receipt.runId);
            Assert.That(guardianSaved.Envelope.hasActiveExpedition, Is.True);
            Assert.That(guardianSaved.Envelope.activeExpedition.currentNodeId, Is.EqualTo(ExtractionNode));
            Assert.That(guardianSaved.Envelope.activeExpedition.completedRoomIds, Does.Contain(C1Node));
            Assert.That(guardianSaved.Envelope.activeExpedition.completedRoomIds, Does.Contain(E1Node));
            Assert.That(guardianSaved.Envelope.activeExpedition.completedRoomIds, Does.Contain(GuardianNode));
            Assert.That(guardianSaved.Envelope.activeExpedition.completedRoomResults.Count(result =>
                result != null && result.roomNodeId == GuardianNode), Is.EqualTo(1));

            int accumulatedRenown = context.App.ActiveExpedition.accumulatedRenown;
            ExpeditionInventorySnapshot inventorySnapshot = JsonUtility.FromJson<ExpeditionInventorySnapshot>(
                guardianSaved.Envelope.activeExpedition.inventorySnapshotJson);
            ExpeditionInventory preExtractionInventory = ExpeditionInventory.Restore(
                context.App.ActiveRun.Inventory.Catalog, inventorySnapshot);
            int lootRenown = CalculateLootRenown(preExtractionInventory,
                context.App.ActiveRun.StartingEquipmentInstanceIds);
            Assert.That(preExtractionInventory.Gold, Is.EqualTo(context.App.ActiveRun.Inventory.Gold),
                "Loot must be calculated from the durable Guardian checkpoint.");

            RoomLifetimeScope scope = context.Runner.Composition.RoomTransitions.ActiveScope;
            RoomPositionMarker2D marker = scope.GetComponentsInChildren<RoomPositionMarker2D>(true)
                .Single(item => item.MarkerId == "extraction.interact");
            Collider2D playerCollider = context.Player.GetComponent<Collider2D>();
            Assert.That(playerCollider, Is.Not.Null);
            F10ExtractionSettlementCoordinator coordinator = null;
            long lastTick = -1, lastInteract = -1000, interactUntil = -1;
            int stalledFrames = 0;
            bool interactionRequested = false;
            double deadline = Time.realtimeSinceStartupAsDouble + 180d;
            for (int frame = 0; frame < 9000 && Time.realtimeSinceStartupAsDouble < deadline; frame++)
            {
                yield return null;
                if (context.App.ActiveRun == null && !context.App.HasActiveExpedition && !context.App.HasPendingSettlement)
                    break;
                if (context.Runner.Composition == null || CurrentNode(context) != ExtractionNode)
                    Assert.Fail("The composition ended before a durable terminal profile was observed.");
                coordinator = context.Runner.Composition.GetComponent<F10ExtractionSettlementCoordinator>();
                if (coordinator != null && (coordinator.State == F10ExtractionSettlementState.SetupFailed ||
                    coordinator.State == F10ExtractionSettlementState.Failed ||
                    coordinator.State == F10ExtractionSettlementState.PendingRetry))
                    Assert.Fail("Extraction did not settle: " + coordinator.State + " · " + coordinator.Error);
                if (coordinator != null && coordinator.State == F10ExtractionSettlementState.Resolving)
                {
                    ReleaseAll(context);
                    continue;
                }
                long tick = context.Player.SimulationTick;
                if (tick == lastTick)
                {
                    if (++stalledFrames > StalledFrameLimit) break;
                    continue;
                }
                stalledFrames = 0;
                lastTick = tick;
                Assert.That(context.Player.IsDead, Is.False, "The player died before extraction interaction.");
                BoxCollider2D trigger = marker.GetComponentsInChildren<BoxCollider2D>(true)
                    .SingleOrDefault(collider => collider.gameObject.name == "F10ObjectiveTrigger.extraction.interact" &&
                        collider.enabled && collider.isTrigger && collider.gameObject.activeInHierarchy);
                if (coordinator == null || trigger == null)
                {
                    ReleaseAll(context);
                    continue;
                }
                ColliderDistance2D overlap = playerCollider.Distance(trigger);
                float dx = marker.transform.position.x - context.Player.transform.position.x;
                bool inRange = overlap.isValid && overlap.distance <= 0f && context.Player.IsGrounded;
                SetKey(context, Key.A, !inRange && dx < 0f);
                SetKey(context, Key.D, !inRange && dx > 0f);
                if (inRange && tick - lastInteract >= 90)
                {
                    lastInteract = tick;
                    interactUntil = tick + 3;
                    interactionRequested = true;
                }
                SetKey(context, Key.E, inRange && tick < interactUntil);
            }
            ReleaseAll(context);
            Assert.That(interactionRequested, Is.True,
                "The player must physically walk into and interact with the safe-extraction marker.");
            double terminalDeadline = Time.realtimeSinceStartupAsDouble + 60d;
            for (int frame = 0; frame < 3600 && Time.realtimeSinceStartupAsDouble < terminalDeadline &&
                (context.App.ActiveRun != null || context.App.HasActiveExpedition || context.App.HasPendingSettlement); frame++)
                yield return null;

            Assert.That(context.App.ActiveRun, Is.Null);
            Assert.That(context.App.HasActiveExpedition, Is.False);
            Assert.That(context.App.HasPendingSettlement, Is.False);
            ProfileSnapshot terminal = ReadV6Profile(context, receipt.runId);
            Assert.That(terminal.Envelope.hasActiveExpedition, Is.False);
            Assert.That(terminal.Envelope.activeExpedition, Is.Null);
            Assert.That(terminal.Envelope.profile, Is.Not.Null);
            Assert.That((terminal.Envelope.profile.processedSettlementRunIds ?? Array.Empty<string>())
                .Count(id => string.Equals(id, receipt.runId, StringComparison.Ordinal)), Is.EqualTo(1));
            Assert.That(context.App.SettlementLedger.ProcessedRunIds.Count(id => id.ToString() == receipt.runId), Is.EqualTo(1));
            Assert.That(terminal.Envelope.profile.availableRenown,
                Is.EqualTo(receipt.initialProfileRenown + accumulatedRenown + lootRenown),
                "Terminal Profile V6 must equal initial Renown plus durable room Renown and exact loot conversion.");
            TestContext.WriteLine("Process B terminal result: RunId=" + receipt.runId +
                "; processed once; Renown=" + terminal.Envelope.profile.availableRenown +
                "; profile SHA-256=" + terminal.Sha256 + ".");
        }

        private static ProfileSnapshot ReadV6Profile(RouteContext context, string runId)
        {
            Assert.That(context.App, Is.Not.Null);
            Assert.That(context.App.F10DiagnosticWitness, Is.Not.Null);
            string expected = SessionProfilePath(ProjectRoot, runId);
            string actual = context.App.F10DiagnosticWitness.Store.GetPrimaryPath(SaveDocument.Profile);
            Assert.That(PathEquals(actual, expected), Is.True,
                "SaveRepository must use only the fixed RunId-scoped profile path inside this copy.");
            AssertInsideProject(ProjectRoot, actual);
            Assert.That(File.Exists(expected), Is.True, "The genuine Profile V6 file is missing: " + expected);
            byte[] bytes = File.ReadAllBytes(expected);
            string json = File.ReadAllText(expected);
            Assert.That(SaveJsonCodec.Decode(json, out ProfileSaveEnvelope envelope, out int version),
                Is.EqualTo(DecodeStatus.Valid));
            Assert.That(version, Is.EqualTo(6));
            return new ProfileSnapshot
            {
                Path = expected,
                Json = json,
                Sha256 = HashBytes(bytes),
                Envelope = envelope
            };
        }

        private static LinuxDiagnosticReceipt ReadLinuxDiagnosticReceipt(string projectRoot)
        {
            string path = Absolute(projectRoot, LinuxRuntimeReceiptRelative);
            AssertInsideProject(projectRoot, path);
            Assert.That(File.Exists(path), Is.True, "The fixed Linux diagnostic receipt is missing.");
            LinuxDiagnosticReceipt receipt = JsonUtility.FromJson<LinuxDiagnosticReceipt>(File.ReadAllText(path));
            Assert.That(receipt, Is.Not.Null, "The Linux diagnostic receipt could not be parsed.");
            return receipt;
        }

        private static void AssertLinuxDiagnosticReceipt(LinuxDiagnosticReceipt receipt, string projectRoot,
            string bootstrapSelector)
        {
            Assert.That(F10DiagnosticLinuxRuntimeEvidenceReader.ValidateForRuntime(projectRoot,
                expectedBootstrapSelector: bootstrapSelector), Is.Not.Null,
                "The exact Linux runner receipt, physical copy inventory, and Unity materialization must revalidate.");
            Assert.That(receipt.schema, Is.EqualTo("ci-linux-diagnostic"));
            Assert.That(receipt.schemaVersion, Is.EqualTo(1));
            Assert.That(receipt.status, Is.EqualTo("verified"));
            Assert.That(receipt.unityVersion, Is.EqualTo("6000.6.10f1"));
            Assert.That(receipt.baseOverlayManifestSha256,
                Is.EqualTo("d918873b7206f8091a4d286cb8e5be94be2d0c45d2df60de85e46cf9e390139c"));
            Assert.That(IsSha256(receipt.linuxOverlayManifestSha256), Is.True);
            Assert.That(receipt.baseSnapshotPath,
                Is.EqualTo("Logs/F10LinuxSourceSnapshot-20261127/source.zip"));
            Assert.That(receipt.sourceInventoryPath,
                Is.EqualTo("Logs/F10LinuxSourceSnapshot-20261127/source-inventory.json"));
            Assert.That(receipt.sourceZipSha256,
                Is.EqualTo("0d710dc65065a1435897db61a9bee2124fe8ed1989e97c738b5ee15ea9b47f0e"));
            Assert.That(receipt.sourceInventorySha256,
                Is.EqualTo("6aca3aa53a27dcba77893b24495041e16a47fb188d9cf727dbcaa2b16a4d99be"));
            Assert.That(IsSha256(receipt.snapshotSha256), Is.True);
            Assert.That(IsSha256(receipt.sourceSnapshotSha256), Is.True);
            Assert.That(receipt.snapshotSha256, Is.Not.EqualTo(receipt.sourceSnapshotSha256));
            Assert.That(PathEquals(receipt.projectRoot, projectRoot), Is.True);
            Assert.That(receipt.linuxOverlayManifestPath,
                Is.EqualTo("Logs/F10V6LinuxAcceptance-20261121/linux-overlay-manifest.json"));
            Assert.That(receipt.materializationReceiptPath, Is.EqualTo(LinuxMaterializationReceiptRelative));
            Assert.That(IsSha256(receipt.materializationReceiptSha256), Is.True);
            Assert.That(receipt.copyInventory, Is.Not.Null.And.Not.Empty);
            Assert.That(IsSha256(receipt.copyInventorySha256), Is.True);

            string manifestPath = Absolute(projectRoot, receipt.linuxOverlayManifestPath);
            AssertInsideProject(projectRoot, manifestPath);
            Assert.That(File.Exists(manifestPath), Is.True);
            Assert.That(HashFile(manifestPath), Is.EqualTo(receipt.linuxOverlayManifestSha256));

            string materializationPath = Absolute(projectRoot, receipt.materializationReceiptPath);
            AssertInsideProject(projectRoot, materializationPath);
            Assert.That(File.Exists(materializationPath), Is.True);
            Assert.That(HashFile(materializationPath), Is.EqualTo(receipt.materializationReceiptSha256));
            LinuxMaterializationReceipt materialization = JsonUtility.FromJson<LinuxMaterializationReceipt>(
                File.ReadAllText(materializationPath));
            Assert.That(materialization, Is.Not.Null);
            Assert.That(materialization.schema, Is.EqualTo("ci-linux-materialization-diagnostic"));
            Assert.That(materialization.schemaVersion, Is.EqualTo(1));
            Assert.That(materialization.status, Is.EqualTo("verified"));
            Assert.That(PathEquals(materialization.projectRoot, projectRoot), Is.True);
            Assert.That(materialization.unityVersion, Is.EqualTo(receipt.unityVersion));
            Assert.That(materialization.outputs, Is.Not.Null.And.Length.EqualTo(18));
            Assert.That(materialization.generatedDirectoryMetas, Is.Not.Null.And.Length.EqualTo(3));
            Assert.That(materialization.generatorFiles, Is.Not.Null);
            Assert.That(materialization.generatorFiles.Any(row => row != null &&
                row.path == "Assets/Luckbound/Editor/F10DiagnosticLinuxMaterializationReceiptExporter.cs"), Is.True);
            Assert.That(materialization.dependencyClosures, Is.Not.Null.And.Length.EqualTo(9));
            Assert.That(materialization.dependencyPaths, Is.Not.Null);
            Assert.That(materialization.dependencyFiles, Is.Not.Null);
            Assert.That(materialization.packageDependencies, Is.Not.Null);
        }

        private static void AssertSavedC1Checkpoint(ProfileSnapshot saved, C1Evidence evidence,
            bool requireC1CurrentRoute)
        {
            Assert.That(saved.Envelope.hasActiveExpedition, Is.True);
            ExpeditionSaveData expedition = saved.Envelope.activeExpedition;
            Assert.That(expedition, Is.Not.Null);
            Assert.That(expedition.runId, Is.EqualTo(evidence.RunId));
            Assert.That(expedition.currentNodeId, Is.EqualTo(E1Node));
            Assert.That(expedition.completedRoomIds, Does.Contain(C1Node));
            Assert.That(expedition.completedRoomIds.Count(id => id == C1Node), Is.EqualTo(1));
            ExpeditionRoomCompletionSaveData result = expedition.completedRoomResults.Single(item =>
                item != null && item.roomNodeId == C1Node);
            Assert.That(result.resultId, Does.StartWith("room-result.v1:"));
            StringAssert.Contains("\"outcome\":\"cleared\"", result.resultJson);
            StringAssert.Contains("\"sourceNodeId\":\"sample.patio.combat\"", result.resultJson);
            StringAssert.Contains("\"targetNodeId\":\"sample.patio.exploration\"", result.resultJson);
            string[] claims = Copy(expedition.claimedRewardIds);
            Assert.That(claims.Length, Is.GreaterThan(0));
            Assert.That(claims.All(string.IsNullOrWhiteSpace), Is.False);
            Assert.That(claims.Distinct(StringComparer.Ordinal).Count(), Is.EqualTo(claims.Length));
            if (evidence.C1ClaimsAfter != null)
                CollectionAssert.AreEqual(evidence.C1ClaimsAfter, claims);
            if (requireC1CurrentRoute)
                Assert.That(expedition.currentNodeId, Is.EqualTo(E1Node));
        }

        private static void AssertSavedC1Checkpoint(ProfileSnapshot saved, F10V6ResumeTestReceipt receipt,
            bool requireC1CurrentRoute)
        {
            Assert.That(saved.Envelope.hasActiveExpedition, Is.True);
            ExpeditionSaveData expedition = saved.Envelope.activeExpedition;
            Assert.That(expedition, Is.Not.Null);
            Assert.That(expedition.runId, Is.EqualTo(receipt.runId));
            Assert.That(expedition.currentNodeId, Is.EqualTo(receipt.currentNodeId));
            Assert.That(expedition.currentNodeId, Is.EqualTo(E1Node));
            CollectionAssert.AreEqual(receipt.c1CompletedRoomIds, expedition.completedRoomIds);
            Assert.That(expedition.completedRoomIds.Count(id => id == C1Node), Is.EqualTo(1));
            ExpeditionRoomCompletionSaveData result = expedition.completedRoomResults.Single(item =>
                item != null && item.roomNodeId == C1Node);
            Assert.That(result.resultId, Is.EqualTo(receipt.c1ResultId));
            Assert.That(result.resultJson, Is.EqualTo(receipt.c1ResultJson));
            CollectionAssert.AreEqual(receipt.c1ClaimedRewardIds, expedition.claimedRewardIds);
            Assert.That(JsonUtility.ToJson(expedition), Is.EqualTo(receipt.activeExpeditionJson));
            if (requireC1CurrentRoute)
                Assert.That(expedition.currentNodeId, Is.EqualTo(E1Node));
        }

        private static F10V6ResumeTestReceipt MakeReceipt(string projectRoot, ProfileSnapshot saved,
            SessionManifest manifest, C1Evidence evidence)
        {
            ExpeditionSaveData expedition = saved.Envelope.activeExpedition;
            ExpeditionRoomCompletionSaveData result = expedition.completedRoomResults.Single(item =>
                item != null && item.roomNodeId == C1Node);
            string expectedRelativeProfile = SessionProfileRelative(evidence.RunId);
            Assert.That(manifest.sessionRelativeDirectory, Is.EqualTo(SessionDirectoryRelative(evidence.RunId)));
            Assert.That(PathEquals(saved.Path, Absolute(projectRoot, expectedRelativeProfile)), Is.True);
            CurrentProcessIdentity(out int processId, out long processStartUtcTicks);
            return new F10V6ResumeTestReceipt
            {
                schemaVersion = 1,
                processId = processId,
                processStartUtcTicks = processStartUtcTicks,
                runId = evidence.RunId,
                sessionRelativeDirectory = manifest.sessionRelativeDirectory,
                profileRelativePath = expectedRelativeProfile,
                currentNodeId = expedition.currentNodeId,
                c1CompletedRoomIds = Copy(expedition.completedRoomIds),
                c1ResultId = result.resultId,
                c1ResultJson = result.resultJson,
                c1ClaimedRewardIds = Copy(expedition.claimedRewardIds),
                c1GoldBefore = evidence.C1GoldBefore,
                c1GoldAfter = evidence.C1GoldAfter,
                c1RenownBefore = evidence.C1RenownBefore,
                c1RenownAfter = evidence.C1RenownAfter,
                initialProfileRenown = evidence.InitialProfileRenown,
                profileSha256 = saved.Sha256,
                activeExpeditionJson = JsonUtility.ToJson(expedition),
                activeExpeditionSha256 = HashUtf8(JsonUtility.ToJson(expedition)),
                copyRoot = manifest.copyRoot,
                copyCertificateSha256 = manifest.copyCertificateSha256,
                preflightReceiptSha256 = manifest.preflightReceiptSha256,
                contentManifestSha256 = manifest.contentManifestSha256,
                routeSnapshotSha256 = manifest.routeSnapshotSha256,
                itemsCatalogSha256 = manifest.itemsCatalogSha256,
                encounterCatalogSha256 = manifest.encounterCatalogSha256,
                contentVersion = manifest.contentVersion,
                generationVersion = manifest.generationVersion,
                seed = manifest.seed
            };
        }

        private static void WriteReadOnlyReceipt(string projectRoot, F10V6ResumeTestReceipt receipt)
        {
            string path = Absolute(projectRoot, TestReceiptRelative);
            AssertInsideProject(projectRoot, path);
            Assert.That(File.Exists(path), Is.False, "Do not overwrite prior A evidence.");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, JsonUtility.ToJson(receipt, true), new UTF8Encoding(false));
            File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
            Assert.That((File.GetAttributes(path) & FileAttributes.ReadOnly) != 0, Is.True);
        }

        private static F10V6ResumeTestReceipt ReadTestReceipt(string path)
        {
            AssertInsideProject(ProjectRoot, path);
            var receipt = JsonUtility.FromJson<F10V6ResumeTestReceipt>(File.ReadAllText(path));
            Assert.That(receipt, Is.Not.Null);
            Assert.That(receipt.schemaVersion, Is.EqualTo(1));
            Assert.That(receipt.processId, Is.GreaterThan(0));
            Assert.That(receipt.processStartUtcTicks, Is.GreaterThan(0L));
            AssertValidRunId(receipt.runId);
            Assert.That(receipt.currentNodeId, Is.EqualTo(E1Node));
            Assert.That(receipt.profileRelativePath, Is.EqualTo(SessionProfileRelative(receipt.runId)));
            Assert.That(receipt.sessionRelativeDirectory, Is.EqualTo(SessionDirectoryRelative(receipt.runId)));
            Assert.That(IsSha256(receipt.profileSha256), Is.True);
            Assert.That(IsSha256(receipt.activeExpeditionSha256), Is.True);
            Assert.That(IsSha256(receipt.copyCertificateSha256), Is.True);
            Assert.That(IsSha256(receipt.preflightReceiptSha256), Is.True);
            Assert.That(IsSha256(receipt.contentManifestSha256), Is.True);
            Assert.That(IsSha256(receipt.routeSnapshotSha256), Is.True);
            Assert.That(IsSha256(receipt.itemsCatalogSha256), Is.True);
            Assert.That(IsSha256(receipt.encounterCatalogSha256), Is.True);
            Assert.That(HashUtf8(receipt.activeExpeditionJson), Is.EqualTo(receipt.activeExpeditionSha256));
            Assert.That(receipt.c1GoldAfter, Is.EqualTo(receipt.c1GoldBefore + 24));
            Assert.That(receipt.c1RenownAfter, Is.EqualTo(receipt.c1RenownBefore + 5));
            Assert.That(receipt.c1ClaimedRewardIds, Is.Not.Empty);
            Assert.That(receipt.c1ClaimedRewardIds.Distinct(StringComparer.Ordinal).Count(),
                Is.EqualTo(receipt.c1ClaimedRewardIds.Length));
            return receipt;
        }

        private static SessionManifest ReadAndValidateManifest(string projectRoot, string runId)
        {
            AssertValidRunId(runId);
            string path = Absolute(projectRoot, SessionManifestRelative);
            AssertInsideProject(projectRoot, path);
            Assert.That(File.Exists(path), Is.True, "The API-owned session manifest is missing.");
            var manifest = JsonUtility.FromJson<SessionManifest>(File.ReadAllText(path));
            Assert.That(manifest, Is.Not.Null);
            Assert.That(manifest.schemaVersion, Is.EqualTo(1));
            Assert.That(manifest.status, Is.EqualTo("active"));
            Assert.That(manifest.runId, Is.EqualTo(runId));
            Assert.That(manifest.copyRoot, Is.Not.Empty);
            Assert.That(PathEquals(manifest.copyRoot, projectRoot), Is.True,
                "The session manifest must be anchored to this exact project copy.");
            Assert.That(manifest.sessionRelativeDirectory, Is.EqualTo(SessionDirectoryRelative(runId)));
            Assert.That(manifest.contentVersion, Is.EqualTo(6));
            Assert.That(manifest.generationVersion, Is.EqualTo(2));
            Assert.That(IsSha256(manifest.copyCertificateSha256), Is.True);
            Assert.That(IsSha256(manifest.preflightReceiptSha256), Is.True);
            Assert.That(IsSha256(manifest.contentManifestSha256), Is.True);
            Assert.That(IsSha256(manifest.routeSnapshotSha256), Is.True);
            Assert.That(IsSha256(manifest.itemsCatalogSha256), Is.True);
            Assert.That(IsSha256(manifest.encounterCatalogSha256), Is.True);
            Assert.That(HashUtf8(manifest.routeSnapshotJson), Is.EqualTo(manifest.routeSnapshotSha256));
            Assert.That(File.Exists(SessionProfilePath(projectRoot, runId)), Is.True,
                "The genuine Profile V6 must exist at its bounded RunId-scoped path.");
            return manifest;
        }

        private static void AssertManifestMatchesReceipt(SessionManifest manifest,
            F10V6ResumeTestReceipt receipt)
        {
            Assert.That(manifest.runId, Is.EqualTo(receipt.runId));
            Assert.That(manifest.sessionRelativeDirectory, Is.EqualTo(receipt.sessionRelativeDirectory));
            Assert.That(PathEquals(manifest.copyRoot, receipt.copyRoot), Is.True);
            Assert.That(manifest.copyCertificateSha256, Is.EqualTo(receipt.copyCertificateSha256));
            Assert.That(manifest.preflightReceiptSha256, Is.EqualTo(receipt.preflightReceiptSha256));
            Assert.That(manifest.contentManifestSha256, Is.EqualTo(receipt.contentManifestSha256));
            Assert.That(manifest.routeSnapshotSha256, Is.EqualTo(receipt.routeSnapshotSha256));
            Assert.That(manifest.itemsCatalogSha256, Is.EqualTo(receipt.itemsCatalogSha256));
            Assert.That(manifest.encounterCatalogSha256, Is.EqualTo(receipt.encounterCatalogSha256));
            Assert.That(manifest.contentVersion, Is.EqualTo(receipt.contentVersion));
            Assert.That(manifest.generationVersion, Is.EqualTo(receipt.generationVersion));
            Assert.That(manifest.seed, Is.EqualTo(receipt.seed));
        }

        private static IEnumerator WaitForNode(RouteContext context, string expected,
            double timeoutSeconds, int maxFrames)
        {
            double deadline = Time.realtimeSinceStartupAsDouble + timeoutSeconds;
            for (int frame = 0; frame < maxFrames && Time.realtimeSinceStartupAsDouble < deadline &&
                CurrentNode(context) != expected; frame++) yield return null;
            AssertNode(context, expected, "route transition");
        }

        private static F10DiagnosticSceneRunner FindRunner(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded) return null;
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                F10DiagnosticSceneRunner runner = root.GetComponentInChildren<F10DiagnosticSceneRunner>(true);
                if (runner != null) return runner;
            }
            return null;
        }

        private static void AssertNode(RouteContext context, string expected, string stage)
        {
            string actual = CurrentNode(context);
            if (context.RouteTrace.Count == 0 || context.RouteTrace[context.RouteTrace.Count - 1] != actual)
            {
                context.RouteTrace.Add(actual);
                TestContext.WriteLine("Observed route node: " + actual + " at " + stage);
            }
            Assert.That(actual, Is.EqualTo(expected),
                "Expected route node " + expected + ", observed " + actual + "; stage=" + stage +
                "; trace=" + string.Join(" -> ", context.RouteTrace));
        }

        private static string CurrentNode(RouteContext context) => context?.Runner == null ||
            context.Runner.Composition == null || context.Runner.Composition.RoomTransitions == null
            ? "<composition unavailable>"
            : context.Runner.Composition.RoomTransitions.CurrentNodeId;

        private static void CloseDiagnostic(RouteContext context)
        {
            if (context == null) return;
            try
            {
                if (context.SilentListener != null)
                {
                    context.SilentListener.enabled = false;
                    UnityEngine.Object.Destroy(context.SilentListener.gameObject);
                    context.SilentListener = null;
                    context.SilentListenerObject = null;
                }
                ReleaseAll(context);
                if (context.PreviousCaptureDelta > 0f || context.PreviousCaptureDelta == 0f)
                    Time.captureDeltaTime = context.PreviousCaptureDelta;
                if (context.Keyboard != null && context.Keyboard.added) InputSystem.RemoveDevice(context.Keyboard);
                if (context.PreviousScene.IsValid() && context.PreviousScene.isLoaded)
                    SceneManager.SetActiveScene(context.PreviousScene);
                if (context.DiagnosticScene.IsValid() && context.DiagnosticScene.isLoaded)
                    SceneManager.UnloadSceneAsync(context.DiagnosticScene);
            }
            finally
            {
                try
                {
                    if (context.RestoreInputSettings && context.PreviousInputSettings != null)
                    {
                        try
                        {
                            context.PreviousInputSettings.backgroundBehavior = context.PreviousBackgroundBehavior;
                        }
                        finally
                        {
                            try
                            {
                                context.PreviousInputSettings.editorInputBehaviorInPlayMode = context.PreviousEditorInputBehavior;
                            }
                            finally
                            {
                                context.RestoreInputSettings = false;
                            }
                        }
                    }
                }
                finally
                {
                    if (context.RestoreAudioListenerGlobals)
                    {
                        try
                        {
                            AudioListener.volume = context.PreviousAudioListenerVolume;
                        }
                        finally
                        {
                            try
                            {
                                AudioListener.pause = context.PreviousAudioListenerPause;
                            }
                            finally
                            {
                                context.RestoreAudioListenerGlobals = false;
                            }
                        }
                    }
                }
            }
        }

        private static void SetKey(RouteContext context, Key key, bool pressed)
        {
            if (pressed ? context.Keys.Add(key) : context.Keys.Remove(key))
                InputSystem.QueueStateEvent(context.Keyboard, new KeyboardState(context.Keys.ToArray()));
        }

        private static void ReleaseAll(RouteContext context)
        {
            if (context?.Keyboard == null || !context.Keyboard.added) return;
            context.Keys.Clear();
            InputSystem.QueueStateEvent(context.Keyboard, new KeyboardState());
        }

        private static int CalculateLootRenown(ExpeditionInventory inventory,
            IReadOnlyList<ItemInstanceId> startingEquipmentInstanceIds)
        {
            Assert.That(inventory, Is.Not.Null);
            var starting = new HashSet<ItemInstanceId>(startingEquipmentInstanceIds ?? Array.Empty<ItemInstanceId>());
            var counted = new HashSet<ItemInstanceId>();
            long value = inventory.Gold / 20;
            value += inventory.GetMaterialSnapshot().Values.Sum(count => (long)count) / 5;
            IEnumerable<InventoryItemStack> items = inventory.Backpack.Concat(new[]
                { inventory.Weapon, inventory.Armor, inventory.RelicOne, inventory.RelicTwo });
            foreach (InventoryItemStack item in items)
            {
                if (item == null || starting.Contains(item.InstanceId) || !counted.Add(item.InstanceId)) continue;
                ItemDefinition definition = inventory.Catalog.Get(item.ItemId);
                switch (definition.Kind)
                {
                    case ItemKind.Weapon: value += RarityValue(item.Rarity, 5, 8, 12); break;
                    case ItemKind.Armor: value += RarityValue(item.Rarity, 4, 6, 9); break;
                    case ItemKind.Relic: value += 8; break;
                    case ItemKind.Consumable:
                    case ItemKind.Material: break;
                    default: throw new ArgumentOutOfRangeException();
                }
            }
            return checked((int)value);
        }

        private static int RarityValue(ItemRarity rarity, int common, int rare, int epic)
        {
            switch (rarity)
            {
                case ItemRarity.Common: return common;
                case ItemRarity.Rare: return rare;
                case ItemRarity.Epic: return epic;
                default: throw new ArgumentOutOfRangeException(nameof(rarity));
            }
        }

        private static string ProjectRoot => Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        private static string Absolute(string root, string relative) => Path.GetFullPath(Path.Combine(root,
            relative.Replace('/', Path.DirectorySeparatorChar)));
        private static string SessionDirectoryRelative(string runId) =>
            ResumeRootRelative + "/sessions/" + runId;
        private static string SessionProfileRelative(string runId) =>
            SessionDirectoryRelative(runId) + "/luckbound-profile.json";
        private static string SessionProfilePath(string root, string runId) =>
            Absolute(root, SessionProfileRelative(runId));

        private static void AssertInsideProject(string projectRoot, string path)
        {
            string root = Path.GetFullPath(projectRoot).TrimEnd(Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string candidate = Path.GetFullPath(path);
            Assert.That(candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase), Is.True,
                "Access must remain below the disposable project root: " + candidate);
        }

        private static bool PathEquals(string left, string right) =>
            string.Equals(Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);

        private static void AssertValidRunId(string value)
        {
            Assert.That(RunId.TryParse(value, out RunId parsed), Is.True);
            Assert.That(parsed.ToString(), Is.EqualTo(value));
        }

        private static string[] Copy(string[] values) => values == null ? Array.Empty<string>() : (string[])values.Clone();

        private static string HashFile(string path) => HashBytes(File.ReadAllBytes(path));
        private static string HashUtf8(string value) => HashBytes(Encoding.UTF8.GetBytes(value ?? string.Empty));

        private static string HashBytes(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
                return string.Concat(sha.ComputeHash(bytes).Select(value => value.ToString("x2")));
        }

        private static bool IsSha256(string value) => value != null && value.Length == 64 &&
            value.All(character => character >= '0' && character <= '9' || character >= 'a' && character <= 'f');

        private sealed class RouteContext
        {
            public Scene PreviousScene;
            public Scene DiagnosticScene;
            public Keyboard Keyboard;
            public readonly HashSet<Key> Keys = new HashSet<Key>();
            public float PreviousCaptureDelta;
            public float PreviousAudioListenerVolume;
            public bool PreviousAudioListenerPause;
            public bool RestoreAudioListenerGlobals;
            public GameObject SilentListenerObject;
            public AudioListener SilentListener;
            public InputSettings PreviousInputSettings;
            public InputSettings.BackgroundBehavior PreviousBackgroundBehavior;
            public InputSettings.EditorInputBehaviorInPlayMode PreviousEditorInputBehavior;
            public bool RestoreInputSettings;
            public F10DiagnosticSceneRunner Runner;
            public ApplicationBootstrapper App;
            public PlayerMotor2D Player;
            public readonly List<string> RouteTrace = new List<string>();
        }

        private sealed class ProfileSnapshot
        {
            public string Path;
            public string Json;
            public string Sha256;
            public ProfileSaveEnvelope Envelope;
        }

        private sealed class CheckpointRetrySnapshot
        {
            public ExpeditionRunConfiguration Run;
            public long Revision;
            public string CheckpointJson;
            public GameObject PlayerObject;
            public PlayerMotor2D PlayerMotor;
            public ActorId ActorId;
            public ItemCollector2D ItemCollector;
            public ExpeditionInventory Inventory;
            public string InventorySnapshotJson;
            public int CurrentHealth;
            public int CurrentEnergy;
            public int HealthPotionCharges;
            public float DodgeCooldownRemaining;
            public long SimulationTick;
            public string ProfilePath;
            public string ProfileSha256;
        }

        private sealed class C1Evidence
        {
            public string RunId;
            public int InitialProfileRenown;
            public int C1GoldBefore;
            public int C1GoldAfter;
            public int C1RenownBefore;
            public int C1RenownAfter;
            public string[] C1ClaimsBefore;
            public string[] C1ClaimsAfter;
            public int CompletedWaveCount;
            public int SeenSlimeCount;
            public int SeenBoneguardCount;
            public bool AllSlimesDied;
            public bool AllBoneguardsDied;
            public int TotalCombatImpacts;
            public int AttackInputs;
            public int DodgeObservations;
            public int JumpInputs;
            public int[] WavesObserved;
        }

        private static void CurrentProcessIdentity(out int processId, out long processStartUtcTicks)
        {
            using (System.Diagnostics.Process process = System.Diagnostics.Process.GetCurrentProcess())
            {
                processId = process.Id;
                processStartUtcTicks = process.StartTime.ToUniversalTime().Ticks;
            }
        }

        [Serializable]
        private sealed class F10DurableRoomResult
        {
            public int schema;
            public string outcome;
            public string roomInstanceId;
            public string sourceNodeId;
            public string targetNodeId;
            public string technicalPayment;
        }

        [Serializable]
        private sealed class SessionManifest
        {
            public int schemaVersion;
            public string status;
            public string copyRoot;
            public string copyCertificateSha256;
            public string preflightReceiptSha256;
            public string contentManifestSha256;
            public string sessionRelativeDirectory;
            public string runId;
            public int contentVersion;
            public int generationVersion;
            public uint seed;
            public string routeSnapshotJson;
            public string routeSnapshotSha256;
            public string itemsCatalogSha256;
            public string encounterCatalogSha256;
        }

        [Serializable]
        private sealed class LinuxDiagnosticReceipt
        {
            public string schema;
            public int schemaVersion;
            public string status;
            public string unityVersion;
            public string baseOverlayManifestSha256;
            public string linuxOverlayManifestPath;
            public string linuxOverlayManifestSha256;
            public string baseSnapshotPath;
            public string sourceInventoryPath;
            public string sourceZipSha256;
            public string sourceInventorySha256;
            public string snapshotSha256;
            public string sourceSnapshotSha256;
            public string projectRoot;
            public string runnerTempRoot;
            public string sourceCheckoutRoot;
            public string workflowName;
            public string jobName;
            public string repository;
            public string runId;
            public string runAttempt;
            public string workflowRef;
            public string runnerImageOS;
            public string runnerImageVersion;
            public string copyInventorySha256;
            public LinuxInventoryRow[] copyInventory;
            public string materializationReceiptPath;
            public string materializationReceiptSha256;
        }

        [Serializable]
        private sealed class LinuxInventoryRow
        {
            public string path;
            public string sha256;
            public long length;
            public uint deviceMajor;
            public uint deviceMinor;
            public long inode;
            public uint linkCount;
        }

        [Serializable]
        private sealed class LinuxMaterializationReceipt
        {
            public string schema;
            public int schemaVersion;
            public string status;
            public string projectRoot;
            public string unityVersion;
            public LinuxInventoryRow[] outputs;
            public LinuxInventoryRow[] generatedDirectoryMetas;
            public LinuxGeneratorFile[] generatorFiles;
            public LinuxDependencyClosure[] dependencyClosures;
            public string[] dependencyPaths;
            public LinuxInventoryRow[] dependencyFiles;
            public LinuxPackageDependency[] packageDependencies;
        }

        [Serializable]
        private sealed class LinuxGeneratorFile { public string path; public string sha256; }
        [Serializable]
        private sealed class LinuxDependencyClosure { public string assetPath; public string[] dependencyPaths; }

        [Serializable]
        private sealed class LinuxPackageDependency
        {
            public string packageName;
            public string packageVersion;
            public string packageSource;
            public string packageId;
            public string registryUrl;
            public string packageAssetPath;
            public string resolvedRootKind;
            public string resolvedRootRelativePath;
            public string resolvedRootAbsolutePath;
            public string resolvedRootIdentity;
            public string lockEntrySource;
            public string lockEntryVersion;
            public string lockEntryUrl;
            public string lockEntryHash;
            public string lockFileSha256;
            public string[] dependencyAssetPaths;
            public LinuxPackageDependencyFile[] files;
        }

        [Serializable]
        private sealed class LinuxPackageDependencyFile
        {
            public string relativePath;
            public string projectRelativePath;
            public string[] roles;
            public string[] assetPaths;
            public string sha256;
            public long length;
            public string identity;
            public uint linkCount;
        }

        [Serializable]
        private sealed class F10V6ResumeTestReceipt
        {
            public int schemaVersion;
            public int processId;
            public long processStartUtcTicks;
            public string runId;
            public string sessionRelativeDirectory;
            public string profileRelativePath;
            public string currentNodeId;
            public string[] c1CompletedRoomIds;
            public string c1ResultId;
            public string c1ResultJson;
            public string[] c1ClaimedRewardIds;
            public int c1GoldBefore;
            public int c1GoldAfter;
            public int c1RenownBefore;
            public int c1RenownAfter;
            public int initialProfileRenown;
            public string profileSha256;
            public string activeExpeditionJson;
            public string activeExpeditionSha256;
            public string copyRoot;
            public string copyCertificateSha256;
            public string preflightReceiptSha256;
            public string contentManifestSha256;
            public string routeSnapshotSha256;
            public string itemsCatalogSha256;
            public string encounterCatalogSha256;
            public int contentVersion;
            public int generationVersion;
            public uint seed;
        }
    }
}
#endif
