#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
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
using Luckbound.Gameplay.Inventory;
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
    /// Integrated E1 pickup, same-store reopen, physical exit and Guardian-entry reopen acceptance.
    /// The accepted fresh prefix is privately reused; every gameplay change comes from the owned
    /// virtual keyboard and real room physics.
    /// </summary>
    public sealed class F10V7ExplorationAcceptanceTests
    {
        private const string FreshExportReceiptRelativePath =
            "Logs/F10V7DiagnosticOpening-20261120/linux-v7-export-receipt.json";
        private const string TutorialNodeId = "sample.tutorial";
        private const string C1NodeId = "sample.patio.combat";
        private const string E1NodeId = "sample.patio.exploration";
        private const string GuardianNodeId = "sample.patio.guardian";
        private const string C1TemplateId = "room.patio.c1";
        private const string E1TemplateId = "room.patio.e1";
        private const int OuterBudgetMilliseconds = 300000;
        private const int PrefixWorkBudgetMilliseconds = 168000;
        private const int CleanupReserveMilliseconds = 22000;
        private const int E1WorkBudgetMilliseconds = 110000;
        private const int StalledFrameLimit = 600;
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        private const string ExpectedV6IncompatibleProfileError =
            "The profile was created by a newer or unsupported save format; it was preserved.";

        [UnityTest]
        [Timeout(OuterBudgetMilliseconds)]
        public IEnumerator FreshPrefixCollectsCacheOnceReopensE1AndAdvancesGuardianOnce()
        {
            // Enter before creating any Unity fixture: EditMode's no-save bootstrap path is required.
            double testStartRealtime = Time.realtimeSinceStartupAsDouble;
            yield return new EnterPlayMode();

            var context = new PrefixContext();
            context.TestStartedRealtime = testStartRealtime;
            var failureMessages = new List<string>();
            var bodyStack = new Stack<IEnumerator>();
            bodyStack.Push(RunAcceptance(context));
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

        private static IEnumerator RunAcceptance(PrefixContext context)
        {
            context.TotalDeadline = context.TestStartedRealtime +
                (OuterBudgetMilliseconds - CleanupReserveMilliseconds) / 1000d;
            context.OuterDeadline = Math.Min(context.TotalDeadline,
                Time.realtimeSinceStartupAsDouble + PrefixWorkBudgetMilliseconds / 1000d);

            Stopwatch prefixClock = Stopwatch.StartNew();
            yield return RunPrefix(context);
            prefixClock.Stop();
            context.PrefixElapsedSeconds = prefixClock.Elapsed.TotalSeconds;
            TestContext.WriteLine("Reused exact prefix scope: the R37 accepted fresh export/Tutorial/physical C1 payment/E1 activation and 120 genuinely yielded idle frames; input geometry, attack cadence, rewards, primary assertions, and protected-state checks are copied unchanged from F10V7PrefixAcceptanceTests. Prefix wall=" +
                context.PrefixElapsedSeconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + "s.");

            context.OuterDeadline = Math.Min(context.TotalDeadline,
                Time.realtimeSinceStartupAsDouble + E1WorkBudgetMilliseconds / 1000d);
            yield return RunE1ReopenSequence(context);
        }

        private static IEnumerator RunPrefix(PrefixContext context)
        {
            Stopwatch prefixPhaseClock = Stopwatch.StartNew();
            Assert.That(Application.isPlaying, Is.True, "The test must have entered Play Mode before creating fixtures.");
            Assert.That(ApplicationBootstrapper.Instance, Is.Null,
                "The V7 opener requires an isolated Editor process with no existing App owner.");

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
                "The verified V7 opener exceeded its 45 s stage subdeadline or the 168 s prefix work deadline.");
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

            TracePrefixPhase("opening-complete", prefixPhaseClock, context);
            yield return CompleteTutorial(context);
            TracePrefixPhase("tutorial-complete", prefixPhaseClock, context);
            AssertNode(context, C1NodeId, "Tutorial physical interaction");
            AssertPlayerIdentity(context);
            AssertActiveRoom(context, C1NodeId, C1TemplateId);
            CaptureC1PrePaymentBaseline(context);
            yield return ClearC1WithRealInput(context);
            TracePrefixPhase("c1-input-complete", prefixPhaseClock, context);
            yield return WaitForE1PaymentSettlement(context);
            TracePrefixPhase("e1-payment-settled", prefixPhaseClock, context);

            AssertNode(context, E1NodeId, "Normal C1 payment and E1 activation");
            AssertPlayerIdentity(context);
            AssertActiveRoom(context, E1NodeId, E1TemplateId);
            AssertE1DurablePayment(context);
            PrimaryObservation settledPrimary = ReadPrimary(context);
            context.SettledPrimaryBytes = (byte[])settledPrimary.Bytes.Clone();
            context.SettledPrimarySha256 = settledPrimary.Sha256;

            ScopeActorAbsenceAtE1(context);
            TracePrefixPhase("e1-idle-start", prefixPhaseClock, context);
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
            TracePrefixPhase("e1-idle-end", prefixPhaseClock, context);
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

        private static void TracePrefixPhase(string phase, Stopwatch clock, PrefixContext context)
        {
            TestContext.WriteLine("V7 prefix timing: phase=" + phase +
                "; wall=" + clock.Elapsed.TotalSeconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) +
                "s; remaining=" + (context.OuterDeadline - Time.realtimeSinceStartupAsDouble)
                    .ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + "s.");
        }

        private static IEnumerator RunE1ReopenSequence(PrefixContext context)
        {
            Stopwatch totalClock = Stopwatch.StartNew();
            AssertNode(context, E1NodeId, "E1 extension baseline");
            AssertE1DurablePayment(context);
            context.E1BaselinePrimary = ReadPrimary(context);
            context.E1RawEntryCheckpoint = context.E1BaselinePrimary.Envelope.activeExpedition.roomEntryCheckpointJson;
            context.E1ProfileJson = JsonUtility.ToJson(context.E1BaselinePrimary.Envelope.profile);
            Assert.That(string.IsNullOrWhiteSpace(context.E1RawEntryCheckpoint), Is.False,
                "The E1 entry checkpoint must already be durable before the optional cache is collected.");

            ExpeditionEncounterRewardResolution policy = ResolveE1RewardPolicy(context);
            context.CacheReward = policy.ExplorationCacheReward;
            context.E1RoomPayout = policy.RoomPayout;
            Assert.That(context.CacheReward, Is.Not.Null);
            Assert.That(context.CacheReward.CacheKey, Is.EqualTo(ExplorationGoldCachePickup2D.F10MarkerId));
            Assert.That(context.CacheReward.Gold, Is.GreaterThan(0));
            Assert.That(context.E1RoomPayout.Gold, Is.Zero);
            Assert.That(context.E1RoomPayout.Renown, Is.EqualTo(3));

            RoomLifetimeScope initialScope = context.Composition.RoomTransitions.ActiveScope;
            RoomPositionMarker2D cacheMarker = RequireMarker(initialScope,
                ExplorationGoldCachePickup2D.F10MarkerId, "treasure");
            ExplorationGoldCachePickup2D pickup = RequireActiveCachePickup(initialScope);
            Vector3 measuredCachePosition = cacheMarker.transform.position;
            context.FirstApp = context.Opening.App;
            context.FirstRunner = context.Runner;
            context.FirstPlayer = context.Player;
            context.CacheContactCount = 0;
            context.RevisitContactCount = 0;
            context.ListeningForRevisit = false;
            AttachCacheContactObserver(context, pickup);

            Stopwatch cacheClock = Stopwatch.StartNew();
            yield return MoveWithRealInputTimed(context, measuredCachePosition,
                () => context.CacheContactCount > 0, 14d, 840, "E1 cache pickup");
            cacheClock.Stop();
            Assert.That(context.CacheContactCount, Is.EqualTo(1),
                "The exact room-owned cache must emit one contact from ordinary physics after A/D movement.");
            AssertObservedCacheContact(context, initialScope, cacheMarker, pickup, context.FirstPlayer);
            TestContext.WriteLine("E1 physical cache contact wall=" +
                cacheClock.Elapsed.TotalSeconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) +
                "s; frame=" + context.LastCacheContact.CapturedFrame +
                "; fixedTime=" + context.LastCacheContact.CapturedFixedTime.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) +
                "; marker=" + measuredCachePosition + "; policyGold=" + context.CacheReward.Gold +
                "; grant=" + context.CacheReward.GoldGrantId + ".");

            Stopwatch cacheCommitClock = Stopwatch.StartNew();
            double cacheCommitDeadline = Math.Min(context.OuterDeadline,
                Time.realtimeSinceStartupAsDouble + 10d);
            for (int frame = 0; frame < 600 && Time.realtimeSinceStartupAsDouble < cacheCommitDeadline &&
                !IsCachePaymentPublished(context); frame++)
            {
                yield return null;
                AssertNode(context, E1NodeId, "physical cache commit");
                AssertHealthyComposition(context);
                if (!context.Runner.IsV7ExplorationOperationInFlight &&
                    !context.Runner.HasPendingV7ExplorationOperation &&
                    !string.IsNullOrEmpty(context.Runner.V7ExplorationError))
                    break;
            }
            cacheCommitClock.Stop();
            Assert.That(IsCachePaymentPublished(context), Is.True,
                "The exact physical cache contact did not settle: inFlight=" +
                context.Runner.IsV7ExplorationOperationInFlight + "; pending=" +
                context.Runner.HasPendingV7ExplorationOperation + "; error=" +
                context.Runner.V7ExplorationError + "; elapsed=" +
                cacheCommitClock.Elapsed.TotalSeconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + "s.");

            context.CachePrimary = ReadPrimary(context);
            AssertE1CachePayment(context, context.E1BaselinePrimary, context.CachePrimary);
            TestContext.WriteLine("E1 cache save wall=" +
                cacheCommitClock.Elapsed.TotalSeconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) +
                "s; sequence=" + context.E1BaselinePrimary.Envelope.sequence + "->" +
                context.CachePrimary.Envelope.sequence + "; transaction=" + context.CacheTransactionId +
                "; full transaction count=" + ParseInventory(context.CachePrimary).transactions.Length + ".");

            Dictionary<string, byte[]> beforeE1ReopenStore = CaptureStoreSnapshot(context.Opening);
            F10V7DiagnosticOpeningReceipt firstOpening = context.Opening;
            ApplicationBootstrapper firstApp = context.Opening.App;
            F10DiagnosticSceneRunner firstRunner = context.Runner;
            PlayerMotor2D firstPlayer = context.Player;
            yield return DestroyOwnedRuntimeForReopen(context, "after E1 cache payment");
            ConfigureInputAudioForNewSession(context);

            Stopwatch e1ReopenClock = Stopwatch.StartNew();
            LogAssert.Expect(LogType.Error, ExpectedV6IncompatibleProfileError);
            Task<F10V7DiagnosticOpeningReceipt> e1ReopenTask = F10V7DiagnosticOpening.ReopenAndStartAsync(
                firstOpening, context.ExportRevisionId, context.ExportManifestSha256);
            double e1ReopenDeadline = Math.Min(context.OuterDeadline,
                Time.realtimeSinceStartupAsDouble + 22d);
            for (int frame = 0; frame < 1320 && !e1ReopenTask.IsCompleted &&
                Time.realtimeSinceStartupAsDouble < e1ReopenDeadline; frame++)
                yield return null;
            e1ReopenClock.Stop();
            Assert.That(e1ReopenTask.IsCompleted, Is.True,
                "The same-store E1 reopen exceeded its bounded 22 s subdeadline; elapsed=" +
                e1ReopenClock.Elapsed.TotalSeconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + "s.");
            context.Opening = e1ReopenTask.GetAwaiter().GetResult();
            BindCurrentRuntime(context, context.Opening);
            Assert.That(ReferenceEquals(context.Opening.Store, firstOpening.Store), Is.True,
                "E1 reopen must use the exact FileSaveStore instance from the prior opening receipt.");
            Assert.That(context.Opening.StoreDirectory, Is.EqualTo(firstOpening.StoreDirectory));
            Assert.That(ReferenceEquals(context.Opening.App, firstApp), Is.False);
            Assert.That(ReferenceEquals(context.Runner, firstRunner), Is.False);
            Assert.That(ReferenceEquals(context.Player, firstPlayer), Is.False,
                "A reopened actor must be a new runtime object.");
            Assert.That(context.Opening.Run.RunId, Is.EqualTo(firstOpening.Run.RunId));
            AssertStoreSnapshotEqual(beforeE1ReopenStore, CaptureStoreSnapshot(context.Opening),
                "E1 reopen SafeOpen and composition startup");
            AssertPrimaryUnchangedAfterReopen(context, context.CachePrimary, E1NodeId,
                "same-store E1 reopen");
            TestContext.WriteLine("E1 reopen wall=" +
                e1ReopenClock.Elapsed.TotalSeconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) +
                "s; primary sequence=" + context.CachePrimary.Envelope.sequence +
                "; primarySha256=" + context.CachePrimary.Sha256 + ".");

            RoomLifetimeScope reopenedScope = context.Composition.RoomTransitions.ActiveScope;
            RoomPositionMarker2D reopenedCacheMarker = RequireMarker(reopenedScope,
                ExplorationGoldCachePickup2D.F10MarkerId, "treasure");
            ExplorationGoldCachePickup2D[] reopenedPickups = reopenedScope
                .GetComponentsInChildren<ExplorationGoldCachePickup2D>(true)
                .Where(item => item != null).ToArray();
            Assert.That(reopenedPickups.Length, Is.LessThanOrEqualTo(1),
                "A claimed cache must not be duplicated during real same-room reopening.");
            context.ListeningForRevisit = true;
            if (reopenedPickups.Length == 1 && reopenedPickups[0].isActiveAndEnabled)
                AttachCacheContactObserver(context, reopenedPickups[0]);
            Vector3 reopenedCachePosition = reopenedCacheMarker.transform.position;

            Stopwatch revisitClock = Stopwatch.StartNew();
            yield return MoveWithRealInputTimed(context, reopenedCachePosition,
                () => HasReachedWorldPoint(context.Player, reopenedCachePosition),
                9d, 540, "real E1 cache revisit after reopen");
            int revisitFrames = 0;
            double revisitStabilityDeadline = Math.Min(context.OuterDeadline,
                Time.realtimeSinceStartupAsDouble + 1.5d);
            for (int frame = 0; frame < 90 && Time.realtimeSinceStartupAsDouble < revisitStabilityDeadline; frame++)
            {
                yield return null;
                revisitFrames++;
                AssertNode(context, E1NodeId, "claimed cache revisit stability");
                AssertHealthyComposition(context);
            }
            revisitClock.Stop();
            Assert.That(revisitFrames, Is.EqualTo(90),
                "The claimed-cache revisit must yield all 90 bounded observation frames.");
            Assert.That(context.RevisitContactCount, Is.LessThanOrEqualTo(1));
            AssertPrimaryUnchangedAfterReopen(context, context.CachePrimary, E1NodeId,
                "real revisit of the already claimed cache");
            AssertStoreSnapshotEqual(beforeE1ReopenStore, CaptureStoreSnapshot(context.Opening),
                "same-room cache revisit");
            UnsubscribeCacheContactObserver(context);
            TestContext.WriteLine("E1 cache revisit wall=" +
                revisitClock.Elapsed.TotalSeconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) +
                "s; actualContactEvents=" + context.RevisitContactCount +
                "; stableFrames=" + revisitFrames + "; primarySequence=" +
                context.CachePrimary.Envelope.sequence + ".");

            ExpeditionRouteNode e1Node = context.Opening.Run.Route.Nodes.Single(node =>
                string.Equals(node.NodeId, E1NodeId, StringComparison.Ordinal));
            RoomPositionMarker2D exitMarker = RequireMarker(reopenedScope, "exit.trigger", "exit_trigger");
            Vector3 measuredExitPosition = exitMarker.transform.position;
            Stopwatch exitClock = Stopwatch.StartNew();
            yield return MoveWithRealInputTimed(context, measuredExitPosition,
                () => string.Equals(CurrentNode(context), GuardianNodeId,
                        StringComparison.Ordinal) ||
                    context.Runner.HasPendingV7ExplorationOperation ||
                    (!context.Runner.IsV7ExplorationOperationInFlight &&
                     !string.IsNullOrEmpty(context.Runner.V7ExplorationError)),
                20d, 1200, "ordinary E1 exit movement");
            double exitSettlementDeadline = Math.Min(context.OuterDeadline,
                Time.realtimeSinceStartupAsDouble + 4d);
            for (int frame = 0; frame < 240 && Time.realtimeSinceStartupAsDouble < exitSettlementDeadline &&
                context.Runner.IsV7ExplorationOperationInFlight; frame++)
            {
                yield return null;
                AssertHealthyComposition(context);
            }
            exitClock.Stop();
            Assert.That(CurrentNode(context), Is.EqualTo(GuardianNodeId),
                "Ordinary movement did not produce a genuine durable E1-to-Guardian handoff; inFlight=" +
                context.Runner.IsV7ExplorationOperationInFlight + "; pending=" +
                context.Runner.HasPendingV7ExplorationOperation + "; error=" +
                context.Runner.V7ExplorationError + "; exit=" + measuredExitPosition + ".");
            Assert.That(context.Runner.IsV7ExplorationOperationInFlight, Is.False);
            Assert.That(context.Runner.HasPendingV7ExplorationOperation, Is.False);
            Assert.That(context.Runner.V7ExplorationError, Is.Empty);
            AssertNoPendingPublicMutation(context.Opening.App, context.Runner);

            context.ExitPrimary = ReadPrimary(context);
            AssertE1AdvanceToGuardian(context, context.CachePrimary, context.ExitPrimary,
                policy, e1Node);
            TestContext.WriteLine("Physical E1 exit and durable Guardian activation wall=" +
                exitClock.Elapsed.TotalSeconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) +
                "s; measuredExit=" + measuredExitPosition + "; sequence=" +
                context.CachePrimary.Envelope.sequence + "->" + context.ExitPrimary.Envelope.sequence +
                "; roomRenown=" + context.E1RoomPayout.Renown + "; cacheGoldUnchanged=" +
                context.CacheReward.Gold + ".");

            Dictionary<string, byte[]> beforeGuardianReopenStore = CaptureStoreSnapshot(context.Opening);
            F10V7DiagnosticOpeningReceipt guardianOpening = context.Opening;
            ApplicationBootstrapper guardianApp = context.Opening.App;
            F10DiagnosticSceneRunner guardianRunner = context.Runner;
            PlayerMotor2D guardianPlayer = context.Player;
            yield return DestroyOwnedRuntimeForReopen(context, "after E1-to-Guardian payment");
            ConfigureInputAudioForNewSession(context);

            Stopwatch guardianReopenClock = Stopwatch.StartNew();
            LogAssert.Expect(LogType.Error, ExpectedV6IncompatibleProfileError);
            Task<F10V7DiagnosticOpeningReceipt> guardianReopenTask = F10V7DiagnosticOpening.ReopenAndStartAsync(
                guardianOpening, context.ExportRevisionId, context.ExportManifestSha256);
            double guardianReopenDeadline = Math.Min(context.OuterDeadline,
                Time.realtimeSinceStartupAsDouble + 22d);
            for (int frame = 0; frame < 1320 && !guardianReopenTask.IsCompleted &&
                Time.realtimeSinceStartupAsDouble < guardianReopenDeadline; frame++)
                yield return null;
            guardianReopenClock.Stop();
            Assert.That(guardianReopenTask.IsCompleted, Is.True,
                "The durable Guardian-entry reopen exceeded its bounded 22 s subdeadline; elapsed=" +
                guardianReopenClock.Elapsed.TotalSeconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + "s.");
            context.Opening = guardianReopenTask.GetAwaiter().GetResult();
            BindCurrentRuntime(context, context.Opening);
            Assert.That(ReferenceEquals(context.Opening.Store, guardianOpening.Store), Is.True);
            Assert.That(context.Opening.StoreDirectory, Is.EqualTo(guardianOpening.StoreDirectory));
            Assert.That(ReferenceEquals(context.Opening.App, guardianApp), Is.False);
            Assert.That(ReferenceEquals(context.Runner, guardianRunner), Is.False);
            Assert.That(ReferenceEquals(context.Player, guardianPlayer), Is.False);
            Assert.That(context.Opening.Run.RunId, Is.EqualTo(guardianOpening.Run.RunId));
            AssertStoreSnapshotEqual(beforeGuardianReopenStore, CaptureStoreSnapshot(context.Opening),
                "Guardian SafeOpen and composition startup");
            AssertPrimaryUnchangedAfterReopen(context, context.ExitPrimary,
                GuardianNodeId, "durable Guardian-entry reopen");

            int guardianStableFrames = 0;
            Stopwatch guardianStableClock = Stopwatch.StartNew();
            double guardianStableDeadline = Math.Min(context.OuterDeadline,
                Time.realtimeSinceStartupAsDouble + 2d);
            for (int frame = 0; frame < 30 && Time.realtimeSinceStartupAsDouble < guardianStableDeadline; frame++)
            {
                yield return null;
                guardianStableFrames++;
                AssertNode(context, GuardianNodeId,
                    "reopened Guardian entry stability");
                AssertHealthyComposition(context);
                Assert.That(context.Runner.IsV7ExplorationOperationInFlight, Is.False);
                Assert.That(context.Runner.HasPendingV7ExplorationOperation, Is.False);
                Assert.That(context.Runner.V7ExplorationError, Is.Empty);
            }
            guardianStableClock.Stop();
            Assert.That(guardianStableFrames, Is.EqualTo(30),
                "The reopened Guardian entry observation must yield all 30 bounded frames.");
            AssertPrimaryUnchangedAfterReopen(context, context.ExitPrimary,
                GuardianNodeId, "stable reopened Guardian entry");
            AssertStoreSnapshotEqual(beforeGuardianReopenStore, CaptureStoreSnapshot(context.Opening),
                "stable Guardian-entry observation");

            totalClock.Stop();
            Assert.That(totalClock.Elapsed.TotalSeconds, Is.LessThanOrEqualTo(E1WorkBudgetMilliseconds / 1000d),
                "The E1 contact/reopen/exit/reopen extension exceeded its 110 s wall budget.");
            Assert.That(Time.realtimeSinceStartupAsDouble, Is.LessThan(context.TotalDeadline),
                "The new acceptance must preserve its 22 s nominal cleanup/entry reserve.");
            TestContext.WriteLine("Guardian reopen wall=" +
                guardianReopenClock.Elapsed.TotalSeconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) +
                "s; stableObservationWall=" + guardianStableClock.Elapsed.TotalSeconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) +
                "s; stableFrames=" + guardianStableFrames + "; primarySequence=" +
                context.ExitPrimary.Envelope.sequence + "; e1ExtensionTotalWall=" +
                totalClock.Elapsed.TotalSeconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + "s.");
            TestContext.WriteLine("E1 exploration acceptance complete: cache contact was physical, cache policy claim/transaction were retained once through reopen/revisit, E1 paid only its room Renown once, and V7 resumed at the Guardian entry without combat or settlement.");
        }

        private static ExpeditionEncounterRewardResolution ResolveE1RewardPolicy(PrefixContext context)
        {
            ExpeditionRunConfiguration run = context.Opening.App.ActiveRun;
            ExpeditionSaveData save = context.Opening.App.ActiveExpedition;
            Assert.That(run, Is.Not.Null);
            Assert.That(save, Is.Not.Null);
            Assert.That(save.pactIds, Is.Not.Null);
            ExpeditionRouteNode node = run.Route.Nodes.Single(candidate =>
                string.Equals(candidate.NodeId, E1NodeId, StringComparison.Ordinal));
            return ExpeditionEncounterRewardPolicy.Resolve(new ExpeditionEncounterRewardRequest(
                run.RunId, run.Seed, run.Route.GenerationVersion, node.NodeId,
                node.TemplateId, node.SectorId, node.Kind,
                Array.Empty<ExpeditionEncounterRewardSpawn>(),
                avaricePactActive: save.pactIds.Contains(PactIds.Avarice, StringComparer.Ordinal),
                vinculoPactActive: false, hasExplorationCache: true,
                explorationCacheKey: ExplorationGoldCachePickup2D.F10MarkerId));
        }

        private static RoomPositionMarker2D RequireMarker(RoomLifetimeScope scope,
            string markerId, string kind)
        {
            Assert.That(scope, Is.Not.Null);
            RoomPositionMarker2D[] matches = scope.GetComponentsInChildren<RoomPositionMarker2D>(true)
                .Where(marker => marker != null && string.Equals(marker.MarkerId, markerId, StringComparison.Ordinal))
                .ToArray();
            Assert.That(matches, Has.Length.EqualTo(1),
                "The exact live room must contain one measured marker " + markerId + ".");
            Assert.That(matches[0].isActiveAndEnabled, Is.True);
            Assert.That(matches[0].Kind, Is.EqualTo(kind));
            Assert.That(matches[0].transform.IsChildOf(scope.transform), Is.True);
            return matches[0];
        }

        private static ExplorationGoldCachePickup2D RequireActiveCachePickup(RoomLifetimeScope scope)
        {
            ExplorationGoldCachePickup2D[] pickups = scope.GetComponentsInChildren<ExplorationGoldCachePickup2D>(true)
                .Where(pickup => pickup != null).ToArray();
            Assert.That(pickups, Has.Length.EqualTo(1),
                "The fresh E1 owner must attach one real room-scoped cache sensor.");
            Assert.That(pickups[0].isActiveAndEnabled, Is.True);
            Assert.That(pickups[0].HasPendingContact, Is.False);
            return pickups[0];
        }

        private static void AttachCacheContactObserver(PrefixContext context,
            ExplorationGoldCachePickup2D pickup)
        {
            UnsubscribeCacheContactObserver(context);
            Assert.That(pickup, Is.Not.Null);
            context.CacheObserverPickup = pickup;
            context.CacheContactObserver = contact =>
            {
                if (contact == null || !ReferenceEquals(contact.Pickup, pickup)) return;
                context.LastCacheContact = contact;
                if (context.ListeningForRevisit) context.RevisitContactCount++;
                else context.CacheContactCount++;
            };
            pickup.ContactRequested += context.CacheContactObserver;
        }

        private static void UnsubscribeCacheContactObserver(PrefixContext context)
        {
            if (context == null) return;
            if (context.CacheObserverPickup != null && context.CacheContactObserver != null)
                context.CacheObserverPickup.ContactRequested -= context.CacheContactObserver;
            context.CacheObserverPickup = null;
            context.CacheContactObserver = null;
        }

        private static void AssertObservedCacheContact(PrefixContext context,
            RoomLifetimeScope scope, RoomPositionMarker2D marker,
            ExplorationGoldCachePickup2D pickup, PlayerMotor2D player)
        {
            ExplorationGoldCacheContact contact = context.LastCacheContact;
            Assert.That(contact, Is.Not.Null);
            Assert.That(ReferenceEquals(contact.Pickup, pickup), Is.True);
            Assert.That(ReferenceEquals(contact.Scope, scope), Is.True);
            Assert.That(ReferenceEquals(contact.Marker, marker), Is.True);
            Assert.That(ReferenceEquals(contact.Player, player), Is.True);
            Assert.That(contact.RoomInstanceId, Is.EqualTo(scope.RoomInstanceId));
            Assert.That(contact.CacheId, Is.EqualTo(ExplorationGoldCachePickup2D.F10MarkerId));
            Assert.That(contact.ActorId, Is.EqualTo(player.ActorId));
            Assert.That(contact.CapturedFrame, Is.GreaterThan(0));
            Assert.That(contact.CapturedFixedTime, Is.GreaterThanOrEqualTo(0d));
        }

        private static IEnumerator MoveWithRealInputTimed(PrefixContext context, Vector3 target,
            Func<bool> stopCondition, double timeoutSeconds, int maxFrames, string stage)
        {
            Stopwatch movementClock = Stopwatch.StartNew();
            try
            {
                yield return MoveWithRealInput(context, target, stopCondition,
                    timeoutSeconds, maxFrames, stage);
            }
            finally
            {
                movementClock.Stop();
                TestContext.WriteLine("Timed real-input stage=" + stage + "; wall=" +
                    movementClock.Elapsed.TotalSeconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + "s.");
            }
        }

        private static IEnumerator MoveWithRealInput(PrefixContext context, Vector3 target,
            Func<bool> stopCondition, double timeoutSeconds, int maxFrames, string stage)
        {
            Assert.That(context.Player, Is.Not.Null);
            Assert.That(stopCondition, Is.Not.Null);
            Vector3 initial = context.Player.transform.position;
            float minimumX = initial.x;
            float maximumX = initial.x;
            long lastTick = -1;
            long lastJumpTick = long.MinValue / 2;
            long jumpUntil = -1;
            int stuckTicks = 0;
            int movingFrames = 0;
            int jumpInputs = 0;
            int observedFrames = 0;
            float previousX = initial.x;
            double deadline = Math.Min(context.OuterDeadline,
                Time.realtimeSinceStartupAsDouble + timeoutSeconds);

            for (int frame = 0; frame < maxFrames && Time.realtimeSinceStartupAsDouble < deadline &&
                !stopCondition(); frame++)
            {
                yield return null;
                observedFrames++;
                if (stopCondition()) break;
                AssertHealthyComposition(context);
                Assert.That(context.Player.IsDead, Is.False, "The actor died during " + stage + ".");
                Vector3 position = context.Player.transform.position;
                minimumX = Mathf.Min(minimumX, position.x);
                maximumX = Mathf.Max(maximumX, position.x);

                long tick = context.Player.SimulationTick;
                if (tick == lastTick) continue;
                lastTick = tick;
                float deltaX = target.x - position.x;
                float moveX = Mathf.Abs(deltaX) > 0.45f ? (deltaX > 0f ? 1f : -1f) : 0f;
                stuckTicks = moveX != 0f && context.Player.IsGrounded &&
                    Mathf.Abs(position.x - previousX) < 0.02f ? stuckTicks + 1 : 0;
                previousX = position.x;

                bool shouldJump = context.Player.IsGrounded && tick - lastJumpTick >= 24 &&
                    (stuckTicks >= 5 ||
                     (Mathf.Abs(deltaX) < 4f && target.y > position.y + 0.85f) ||
                     (Mathf.Abs(deltaX) > 1f && tick - lastJumpTick >= 48));
                if (shouldJump)
                {
                    lastJumpTick = tick;
                    jumpUntil = tick + 7;
                    jumpInputs++;
                    stuckTicks = 0;
                }

                SetKey(context, Key.A, moveX < 0f);
                SetKey(context, Key.D, moveX > 0f);
                SetKey(context, Key.Space, tick < jumpUntil);
                if (context.Player.HasConsumedCommand &&
                    Mathf.Abs(context.Player.LastConsumedCommand.MoveX) > 0.1f)
                    movingFrames++;
            }

            ReleaseAll(context);
            TestContext.WriteLine("Real-input movement stage=" + stage + "; frames=" + observedFrames +
                "; tick=" + (context.Player == null ? -1 : context.Player.SimulationTick) +
                "; start=" + initial + "; end=" +
                (context.Player == null ? Vector3.positiveInfinity : context.Player.transform.position) +
                "; measuredTarget=" + target + "; xRange=" + minimumX + ".." + maximumX +
                "; consumedMoveFrames=" + movingFrames + "; jumpInputs=" + jumpInputs +
                "; stopObserved=" + stopCondition() + ".");
            Assert.That(observedFrames, Is.GreaterThan(0), stage + " must yield real Unity frames.");
            Assert.That(movingFrames, Is.GreaterThan(0), stage + " must consume real A/D input.");
            Assert.That((context.Player.transform.position - initial).sqrMagnitude, Is.GreaterThan(0.01f),
                stage + " must produce physical displacement through the room.");
            Assert.That(stopCondition(), Is.True,
                stage + " did not reach its observed stop condition before the bounded deadline. runnerError=" +
                context.Runner.LastError + "; V7 error=" + context.Runner.V7ExplorationError +
                "; inFlight=" + context.Runner.IsV7ExplorationOperationInFlight +
                "; pending=" + context.Runner.HasPendingV7ExplorationOperation + ".");
        }

        private static bool HasReachedWorldPoint(PlayerMotor2D player, Vector3 target)
        {
            return player != null && (player.transform.position - target).sqrMagnitude <= 2.25f;
        }

        private static void AssertE1CachePayment(PrefixContext context,
            PrimaryObservation before, PrimaryObservation after)
        {
            Assert.That(after.Envelope, Is.Not.Null);
            Assert.That(after.Envelope.sequence, Is.EqualTo(before.Envelope.sequence + 1),
                "The physical cache must produce one durable V7 sequence advancement.");
            Assert.That(after.Envelope.hasActiveExpedition, Is.True);
            ExpeditionSaveDataV7 oldState = before.Envelope.activeExpedition;
            ExpeditionSaveDataV7 saved = after.Envelope.activeExpedition;
            Assert.That(saved.runId, Is.EqualTo(oldState.runId));
            Assert.That(saved.seed, Is.EqualTo(oldState.seed));
            Assert.That(saved.currentNodeId, Is.EqualTo(E1NodeId));
            Assert.That(saved.roomEntryCheckpointJson, Is.EqualTo(context.E1RawEntryCheckpoint),
                "Cache collection must preserve the raw E1 rollback checkpoint byte-for-byte.");
            Assert.That(JsonUtility.ToJson(saved.encounterPlanPin), Is.EqualTo(JsonUtility.ToJson(oldState.encounterPlanPin)));
            Assert.That(JsonUtility.ToJson(after.Envelope.profile), Is.EqualTo(context.E1ProfileJson),
                "The permanent profile payload must survive cache collection exactly.");
            Assert.That(saved.accumulatedRenown, Is.EqualTo(oldState.accumulatedRenown));
            CollectionAssert.AreEqual(oldState.visitedNodeIds, saved.visitedNodeIds);
            CollectionAssert.AreEqual(oldState.completedRoomIds, saved.completedRoomIds);
            Assert.That(JsonUtility.ToJson(oldState.completedRoomResults),
                Is.EqualTo(JsonUtility.ToJson(saved.completedRoomResults)));

            string[] expectedClaims = (oldState.claimedRewardIds ?? Array.Empty<string>())
                .Concat(new[] { context.CacheReward.GoldGrantId }).OrderBy(id => id, StringComparer.Ordinal).ToArray();
            CollectionAssert.AreEqual(expectedClaims, saved.claimedRewardIds);
            AssertNoDuplicateClaims(saved.claimedRewardIds, "E1 cache grant");
            Assert.That((saved.claimedRewardIds ?? Array.Empty<string>()).Count(id =>
                string.Equals(id, context.CacheReward.GoldGrantId, StringComparison.Ordinal)), Is.EqualTo(1));

            ExpeditionInventorySnapshot beforeInventory = ParseInventory(before);
            ExpeditionInventorySnapshot afterInventory = ParseInventory(after);
            Assert.That(afterInventory.gold, Is.EqualTo(beforeInventory.gold + context.CacheReward.Gold));
            InventoryTransactionSnapshot[] newTransactions = afterInventory.transactions
                .Where(transaction => !beforeInventory.transactions.Any(prior =>
                    string.Equals(prior.transactionId, transaction.transactionId, StringComparison.Ordinal)))
                .ToArray();
            Assert.That(newTransactions, Has.Length.EqualTo(1),
                "One policy grant must create one deterministic inventory transaction.");
            InventoryTransactionSnapshot cacheTransaction = newTransactions[0];
            Assert.That(TransactionId.TryParse(cacheTransaction.transactionId, out TransactionId transactionId), Is.True);
            Assert.That(transactionId.IsValid, Is.True);
            Assert.That(cacheTransaction.status, Is.EqualTo((int)InventoryOperationStatus.Succeeded));
            Assert.That(cacheTransaction.itemId, Is.EqualTo("currency.gold"));
            Assert.That(string.IsNullOrWhiteSpace(cacheTransaction.signature), Is.False);
            context.CacheTransactionId = cacheTransaction.transactionId;

            ExpeditionInventorySnapshot expectedInventory = CloneInventory(beforeInventory);
            expectedInventory.gold = checked(beforeInventory.gold + context.CacheReward.Gold);
            expectedInventory.transactions = beforeInventory.transactions
                .Select(CloneInventoryTransaction).Concat(new[] { CloneInventoryTransaction(cacheTransaction) })
                .OrderBy(transaction => transaction.transactionId, StringComparer.Ordinal).ToArray();
            Assert.That(JsonUtility.ToJson(expectedInventory), Is.EqualTo(JsonUtility.ToJson(afterInventory)),
                "The cache may change only policy gold and its single accepted transaction in the complete inventory snapshot.");

            ExpeditionSaveDataV7 expectedState = CloneExpeditionV7(oldState);
            expectedState.currentHealth = saved.currentHealth;
            expectedState.maximumHealth = saved.maximumHealth;
            expectedState.currentEnergy = saved.currentEnergy;
            expectedState.maximumEnergy = saved.maximumEnergy;
            expectedState.healthPotionCharges = saved.healthPotionCharges;
            expectedState.inventorySnapshotJson = saved.inventorySnapshotJson;
            expectedState.claimedRewardIds = Copy(saved.claimedRewardIds);
            Assert.That(JsonUtility.ToJson(expectedState), Is.EqualTo(JsonUtility.ToJson(saved)),
                "Cache publication must preserve every E1 field except the single inventory grant, its claim, and real binder resources.");

            Assert.That(context.Runner.IsV7ExplorationOperationInFlight, Is.False);
            Assert.That(context.Runner.HasPendingV7ExplorationOperation, Is.False);
            Assert.That(context.Runner.V7ExplorationError, Is.Empty);
            AssertNoPendingPublicMutation(context.Opening.App, context.Runner);
            AssertAppMatchesPrimary(context, after, E1NodeId, E1TemplateId);
            AssertV6WriteFence(context.Opening.App);
        }

        private static void AssertE1AdvanceToGuardian(PrefixContext context,
            PrimaryObservation before, PrimaryObservation after,
            ExpeditionEncounterRewardResolution policy, ExpeditionRouteNode e1Node)
        {
            Assert.That(policy, Is.Not.Null);
            ExpeditionRoomCompletionPayout payout = policy.RoomPayout;
            Assert.That(payout.Gold, Is.Zero, "E1 exit cannot pay cache gold.");
            Assert.That(payout.Renown, Is.EqualTo(3));
            Assert.That(payout.RenownGrantId, Is.Not.Empty);
            Assert.That(after.Envelope.sequence, Is.EqualTo(before.Envelope.sequence + 1),
                "The real E1 exit must create exactly one durable V7 sequence advancement.");
            ExpeditionSaveDataV7 beforeState = before.Envelope.activeExpedition;
            ExpeditionSaveDataV7 saved = after.Envelope.activeExpedition;
            string e1RoomId = ExpeditionRoomIdentity.ForNode(context.Opening.Run.RunId, E1NodeId).ToString();
            string expectedResultId = "room-result.v1:" + e1RoomId;
            string guardianId = GuardianNodeId;
            string expectedResultJson = "{\"schema\":1,\"outcome\":\"cleared\",\"roomInstanceId\":\"" +
                e1RoomId + "\",\"sourceNodeId\":\"" + E1NodeId + "\",\"targetNodeId\":\"" +
                guardianId + "\",\"technicalPayment\":\"f10-room.v1\"}";

            Assert.That(saved.runId, Is.EqualTo(beforeState.runId));
            Assert.That(saved.currentNodeId, Is.EqualTo(guardianId));
            CollectionAssert.AreEqual(beforeState.completedRoomIds.Concat(new[] { E1NodeId }).ToArray(),
                saved.completedRoomIds, "The exit may complete exactly E1 once.");
            CollectionAssert.AreEqual(beforeState.visitedNodeIds.Concat(new[] { guardianId }).ToArray(),
                saved.visitedNodeIds, "The E1 exit must add exactly one Guardian visit.");
            Assert.That(saved.accumulatedRenown, Is.EqualTo(beforeState.accumulatedRenown + payout.Renown));
            CollectionAssert.AreEqual((beforeState.claimedRewardIds ?? Array.Empty<string>())
                .Concat(new[] { payout.RenownGrantId }).OrderBy(id => id, StringComparer.Ordinal).ToArray(), saved.claimedRewardIds,
                "Only E1's one room Renown claim may be added by exit.");
            AssertNoDuplicateClaims(saved.claimedRewardIds, "E1 room completion");
            Assert.That((saved.claimedRewardIds ?? Array.Empty<string>()).Count(id =>
                string.Equals(id, context.CacheReward.GoldGrantId, StringComparison.Ordinal)), Is.EqualTo(1),
                "The previously collected cache claim must remain exactly once.");
            Assert.That(saved.inventorySnapshotJson, Is.EqualTo(beforeState.inventorySnapshotJson),
                "E1 exit must preserve the complete cache inventory and transaction history.");
            Assert.That(ParseInventory(after).gold, Is.EqualTo(ParseInventory(before).gold));
            Assert.That(JsonUtility.ToJson(after.Envelope.profile), Is.EqualTo(context.E1ProfileJson));

            ExpeditionRoomCompletionSaveDataV7[] priorResults = beforeState.completedRoomResults ??
                Array.Empty<ExpeditionRoomCompletionSaveDataV7>();
            ExpeditionRoomCompletionSaveDataV7[] results = saved.completedRoomResults ??
                Array.Empty<ExpeditionRoomCompletionSaveDataV7>();
            Assert.That(results.Length, Is.EqualTo(priorResults.Length + 1));
            foreach (ExpeditionRoomCompletionSaveDataV7 prior in priorResults)
            {
                ExpeditionRoomCompletionSaveDataV7 retained = results.Single(result =>
                    string.Equals(result.roomNodeId, prior.roomNodeId, StringComparison.Ordinal));
                Assert.That(retained.resultId, Is.EqualTo(prior.resultId));
                Assert.That(retained.resultJson, Is.EqualTo(prior.resultJson));
            }
            ExpeditionRoomCompletionSaveDataV7 e1Result = results.Single(result =>
                string.Equals(result.roomNodeId, E1NodeId, StringComparison.Ordinal));
            Assert.That(e1Result.resultId, Is.EqualTo(expectedResultId));
            Assert.That(e1Result.resultJson, Is.EqualTo(expectedResultJson));

            EncounterPlanPinSaveDataV7 pin = saved.encounterPlanPin;
            Assert.That(pin, Is.Not.Null);
            Assert.That(pin.entry, Is.Not.Null);
            Assert.That(pin.entry.nodeId, Is.EqualTo(guardianId));
            EncounterPlanNodeBindingSaveDataV7 guardianBinding = pin.bindings.Single(binding =>
                string.Equals(binding.nodeId, guardianId, StringComparison.Ordinal));
            Assert.That(guardianBinding.templateId, Is.EqualTo("room.patio.guardian"));
            Assert.That(guardianBinding.roomInstanceId,
                Is.EqualTo(ExpeditionRoomIdentity.ForNode(context.Opening.Run.RunId, guardianId).ToString()));
            Assert.That(guardianBinding.resolvedPlanSha256, Is.EqualTo(pin.entry.resolvedPlanSha256));
            Assert.That(guardianBinding.encounterId, Is.EqualTo(F10V7DiagnosticCatalogBuilder.GuardianEncounterId));

            ExpeditionRoomCheckpointSaveDataV7 checkpoint = JsonUtility.FromJson<ExpeditionRoomCheckpointSaveDataV7>(
                saved.roomEntryCheckpointJson);
            Assert.That(checkpoint, Is.Not.Null);
            Assert.That(checkpoint.roomNodeId, Is.EqualTo(guardianId));
            Assert.That(checkpoint.encounterEntry, Is.Not.Null);
            Assert.That(checkpoint.encounterEntry.nodeId, Is.EqualTo(guardianId));
            Assert.That(checkpoint.encounterEntry.resolvedPlanSha256, Is.EqualTo(pin.entry.resolvedPlanSha256));
            Assert.That(checkpoint.currentHealth, Is.EqualTo(saved.currentHealth));
            Assert.That(checkpoint.maximumHealth, Is.EqualTo(saved.maximumHealth));
            Assert.That(checkpoint.currentEnergy, Is.EqualTo(saved.currentEnergy));
            Assert.That(checkpoint.maximumEnergy, Is.EqualTo(saved.maximumEnergy));
            Assert.That(checkpoint.healthPotionCharges, Is.EqualTo(saved.healthPotionCharges));
            Assert.That(checkpoint.inventorySnapshotJson, Is.EqualTo(saved.inventorySnapshotJson));
            var expectedCheckpoint = new ExpeditionRoomCheckpointSaveDataV7
            {
                roomNodeId = guardianId,
                inventorySnapshotJson = saved.inventorySnapshotJson,
                maximumHealth = saved.maximumHealth,
                currentHealth = saved.currentHealth,
                maximumEnergy = saved.maximumEnergy,
                currentEnergy = saved.currentEnergy,
                healthPotionCharges = saved.healthPotionCharges,
                accumulatedRenown = saved.accumulatedRenown,
                fortuneOfferBookSnapshot = saved.fortuneOfferBookSnapshot,
                pactIds = Copy(saved.pactIds),
                collectedItemIds = Copy(saved.collectedItemIds),
                claimedRewardIds = Copy(saved.claimedRewardIds),
                encounterEntry = JsonUtility.FromJson<EncounterPlanEntryReferenceSaveDataV7>(
                    JsonUtility.ToJson(pin.entry))
            };
            Assert.That(JsonUtility.ToJson(checkpoint), Is.EqualTo(JsonUtility.ToJson(expectedCheckpoint)),
                "The Guardian checkpoint must exactly mirror the admitted route, resources, inventory and claims.");

            ExpeditionSaveDataV7 expectedState = CloneExpeditionV7(beforeState);
            expectedState.currentNodeId = saved.currentNodeId;
            expectedState.visitedNodeIds = Copy(saved.visitedNodeIds);
            expectedState.completedRoomIds = Copy(saved.completedRoomIds);
            expectedState.completedRoomResults = (saved.completedRoomResults ??
                Array.Empty<ExpeditionRoomCompletionSaveDataV7>()).Select(CloneRoomResult).ToArray();
            expectedState.accumulatedRenown = saved.accumulatedRenown;
            expectedState.claimedRewardIds = Copy(saved.claimedRewardIds);
            expectedState.encounterPlanPin = saved.encounterPlanPin;
            expectedState.roomEntryCheckpointJson = saved.roomEntryCheckpointJson;
            expectedState.currentHealth = saved.currentHealth;
            expectedState.maximumHealth = saved.maximumHealth;
            expectedState.currentEnergy = saved.currentEnergy;
            expectedState.maximumEnergy = saved.maximumEnergy;
            expectedState.healthPotionCharges = saved.healthPotionCharges;
            Assert.That(JsonUtility.ToJson(expectedState), Is.EqualTo(JsonUtility.ToJson(saved)),
                "E1 advance may change only its exact room result/visit/payout/current pin/checkpoint and real binder resources.");

            Assert.That(saved.completedRoomIds.Count(id =>
                string.Equals(id, "sample.safe_extraction", StringComparison.Ordinal)), Is.Zero);
            Assert.That(saved.completedRoomResults.Any(result => result != null &&
                string.Equals(result.roomNodeId, "sample.safe_extraction", StringComparison.Ordinal)), Is.False);
            Assert.That((saved.claimedRewardIds ?? Array.Empty<string>()).Any(claim =>
                claim.IndexOf("settlement", StringComparison.OrdinalIgnoreCase) >= 0), Is.False);
            Assert.That(context.Opening.App.ActiveRun, Is.Not.Null,
                "The V7 acceptance stops with its active run at the Guardian entry.");
            Assert.That(context.Opening.App.ActiveExpedition.currentNodeId, Is.EqualTo(guardianId));
            Assert.That(context.Opening.App.Profile.processedSettlementRunIds.Contains(saved.runId,
                StringComparer.Ordinal), Is.False);
            Assert.That(context.Runner.IsV7ExplorationOperationInFlight, Is.False);
            Assert.That(context.Runner.HasPendingV7ExplorationOperation, Is.False);
            Assert.That(context.Runner.V7ExplorationError, Is.Empty);
            AssertNoPendingPublicMutation(context.Opening.App, context.Runner);
            AssertAppMatchesPrimary(context, after, guardianId, "room.patio.guardian");
            AssertV6WriteFence(context.Opening.App);
            RoomLifetimeScope guardianScope = context.Composition.RoomTransitions.ActiveScope;
            Assert.That(guardianScope.GetComponentsInChildren<CustodianBoss2D>(true)
                .Where(actor => actor != null), Is.Empty,
                "The route must stop at Guardian entry without starting its V6 combat coordinator.");
            Assert.That(e1Node, Is.Not.Null);
        }

        private static void AssertPrimaryUnchangedAfterReopen(PrefixContext context,
            PrimaryObservation expected, string expectedNodeId, string stage)
        {
            PrimaryObservation actual = ReadPrimary(context);
            CollectionAssert.AreEqual(expected.Bytes, actual.Bytes,
                "A reopen/revisit must preserve the full primary bytes during " + stage + ".");
            Assert.That(actual.Sha256, Is.EqualTo(expected.Sha256));
            AssertObservedV7Primary(context, actual, expectedNodeId);
            AssertV6WriteFence(context.Opening.App);
            AssertNoPendingPublicMutation(context.Opening.App, context.Runner);
            Assert.That(context.Runner.IsV7ExplorationOperationInFlight, Is.False);
            Assert.That(context.Runner.HasPendingV7ExplorationOperation, Is.False);
            Assert.That(context.Runner.V7ExplorationError, Is.Empty);
            AssertAppMatchesPrimary(context, actual, expectedNodeId,
                string.Equals(expectedNodeId, E1NodeId, StringComparison.Ordinal)
                    ? E1TemplateId
                    : "room.patio.guardian");
        }

        private static void AssertAppMatchesPrimary(PrefixContext context,
            PrimaryObservation primary, string nodeId, string templateId)
        {
            ApplicationBootstrapper app = context.Opening.App;
            ExpeditionRunConfiguration run = app.ActiveRun;
            ExpeditionSaveData live = app.ActiveExpedition;
            ExpeditionSaveDataV7 stored = primary.Envelope.activeExpedition;
            Assert.That(run, Is.Not.Null);
            Assert.That(live, Is.Not.Null);
            Assert.That(run.RunId.ToString(), Is.EqualTo(stored.runId));
            Assert.That(live.runId, Is.EqualTo(stored.runId));
            Assert.That(live.currentNodeId, Is.EqualTo(nodeId));
            Assert.That(stored.currentNodeId, Is.EqualTo(nodeId));
            Assert.That(run.Inventory.Gold, Is.EqualTo(ParseInventory(primary).gold));
            Assert.That(JsonUtility.ToJson(run.Inventory.CreateSnapshot()),
                Is.EqualTo(JsonUtility.ToJson(ParseInventory(primary))),
                "The App-published run must carry the full authenticated inventory including every transaction.");
            Assert.That(live.inventorySnapshotJson, Is.EqualTo(stored.inventorySnapshotJson));
            Assert.That(live.accumulatedRenown, Is.EqualTo(stored.accumulatedRenown));
            CollectionAssert.AreEqual(live.claimedRewardIds, stored.claimedRewardIds);
            CollectionAssert.AreEqual(live.visitedNodeIds, stored.visitedNodeIds);
            CollectionAssert.AreEqual(live.completedRoomIds, stored.completedRoomIds);
            Assert.That(live.currentHealth, Is.EqualTo(stored.currentHealth));
            Assert.That(live.maximumHealth, Is.EqualTo(stored.maximumHealth));
            Assert.That(live.currentEnergy, Is.EqualTo(stored.currentEnergy));
            Assert.That(live.maximumEnergy, Is.EqualTo(stored.maximumEnergy));
            Assert.That(live.healthPotionCharges, Is.EqualTo(stored.healthPotionCharges));
            Assert.That(context.Player.HealthPotionCharges, Is.EqualTo(live.healthPotionCharges));
            Assert.That(context.Player.CurrentHealth, Is.EqualTo(live.currentHealth));
            Assert.That(context.Player.CombatStats.MaximumHealth, Is.EqualTo(live.maximumHealth));
            Assert.That(context.Player.CurrentEnergy, Is.EqualTo(live.currentEnergy));
            Assert.That(context.Player.MaximumEnergy, Is.EqualTo(live.maximumEnergy));
            Assert.That(context.Composition.RoomTransitions.CurrentRoomId,
                Is.EqualTo(app.ActiveRoomInstanceId));
            AssertActiveRoom(context, nodeId, templateId);
            AssertPlayerIdentity(context);
        }

        private static ExpeditionInventorySnapshot ParseInventory(PrimaryObservation primary)
        {
            ExpeditionInventorySnapshot snapshot = JsonUtility.FromJson<ExpeditionInventorySnapshot>(
                primary.Envelope.activeExpedition.inventorySnapshotJson);
            Assert.That(snapshot, Is.Not.Null);
            Assert.That(snapshot.transactions, Is.Not.Null);
            return snapshot;
        }

        private static ExpeditionInventorySnapshot CloneInventory(ExpeditionInventorySnapshot value)
        {
            return JsonUtility.FromJson<ExpeditionInventorySnapshot>(JsonUtility.ToJson(value));
        }

        private static InventoryTransactionSnapshot CloneInventoryTransaction(
            InventoryTransactionSnapshot value)
        {
            return JsonUtility.FromJson<InventoryTransactionSnapshot>(JsonUtility.ToJson(value));
        }

        private static ExpeditionSaveDataV7 CloneExpeditionV7(ExpeditionSaveDataV7 value)
        {
            return JsonUtility.FromJson<ExpeditionSaveDataV7>(JsonUtility.ToJson(value));
        }

        private static bool IsCachePaymentPublished(PrefixContext context)
        {
            ApplicationBootstrapper app = context.Opening == null ? null : context.Opening.App;
            ExpeditionRunConfiguration run = app == null ? null : app.ActiveRun;
            ExpeditionSaveData save = app == null ? null : app.ActiveExpedition;
            if (app == null || run == null || save == null || context.CacheReward == null ||
                context.E1BaselinePrimary == null)
                return false;
            ExpeditionInventorySnapshot before = ParseInventory(context.E1BaselinePrimary);
            return run.RunId == context.Opening.Run.RunId &&
                run.Inventory.Gold == before.gold + context.CacheReward.Gold &&
                save.claimedRewardIds != null && save.claimedRewardIds.Count(id =>
                    string.Equals(id, context.CacheReward.GoldGrantId, StringComparison.Ordinal)) == 1 &&
                !context.Runner.IsV7ExplorationOperationInFlight &&
                !context.Runner.HasPendingV7ExplorationOperation;
        }

        private static void BindCurrentRuntime(PrefixContext context,
            F10V7DiagnosticOpeningReceipt opening)
        {
            Assert.That(opening, Is.Not.Null);
            Assert.That(opening.App, Is.Not.Null);
            Assert.That(ReferenceEquals(ApplicationBootstrapper.Instance, opening.App), Is.True);
            F10DiagnosticSceneRunner[] runners = FindLoadedRunners();
            Assert.That(runners, Has.Length.EqualTo(1));
            context.Opening = opening;
            context.Runner = runners[0];
            context.Composition = context.Runner.Composition;
            Assert.That(context.Runner.LastError, Is.Empty);
            Assert.That(context.Composition, Is.Not.Null);
            Assert.That(context.Composition.IsReady, Is.True);
            Assert.That(context.Composition.LastError, Is.Empty);
            context.Player = context.Composition.PlayerMotor;
            context.PlayerObject = context.Composition.PlayerObject;
            Assert.That(context.Player, Is.Not.Null);
            Assert.That(context.PlayerObject, Is.Not.Null);
            AssertPlayerIdentity(context);
            context.PrimaryPath = opening.Store.GetPrimaryPath(SaveDocument.Profile);
            AssertPrimaryPathInsideStore(context.PrimaryPath, opening.StoreDirectory);
        }

        private static IEnumerator DestroyOwnedRuntimeForReopen(PrefixContext context, string stage)
        {
            Stopwatch cleanupClock = Stopwatch.StartNew();
            double cleanupDeadline = Math.Min(context.OuterDeadline,
                Time.realtimeSinceStartupAsDouble + 4d);
            ApplicationBootstrapper app = context.Opening.App;
            F10DiagnosticSceneRunner runner = context.Runner;
            Assert.That(ReferenceEquals(ApplicationBootstrapper.Instance, app), Is.True);
            AssertNoPendingPublicMutation(app, runner);
            Assert.That(runner.IsV7ExplorationOperationInFlight, Is.False);
            Assert.That(runner.HasPendingV7ExplorationOperation, Is.False);
            UnsubscribeCacheContactObserver(context);
            ReleaseAll(context);
            yield return null;

            if (context.Keyboard != null && context.Keyboard.added)
                InputSystem.RemoveDevice(context.Keyboard);
            context.Keyboard = null;
            context.PressedKeys.Clear();
            RestoreInputAudioGlobals(context);

            if (runner != null) UnityEngine.Object.Destroy(runner.gameObject);
            // This is still the exact App owner from the receipt. The runner normally destroys
            // it on teardown; this ownership check covers a delayed OnDestroy ordering only.
            if (app != null && ReferenceEquals(ApplicationBootstrapper.Instance, app))
                UnityEngine.Object.Destroy(app.gameObject);

            for (int frame = 0; frame < 120 && Time.realtimeSinceStartupAsDouble < cleanupDeadline &&
                (ApplicationBootstrapper.Instance != null || FindLoadedRunners().Length != 0); frame++)
                yield return null;
            cleanupClock.Stop();
            TestContext.WriteLine("Owned runtime cleanup stage=" + stage + "; wall=" +
                cleanupClock.Elapsed.TotalSeconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) +
                "s; remainingToE1Deadline=" + Math.Max(0d,
                    context.OuterDeadline - Time.realtimeSinceStartupAsDouble).ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + "s.");
            Assert.That(ApplicationBootstrapper.Instance, Is.Null,
                "The prior App owner must complete OnDestroy before a new App is created.");
            Assert.That(FindLoadedRunners(), Is.Empty,
                "The prior runner and all owned composition actors must complete destruction before reopen.");
            Assert.That(context.Keyboard, Is.Null);
            Assert.That(context.RestoreInputSettings, Is.False);
            Assert.That(context.RestoreAudioGlobals, Is.False);
            Assert.That(Time.captureDeltaTime, Is.EqualTo(context.PreviousCaptureDelta));
            Assert.That(ApplicationBootstrapper.EditorSaveStoreFactoryForTests, Is.Null);
        }

        private static void RestoreInputAudioGlobals(PrefixContext context)
        {
            if (context.RestoreInputSettings && context.PreviousInputSettings != null)
            {
                context.PreviousInputSettings.backgroundBehavior = context.PreviousBackgroundBehavior;
                context.PreviousInputSettings.editorInputBehaviorInPlayMode =
                    context.PreviousEditorInputBehavior;
                context.RestoreInputSettings = false;
            }
            if (context.RestoreAudioGlobals)
            {
                AudioListener.volume = context.PreviousAudioVolume;
                AudioListener.pause = context.PreviousAudioPause;
                context.RestoreAudioGlobals = false;
            }
            Time.captureDeltaTime = context.PreviousCaptureDelta;
        }

        private static void ConfigureInputAudioForNewSession(PrefixContext context)
        {
            Assert.That(ApplicationBootstrapper.Instance, Is.Null);
            Assert.That(FindLoadedRunners(), Is.Empty);
            Assert.That(context.Keyboard, Is.Null);
            Assert.That(context.PreviousInputSettings, Is.Not.Null);
            context.RestoreInputSettings = true;
            context.PreviousInputSettings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            context.PreviousInputSettings.editorInputBehaviorInPlayMode =
                InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            context.RestoreAudioGlobals = true;
            AudioListener.volume = 0f;
            AudioListener.pause = true;
            Time.captureDeltaTime = 1f / 30f;
            context.Keyboard = InputSystem.AddDevice<Keyboard>();
            InputSystem.EnableDevice(context.Keyboard);
            Assert.That(context.Keyboard != null && context.Keyboard.added && context.Keyboard.enabled,
                Is.True, "A new test-owned virtual keyboard must be created after prior runtime cleanup.");
        }

        private static Dictionary<string, byte[]> CaptureStoreSnapshot(
            F10V7DiagnosticOpeningReceipt opening)
        {
            string directory = Path.GetFullPath(opening.StoreDirectory);
            Assert.That(Directory.Exists(directory), Is.True);
            var snapshot = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (string path in Directory.GetFileSystemEntries(directory))
            {
                FileAttributes attributes = File.GetAttributes(path);
                Assert.That((attributes & FileAttributes.ReparsePoint) != 0, Is.False,
                    "Diagnostic store snapshots reject reparse points.");
                Assert.That((attributes & FileAttributes.Directory) != 0, Is.False,
                    "Diagnostic stores cannot contain nested directories.");
                string name = Path.GetFileName(path);
                Assert.That(snapshot.ContainsKey(name), Is.False);
                snapshot.Add(name, File.ReadAllBytes(path));
            }
            Assert.That(snapshot.ContainsKey(FileSaveStore.ProfileFileName), Is.True);
            return snapshot;
        }

        private static void AssertStoreSnapshotEqual(Dictionary<string, byte[]> expected,
            Dictionary<string, byte[]> actual, string stage)
        {
            CollectionAssert.AreEquivalent(expected.Keys, actual.Keys,
                "The exact store file inventory changed during " + stage + ".");
            foreach (string name in expected.Keys)
                CollectionAssert.AreEqual(expected[name], actual[name],
                    "Existing store bytes changed during " + stage + ": " + name + ".");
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
            SafeCleanup(context, () => UnsubscribeCacheContactObserver(context));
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
            internal double TestStartedRealtime;
            internal double TotalDeadline;
            internal double PrefixElapsedSeconds;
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
            internal PrimaryObservation E1BaselinePrimary;
            internal PrimaryObservation CachePrimary;
            internal PrimaryObservation ExitPrimary;
            internal string E1RawEntryCheckpoint;
            internal string E1ProfileJson;
            internal string CacheTransactionId;
            internal ExpeditionExplorationCacheReward CacheReward;
            internal ExpeditionRoomCompletionPayout E1RoomPayout;
            internal ApplicationBootstrapper FirstApp;
            internal F10DiagnosticSceneRunner FirstRunner;
            internal PlayerMotor2D FirstPlayer;
            internal int CacheContactCount;
            internal int RevisitContactCount;
            internal bool ListeningForRevisit;
            internal ExplorationGoldCachePickup2D CacheObserverPickup;
            internal Action<ExplorationGoldCacheContact> CacheContactObserver;
            internal ExplorationGoldCacheContact LastCacheContact;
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
