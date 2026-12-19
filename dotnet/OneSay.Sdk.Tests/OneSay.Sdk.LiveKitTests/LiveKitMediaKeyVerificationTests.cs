#nullable enable

using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LiveKit;
using OneSay.Sdk.Control;
using DataPacketKind = LiveKit.Proto.DataPacketKind;
using EncryptionState = LiveKit.Proto.EncryptionState;
using OneSay.Sdk.Control.Generated;
using OneSay.Sdk.Rtc;

namespace OneSay.Sdk.LiveKitTests
{
    /// <summary>
    /// Verifies the media-key sink and event bridge against the io.livekit.livekit-sdk 2.1.1 signature mirror:
    /// Room.E2EEManager.KeyProvider.SetKey, E2EEManager.frameCryptors() / FrameCryptor.SetKeyIndex, and the
    /// Room events DataReceived, E2EeStateChanged, TrackSubscribed, LocalTrackPublished, Reconnected and Disconnected.
    /// </summary>
    public static class LiveKitMediaKeyVerificationTests
    {
        private const string LocalIdentity = "0123456789abcdef0123456789abcdef";
        private const string PeerA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        private const string PeerB = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        private const string ConnectionId = "conn_lk_keys";
        private const string RoomId = "room_lk_keys";

        public static async Task RunMediaKeyBridgeVerificationAsync()
        {
            var manager = new E2EEManager();
            var micCryptor = new FrameCryptor(LocalIdentity, "TR_mic", true, 0);
            var peerCryptor = new FrameCryptor(PeerA, "TR_peer", true, 0);
            manager.Cryptors.Add(micCryptor);
            manager.Cryptors.Add(peerCryptor);
            var room = new Room { LocalParticipant = new LocalParticipant(LocalIdentity), E2EEManager = manager };

            long peerGeneration = 0;
            int reads = 0;
            var delays = new List<TimeSpan>();
            var controller = new OneSayMediaKeyController(
                ConnectionId,
                RoomId,
                1,
                _ =>
                {
                    Interlocked.Increment(ref reads);
                    return Task.FromResult(Keys(Interlocked.Read(ref peerGeneration)));
                },
                new OneSayLiveKitMediaKeySink(room, keyInstallVerified: true),
                localIdentity: () => room.LocalParticipant?.Identity,
                delayAsync: (wait, token) =>
                {
                    lock (delays)
                    {
                        delays.Add(wait);
                    }
                    return new TaskCompletionSource<bool>().Task;
                });

            OneSayLiveKitMediaKeyBridge bridge = OneSayLiveKitMediaKeyBridge.Attach(room, controller);
            AssertTrue(ReferenceEquals(room, bridge.Room), "the bridge keeps the caller's Room");
            AssertTrue(room.DataReceivedHandlerCount == 1, "DataReceived subscribed");
            AssertTrue(room.E2eeStateChangedHandlerCount == 1, "E2EeStateChanged subscribed");
            AssertTrue(room.TrackSubscribedHandlerCount == 1, "TrackSubscribed subscribed");
            AssertTrue(room.LocalTrackPublishedHandlerCount == 1, "LocalTrackPublished subscribed");
            AssertTrue(room.ReconnectedHandlerCount == 1, "Reconnected subscribed");
            AssertTrue(room.DisconnectedHandlerCount == 1, "Disconnected subscribed");
            AssertTrue(room.ReconnectingHandlerCount == 0, "Reconnecting has no listener");

            // Join: receivers through KeyProvider.SetKey first, the sender last, then FrameCryptor.SetKeyIndex on the local cryptor only.
            await controller.RefreshAsync();
            AssertSequence(new[] { $"setKey:{PeerA}:0", $"setKey:{LocalIdentity}:2" }, manager.KeyProvider.Calls, "SetKey order");
            AssertTrue(manager.KeyProvider.KeyCopies.TrueForAll(k => k.Length == 32), "32-byte keys");
            AssertSequence(new[] { 2 }, micCryptor.SetKeyIndexCalls, "local cryptor activation");
            AssertTrue(peerCryptor.SetKeyIndexCalls.Count == 0, "a peer's cryptor is never re-indexed");

            // Rotation notices count only when the server sends them: no participant, reliable, exact topic.
            Interlocked.Exchange(ref peerGeneration, 1);
            byte[] notice = Encoding.UTF8.GetBytes(
                "{\"v\":1,\"room_id\":\"" + RoomId + "\",\"publisher_identity\":\"" + PeerA + "\",\"key_generation\":1,\"reason\":\"publisher_joined\"}");
            room.RaiseDataReceived(notice, new RemoteParticipant(PeerB), DataPacketKind.KindReliable, OneSayMediaKeyController.RotationTopic);
            room.RaiseDataReceived(notice, null, DataPacketKind.KindLossy, OneSayMediaKeyController.RotationTopic);
            room.RaiseDataReceived(notice, null, DataPacketKind.KindReliable, "chat");
            await Task.Delay(80);
            AssertTrue(Volatile.Read(ref reads) == 1, "peer, lossy or other-topic data never reads");
            room.RaiseDataReceived(notice, null, DataPacketKind.KindReliable, OneSayMediaKeyController.RotationTopic);
            await WaitForAsync(() => manager.KeyProvider.Calls.Contains($"setKey:{PeerA}:1"), "server notice installs the new generation");
            AssertTrue(Volatile.Read(ref reads) == 2, "one read per server notice");

            // A healthy E2EE state reads nothing; a known publisher's track reads nothing; an unknown one self-heals.
            room.RaiseE2eeStateChanged(room.LocalParticipant, EncryptionState.Ok);
            room.RaiseTrackSubscribed(new RemoteParticipant(PeerA));
            await Task.Delay(80);
            AssertTrue(Volatile.Read(ref reads) == 2, "Ok state and known publisher read nothing");
            room.RaiseTrackSubscribed(new RemoteParticipant(PeerB));
            await WaitForAsync(() => Volatile.Read(ref reads) == 3, "unknown publisher self-heal");
            await Task.Delay(80);

            // An encryption failure after a read without progress waits for the one-shot backoff.
            room.RaiseE2eeStateChanged(new RemoteParticipant(PeerB), EncryptionState.DecryptionFailed);
            await WaitForAsync(() => { lock (delays) { return delays.Count == 1; } }, "self-heal backoff");
            AssertTrue(delays[0] == TimeSpan.FromSeconds(1), "first backoff is 1 s");

            // A local track published later gets the active sender index on its new frame cryptor.
            var camCryptor = new FrameCryptor(LocalIdentity, "TR_cam", true, 0);
            manager.Cryptors.Add(camCryptor);
            room.RaiseLocalTrackPublished(room.LocalParticipant!);
            await WaitForAsync(() => camCryptor.SetKeyIndexCalls.Count == 1, "new local cryptor activation");
            AssertTrue(camCryptor.KeyIndex == 2, "new local cryptor uses the active sender index");

            // Reconnected reads at once.
            room.RaiseReconnected();
            await WaitForAsync(() => Volatile.Read(ref reads) == 4, "reconnect read");

            // Disconnected disposes the controller and detaches every handler.
            room.RaiseDisconnected();
            AssertTrue(controller.IsDisposed, "Disconnected disposes the controller");
            AssertTrue(room.DataReceivedHandlerCount == 0 && room.E2eeStateChangedHandlerCount == 0
                && room.TrackSubscribedHandlerCount == 0 && room.LocalTrackPublishedHandlerCount == 0
                && room.ReconnectedHandlerCount == 0 && room.DisconnectedHandlerCount == 0, "every handler is detached");
            bridge.Dispose();

            // No E2EE manager (Room connected without RoomOptions.E2EE): the join refresh fails closed.
            var plainRoom = new Room { LocalParticipant = new LocalParticipant(LocalIdentity) };
            using (var plain = new OneSayMediaKeyController(
                ConnectionId, RoomId, 1, _ => Task.FromResult(Keys(0)), new OneSayLiveKitMediaKeySink(plainRoom, keyInstallVerified: true)))
            {
                OneSayException error = await ExpectOneSayExceptionAsync(() => plain.RefreshAsync());
                AssertTrue(error.ErrorType == "sdk.rtc_encryption" && !error.Retryable, "missing E2EE manager is a non-retryable encryption error");
            }

            // An upstream key-provider failure is a non-retryable encryption error that names no key material.
            var failingManager = new E2EEManager();
            failingManager.KeyProvider.ThrowUnknownRequestType = true;
            var failingRoom = new Room { LocalParticipant = new LocalParticipant(LocalIdentity), E2EEManager = failingManager };
            using (var failing = new OneSayMediaKeyController(
                ConnectionId, RoomId, 1, _ => Task.FromResult(Keys(0)), new OneSayLiveKitMediaKeySink(failingRoom, keyInstallVerified: true)))
            {
                OneSayException error = await ExpectOneSayExceptionAsync(() => failing.RefreshAsync());
                AssertTrue(error.ErrorType == "sdk.rtc_encryption" && !error.Retryable, "upstream failure is a non-retryable encryption error");
                AssertTrue(error.InnerException?.Message.Contains("Unknown request type", StringComparison.Ordinal) == true, "the upstream error is kept as the cause");
            }
        }

