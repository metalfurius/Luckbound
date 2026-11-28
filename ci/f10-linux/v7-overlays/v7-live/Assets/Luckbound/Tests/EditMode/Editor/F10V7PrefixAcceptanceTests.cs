#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Luckbound.App;
using Luckbound.Content;
using Luckbound.Core.Expeditions;
using Luckbound.Core.Identifiers;
using Luckbound.Core.Inventory;
using Luckbound.Core.Pacts;
using Luckbound.Core.Saves;
using Luckbound.Core.Saves.V7;
using Luckbound.Editor;
using Luckbound.Gameplay.Enemies;
using Luckbound.Gameplay.Input;
using Luckbound.Gameplay.Movement;
using Luckbound.Gameplay.Rooms;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Luckbound.Tests.Editor
{
    /// <summary>
    /// One EditMode-selected acceptance that enters Play Mode only after its coroutine starts.
    /// Every gameplay change comes from the owned virtual keyboard and real room physics.
    /// </summary>
    public sealed class F10V7PrefixAcceptanceTests
    {
        private const string FreshExportReceiptRelativePath =
            "Logs/F10V7DiagnosticOpening-20261120/linux-v7-export-receipt.json";
        private const string TutorialNodeId = "sample.tutorial";
        private const string C1NodeId = "sample.patio.combat";
        private const string E1NodeId = "sample.patio.exploration";
        private const string C1TemplateId = "room.patio.c1";
        private const string E1TemplateId = "room.patio.e1";
        private const int OuterBudgetMilliseconds = 180000;
        private const int StalledFrameLimit = 600;
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        [UnityTest]
        [Timeout(OuterBudgetMilliseconds)]
        public IEnumerator FreshExportOpensTutorialClearsC1AndPaysE1Once()
        {
            // Enter before creating any Unity fixture: EditMode's no-save bootstrap path is required.
            yield return new EnterPlayMode();

            var context = new PrefixContext();
            var failureMessages = new List<string>();
            var bodyStack = new Stack<IEnumerator>();
            bodyStack.Push(RunPrefix(context));
            while (true)
            {
                bool hasYield = TryAdvance(bodyStack, out object yielded, out Exception error);
                if (error != null)
                {
                    failureMessages.Add("Acceptance body failed:\n" + error);
                    DisposeStack(bodyStack, failureMessages);
                    break;
                }
                if (!hasYield) break;
                yield return yielded;
            }

            var cleanupStack = new Stack<IEnumerator>();
            cleanupStack.Push(Cleanup(context));
            while (true)
            {
                bool hasYield = TryAdvance(cleanupStack, out object yielded, out Exception error);
                if (error != null)
                {
                    failureMessages.Add("Cleanup failed:\n" + error);
                    DisposeStack(cleanupStack, failureMessages);
                    break;
                }
                if (!hasYield) break;
                yield return yielded;
            }

            foreach (Exception cleanupFailure in context.CleanupFailures)
                failureMessages.Add("Cleanup action failed:\n" + cleanupFailure);

            bool exitPlayMode = Application.isPlaying;
            string failureText = string.Join("\n\n", failureMessages);
            if (exitPlayMode) yield return new ExitPlayMode();

            if (failureMessages.Count != 0)
                throw new AssertionException(failureText);
        }

        private static IEnumerator RunPrefix(PrefixContext context)
        {
            Assert.That(Application.isPlaying, Is.True, "The test must have entered Play Mode before creating fixtures.");
            Assert.That(ApplicationBootstrapper.Instance, Is.Null,
                "The V7 opener requires an isolated Editor process with no existing App owner.");

            context.OuterDeadline = Time.realtimeSinceStartupAsDouble +
                (OuterBudgetMilliseconds - 12000) / 1000d;
            context.PreviousScene = SceneManager.GetActiveScene();
            context.Scene = SceneManager.CreateScene("F10V7PrefixAcceptanceInMemory");
            Assert.That(context.Scene.IsValid() && context.Scene.isLoaded, Is.True,
                "The in-memory test scene did not load.");
            Assert.That(string.Equals(context.Scene.name, "Bootstrap", StringComparison.Ordinal), Is.False);
            Assert.That(SceneManager.SetActiveScene(context.Scene), Is.True,
                "The in-memory non-Bootstrap scene must be active before the opener runs.");

            context.PreviousCaptureDelta = Time.captureDeltaTime;
            context.PreviousAudioVolume = AudioListener.volume;
            context.PreviousAudioPause = AudioListener.pause;
            context.RestoreAudioGlobals = true;
            AudioListener.volume = 0f;
            AudioListener.pause = true;
            Time.captureDeltaTime = 1f / 30f;

            context.PreviousInputSettings = InputSystem.settings;
            context.PreviousBackgroundBehavior = context.PreviousInputSettings.backgroundBehavior;
            context.PreviousEditorInputBehavior =
                context.PreviousInputSettings.editorInputBehaviorInPlayMode;
            context.RestoreInputSettings = true;
            context.PreviousInputSettings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            context.PreviousInputSettings.editorInputBehaviorInPlayMode =
                InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            context.Keyboard = InputSystem.AddDevice<Keyboard>();
            InputSystem.EnableDevice(context.Keyboard);
            Assert.That(context.Keyboard != null && context.Keyboard.added && context.Keyboard.enabled,
                Is.True, "The test-owned virtual keyboard must be enabled.");

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string exportReceiptPath = Path.Combine(projectRoot,
                FreshExportReceiptRelativePath.Replace('/', Path.DirectorySeparatorChar));
            Assert.That(File.Exists(exportReceiptPath), Is.True,
                "The normal fresh V7 export receipt is required before the opener is called.");
            byte[] exportReceiptBytes = File.ReadAllBytes(exportReceiptPath);
            string exportReceiptJson = StrictUtf8.GetString(exportReceiptBytes);
            FreshExportReceiptFields exportReceipt =
                JsonUtility.FromJson<FreshExportReceiptFields>(exportReceiptJson);
            Assert.That(exportReceipt, Is.Not.Null);
            Assert.That(RegexMatches(exportReceipt.revisionId,
                "^[0-9]{8}T[0-9]{13}Z-[0-9a-f]{32}$"), Is.True,
                "The fresh export receipt must provide its revisionId.");
            Assert.That(IsLowerSha256(exportReceipt.bundleManifestSha256), Is.True,
                "The fresh export receipt must provide its bundleManifestSha256.");
            context.ExportReceiptPath = exportReceiptPath;
            context.ExportReceiptSha256 = Sha256(exportReceiptBytes);
            context.ExportRevisionId = exportReceipt.revisionId;
            context.ExportManifestSha256 = exportReceipt.bundleManifestSha256;

            Assert.That(FindLoadedRunners(), Is.Empty,
                "The exact runner must be created by this one opener call.");
            Assert.That(context.OpenCallCount, Is.Zero);
            context.OpenCallCount++;
            Task<F10V7DiagnosticOpeningReceipt> openingTask =
                F10V7DiagnosticOpening.OpenAndStartAsync(
                    exportReceipt.revisionId, exportReceipt.bundleManifestSha256);
            double openingDeadline = Math.Min(context.OuterDeadline,
                Time.realtimeSinceStartupAsDouble + 45d);
            for (int frame = 0; frame < 2700 && !openingTask.IsCompleted &&
                Time.realtimeSinceStartupAsDouble < openingDeadline; frame++)
                yield return null;
            Assert.That(openingTask.IsCompleted, Is.True,
                "The verified V7 opener exceeded its bounded wait or the 180000 ms outer budget.");
            context.Opening = openingTask.GetAwaiter().GetResult();
            Assert.That(context.OpenCallCount, Is.EqualTo(1),
                "OpenAndStartAsync must be called exactly once.");

            F10V7DiagnosticOpeningReceipt receipt = context.Opening;
            Assert.That(receipt, Is.Not.Null);
            Assert.That(receipt.BundleRevisionId, Is.EqualTo(exportReceipt.revisionId));
            Assert.That(receipt.BundleManifestSha256, Is.EqualTo(exportReceipt.bundleManifestSha256));
            Assert.That(receipt.App, Is.Not.Null);
            Assert.That(ReferenceEquals(ApplicationBootstrapper.Instance, receipt.App), Is.True,
                "The opener receipt must identify the unique live App owner.");
            Assert.That(receipt.Run, Is.Not.Null);
            Assert.That(receipt.Run.RunId.IsValid, Is.True);
            Assert.That(receipt.RunId, Is.EqualTo(receipt.Run.RunId.ToString()));
            Assert.That(receipt.App.ActiveRun, Is.Not.Null);
            Assert.That(receipt.App.ActiveRun.RunId, Is.EqualTo(receipt.Run.RunId));
            Assert.That(receipt.App.ActiveExpedition, Is.Not.Null);
            Assert.That(receipt.App.ActiveExpedition.runId, Is.EqualTo(receipt.Run.RunId.ToString()));

            F10DiagnosticSceneRunner[] runners = FindLoadedRunners();
            Assert.That(runners, Has.Length.EqualTo(1),
                "The opener must produce one unique F10DiagnosticSceneRunner.");
            context.Runner = runners[0];
            Assert.That(context.Runner, Is.Not.Null);
            Assert.That(context.Runner.LastError, Is.Empty);
            context.Composition = context.Runner.Composition;
            Assert.That(context.Composition, Is.Not.Null);
            Assert.That(context.Composition.IsReady, Is.True);
            Assert.That(context.Composition.LastError, Is.Empty);
            Assert.That(context.Composition.RoomTransitions, Is.Not.Null);
            context.Player = context.Composition.PlayerMotor;
            context.PlayerObject = context.Composition.PlayerObject;
            Assert.That(context.Player, Is.Not.Null);
            Assert.That(context.PlayerObject, Is.Not.Null);
            Assert.That(ReferenceEquals(context.Player.gameObject, context.PlayerObject), Is.True);
            Assert.That(ReferenceEquals(context.PlayerObject.GetComponent<PlayerMotor2D>(), context.Player), Is.True);
            Assert.That(context.Runner.gameObject.scene.IsValid() &&
                context.Runner.gameObject.scene.isLoaded, Is.True);

            string primaryPath = receipt.Store.GetPrimaryPath(SaveDocument.Profile);
            AssertPrimaryPathInsideStore(primaryPath, receipt.StoreDirectory);
            context.PrimaryPath = primaryPath;
            PrimaryObservation openedPrimary = ReadPrimary(context);
            Assert.That(openedPrimary.Json, Is.EqualTo(receipt.PrimaryJson),
                "The opener's exact internally authenticated primary must match the store bytes.");
            Assert.That(openedPrimary.Sha256, Is.EqualTo(receipt.PrimarySha256));
            context.OpeningPrimarySha256 = openedPrimary.Sha256;
            context.OpeningPrimaryBytes = (byte[])openedPrimary.Bytes.Clone();
            AssertObservedV7Primary(context, openedPrimary, TutorialNodeId);
            AssertNode(context, TutorialNodeId, "V7 opening");
            AssertActiveRoom(context, TutorialNodeId, null);
            AssertPlayerIdentity(context);
            AssertV6WriteFence(context.Opening.App);
            TestContext.WriteLine("independentPrimaryReauthentication=false; reason=App-internal codec unavailable to Editor.Tests. JsonUtility and SHA-256 are observational only; opener/payment internal checks remain unchanged.");

            TestContext.WriteLine("V7 opening evidence: revisionId=" + context.ExportRevisionId +
                "; bundleManifestSha256=" + context.ExportManifestSha256 +
                "; exportReceiptSha256=" + context.ExportReceiptSha256 +
                "; runId=" + receipt.RunId +
                "; catalogId=" + receipt.Catalog.Pin.CatalogId +
                "; catalogRevision=" + receipt.Catalog.Pin.CatalogRevision +
                "; catalogSha256=" + receipt.Catalog.Pin.CatalogSha256 +
                "; primarySha256=" + openedPrimary.Sha256 + ".");

            yield return CompleteTutorial(context);
            AssertNode(context, C1NodeId, "Tutorial physical interaction");
            AssertPlayerIdentity(context);
            AssertActiveRoom(context, C1NodeId, C1TemplateId);
            CaptureC1PrePaymentBaseline(context);
            yield return ClearC1WithRealInput(context);
            yield return WaitForE1PaymentSettlement(context);

            AssertNode(context, E1NodeId, "Normal C1 payment and E1 activation");
            AssertPlayerIdentity(context);
            AssertActiveRoom(context, E1NodeId, E1TemplateId);
            AssertE1DurablePayment(context);
            PrimaryObservation settledPrimary = ReadPrimary(context);
            context.SettledPrimaryBytes = (byte[])settledPrimary.Bytes.Clone();
            context.SettledPrimarySha256 = settledPrimary.Sha256;

            ScopeActorAbsenceAtE1(context);
            int observedIdleFrames = 0;
            for (int frame = 0; frame < 120 &&
                Time.realtimeSinceStartupAsDouble < context.OuterDeadline; frame++)
            {
                yield return null;
                observedIdleFrames++;
                AssertNode(context, E1NodeId, "bounded idle at E1");
                AssertPlayerIdentity(context);
                AssertActiveRoom(context, E1NodeId, E1TemplateId);
                AssertV6WriteFence(context.Opening.App);
                AssertNoPendingPublicMutation(context.Opening.App, context.Runner);
            }
            Assert.That(observedIdleFrames, Is.EqualTo(120),
                "The E1 idle stability observation must include all 120 requested frames within the existing outer budget.");

            PrimaryObservation idlePrimary = ReadPrimary(context);
            CollectionAssert.AreEqual(context.SettledPrimaryBytes, idlePrimary.Bytes,
                "The real E1 primary bytes must remain unchanged during bounded idle.");
            Assert.That(idlePrimary.Sha256, Is.EqualTo(context.SettledPrimarySha256));
            AssertE1DurablePayment(context);
            ScopeActorAbsenceAtE1(context);
            TestContext.WriteLine("V7 prefix accepted technically: runId=" + receipt.RunId +
                "; C1 primaryBeforePaymentSha256=" + context.C1PrimarySha256 +
                "; E1 primarySha256=" + context.SettledPrimarySha256 +
                "; observedActors=" + context.Actors.Count +
                "; defeatedEvents=" + context.Actors.Values.Sum(actor => actor.DefeatedEventCount) +
                "; meleeImpacts=" + context.Actors.Values.Sum(actor => actor.MeleeImpactCount) +
                "; C1 goldDelta=" + context.ExpectedReward.GoldDelta +
                "; C1 renownDelta=" + context.ExpectedReward.RenownDelta +
                "; C1 newClaims=" + string.Join(",", context.ExpectedReward.ClaimIds) + ".");
            TestContext.WriteLine("Actor identity limit: runtime ActorId values are unique and match the verified plan's spawn count; public actor surfaces do not expose the App-owned spawnKey-to-ActorId binding.");
        }

        private static IEnumerator CompleteTutorial(PrefixContext context)
        {
            AssertNode(context, TutorialNodeId, "tutorial start");
            Vector3 initialPosition = context.Player.transform.position;
            float minX = initialPosition.x;
            float maxX = initialPosition.x;
            float minY = initialPosition.y;
            float maxY = initialPosition.y;
            long initialTick = context.Player.SimulationTick;
            long lastTick = -1;
            long jumpUntil = -1;
            long interactUntil = -1;
            int observedFrames = 0;
            int movingCommandFrames = 0;
            int groundedFrames = 0;
            int stalledFrames = 0;
            bool interactionRequested = false;
            double deadline = Math.Min(context.OuterDeadline,
                Time.realtimeSinceStartupAsDouble + 35d);

            for (int frame = 0; frame < 6300 &&
                Time.realtimeSinceStartupAsDouble < deadline &&
                CurrentNode(context) == TutorialNodeId; frame++)
            {
                yield return null;
                observedFrames++;
                AssertHealthyComposition(context);
                Vector3 position = context.Player.transform.position;
                minX = Mathf.Min(minX, position.x);
                maxX = Mathf.Max(maxX, position.x);
                minY = Mathf.Min(minY, position.y);
                maxY = Mathf.Max(maxY, position.y);
                if (context.Player.IsGrounded) groundedFrames++;
                if (context.Player.HasConsumedCommand &&
                    Mathf.Abs(context.Player.LastConsumedCommand.MoveX) > 0.1f)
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
                    if (x >= 13f)
                    {
                        interactionRequested = true;
                        interactUntil = tick + 3;
                    }
                    SetKey(context, Key.Space, tick < jumpUntil);
                }
                SetKey(context, Key.E, interactionRequested && tick < interactUntil);
            }

            Rigidbody2D body = context.Player.GetComponent<Rigidbody2D>();
            string observation = "frames=" + observedFrames + "; tick=" + initialTick +
                "->" + context.Player.SimulationTick + "; initial=" + initialPosition +
                "; final=" + context.Player.transform.position + "; xRange=" + minX +
                ".." + maxX + "; yRange=" + minY + ".." + maxY +
                "; groundedFrames=" + groundedFrames +
                "; movingCommandFrames=" + movingCommandFrames +
                "; consumed=" + context.Player.HasConsumedCommand +
                "; commandMove=" + context.Player.LastConsumedCommand.MoveX +
                "; commandPressed=" + context.Player.LastConsumedCommand.Pressed +
                "; velocity=" + (body == null ? "missing" : body.linearVelocity.ToString()) +
                "; keyboardEnabled=" + (context.Keyboard != null && context.Keyboard.enabled) +
                "; node=" + CurrentNode(context);
            ReleaseAll(context);
            TestContext.WriteLine("Tutorial input observation: " + observation);
            Assert.That(interactionRequested, Is.True,
                "The virtual keyboard did not reach the tutorial interaction. " + observation);
            yield return WaitForNode(context, C1NodeId, 35d, 2100, "tutorial transition");
        }

        private static void CaptureC1PrePaymentBaseline(PrefixContext context)
        {
            AssertNode(context, C1NodeId, "C1 pre-payment baseline");
            AssertActiveRoom(context, C1NodeId, C1TemplateId);
            AssertPlayerIdentity(context);
            context.C1Plan = BuildC1PlanExpectation(context.Opening);

            ExpeditionSaveData active = context.Opening.App.ActiveExpedition;
            Assert.That(active, Is.Not.Null);
            context.C1GoldBefore = context.Opening.App.ActiveRun.Inventory.Gold;
            context.C1RenownBefore = active.accumulatedRenown;
            context.C1ClaimsBefore = Copy(active.claimedRewardIds);
            context.C1PactsBefore = Copy(active.pactIds);
            AssertNoDuplicateClaims(context.C1ClaimsBefore, "C1 pre-payment");
            context.C1Primary = ReadPrimary(context);
            AssertObservedV7Primary(context, context.C1Primary, C1NodeId);

            ProfileSaveEnvelopeV7 stored = context.C1Primary.Envelope;
            ExpeditionSaveDataV7 storedExpedition = stored.activeExpedition;
            ExpeditionInventorySnapshot storedInventory =
                JsonUtility.FromJson<ExpeditionInventorySnapshot>(storedExpedition.inventorySnapshotJson);
            Assert.That(storedInventory, Is.Not.Null);
            Assert.That(storedInventory.gold, Is.EqualTo(context.C1GoldBefore),
                "The pre-payment primary gold must match the App-published run balance.");
            Assert.That(storedExpedition.accumulatedRenown, Is.EqualTo(context.C1RenownBefore));
            CollectionAssert.AreEquivalent(context.C1ClaimsBefore, storedExpedition.claimedRewardIds);
            Assert.That(active.currentNodeId, Is.EqualTo(C1NodeId));
            Assert.That(storedExpedition.currentNodeId, Is.EqualTo(C1NodeId));
            context.C1RoomResultsBefore = (storedExpedition.completedRoomResults ??
                Array.Empty<ExpeditionRoomCompletionSaveDataV7>())
                .Select(CloneRoomResult).ToArray();
            Assert.That(context.C1RoomResultsBefore.Any(result =>
                string.Equals(result.roomNodeId, C1NodeId, StringComparison.Ordinal)), Is.False,
                "C1 must not already have a durable result before its physical clear.");
            ExpeditionRoomCompletionSaveData[] appResultsBefore =
                active.completedRoomResults ?? Array.Empty<ExpeditionRoomCompletionSaveData>();
            Assert.That(appResultsBefore.Length, Is.EqualTo(context.C1RoomResultsBefore.Length));
            foreach (ExpeditionRoomCompletionSaveDataV7 prior in context.C1RoomResultsBefore)
            {
                ExpeditionRoomCompletionSaveData appPrior = appResultsBefore.Single(result =>
                    string.Equals(result.roomNodeId, prior.roomNodeId, StringComparison.Ordinal));
                Assert.That(appPrior.resultId, Is.EqualTo(prior.resultId));
                Assert.That(appPrior.resultJson, Is.EqualTo(prior.resultJson));
            }
            context.C1PrimarySha256 = context.C1Primary.Sha256;
            CaptureC1RewardExpectation(context);
            TestContext.WriteLine("C1 pre-payment observation: primarySha256=" +
                context.C1PrimarySha256 + "; gold=" + context.C1GoldBefore +
                "; accumulatedRenown=" + context.C1RenownBefore +
                "; claims=" + context.C1ClaimsBefore.Length +
                "; resolvedSpawns=" + context.C1Plan.SpawnCount + ".");
        }

        private static IEnumerator ClearC1WithRealInput(PrefixContext context)
        {
            AssertNode(context, C1NodeId, "C1 physical combat start");
            Assert.That(context.C1Plan, Is.Not.Null);
            Assert.That(context.Actors.Count, Is.Zero);
            context.CurrentObservedWave = 1;

            long lastTick = -1;
            long lastAttack = -1000;
            long lastDodge = -1000;
            long lastJump = -1000;
            long attackUntil = -1;
            long dodgeUntil = -1;
            long jumpUntil = -1;
            int stalledFrames = 0;
            int stalledMotionFrames = 0;
            int facingTurnInputs = 0;
            int attackInputs = 0;
            int dodgeInputs = 0;
            float previousX = context.Player.transform.position.x;
            double deadline = Math.Min(context.OuterDeadline,
                Time.realtimeSinceStartupAsDouble + 135d);

            for (int frame = 0; frame < 27000 &&
                Time.realtimeSinceStartupAsDouble < deadline &&
                CurrentNode(context) == C1NodeId; frame++)
            {
                yield return null;
                if (CurrentNode(context) != C1NodeId) break;
                AssertHealthyComposition(context);
                Assert.That(context.Player.IsDead, Is.False, "The player died during physical C1 combat.");

                RoomLifetimeScope scope = context.Composition.RoomTransitions.ActiveScope;
                Assert.That(scope, Is.Not.Null, "The active C1 room scope disappeared before payment.");
                Assert.That(scope.IsDisposed, Is.False);
                Assert.That(scope.RoomInstanceId,
                    Is.EqualTo(ExpeditionRoomIdentity.ForNode(context.Opening.Run.RunId, C1NodeId)));
                Assert.That(scope.TemplateId, Is.EqualTo(C1TemplateId));
                if (context.CurrentObservedWave == 1 && IsWaveDefeated(context, 1) &&
                    context.CurrentObservedWave < context.C1Plan.Waves.Count)
                    context.CurrentObservedWave++;
                ObserveScopeActors(context, scope);

                Slime2D[] slimes = scope.GetComponentsInChildren<Slime2D>(true)
                    .Where(actor => actor != null).ToArray();
                Huesoguardia2D[] boneguards = scope.GetComponentsInChildren<Huesoguardia2D>(true)
                    .Where(actor => actor != null).ToArray();
                Transform target = slimes.Where(actor => actor.gameObject.activeInHierarchy && !actor.IsDead)
                    .Select(actor => actor.transform)
                    .Concat(boneguards.Where(actor => actor.gameObject.activeInHierarchy && !actor.IsDead)
                        .Select(actor => actor.transform))
                    .OrderBy(actor => Mathf.Abs(actor.position.x - context.Player.transform.position.x))
                    .FirstOrDefault();

                long tick = context.Player.SimulationTick;
                if (tick == lastTick)
                {
                    if (++stalledFrames > StalledFrameLimit) break;
                    continue;
                }
                stalledFrames = 0;
                lastTick = tick;

                float dx = target == null ? 0f :
                    target.position.x - context.Player.transform.position.x;
                bool imminent = slimes.Any(actor => actor.gameObject.activeInHierarchy && !actor.IsDead &&
                        (actor.State == SlimeBehaviorState.Attack ||
                         actor.State == SlimeBehaviorState.Telegraph && actor.TelegraphTicksRemaining <= 3) &&
                        Mathf.Abs(actor.transform.position.x - context.Player.transform.position.x) < 3.4f) ||
                    boneguards.Any(actor => actor.gameObject.activeInHierarchy && !actor.IsDead &&
                        (actor.State == HuesoguardiaBehaviorState.Attack ||
                         actor.State == HuesoguardiaBehaviorState.Telegraph && actor.TelegraphTicksRemaining <= 3) &&
                        Mathf.Abs(actor.transform.position.x - context.Player.transform.position.x) < 3.5f);

                if (imminent && context.Player.IsDodgeReady && tick - lastDodge >= 48)
                {
                    lastDodge = tick;
                    dodgeUntil = tick + 1;
                    dodgeInputs++;
                }
                float move = target == null ? 0f : tick < dodgeUntil
                    ? (dx >= 0f ? -1f : 1f)
                    : Mathf.Abs(dx) > 1.35f ? (dx > 0f ? 1f : -1f) : 0f;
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
                }

                SetKey(context, Key.A, move < 0f);
                SetKey(context, Key.D, move > 0f);
                SetKey(context, Key.Space, tick < jumpUntil);
                SetKey(context, Key.LeftShift, tick < dodgeUntil);
                if (target != null && Mathf.Abs(dx) <= 1.55f && tick - lastAttack >= 29)
                {
                    lastAttack = tick;
                    attackUntil = tick + 1;
                    attackInputs++;
                }
                SetKey(context, Key.J, tick < attackUntil);
            }

            ReleaseAll(context);
            yield return WaitForNode(context, E1NodeId, 35d, 2100,
                "normal C1 physical clear payment");
            AssertPhysicalC1Roster(context);
            Assert.That(attackInputs, Is.GreaterThan(0),
                "The route must receive real virtual J attack inputs.");
            Assert.That(context.Player.MeleeAttackActivationCount, Is.GreaterThan(0),
                "The PlayerMotor must report a real melee activation.");
            TestContext.WriteLine("C1 physical observation: waves=" +
                string.Join(",", context.C1Plan.Waves.Select(wave => wave.Spawns.Count)) +
                "; actorIds=" + string.Join(",", context.Actors.Keys.Select(id => id.ToString())) +
                "; attackInputs=" + attackInputs + "; dodgeInputs=" + dodgeInputs +
                "; facingTurnInputs=" + facingTurnInputs +
                "; impactCount=" + context.Actors.Values.Sum(actor => actor.MeleeImpactCount) + ".");
        }

        private static IEnumerator WaitForE1PaymentSettlement(PrefixContext context)
        {
            AssertNode(context, E1NodeId, "C1 route transition");
            double deadline = Math.Min(context.OuterDeadline,
                Time.realtimeSinceStartupAsDouble + 20d);
            for (int frame = 0; frame < 1200 && Time.realtimeSinceStartupAsDouble < deadline; frame++)
            {
                if (!HasPendingPublicMutation(context.Opening.App, context.Runner)) break;
                yield return null;
                AssertNode(context, E1NodeId, "C1 payment settlement");
                AssertHealthyComposition(context);
            }
            AssertNoPendingPublicMutation(context.Opening.App, context.Runner);
            Assert.That(context.Composition.RoomTransitions.LastTransitionError, Is.Empty);
            Assert.That(context.Opening.App.ActiveExpedition.currentNodeId, Is.EqualTo(E1NodeId));
        }

        private static void AssertE1DurablePayment(PrefixContext context)
        {
            AssertNode(context, E1NodeId, "E1 durable payment assertion");
            AssertHealthyComposition(context);
            AssertV6WriteFence(context.Opening.App);
            AssertNoPendingPublicMutation(context.Opening.App, context.Runner);

            ApplicationBootstrapper app = context.Opening.App;
            ExpeditionRunConfiguration run = app.ActiveRun;
            ExpeditionSaveData published = app.ActiveExpedition;
            Assert.That(run, Is.Not.Null);
            Assert.That(published, Is.Not.Null);
            Assert.That(run.RunId, Is.EqualTo(context.Opening.Run.RunId));
            Assert.That(published.runId, Is.EqualTo(context.Opening.Run.RunId.ToString()));
            Assert.That(published.contentVersion, Is.EqualTo(7));
            Assert.That(published.currentNodeId, Is.EqualTo(E1NodeId));
            Assert.That(app.ActiveRoomInstanceId,
                Is.EqualTo(ExpeditionRoomIdentity.ForNode(run.RunId, E1NodeId)));
            AssertActiveRoom(context, E1NodeId, E1TemplateId);

            PrimaryObservation primary = ReadPrimary(context);
            AssertObservedV7Primary(context, primary, E1NodeId);
            ProfileSaveEnvelopeV7 envelope = primary.Envelope;
            ExpeditionSaveDataV7 stored = envelope.activeExpedition;
            Assert.That(envelope.contentVersion, Is.EqualTo(7));
            Assert.That(envelope.hasActiveExpedition, Is.True);
            Assert.That(stored.contentVersion, Is.EqualTo(7));
            Assert.That(stored.runId, Is.EqualTo(run.RunId.ToString()));
            Assert.That(stored.seed, Is.EqualTo(run.Seed));
            Assert.That(stored.generationVersion, Is.EqualTo(run.Route.GenerationVersion));
            Assert.That(stored.classId, Is.EqualTo(run.ClassId));
            Assert.That(stored.raceId, Is.EqualTo(run.RaceId));
            CollectionAssert.AreEqual(run.SkillIds, stored.selectedSkillIds);
            Assert.That(stored.currentNodeId, Is.EqualTo(E1NodeId));
            CollectionAssert.AreEqual(published.completedRoomIds, stored.completedRoomIds);
            CollectionAssert.AreEquivalent(published.claimedRewardIds, stored.claimedRewardIds);
            Assert.That(stored.accumulatedRenown, Is.EqualTo(published.accumulatedRenown));
            Assert.That(envelope.profile.availableRenown, Is.EqualTo(app.Profile.availableRenown));
            Assert.That(stored.currentHealth, Is.EqualTo(published.currentHealth));
            Assert.That(stored.currentEnergy, Is.EqualTo(published.currentEnergy));
            Assert.That(stored.inventorySnapshotJson, Is.EqualTo(published.inventorySnapshotJson),
                "The stored inventory snapshot must match the App-published expedition state.");

            ExpeditionInventorySnapshot inventory =
                JsonUtility.FromJson<ExpeditionInventorySnapshot>(stored.inventorySnapshotJson);
            Assert.That(inventory, Is.Not.Null);
            Assert.That(inventory.gold, Is.EqualTo(run.Inventory.Gold),
                "The stored gold must match the App-published run inventory.");
            Assert.That(inventory.classId, Is.EqualTo(run.ClassId));
            Assert.That(published.accumulatedRenown,
                Is.EqualTo(context.C1RenownBefore + context.ExpectedReward.RenownDelta));
            Assert.That(run.Inventory.Gold,
                Is.EqualTo(context.C1GoldBefore + context.ExpectedReward.GoldDelta));

            string[] expectedClaims = ExpectedClaimsAfterC1(context);
            AssertNoDuplicateClaims(published.claimedRewardIds, "App published");
            AssertNoDuplicateClaims(stored.claimedRewardIds, "stored");
            CollectionAssert.AreEquivalent(expectedClaims, published.claimedRewardIds,
                "The C1 claims must be exactly the baseline claims plus public Core reward grants.");
            CollectionAssert.AreEquivalent(expectedClaims, stored.claimedRewardIds);
            CollectionAssert.AreEqual(context.C1PactsBefore, published.pactIds);

            Assert.That(published.completedRoomIds.Count(node => node == C1NodeId), Is.EqualTo(1));
            Assert.That(stored.completedRoomIds.Count(node => node == C1NodeId), Is.EqualTo(1));
            Assert.That(published.completedRoomIds.Any(IsLaterNode), Is.False);
            Assert.That(stored.completedRoomIds.Any(IsLaterNode), Is.False);
            ExpeditionRoomCompletionSaveData[] appResults =
                published.completedRoomResults ?? Array.Empty<ExpeditionRoomCompletionSaveData>();
            ExpeditionRoomCompletionSaveDataV7[] storedResults =
                stored.completedRoomResults ?? Array.Empty<ExpeditionRoomCompletionSaveDataV7>();
            int expectedResultCount = context.C1RoomResultsBefore.Length + 1;
            Assert.That(appResults.Length, Is.EqualTo(expectedResultCount),
                "E1 must preserve all C1 pre-payment results and add one C1 result.");
            Assert.That(storedResults.Length, Is.EqualTo(expectedResultCount));
            foreach (ExpeditionRoomCompletionSaveDataV7 prior in context.C1RoomResultsBefore)
            {
                ExpeditionRoomCompletionSaveData appPrior = appResults.Single(result =>
                    string.Equals(result.roomNodeId, prior.roomNodeId, StringComparison.Ordinal));
                ExpeditionRoomCompletionSaveDataV7 storedPrior = storedResults.Single(result =>
                    string.Equals(result.roomNodeId, prior.roomNodeId, StringComparison.Ordinal));
                Assert.That(appPrior.resultId, Is.EqualTo(prior.resultId));
                Assert.That(appPrior.resultJson, Is.EqualTo(prior.resultJson));
                Assert.That(storedPrior.resultId, Is.EqualTo(prior.resultId));
                Assert.That(storedPrior.resultJson, Is.EqualTo(prior.resultJson));
            }
            ExpeditionRoomCompletionSaveData appResult = appResults.Single(result =>
                string.Equals(result.roomNodeId, C1NodeId, StringComparison.Ordinal));
            ExpeditionRoomCompletionSaveDataV7 storedResult = storedResults.Single(result =>
                string.Equals(result.roomNodeId, C1NodeId, StringComparison.Ordinal));
            Assert.That(appResult.roomNodeId, Is.EqualTo(C1NodeId));
            Assert.That(storedResult.roomNodeId, Is.EqualTo(C1NodeId));
            Assert.That(appResult.resultId, Is.Not.Null.And.Not.Empty);
            Assert.That(storedResult.resultId, Is.EqualTo(appResult.resultId));
            Assert.That(storedResult.resultJson, Is.EqualTo(appResult.resultJson));
            Assert.That(appResults.Count(result => result.roomNodeId == C1NodeId),
                Is.EqualTo(1));
            Assert.That(storedResults.Count(result => result.roomNodeId == C1NodeId),
                Is.EqualTo(1));
            Assert.That(appResults.Any(result => IsLaterNode(result.roomNodeId)), Is.False);
            Assert.That(storedResults.Any(result => IsLaterNode(result.roomNodeId)), Is.False);
            Assert.That(envelope.profile.processedSettlementRunIds ?? Array.Empty<string>(),
                Does.Not.Contain(run.RunId.ToString()));

            ExpeditionRoomCheckpointSaveDataV7 checkpoint =
                JsonUtility.FromJson<ExpeditionRoomCheckpointSaveDataV7>(stored.roomEntryCheckpointJson);
            Assert.That(checkpoint, Is.Not.Null);
            Assert.That(checkpoint.roomNodeId, Is.EqualTo(E1NodeId));
            Assert.That(checkpoint.encounterEntry, Is.Not.Null);
            Assert.That(checkpoint.encounterEntry.nodeId, Is.EqualTo(E1NodeId));
            CollectionAssert.AreEquivalent(expectedClaims, checkpoint.claimedRewardIds);

            TestContext.WriteLine("E1 primary observation: primarySha256=" + primary.Sha256 +
                "; runId=" + stored.runId +
                "; currentNode=" + stored.currentNodeId +
                "; roomInstanceId=" + context.Composition.RoomTransitions.ActiveScope.RoomInstanceId +
                "; template=" + context.Composition.RoomTransitions.ActiveScope.TemplateId +
                "; inventoryGold=" + inventory.gold +
                "; accumulatedRenown=" + stored.accumulatedRenown +
                "; C1 resultId=" + storedResult.resultId +
                "; claimIds=" + string.Join(",", stored.claimedRewardIds) + ".");
        }

        private static C1PlanExpectation BuildC1PlanExpectation(
            F10V7DiagnosticOpeningReceipt receipt)
        {
            Assert.That(receipt.Catalog, Is.Not.Null);
            ResolvedEncounterPlanV1 plan = receipt.Catalog.ResolvedPlans.Single(candidate =>
                string.Equals(candidate.NodeId, C1NodeId, StringComparison.Ordinal));
            Assert.That(plan.Mode, Is.EqualTo(EncounterCatalogBindingMode.Encounter));
            Assert.That(plan.RunId, Is.EqualTo(receipt.Run.RunId));
            Assert.That(plan.Seed, Is.EqualTo(receipt.Run.Seed));
            Assert.That(plan.GenerationVersion, Is.EqualTo(receipt.Run.Route.GenerationVersion));
            Assert.That(plan.NodeId, Is.EqualTo(C1NodeId));
            Assert.That(plan.TemplateId, Is.EqualTo(C1TemplateId));
            Assert.That(plan.NodeKind, Is.EqualTo(ExpeditionRouteNodeKind.Combat));
            Assert.That(plan.RoomInstanceId,
                Is.EqualTo(ExpeditionRoomIdentity.ForNode(receipt.Run.RunId, C1NodeId)));
            Assert.That(plan.SelectedVariant, Is.Not.Null);
            Assert.That(plan.SelectedVariant.Waves.Count, Is.EqualTo(2),
                "The resolved C1 plan must contain the two physical waves being exercised.");

            var identityBySpawnId = receipt.Catalog.ResolvedPlans
                .Single(candidate => string.Equals(candidate.NodeId, C1NodeId, StringComparison.Ordinal))
                .SpawnIdentities.ToDictionary(identity => identity.LocalSpawnId, StringComparer.Ordinal);
            var waves = new List<PlannedWave>();
            var seenLocalSpawnIds = new HashSet<string>(StringComparer.Ordinal);
            var seenIdentityKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (EncounterCatalogWave sourceWave in plan.SelectedVariant.Waves)
            {
                Assert.That(sourceWave, Is.Not.Null);
                Assert.That(sourceWave.Spawns, Is.Not.Null.And.Not.Empty);
                var plannedWave = new PlannedWave();
                foreach (EncounterCatalogSpawn sourceSpawn in sourceWave.Spawns)
                {
                    Assert.That(sourceSpawn, Is.Not.Null);
                    Assert.That(seenLocalSpawnIds.Add(sourceSpawn.SpawnId), Is.True,
                        "The verified C1 plan contains duplicate local spawn IDs.");
                    Assert.That(identityBySpawnId.TryGetValue(sourceSpawn.SpawnId,
                        out EncounterSpawnIdentityV1 identity), Is.True,
                        "Every verified plan spawn must have its resolved identity.");
                    Assert.That(identity.RunId, Is.EqualTo(plan.RunId));
                    Assert.That(identity.RouteGenerationVersion, Is.EqualTo((uint)plan.GenerationVersion));
                    Assert.That(identity.NodeId, Is.EqualTo(plan.NodeId));
                    Assert.That(identity.RoomInstanceId, Is.EqualTo(plan.RoomInstanceId));
                    Assert.That(identity.EncounterId, Is.EqualTo(plan.EncounterId));
                    Assert.That(seenIdentityKeys.Add(identity.Key), Is.True);
                    identity.EnsureCanonicalKeyMatches(identity.Key);
                    Assert.That(sourceSpawn.RewardKind,
                        Is.EqualTo(ExpeditionEncounterRewardEnemyKind.Normal),
                        "C1's verified physical roster is expected to use ordinary enemies.");
                    Assert.That(sourceSpawn.VinculoSequenceOrdinal, Is.Zero);
                    plannedWave.Spawns.Add(new PlannedSpawn(sourceSpawn.SpawnId, identity.Key,
                        sourceSpawn.EnemyId, ResolveActorKind(sourceSpawn.EnemyId)));
                }
                waves.Add(plannedWave);
            }
            Assert.That(identityBySpawnId.Count, Is.EqualTo(seenLocalSpawnIds.Count));
            Assert.That(seenIdentityKeys.Count, Is.EqualTo(plan.SpawnIdentities.Count));
            Assert.That(waves.Sum(wave => wave.Spawns.Count), Is.GreaterThan(0));

            return new C1PlanExpectation(plan, waves);
        }

        private static void ObserveScopeActors(PrefixContext context, RoomLifetimeScope scope)
        {
            Slime2D[] slimes = scope.GetComponentsInChildren<Slime2D>(true)
                .Where(actor => actor != null).ToArray();
            Huesoguardia2D[] boneguards = scope.GetComponentsInChildren<Huesoguardia2D>(true)
                .Where(actor => actor != null).ToArray();
            foreach (Slime2D slime in slimes)
            {
                Assert.That(slime.transform.IsChildOf(scope.transform), Is.True);
                Assert.That(slime.gameObject.scene, Is.EqualTo(scope.gameObject.scene));
                ActorId id = slime.ActorId;
                Assert.That(id.IsValid, Is.True, "Every observed Slime must expose a valid ActorId.");
                if (!context.Actors.TryGetValue(id, out ActorObservation record))
                {
                    Assert.That(context.CurrentObservedWave, Is.InRange(1, context.C1Plan.Waves.Count));
                    record = new ActorObservation(id, ActorKind.Slime, context.CurrentObservedWave, slime);
                    context.Actors.Add(id, record);
                    record.SlimeHandler = reportedId =>
                    {
                        record.DefeatedEventCount++;
                        record.DefeatedEventActorId = reportedId;
                        record.EventObservedDead = slime.IsDead;
                        record.EventHealth = slime.CurrentHealth;
                        record.EventMeleeImpactCount = slime.MeleeImpactCount;
                        record.MeleeImpactCount = Math.Max(record.MeleeImpactCount,
                            slime.MeleeImpactCount);
                    };
                    slime.Defeated += record.SlimeHandler;
                }
                else
                {
                    Assert.That(record.Kind, Is.EqualTo(ActorKind.Slime),
                        "A public ActorId cannot be reused by a different actor type.");
                    Assert.That(ReferenceEquals(record.Slime, slime), Is.True,
                        "Two scope-owned components cannot share one ActorId.");
                }
                record.MeleeImpactCount = Math.Max(record.MeleeImpactCount, slime.MeleeImpactCount);
                if (slime.IsDead && slime.CurrentHealth <= 0) record.PolledDead = true;
            }
            foreach (Huesoguardia2D boneguard in boneguards)
            {
                Assert.That(boneguard.transform.IsChildOf(scope.transform), Is.True);
                Assert.That(boneguard.gameObject.scene, Is.EqualTo(scope.gameObject.scene));
                ActorId id = boneguard.ActorId;
                Assert.That(id.IsValid, Is.True, "Every observed Huesoguardia must expose a valid ActorId.");
                if (!context.Actors.TryGetValue(id, out ActorObservation record))
                {
                    Assert.That(context.CurrentObservedWave, Is.InRange(1, context.C1Plan.Waves.Count));
                    record = new ActorObservation(id, ActorKind.Huesoguardia,
                        context.CurrentObservedWave, boneguard: boneguard);
                    context.Actors.Add(id, record);
                    record.BoneguardHandler = reportedId =>
                    {
                        record.DefeatedEventCount++;
                        record.DefeatedEventActorId = reportedId;
                        record.EventObservedDead = boneguard.IsDead;
                        record.EventHealth = boneguard.CurrentHealth;
                        record.EventMeleeImpactCount = boneguard.MeleeImpactCount;
                        record.MeleeImpactCount = Math.Max(record.MeleeImpactCount,
                            boneguard.MeleeImpactCount);
                    };
                    boneguard.Defeated += record.BoneguardHandler;
                }
                else
                {
                    Assert.That(record.Kind, Is.EqualTo(ActorKind.Huesoguardia),
                        "A public ActorId cannot be reused by a different actor type.");
                    Assert.That(ReferenceEquals(record.Boneguard, boneguard), Is.True,
                        "Two scope-owned components cannot share one ActorId.");
                }
                record.MeleeImpactCount = Math.Max(record.MeleeImpactCount, boneguard.MeleeImpactCount);
                if (boneguard.IsDead && boneguard.CurrentHealth <= 0) record.PolledDead = true;
            }
        }

        private static bool IsWaveDefeated(PrefixContext context, int waveNumber)
        {
            int expectedCount = context.C1Plan.Waves[waveNumber - 1].Spawns.Count;
            ActorObservation[] wave = context.Actors.Values
                .Where(actor => actor.WaveNumber == waveNumber).ToArray();
            return wave.Length == expectedCount && wave.All(actor =>
                actor.DefeatedEventCount == 1 && actor.EventObservedDead && actor.EventHealth <= 0);
        }

        private static void AssertPhysicalC1Roster(PrefixContext context)
        {
            Assert.That(context.Actors.Count, Is.EqualTo(context.C1Plan.SpawnCount),
                "The unique public actor identities must match the verified C1 plan spawn count.");
            Assert.That(context.Actors.Keys.All(id => id.IsValid), Is.True);
            Assert.That(context.Actors.Keys.Distinct().Count(), Is.EqualTo(context.Actors.Count));
            for (int waveIndex = 0; waveIndex < context.C1Plan.Waves.Count; waveIndex++)
            {
                int waveNumber = waveIndex + 1;
                PlannedWave expected = context.C1Plan.Waves[waveIndex];
                ActorObservation[] observed = context.Actors.Values
                    .Where(actor => actor.WaveNumber == waveNumber).ToArray();
                Assert.That(observed.Length, Is.EqualTo(expected.Spawns.Count),
                    "Observed physical actors in wave " + waveNumber +
                    " must match the verified plan's spawn count.");
                CollectionAssert.AreEquivalent(expected.Spawns.Select(spawn => spawn.Kind),
                    observed.Select(actor => actor.Kind),
                    "Observed actor types in wave " + waveNumber +
                    " must match the verified resolved C1 plan.");
            }

            foreach (ActorObservation actor in context.Actors.Values)
            {
                Assert.That(actor.DefeatedEventCount, Is.EqualTo(1),
                    "Every unique physical actor must raise exactly one Defeated event.");
                Assert.That(actor.DefeatedEventActorId, Is.EqualTo(actor.ActorId));
                Assert.That(actor.EventObservedDead || actor.PolledDead, Is.True,
                    "Actor disappearance is not accepted as physical death.");
                Assert.That(actor.EventObservedDead, Is.True,
                    "The Defeated callback must observe the actor's public IsDead state.");
                Assert.That(actor.EventHealth, Is.LessThanOrEqualTo(0),
                    "The Defeated callback must observe non-positive public health.");
                Assert.That(actor.MeleeImpactCount, Is.GreaterThan(0),
                    "Each defeated actor must show a real melee impact.");
                Assert.That(actor.EventMeleeImpactCount, Is.GreaterThan(0),
                    "The public Defeated callback must retain the actor's melee impact count.");
            }
        }

        private static void CaptureC1RewardExpectation(PrefixContext context)
        {
            C1PlanExpectation c1 = context.C1Plan;
            ExpeditionRunConfiguration run = context.Opening.Run;
            ExpeditionRouteNode routeNode = run.Route.Nodes.Single(node =>
                string.Equals(node.NodeId, C1NodeId, StringComparison.Ordinal));
            bool avarice = context.C1PactsBefore.Contains(PactIds.Avarice, StringComparer.Ordinal);
            var rewardSpawns = c1.Waves.SelectMany(wave => wave.Spawns)
                .Select(spawn => new ExpeditionEncounterRewardSpawn(
                    spawn.IdentityKey, ExpeditionEncounterRewardEnemyKind.Normal)).ToArray();
            var request = new ExpeditionEncounterRewardRequest(run.RunId, run.Seed,
                run.Route.GenerationVersion, routeNode.NodeId, routeNode.TemplateId,
                routeNode.SectorId, routeNode.Kind, rewardSpawns,
                avaricePactActive: avarice, vinculoPactActive: false,
                hasExplorationCache: false);
            ExpeditionEncounterRewardResolution resolution =
                ExpeditionEncounterRewardPolicy.Resolve(request);
            Assert.That(resolution, Is.Not.Null);
            Assert.That(resolution.RoomPayout, Is.Not.Null);
            Assert.That(resolution.ExplorationCacheReward, Is.Null);
            Assert.That(resolution.OfferRequirement, Is.Null);
            Assert.That(resolution.EnemyOutcomes.Count, Is.EqualTo(c1.SpawnCount));

            var claims = new List<string>();
            int gold = resolution.RoomPayout.Gold;
            foreach (ExpeditionEnemyRewardOutcome enemy in resolution.EnemyOutcomes)
            {
                Assert.That(enemy.FortuneCharges, Is.Zero);
                Assert.That(enemy.RelicOfferId, Is.Null);
                Assert.That(enemy.TotalGold, Is.GreaterThanOrEqualTo(0));
                gold = checked(gold + enemy.TotalGold);
                if (enemy.TotalGold > 0)
                {
                    Assert.That(enemy.GoldGrantId, Is.Not.Null.And.Not.Empty);
                    claims.Add(enemy.GoldGrantId);
                }
            }
            if (resolution.RoomPayout.Gold > 0)
            {
                Assert.That(resolution.RoomPayout.GoldGrantId, Is.Not.Null.And.Not.Empty);
                claims.Add(resolution.RoomPayout.GoldGrantId);
            }
            if (resolution.RoomPayout.Renown > 0)
            {
                Assert.That(resolution.RoomPayout.RenownGrantId, Is.Not.Null.And.Not.Empty);
                claims.Add(resolution.RoomPayout.RenownGrantId);
            }
            Assert.That(claims.Count, Is.GreaterThan(0));
            Assert.That(claims.Distinct(StringComparer.Ordinal).Count(), Is.EqualTo(claims.Count));
            Assert.That(resolution.RoomPayout.Renown, Is.GreaterThanOrEqualTo(0));
            context.ExpectedReward = new RewardExpectation(gold,
                resolution.RoomPayout.Renown, claims.OrderBy(id => id, StringComparer.Ordinal).ToArray());
        }

        private static void AssertObservedV7Primary(PrefixContext context,
            PrimaryObservation observation, string currentNodeId)
        {
            Assert.That(observation, Is.Not.Null);
            Assert.That(observation.Bytes, Is.Not.Null.And.Not.Empty);
            Assert.That(observation.Json, Is.Not.Null.And.Not.Empty);
            Assert.That(IsLowerSha256(observation.Sha256), Is.True);
            ProfileSaveEnvelopeV7 envelope =
                JsonUtility.FromJson<ProfileSaveEnvelopeV7>(observation.Json);
            Assert.That(envelope, Is.Not.Null);
            Assert.That(envelope.schemaVersion, Is.EqualTo(1));
            Assert.That(envelope.contentVersion, Is.EqualTo(7));
            Assert.That(envelope.hasActiveExpedition, Is.True);
            Assert.That(envelope.activeExpedition, Is.Not.Null);
            Assert.That(envelope.activeExpedition.contentVersion, Is.EqualTo(7));
            Assert.That(envelope.activeExpedition.runId,
                Is.EqualTo(context.Opening.Run.RunId.ToString()));
            Assert.That(envelope.activeExpedition.currentNodeId, Is.EqualTo(currentNodeId));
            Assert.That(observation.Sha256, Is.EqualTo(Sha256(observation.Bytes)));
            observation.Envelope = envelope;

            AssertCatalogPinObservation(context, observation.Json, currentNodeId);
            ExpeditionRoomCheckpointSaveDataV7 checkpoint =
                JsonUtility.FromJson<ExpeditionRoomCheckpointSaveDataV7>(
                    envelope.activeExpedition.roomEntryCheckpointJson);
            Assert.That(checkpoint, Is.Not.Null);
            Assert.That(checkpoint.roomNodeId, Is.EqualTo(currentNodeId));
            Assert.That(checkpoint.encounterEntry, Is.Not.Null);
            Assert.That(checkpoint.encounterEntry.nodeId, Is.EqualTo(currentNodeId));
        }

        private static void AssertCatalogPinObservation(PrefixContext context,
            string primaryJson, string currentNodeId)
        {
            EncounterPlanPinV1 expected = context.Opening.Catalog.Pin;
            PrimaryPinObservationEnvelope pinEnvelope =
                JsonUtility.FromJson<PrimaryPinObservationEnvelope>(primaryJson);
            PrimaryPinObservationExpedition pinExpedition =
                pinEnvelope == null ? null : pinEnvelope.activeExpedition;
            PrimaryPinObservation actual = pinExpedition == null
                ? null : pinExpedition.encounterPlanPin;
            Assert.That(actual, Is.Not.Null);
            Assert.That(actual.schemaVersion, Is.EqualTo(expected.SchemaVersion));
            Assert.That(actual.runId, Is.EqualTo(expected.RunId.ToString()));
            Assert.That(actual.catalogId, Is.EqualTo(expected.CatalogId));
            Assert.That(actual.catalogRevision, Is.EqualTo(expected.CatalogRevision));
            Assert.That(actual.catalogSha256, Is.EqualTo(expected.CatalogSha256));
            Assert.That(actual.routeSha256, Is.EqualTo(expected.RouteSha256));
            Assert.That(actual.identityCodec, Is.EqualTo(expected.IdentityCodec));
            Assert.That(actual.bindings, Is.Not.Null);
            Assert.That(actual.bindings.Length, Is.EqualTo(expected.Bindings.Count));
            foreach (EncounterPlanNodeBindingV1 expectedBinding in expected.Bindings)
            {
                PrimaryPinBindingObservation actualBinding =
                    actual.bindings.Single(binding => string.Equals(
                        binding.nodeId, expectedBinding.NodeId, StringComparison.Ordinal));
                Assert.That(actualBinding.generationVersion, Is.EqualTo(expectedBinding.GenerationVersion));
                Assert.That(actualBinding.templateId, Is.EqualTo(expectedBinding.TemplateId));
                Assert.That(actualBinding.roomInstanceId, Is.EqualTo(expectedBinding.RoomInstanceId.ToString()));
                string expectedMode = expectedBinding.Mode == EncounterCatalogBindingMode.None
                    ? "none"
                    : expectedBinding.Mode == EncounterCatalogBindingMode.Encounter
                        ? "encounter"
                        : throw new AssertionException("The verified plan pin contains an unsupported binding mode.");
                Assert.That(actualBinding.mode, Is.EqualTo(expectedMode));
                Assert.That(actualBinding.encounterId, Is.EqualTo(expectedBinding.EncounterId));
                Assert.That(actualBinding.definitionRevision, Is.EqualTo(expectedBinding.DefinitionRevision));
                Assert.That(actualBinding.definitionSha256, Is.EqualTo(expectedBinding.DefinitionSha256));
                Assert.That(actualBinding.variantId, Is.EqualTo(expectedBinding.VariantId));
                CollectionAssert.AreEqual(expectedBinding.ContextPactIds,
                    actualBinding.contextPactIds ?? Array.Empty<string>());
                Assert.That(actualBinding.calendarOrdinal, Is.EqualTo(expectedBinding.CalendarOrdinal));
                Assert.That(actualBinding.resolvedPlanSha256,
                    Is.EqualTo(expectedBinding.ResolvedPlanSha256));
            }

            EncounterPlanNodeBindingV1 currentBinding = expected.Bindings.Single(binding =>
                string.Equals(binding.NodeId, currentNodeId, StringComparison.Ordinal));
            Assert.That(actual.entry, Is.Not.Null);
            Assert.That(actual.entry.nodeId, Is.EqualTo(currentNodeId));
            Assert.That(actual.entry.resolvedPlanSha256,
                Is.EqualTo(currentBinding.ResolvedPlanSha256));
        }

        private static string[] ExpectedClaimsAfterC1(PrefixContext context)
        {
            var expected = new HashSet<string>(context.C1ClaimsBefore ?? Array.Empty<string>(),
                StringComparer.Ordinal);
            foreach (string claimId in context.ExpectedReward.ClaimIds)
                Assert.That(expected.Add(claimId), Is.True,
                    "The deterministic C1 claim IDs must be new and unique for this run.");
            return expected.OrderBy(id => id, StringComparer.Ordinal).ToArray();
        }

        private static void AssertActiveRoom(PrefixContext context,
            string expectedNodeId, string expectedTemplateId)
        {
            ExpeditionRoomTransitionController transitions =
                context.Composition.RoomTransitions;
            Assert.That(transitions, Is.Not.Null);
            Assert.That(transitions.CurrentNodeId, Is.EqualTo(expectedNodeId));
            Assert.That(transitions.ActiveRoomCount, Is.EqualTo(1));
            Assert.That(transitions.ActiveRoomRoot, Is.Not.Null);
            RoomLifetimeScope scope = transitions.ActiveScope;
            Assert.That(scope, Is.Not.Null);
            Assert.That(scope.IsDisposed, Is.False);
            Assert.That(scope.RoomInstanceId.IsValid, Is.True);
            Assert.That(transitions.CurrentRoomId, Is.EqualTo(scope.RoomInstanceId));
            Assert.That(ReferenceEquals(scope.gameObject, transitions.ActiveRoomRoot), Is.True);
            Assert.That(scope.gameObject.scene.IsValid() && scope.gameObject.scene.isLoaded, Is.True);
            Assert.That(ReferenceEquals(scope.transform.parent, transitions.transform), Is.True,
                "The active scope root must remain parented to its exact room transition controller.");
            Assert.That(scope.TemplateId, Is.Not.Null.And.Not.Empty);
            if (expectedTemplateId != null)
                Assert.That(scope.TemplateId, Is.EqualTo(expectedTemplateId));
            RunId runId = context.Opening.Run.RunId;
            Assert.That(scope.RoomInstanceId,
                Is.EqualTo(ExpeditionRoomIdentity.ForNode(runId, expectedNodeId)));
        }

        private static void ScopeActorAbsenceAtE1(PrefixContext context)
        {
            AssertActiveRoom(context, E1NodeId, E1TemplateId);
            RoomLifetimeScope scope = context.Composition.RoomTransitions.ActiveScope;
            Assert.That(scope.GetComponentsInChildren<CustodianBoss2D>(true)
                .Where(actor => actor != null), Is.Empty,
                "E1 must not contain a Custodian actor.");
        }

        private static void AssertNoPendingPublicMutation(ApplicationBootstrapper app,
            F10DiagnosticSceneRunner runner)
        {
            Assert.That(app, Is.Not.Null);
            Assert.That(app.HasPendingRoomAdvance, Is.False);
            Assert.That(app.IsRoomAdvanceInFlight, Is.False);
            Assert.That(app.HasPendingSessionMutation, Is.False);
            Assert.That(app.HasPendingExpeditionWrite, Is.False);
            Assert.That(app.HasPendingSettlement, Is.False);
            Assert.That(runner, Is.Not.Null);
            Assert.That(runner.LastError, Is.Empty);
            Assert.That(runner.Composition, Is.Not.Null);
            Assert.That(runner.Composition.LastError, Is.Empty);
            Assert.That(runner.Composition.RoomTransitions.LastTransitionError, Is.Empty);
        }

        private static bool HasPendingPublicMutation(ApplicationBootstrapper app,
            F10DiagnosticSceneRunner runner)
        {
            return app.HasPendingRoomAdvance || app.IsRoomAdvanceInFlight ||
                app.HasPendingSessionMutation || app.HasPendingExpeditionWrite ||
                app.HasPendingSettlement || runner == null || !string.IsNullOrEmpty(runner.LastError) ||
                runner.Composition == null || !string.IsNullOrEmpty(runner.Composition.LastError);
        }

        private static void AssertV6WriteFence(ApplicationBootstrapper app)
        {
            Assert.That(app.CanWriteProfile, Is.False);
            Assert.That(app.CanStartNewExpedition, Is.False);
            Assert.That(app.CanContinueExpedition, Is.False);
        }

        private static void AssertPlayerIdentity(PrefixContext context)
        {
            Assert.That(context.Runner, Is.Not.Null);
            Assert.That(ReferenceEquals(context.Runner.Composition, context.Composition), Is.True);
            Assert.That(ReferenceEquals(context.Composition.PlayerMotor, context.Player), Is.True);
            Assert.That(ReferenceEquals(context.Composition.PlayerObject, context.PlayerObject), Is.True);
            Assert.That(ReferenceEquals(context.Player.gameObject, context.PlayerObject), Is.True);
        }

        private static void AssertHealthyComposition(PrefixContext context)
        {
            Assert.That(context.Runner, Is.Not.Null);
            Assert.That(context.Runner.LastError, Is.Empty);
            Assert.That(context.Composition, Is.Not.Null);
            Assert.That(context.Composition.IsReady, Is.True);
            Assert.That(context.Composition.LastError, Is.Empty);
            Assert.That(context.Composition.RoomTransitions, Is.Not.Null);
            AssertPlayerIdentity(context);
        }

        private static IEnumerator WaitForNode(PrefixContext context, string expectedNodeId,
            double timeoutSeconds, int maxFrames, string stage)
        {
            double deadline = Math.Min(context.OuterDeadline,
                Time.realtimeSinceStartupAsDouble + timeoutSeconds);
            for (int frame = 0; frame < maxFrames &&
                Time.realtimeSinceStartupAsDouble < deadline &&
                CurrentNode(context) != expectedNodeId; frame++)
            {
                yield return null;
                AssertHealthyComposition(context);
            }
            AssertNode(context, expectedNodeId, stage);
        }

        private static void AssertNode(PrefixContext context, string expectedNodeId, string stage)
        {
            string actual = CurrentNode(context);
            Assert.That(actual, Is.EqualTo(expectedNodeId),
                "Expected node " + expectedNodeId + ", observed " + actual +
                "; stage=" + stage + "; runnerError=" +
                (context.Runner == null ? "<null>" : context.Runner.LastError) +
                "; compositionError=" +
                (context.Composition == null ? "<null>" : context.Composition.LastError));
        }

        private static string CurrentNode(PrefixContext context)
        {
            return context == null || context.Composition == null ||
                context.Composition.RoomTransitions == null
                ? "<composition unavailable>"
                : context.Composition.RoomTransitions.CurrentNodeId;
        }

        private static PrimaryObservation ReadPrimary(PrefixContext context)
        {
            Assert.That(context.Opening, Is.Not.Null);
            string primaryPath = context.Opening.Store.GetPrimaryPath(SaveDocument.Profile);
            AssertPrimaryPathInsideStore(primaryPath, context.Opening.StoreDirectory);
            byte[] bytes = File.ReadAllBytes(primaryPath);
            string json = StrictUtf8.GetString(bytes);
            var observation = new PrimaryObservation(primaryPath, bytes, json, Sha256(bytes));
            observation.Envelope = JsonUtility.FromJson<ProfileSaveEnvelopeV7>(json);
            return observation;
        }

        private static void AssertPrimaryPathInsideStore(string primaryPath, string storeDirectory)
        {
            Assert.That(string.IsNullOrWhiteSpace(primaryPath), Is.False);
            Assert.That(string.IsNullOrWhiteSpace(storeDirectory), Is.False);
            string fullPath = Path.GetFullPath(primaryPath);
            string root = Path.GetFullPath(storeDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
                Path.DirectorySeparatorChar;
            Assert.That(fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase), Is.True,
                "The inspected primary must remain within the exact receipt-owned store directory.");
        }

        private static void AssertNoDuplicateClaims(IEnumerable<string> claimIds, string source)
        {
            string[] claims = claimIds == null ? Array.Empty<string>() : claimIds.ToArray();
            Assert.That(claims.All(claim => !string.IsNullOrWhiteSpace(claim)), Is.True,
                source + " claims cannot contain blank IDs.");
            Assert.That(claims.Distinct(StringComparer.Ordinal).Count(), Is.EqualTo(claims.Length),
                source + " claims must not contain duplicate IDs.");
        }

        private static bool IsLaterNode(string nodeId)
        {
            return string.Equals(nodeId, "sample.patio.guardian", StringComparison.Ordinal) ||
                string.Equals(nodeId, "sample.safe_extraction", StringComparison.Ordinal) ||
                string.Equals(nodeId, "sample.patio.exploration.e2", StringComparison.Ordinal);
        }

        private static ActorKind ResolveActorKind(string enemyId)
        {
            if (string.Equals(enemyId, "enemy.slime", StringComparison.Ordinal))
                return ActorKind.Slime;
            if (string.Equals(enemyId, "enemy.huesoguardia", StringComparison.Ordinal))
                return ActorKind.Huesoguardia;
            throw new AssertionException("The verified C1 plan contains unsupported enemyId " + enemyId + ".");
        }

        private static F10DiagnosticSceneRunner[] FindLoadedRunners()
        {
            return Resources.FindObjectsOfTypeAll<F10DiagnosticSceneRunner>()
                .Where(runner => runner != null && runner.gameObject.scene.IsValid() &&
                    runner.gameObject.scene.isLoaded)
                .ToArray();
        }

        private static void SetKey(PrefixContext context, Key key, bool pressed)
        {
            if (context.Keyboard == null || !context.Keyboard.added)
                throw new InvalidOperationException("The test-owned virtual keyboard is unavailable.");
            bool changed = pressed ? context.PressedKeys.Add(key) : context.PressedKeys.Remove(key);
            if (changed)
                InputSystem.QueueStateEvent(context.Keyboard,
                    new KeyboardState(context.PressedKeys.ToArray()));
        }

        private static void ReleaseAll(PrefixContext context)
        {
            if (context == null || context.Keyboard == null || !context.Keyboard.added) return;
            context.PressedKeys.Clear();
            InputSystem.QueueStateEvent(context.Keyboard, new KeyboardState());
        }

        private static string[] Copy(string[] values)
        {
            return values == null ? Array.Empty<string>() : (string[])values.Clone();
        }

        private static ExpeditionRoomCompletionSaveDataV7 CloneRoomResult(
            ExpeditionRoomCompletionSaveDataV7 value)
        {
            return new ExpeditionRoomCompletionSaveDataV7
            {
                roomNodeId = value.roomNodeId,
                resultId = value.resultId,
                resultJson = value.resultJson
            };
        }

        private static bool RegexMatches(string value, string pattern)
        {
            return !string.IsNullOrEmpty(value) &&
                System.Text.RegularExpressions.Regex.IsMatch(value, pattern);
        }

        private static bool IsLowerSha256(string value)
        {
            return value != null && value.Length == 64 &&
                value.All(character => character >= '0' && character <= '9' ||
                    character >= 'a' && character <= 'f');
        }

        private static string Sha256(byte[] bytes)
        {
            using (SHA256 sha256 = SHA256.Create())
                return string.Concat(sha256.ComputeHash(bytes)
                    .Select(value => value.ToString("x2", System.Globalization.CultureInfo.InvariantCulture)));
        }

        private static bool TryAdvance(Stack<IEnumerator> stack, out object yielded,
            out Exception error)
        {
            yielded = null;
            error = null;
            while (stack.Count != 0)
            {
                IEnumerator current = stack.Peek();
                bool hasNext;
                object value = null;
                try
                {
                    hasNext = current.MoveNext();
                    if (hasNext) value = current.Current;
                }
                catch (Exception exception)
                {
                    error = exception;
                    return false;
                }

                if (!hasNext)
                {
                    stack.Pop();
                    try { (current as IDisposable)?.Dispose(); }
                    catch (Exception exception)
                    {
                        error = exception;
                        return false;
                    }
                    continue;
                }

                if (value is IEnumerator nested)
                {
                    stack.Push(nested);
                    continue;
                }

                yielded = value;
                return true;
            }
            return false;
        }

        private static void DisposeStack(Stack<IEnumerator> stack, List<string> failures)
        {
            while (stack.Count != 0)
            {
                IEnumerator current = stack.Pop();
                try { (current as IDisposable)?.Dispose(); }
                catch (Exception exception) { failures.Add("Enumerator disposal failed:\n" + exception); }
            }
        }

        private static IEnumerator Cleanup(PrefixContext context)
        {
            SafeCleanup(context, () => ReleaseAll(context));
            foreach (ActorObservation actor in context.Actors.Values)
            {
                if (actor.Slime != null && actor.SlimeHandler != null)
                    SafeCleanup(context, () => actor.Slime.Defeated -= actor.SlimeHandler);
                if (actor.Boneguard != null && actor.BoneguardHandler != null)
                    SafeCleanup(context, () => actor.Boneguard.Defeated -= actor.BoneguardHandler);
            }

            if (context.Keyboard != null && context.Keyboard.added)
                SafeCleanup(context, () => InputSystem.RemoveDevice(context.Keyboard));
            if (context.RestoreInputSettings && context.PreviousInputSettings != null)
            {
                SafeCleanup(context, () =>
                    context.PreviousInputSettings.backgroundBehavior = context.PreviousBackgroundBehavior);
                SafeCleanup(context, () =>
                    context.PreviousInputSettings.editorInputBehaviorInPlayMode =
                        context.PreviousEditorInputBehavior);
                context.RestoreInputSettings = false;
            }
            if (context.RestoreAudioGlobals)
            {
                SafeCleanup(context, () => AudioListener.volume = context.PreviousAudioVolume);
                SafeCleanup(context, () => AudioListener.pause = context.PreviousAudioPause);
                context.RestoreAudioGlobals = false;
            }
            SafeCleanup(context, () => Time.captureDeltaTime = context.PreviousCaptureDelta);

            if (context.Runner != null)
                SafeCleanup(context, () => UnityEngine.Object.Destroy(context.Runner.gameObject));
            if (context.Opening != null && context.Opening.App != null &&
                (context.Runner == null ||
                 !ReferenceEquals(context.Opening.App.gameObject, context.Runner.gameObject)))
                SafeCleanup(context, () => UnityEngine.Object.Destroy(context.Opening.App.gameObject));

            yield return null;

            Scene targetScene = context.PreviousScene;
            if (!targetScene.IsValid() || !targetScene.isLoaded ||
                string.Equals(targetScene.name, "Bootstrap", StringComparison.Ordinal))
            {
                targetScene = default;
                for (int index = 0; index < SceneManager.sceneCount; index++)
                {
                    Scene candidate = SceneManager.GetSceneAt(index);
                    if (candidate.IsValid() && candidate.isLoaded && candidate != context.Scene &&
                        !string.Equals(candidate.name, "Bootstrap", StringComparison.Ordinal))
                    {
                        targetScene = candidate;
                        break;
                    }
                }
            }

            if (targetScene.IsValid() && targetScene.isLoaded)
            {
                bool activeSet = false;
                SafeCleanup(context, () => activeSet = SceneManager.SetActiveScene(targetScene));
                if (!activeSet)
                    context.CleanupFailures.Add(new InvalidOperationException(
                        "Could not restore a non-Bootstrap active scene before unloading the in-memory fixture."));
                if (context.Scene.IsValid() && context.Scene.isLoaded &&
                    context.Scene != targetScene)
                {
                    AsyncOperation unload = null;
                    SafeCleanup(context, () => unload = SceneManager.UnloadSceneAsync(context.Scene));
                    if (unload != null) yield return unload;
                }
            }
            // If the only previous scene was Bootstrap, keep this transient scene active until
            // ExitPlayMode; the Editor test runner restores its edit-time scene then.
        }

        private static void SafeCleanup(PrefixContext context, Action action)
        {
            try { action(); }
            catch (Exception exception) { context.CleanupFailures.Add(exception); }
        }

        private enum ActorKind
        {
            Slime = 0,
            Huesoguardia = 1
        }

        private sealed class PrefixContext
        {
            internal double OuterDeadline;
            internal Scene PreviousScene;
            internal Scene Scene;
            internal float PreviousCaptureDelta;
            internal float PreviousAudioVolume;
            internal bool PreviousAudioPause;
            internal bool RestoreAudioGlobals;
            internal InputSettings PreviousInputSettings;
            internal InputSettings.BackgroundBehavior PreviousBackgroundBehavior;
            internal InputSettings.EditorInputBehaviorInPlayMode PreviousEditorInputBehavior;
            internal bool RestoreInputSettings;
            internal Keyboard Keyboard;
            internal readonly HashSet<Key> PressedKeys = new HashSet<Key>();
            internal int OpenCallCount;
            internal string ExportReceiptPath;
            internal string ExportReceiptSha256;
            internal string ExportRevisionId;
            internal string ExportManifestSha256;
            internal F10V7DiagnosticOpeningReceipt Opening;
            internal F10DiagnosticSceneRunner Runner;
            internal ExpeditionGameplayComposition Composition;
            internal PlayerMotor2D Player;
            internal GameObject PlayerObject;
            internal string PrimaryPath;
            internal string OpeningPrimarySha256;
            internal byte[] OpeningPrimaryBytes;
            internal C1PlanExpectation C1Plan;
            internal int CurrentObservedWave;
            internal readonly Dictionary<ActorId, ActorObservation> Actors =
                new Dictionary<ActorId, ActorObservation>();
            internal PrimaryObservation C1Primary;
            internal string C1PrimarySha256;
            internal int C1GoldBefore;
            internal int C1RenownBefore;
            internal string[] C1ClaimsBefore;
            internal string[] C1PactsBefore;
            internal ExpeditionRoomCompletionSaveDataV7[] C1RoomResultsBefore;
            internal RewardExpectation ExpectedReward;
            internal byte[] SettledPrimaryBytes;
            internal string SettledPrimarySha256;
            internal readonly List<Exception> CleanupFailures = new List<Exception>();
        }

        [Serializable]
        private sealed class FreshExportReceiptFields
        {
            public string revisionId;
            public string bundleManifestSha256;
        }

        [Serializable]
        private sealed class PrimaryPinObservationEnvelope
        {
            public PrimaryPinObservationExpedition activeExpedition;
        }

        [Serializable]
        private sealed class PrimaryPinObservationExpedition
        {
            public PrimaryPinObservation encounterPlanPin;
        }

        [Serializable]
        private sealed class PrimaryPinObservation
        {
            public int schemaVersion;
            public string runId;
            public string catalogId;
            public int catalogRevision;
            public string catalogSha256;
            public string routeSha256;
            public string identityCodec;
            public PrimaryPinBindingObservation[] bindings;
            public PrimaryPinEntryObservation entry;
        }

        [Serializable]
        private sealed class PrimaryPinBindingObservation
        {
            public string nodeId;
            public int generationVersion;
            public string templateId;
            public string roomInstanceId;
            public string mode;
            public string encounterId;
            public int definitionRevision;
            public string definitionSha256;
            public string variantId;
            public string[] contextPactIds = Array.Empty<string>();
            public int calendarOrdinal;
            public string resolvedPlanSha256;
        }

        [Serializable]
        private sealed class PrimaryPinEntryObservation
        {
            public string nodeId;
            public string resolvedPlanSha256;
        }

        private sealed class C1PlanExpectation
        {
            internal C1PlanExpectation(ResolvedEncounterPlanV1 plan, IReadOnlyList<PlannedWave> waves)
            {
                Plan = plan;
                Waves = waves;
                SpawnCount = waves.Sum(wave => wave.Spawns.Count);
            }
            internal ResolvedEncounterPlanV1 Plan { get; }
            internal IReadOnlyList<PlannedWave> Waves { get; }
            internal int SpawnCount { get; }
        }

        private sealed class PlannedWave
        {
            internal readonly List<PlannedSpawn> Spawns = new List<PlannedSpawn>();
        }

        private sealed class PlannedSpawn
        {
            internal PlannedSpawn(string localSpawnId, string identityKey, string enemyId, ActorKind kind)
            {
                LocalSpawnId = localSpawnId;
                IdentityKey = identityKey;
                EnemyId = enemyId;
                Kind = kind;
            }
            internal string LocalSpawnId { get; }
            internal string IdentityKey { get; }
            internal string EnemyId { get; }
            internal ActorKind Kind { get; }
        }

        private sealed class ActorObservation
        {
            internal ActorObservation(ActorId actorId, ActorKind kind, int waveNumber,
                Slime2D slime = null, Huesoguardia2D boneguard = null)
            {
                ActorId = actorId;
                Kind = kind;
                WaveNumber = waveNumber;
                Slime = slime;
                Boneguard = boneguard;
            }
            internal ActorId ActorId { get; }
            internal ActorKind Kind { get; }
            internal int WaveNumber { get; }
            internal Slime2D Slime { get; }
            internal Huesoguardia2D Boneguard { get; }
            internal Action<ActorId> SlimeHandler;
            internal Action<ActorId> BoneguardHandler;
            internal int DefeatedEventCount;
            internal ActorId DefeatedEventActorId;
            internal bool EventObservedDead;
            internal int EventHealth = int.MaxValue;
            internal int EventMeleeImpactCount;
            internal bool PolledDead;
            internal int MeleeImpactCount;
        }

        private sealed class RewardExpectation
        {
            internal RewardExpectation(int goldDelta, int renownDelta, string[] claimIds)
            {
                GoldDelta = goldDelta;
                RenownDelta = renownDelta;
                ClaimIds = claimIds;
            }
            internal int GoldDelta { get; }
            internal int RenownDelta { get; }
            internal string[] ClaimIds { get; }
        }

        private sealed class PrimaryObservation
        {
            internal PrimaryObservation(string path, byte[] bytes, string json, string sha256)
            {
                Path = path;
                Bytes = bytes;
                Json = json;
                Sha256 = sha256;
            }
            internal string Path { get; }
            internal byte[] Bytes { get; }
            internal string Json { get; }
            internal string Sha256 { get; }
            internal ProfileSaveEnvelopeV7 Envelope { get; set; }
        }
    }
}
#endif