        /// <summary>
        /// The public sink refuses explicitly while no verified LiveKit Unity version opens the gate: the join refresh
        /// fails closed with a non-retryable <c>sdk.rtc_encryption</c> error and no upstream E2EE API is ever called,
        /// even though the stub key provider would accept the key (no reliance on upstream's own throw).
        /// </summary>
        public static async Task RunDefaultSinkRefusesWithoutUpstreamCallsAsync()
        {
            AssertTrue(!OneSayLiveKitE2ee.IsSupported, "no verified LiveKit Unity version opens the E2EE gate in this build");

            var manager = new E2EEManager();
            manager.KeyProvider.ThrowUnknownRequestType = false;
            var micCryptor = new FrameCryptor(LocalIdentity, "TR_mic", true, 0);
            manager.Cryptors.Add(micCryptor);
            var room = new Room { LocalParticipant = new LocalParticipant(LocalIdentity), E2EEManager = manager };
            int reads = 0;
            using (var controller = new OneSayMediaKeyController(
                ConnectionId,
                RoomId,
                1,
                _ =>
                {
                    Interlocked.Increment(ref reads);
                    return Task.FromResult(Keys(0));
                },
                new OneSayLiveKitMediaKeySink(room)))
            {
                OneSayException error = await ExpectOneSayExceptionAsync(() => controller.RefreshAsync());
                AssertTrue(error.ErrorType == "sdk.rtc_encryption", "the default sink refuses with sdk.rtc_encryption");
                AssertTrue(!error.Retryable, "the refusal is not retryable");
                AssertTrue(error.Code == OneSayErrorCode.ResourceStateInvalid, "the refusal is resource_state_invalid");
                AssertTrue(error.InnerException is null, "the refusal is OneSay's own, not a mapped upstream error");
                AssertTrue(error.Message.Contains("io.livekit.livekit-sdk", StringComparison.Ordinal), "the refusal names the upstream package");
                AssertTrue(!error.Message.Contains(LocalIdentity, StringComparison.Ordinal) && !error.Message.Contains(PeerA, StringComparison.Ordinal),
                    "the refusal names no identity");
            }
            AssertTrue(manager.KeyProvider.Calls.Count == 0 && manager.KeyProvider.KeyCopies.Count == 0, "KeyProvider.SetKey is never called");
            AssertTrue(micCryptor.SetKeyIndexCalls.Count == 0, "FrameCryptor.SetKeyIndex is never called");

            // Direct sink calls refuse the same way, before touching the Room's E2EE manager.
            var sink = new OneSayLiveKitMediaKeySink(new Room { LocalParticipant = new LocalParticipant(LocalIdentity) });
            OneSayException install = await ExpectOneSayExceptionAsync(() => sink.InstallMediaKeyAsync(new byte[32], PeerA, 0));
            OneSayException activate = await ExpectOneSayExceptionAsync(() => sink.ActivateSenderKeyIndexAsync(0, LocalIdentity));
            AssertTrue(install.ErrorType == "sdk.rtc_encryption" && !install.Retryable && install.InnerException is null, "install refuses explicitly");
            AssertTrue(activate.ErrorType == "sdk.rtc_encryption" && !activate.Retryable && activate.InnerException is null, "activation refuses explicitly");

            // The gate itself.
            bool threw = false;
            try
            {
                OneSayLiveKitE2ee.EnsureSupported();
            }
            catch (OneSayException gate) when (gate.ErrorType == "sdk.rtc_encryption" && !gate.Retryable)
            {
                threw = true;
            }
            AssertTrue(threw, "EnsureSupported refuses with a non-retryable sdk.rtc_encryption error");
        }

        private static RTCMediaKeysResource Keys(long peerGeneration)
        {
            return new RTCMediaKeysResource(
                ConnectionId,
                1,
                "e2ee",
                "root-1",
                "2026-12-08T12:00:00Z",
                new[] { new RTCMediaKeyReceiver(PeerA, currentKey: Key(peerGeneration, 0x0A)) },
                keyModel: "generation",
                sender: new RTCMediaKeySender(LocalIdentity, currentKey: Key(2, 0x22)));
        }

        private static RTCMediaKeyGeneration Key(long generation, byte fill)
        {
            var bytes = new byte[32];
            for (int i = 0; i < bytes.Length; i++)
            {
                bytes[i] = fill;
            }
            return new RTCMediaKeyGeneration(generation, (int)(generation % 16), Convert.ToBase64String(bytes));
        }

        private static async Task<OneSayException> ExpectOneSayExceptionAsync(Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (OneSayException error)
            {
                return error;
            }
            throw new InvalidOperationException("Assertion failed: expected a OneSayException.");
        }

        private static async Task WaitForAsync(Func<bool> condition, string message)
        {
            for (int attempt = 0; attempt < 500; attempt++)
            {
                if (condition())
                {
                    return;
                }
                await Task.Delay(10);
            }
            throw new InvalidOperationException("Assertion failed: timed out waiting for " + message);
        }

        private static void AssertSequence<T>(IReadOnlyList<T> expected, IReadOnlyList<T> actual, string message)
        {
            bool equal = expected.Count == actual.Count;
            for (int i = 0; equal && i < expected.Count; i++)
            {
                equal = EqualityComparer<T>.Default.Equals(expected[i], actual[i]);
            }
            AssertTrue(equal, message);
        }

        private static void AssertTrue(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException("Assertion failed: " + message);
            }
        }
    }
}
