#nullable enable

using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OneSay.Sdk.Control;
using OneSay.Sdk.Control.Generated;
using OneSay.Sdk.Rtc;
using OneSay.Sdk.Samples.VoiceAgentStarter;

namespace OneSay.Sdk.Tests
{
    internal static class RtcTests
    {
        public static void Register(TestSuiteRunner runner)
        {
            runner.AddAsync("Rtc.TokenSourceGuestRotationClearSecretsAndZeroWallClockExp", TestGuestTokenSource);
            runner.AddAsync("Rtc.TokenSourceAuthenticated202Polling255ByteGuardAndDelegated", TestAuthenticatedTokenSource);
            runner.AddAsync("Rtc.TokenSourceDeviceZeroRegistryDigestAnd202Polling", TestDeviceTokenSource);
            runner.AddAsync("Rtc.ConsentStateMachineMonotonicAndNonIntrusiveBridge", TestConsentStateMachineAndBridge);
            runner.AddAsync("Rtc.TokenSourceLoneSurrogateAndInterruptedTransportOnClearSecrets", TestTokenSourceSurrogateAndInterruptedTransport);
            runner.AddAsync("Rtc.MediaKeysGenerationReceiversFirstSenderLastActivateAndIdempotent", TestMediaKeysGenerationOrder);
            runner.AddAsync("Rtc.MediaKeysFailClosedOnInvalidResponses", TestMediaKeysFailClosed);
            runner.AddAsync("Rtc.MediaKeysSingleFlightAndPendingNoticeTarget", TestMediaKeysSingleFlight);
            runner.AddAsync("Rtc.MediaKeysRotationNoticeStrictParsing", TestMediaKeysRotationNotices);
            runner.AddAsync("Rtc.MediaKeysLegacyEpochSenderCurrentLast", TestMediaKeysLegacyEpochs);
            runner.AddAsync("Rtc.MediaKeysOneShotBackoffAndFailedOnce", TestMediaKeysBackoff);
            runner.AddAsync("Rtc.MediaKeysSelfHealReconnectAndDispose", TestMediaKeysSelfHealAndDispose);
            runner.AddAsync("Rtc.MediaKeysServerOriginFilterAndConstants", TestMediaKeysServerOriginFilter);
            runner.AddAsync("Rtc.MediaKeysFromControlReadsGenerationKeys", TestMediaKeysFromControl);
            runner.AddAsync("Rtc.MediaKeysActivationFailureRetriesAndSinkExceptionsFailClosed", TestMediaKeysActivationFailureAndSinkErrors);
            runner.AddAsync("Rtc.CallDiagnosisExactRoomMatchAndLiveKitBridgeAndSample", TestCallDiagnosisAndBridge);
        }

        private static async Task TestGuestTokenSource()
        {
            string joinSecret = new string('J', 43);
            string rejoin1 = new string('R', 43);
            string rejoin2 = new string('S', 43);
            // JWT with ancient exp=1 (1970) proves SDK performs ZERO local wall-clock exp rejection (server-authoritative expiry).
            string ancientExpJwt = TestAssert.BuildSyntheticJwt(
                "{\"sub\":\"visitor_1\",\"exp\":1,\"attributes\":{\"onesay.consent.content_delivery\":\"denied\",\"onesay.consent.epoch\":\"1\"}}");

            int joinCall = 0;
            var lateGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var enteredThirdCall = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            var stub = new StubHttpTransport(async (req, ct) =>
            {
                TestAssert.False(req.Headers.ContainsKey("Authorization"), "Guest join must be anonymous");
                if (req.Url.EndsWith("/v1/agent-calls/join", StringComparison.Ordinal))
                {
                    joinCall++;
                    if (joinCall == 3)
                    {
                        enteredThirdCall.TrySetResult(true);
                        await lateGate.Task.ConfigureAwait(false);
                        // Even if a transport ignores CancellationToken and returns late, ClearSecrets MUST reject write-back!
                    }
                    string nextRejoin = joinCall == 1 ? rejoin1 : rejoin2;
                    string json = "{\"data\":{\"agent_call_link_id\":\"acl_1\",\"connection_id\":\"conn_g_" + joinCall + "\",\"room_id\":\"room_guest_1\",\"participant_id\":\"part_guest_1\",\"service_kind\":\"livekit\",\"connection_generation\":" + joinCall + ",\"state\":\"prepared\",\"expires_at\":\"2026-12-08T18:00:00Z\",\"connection_material\":{\"type\":\"livekit.v1\",\"server_url\":\"wss://realtime.onesay.com\",\"access_token\":\"" + ancientExpJwt + "\",\"expires_at\":\"2026-12-08T18:00:00Z\"},\"capabilities\":{\"audio\":true,\"data_packets\":true,\"data_tracks\":false,\"e2ee\":false},\"microphone_publication\":{\"publication_id\":\"pub_1\",\"binding_material\":{\"type\":\"livekit.v1\",\"bind_handle\":\"mic\",\"expires_at\":\"2026-12-08T18:00:00Z\"}},\"rejoin_secret\":\"" + nextRejoin + "\",\"content_consent_state\":\"denied\",\"content_consent_epoch\":1}}";
                    return new OneSayHttpResponse(200, null, Encoding.UTF8.GetBytes(json));
                }
                if (req.Url.EndsWith("/v1/agent-calls/visitor-consent/grant", StringComparison.Ordinal))
                {
                    return new OneSayHttpResponse(200, null, Encoding.UTF8.GetBytes(
                        "{\"data\":{\"visitor_content_consent_id\":\"vcc_1\",\"room_id\":\"room_guest_1\",\"purpose\":\"conversation\",\"state\":\"granted\",\"consent_epoch\":2,\"updated_at\":\"2026-12-08T18:00:00Z\"}}"));
                }
                return new OneSayHttpResponse(200, null, Encoding.UTF8.GetBytes(
                    "{\"data\":{\"visitor_content_consent_id\":\"vcc_1\",\"room_id\":\"room_guest_1\",\"purpose\":\"conversation\",\"state\":\"withdrawn\",\"consent_epoch\":2,\"updated_at\":\"2026-12-08T18:00:00Z\"}}"));
            });

            using (var source = OneSayTokenSource.CreateGuest(
                joinSecret: joinSecret,
                displayName: "Unity Guest",
                visitorContentConsent: new VisitorContentConsentDecisionInput("granted", "notice-v1"),
                transport: stub))
            {
                // First fetch includes initial consent and caches rejoin1.
                OneSayConnectionMaterial mat1 = await source.FetchAsync().ConfigureAwait(false);
                TestAssert.Equal("wss://realtime.onesay.com", mat1.ServerUrl);
                TestAssert.Equal(ancientExpJwt, mat1.ParticipantToken);
                TestAssert.True(source.HasCachedRejoinSecret);
                string firstBody = Encoding.UTF8.GetString(stub.CapturedRequests[0].Body!);
                TestAssert.True(firstBody.Contains("\"visitor_content_consent\"", StringComparison.Ordinal));
                TestAssert.False(firstBody.Contains("\"rejoin_secret\"", StringComparison.Ordinal));

                mat1.ClearToken();
                TestAssert.Equal(string.Empty, mat1.ParticipantToken);

                // Second fetch sends rotated rejoin1 and omits initial consent.
                OneSayConnectionMaterial mat2 = await source.FetchAsync().ConfigureAwait(false);
                TestAssert.Equal("room_guest_1", mat2.RoomName);
                string secondBody = Encoding.UTF8.GetString(stub.CapturedRequests[1].Body!);
                TestAssert.True(secondBody.Contains(rejoin1, StringComparison.Ordinal));
                TestAssert.False(secondBody.Contains("\"visitor_content_consent\"", StringComparison.Ordinal));

                // Third fetch in flight when ClearSecrets() fires: must reject late response and NEVER restore secrets!
                Task<OneSayConnectionMaterial> inFlight = source.FetchAsync();
                await enteredThirdCall.Task.ConfigureAwait(false);
                source.ClearSecrets();
                TestAssert.True(source.IsCleared);
                TestAssert.False(source.HasCachedRejoinSecret);
                TestAssert.Null(source.LastAdmission);

                lateGate.TrySetResult(true);
                OneSayException cancelledErr = await TestAssert.ThrowsAsync<OneSayException>(() => inFlight).ConfigureAwait(false);
                TestAssert.Equal("sdk.request_cancelled", cancelledErr.ErrorType);
                TestAssert.False(source.HasCachedRejoinSecret);
                TestAssert.Null(source.LastAdmission);

                // Subsequent FetchAsync after ClearSecrets fails closed.
                await TestAssert.ThrowsAsync<OneSayException>(() => source.FetchAsync()).ConfigureAwait(false);
            }

            // External caller CancellationToken must propagate OperationCanceledException (not OneSayException).
            var waitTransport = new StubHttpTransport(async (_, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
                return new OneSayHttpResponse(200);
            });
            using (var source = OneSayTokenSource.CreateGuest(joinSecret, "Guest", transport: waitTransport))
            using (var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50)))
            {
                await TestAssert.ThrowsAsync<OperationCanceledException>(() => source.FetchAsync(cancellationToken: cts.Token)).ConfigureAwait(false);
                TestAssert.False(source.IsCleared);
            }
        }

        private static async Task TestAuthenticatedTokenSource()
        {
            string jwt = TestAssert.BuildSyntheticJwt("{\"sub\":\"user_1\",\"exp\":1}");
            int attempt = 0;
            var sleepDelays = new List<TimeSpan>();

            var stub = new StubHttpTransport((req, _) =>
            {
                attempt++;
                if (attempt <= 2)
                {
                    return Task.FromResult(new OneSayHttpResponse(202, null, Encoding.UTF8.GetBytes(
                        "{\"data\":{\"room_id\":\"room_auth_1\",\"state\":\"preparing\",\"retry_after_ms\":12000}}")));
                }
                return Task.FromResult(new OneSayHttpResponse(200, null, Encoding.UTF8.GetBytes(
                    "{\"data\":{\"connection_id\":\"conn_auth_1\",\"room_id\":\"room_auth_1\",\"participant_id\":\"part_auth_1\",\"app_session_id\":\"appsess_auth_1\",\"service_kind\":\"livekit\",\"connection_generation\":1,\"state\":\"prepared\",\"expires_at\":\"2026-12-08T18:00:00Z\",\"connection_material\":{\"type\":\"livekit.v1\",\"server_url\":\"wss://realtime.onesay.com\",\"access_token\":\"" + jwt + "\",\"expires_at\":\"2026-12-08T18:00:00Z\"},\"capabilities\":{\"audio\":true,\"data_packets\":true,\"data_tracks\":false,\"e2ee\":false}}}")));
            });

            using (var control = new OneSayControlClient(bearerToken: "short_lived_auth_token", transport: stub))
            using (var source = OneSayTokenSource.CreateAuthenticated(
                control: control,
                roomId: "room_auth_1",
                appSessionId: "appsess_auth_1",
                idempotencyKey: "auth-base-key",
                sleepAsync: (delay, _) => { sleepDelays.Add(delay); return Task.CompletedTask; }))
            {
                OneSayConnectionMaterial mat = await source.FetchAsync().ConfigureAwait(false);
                TestAssert.Equal("conn_auth_1", mat.Admission?.ConnectionId);
                TestAssert.Equal(3, stub.CapturedRequests.Count);
                TestAssert.Equal("auth-base-key", stub.CapturedRequests[0].Headers[OneSaySpecMetadata.IdempotencyKeyHeader]);
                TestAssert.Equal("auth-base-key:ready-1", stub.CapturedRequests[1].Headers[OneSaySpecMetadata.IdempotencyKeyHeader]);
                TestAssert.Equal("auth-base-key:ready-2", stub.CapturedRequests[2].Headers[OneSaySpecMetadata.IdempotencyKeyHeader]);
                // Delay clamped from 12000ms to 5000ms.
                TestAssert.Equal(2, sleepDelays.Count);
                TestAssert.Equal(TimeSpan.FromMilliseconds(5000), sleepDelays[0]);
            }

            // 255-byte pre-check: 252-char base key cannot append ":ready-1" (260 bytes > 255).
            var prepOnlyStub = new StubHttpTransport((_, __) =>
                Task.FromResult(new OneSayHttpResponse(202, null, Encoding.UTF8.GetBytes(
                    "{\"data\":{\"room_id\":\"room_auth_1\",\"state\":\"preparing\",\"retry_after_ms\":200}}"))));

            using (var control = new OneSayControlClient(bearerToken: "short_lived_auth_token", transport: prepOnlyStub))
            using (var longKeySource = OneSayTokenSource.CreateAuthenticated(
                control: control,
                roomId: "room_auth_1",
                appSessionId: "appsess_auth_1",
                idempotencyKey: new string('k', 252),
                sleepAsync: (_, __) => Task.CompletedTask))
            {
                OneSayException err = await TestAssert.ThrowsAsync<OneSayException>(() => longKeySource.FetchAsync()).ConfigureAwait(false);
                TestAssert.Equal("sdk.rtc_room_preparing", err.ErrorType);
                TestAssert.True(err.Retryable);
            }

            // Delegated mode requires explicit idempotencyKey and refuses auto-retrying 202 with mutated keys.
            using (var control = new OneSayControlClient(bearerToken: "short_lived_auth_token", transport: prepOnlyStub))
            {
                using (var missingKey = OneSayTokenSource.CreateAuthenticated(
                    control: control,
                    roomId: "room_auth_1",
                    appSessionId: "appsess_auth_1",
                    delegationId: "dlg_1"))
                {
                    await TestAssert.ThrowsAsync<OneSayException>(() => missingKey.FetchAsync()).ConfigureAwait(false);
                }

                using (var delegated = OneSayTokenSource.CreateAuthenticated(
                    control: control,
                    roomId: "room_auth_1",
                    appSessionId: "appsess_auth_1",
                    delegationId: "dlg_1",
                    idempotencyKey: "consent-00000001"))
                {
                    OneSayException err = await TestAssert.ThrowsAsync<OneSayException>(() => delegated.FetchAsync()).ConfigureAwait(false);
                    TestAssert.Equal("sdk.rtc_room_preparing", err.ErrorType);
                }
            }
        }

        private static async Task TestDeviceTokenSource()
        {
            string jwt = TestAssert.BuildSyntheticJwt("{\"sub\":\"dev_1\",\"exp\":1}");
            int calls = 0;
            var stub = new StubHttpTransport((req, _) =>
            {
                TestAssert.False(req.Headers.ContainsKey(OneSaySpecMetadata.RegistryDigestHeader), "Device mode must never send OneSay-Registry-Digest");
                calls++;
                if (calls == 1)
                {
                    return Task.FromResult(new OneSayHttpResponse(202, null, Encoding.UTF8.GetBytes(
                        "{\"data\":{\"room_id\":\"room_dev_1\",\"state\":\"preparing\",\"retry_after_ms\":100}}")));
                }
                return Task.FromResult(new OneSayHttpResponse(200, null, Encoding.UTF8.GetBytes(
                    "{\"data\":{\"room_id\":\"room_dev_1\",\"app_session_id\":\"appsess_dev_1\",\"connection\":{\"connection_id\":\"conn_dev_1\",\"room_id\":\"room_dev_1\",\"participant_id\":\"part_dev_1\",\"app_session_id\":\"appsess_dev_1\",\"service_kind\":\"livekit\",\"connection_generation\":1,\"state\":\"active\",\"expires_at\":\"2026-12-08T18:00:00Z\",\"connection_material\":{\"type\":\"livekit.v1\",\"server_url\":\"wss://realtime.onesay.com\",\"access_token\":\"" + jwt + "\",\"expires_at\":\"2026-12-08T18:00:00Z\"},\"capabilities\":{\"audio\":true,\"data_packets\":true,\"data_tracks\":false,\"e2ee\":false}},\"publication\":{\"publication_id\":\"pub_dev_1\",\"signal_id\":\"sig_1\",\"room_id\":\"room_dev_1\",\"participant_id\":\"part_dev_1\",\"source_id\":\"src_1\",\"connection_id\":\"conn_dev_1\",\"connection_generation\":1,\"publication_generation\":1,\"profile\":\"audio\",\"media_direction\":\"publish\",\"desired_state\":\"active\",\"state\":\"active\",\"authority_expires_at\":\"2026-12-08T18:00:00Z\",\"binding_material\":{\"type\":\"livekit.v1\",\"bind_handle\":\"mic\",\"expires_at\":\"2026-12-08T18:00:00Z\"}}}}")));
            });

            using (var source = OneSayTokenSource.CreateDevice(
                deviceId: "dev_demo_1",
                deviceAccessTokenProvider: _ => Task.FromResult("short_lived_device_jwt"),
                idempotencyKey: "dev-key-base",
                transport: stub,
                sleepAsync: (_, __) => Task.CompletedTask))
            {
                OneSayConnectionMaterial mat = await source.FetchAsync().ConfigureAwait(false);
                TestAssert.Equal("room_dev_1", mat.RoomName);
                TestAssert.Equal("conn_dev_1", mat.Admission?.ConnectionId);
                TestAssert.Equal(2, stub.CapturedRequests.Count);
                TestAssert.Equal("dev-key-base", stub.CapturedRequests[0].Headers[OneSaySpecMetadata.IdempotencyKeyHeader]);
                TestAssert.Equal("dev-key-base:ready-1", stub.CapturedRequests[1].Headers[OneSaySpecMetadata.IdempotencyKeyHeader]);
            }
        }

        private static async Task TestConsentStateMachineAndBridge()
        {
            var machine = new OneSayConsentStateMachine();
            var notifications = new List<OneSayVisitorConsentSnapshot>();
            using (machine.Subscribe(s => notifications.Add(s)))
            {
                TestAssert.Equal(VisitorContentConsentState.Denied, machine.EffectiveState);
                TestAssert.Equal(0L, machine.EffectiveEpoch);

                // Epoch 1 granted -> accepted.
                TestAssert.True(machine.Apply(new OneSayVisitorConsentSnapshot(VisitorContentConsentState.Granted, 1)));
                // Same epoch denied -> rejected (same epoch only transitions toward Withdrawn).
                TestAssert.False(machine.Apply(new OneSayVisitorConsentSnapshot(VisitorContentConsentState.Denied, 1)));
                // Same epoch withdrawn -> accepted.
                TestAssert.True(machine.Apply(new OneSayVisitorConsentSnapshot(VisitorContentConsentState.Withdrawn, 1)));
                // Regressing to epoch 1 granted -> rejected.
                TestAssert.False(machine.Apply(new OneSayVisitorConsentSnapshot(VisitorContentConsentState.Granted, 1)));
                // Advancing to epoch 2 granted -> accepted.
                TestAssert.True(machine.Apply(new OneSayVisitorConsentSnapshot(VisitorContentConsentState.Granted, 2)));
                // Stale epoch 1 withdrawn -> rejected.
                TestAssert.False(machine.Apply(new OneSayVisitorConsentSnapshot(VisitorContentConsentState.Withdrawn, 1)));
            }
            TestAssert.Equal(3, notifications.Count);

            // Non-intrusive OneSayConsentBridge tests.
            var localEmptyId = new FakeConsentParticipant(string.Empty, new Dictionary<string, string>
            {
                [OneSayConsentAttributes.ContentDelivery] = "denied",
                [OneSayConsentAttributes.Epoch] = "1",
            });
            var remoteEmptyId = new FakeConsentParticipant(string.Empty, new Dictionary<string, string>
            {
                [OneSayConsentAttributes.ContentDelivery] = "granted",
                [OneSayConsentAttributes.Epoch] = "9",
            });

            // Empty identity remote participant MUST NEVER falsely match empty identity local participant!
            TestAssert.False(OneSayConsentBridge.IsLocalParticipant(localEmptyId, remoteEmptyId));
            TestAssert.True(OneSayConsentBridge.IsLocalParticipant(localEmptyId, localEmptyId));

            var local = new FakeConsentParticipant("visitor-1", new Dictionary<string, string>
            {
                [OneSayConsentAttributes.ContentDelivery] = "denied",
                [OneSayConsentAttributes.Epoch] = "1",
            });
            var roomAdapter = new FakeConsentRoomAdapter(local);

            string joinSecret = new string('K', 43);
            string rejoinSecret = new string('M', 43);
            string jwt = TestAssert.BuildSyntheticJwt("{\"sub\":\"visitor-1\"}");
            var stub = new StubHttpTransport((req, _) =>
            {
                if (req.Url.EndsWith("/v1/agent-calls/join", StringComparison.Ordinal))
                {
                    return Task.FromResult(new OneSayHttpResponse(200, null, Encoding.UTF8.GetBytes(
                        "{\"data\":{\"agent_call_link_id\":\"acl_1\",\"connection_id\":\"conn_1\",\"room_id\":\"room_1\",\"participant_id\":\"visitor-1\",\"service_kind\":\"livekit\",\"connection_generation\":1,\"state\":\"active\",\"expires_at\":\"2026-12-08T18:00:00Z\",\"connection_material\":{\"type\":\"livekit.v1\",\"server_url\":\"wss://realtime.onesay.com\",\"access_token\":\"" + jwt + "\",\"expires_at\":\"2026-12-08T18:00:00Z\"},\"capabilities\":{\"audio\":true,\"data_packets\":true,\"data_tracks\":false,\"e2ee\":false},\"microphone_publication\":{\"publication_id\":\"pub_1\",\"binding_material\":{\"type\":\"livekit.v1\",\"bind_handle\":\"mic\",\"expires_at\":\"2026-12-08T18:00:00Z\"}},\"rejoin_secret\":\"" + rejoinSecret + "\"}}")));
                }
                if (req.Url.EndsWith("/grant", StringComparison.Ordinal))
                {
                    return Task.FromResult(new OneSayHttpResponse(200, null, Encoding.UTF8.GetBytes(
                        "{\"data\":{\"visitor_content_consent_id\":\"vcc_1\",\"room_id\":\"room_1\",\"purpose\":\"conv\",\"state\":\"granted\",\"consent_epoch\":3,\"updated_at\":\"2026-12-08T18:00:00Z\"}}")));
                }
                return Task.FromResult(new OneSayHttpResponse(200, null, Encoding.UTF8.GetBytes(
                    "{\"data\":{\"visitor_content_consent_id\":\"vcc_1\",\"room_id\":\"room_1\",\"purpose\":\"conv\",\"state\":\"withdrawn\",\"consent_epoch\":3,\"updated_at\":\"2026-12-08T18:00:00Z\"}}")));
            });

            using (var tokenSource = OneSayTokenSource.CreateGuest(joinSecret, "Visitor", transport: stub))
            using (var bridge = new OneSayConsentBridge(roomAdapter, tokenSource: tokenSource))
            {
                await tokenSource.FetchAsync().ConfigureAwait(false);
                TestAssert.Equal(VisitorContentConsentState.Denied, bridge.StateMachine.EffectiveState);
                TestAssert.Equal(1L, bridge.StateMachine.EffectiveEpoch);

                // Partial attribute diff merges with full participant.Attributes.
                local.MutableAttributes[OneSayConsentAttributes.Epoch] = "2";
                roomAdapter.EmitAttributesChanged(local, new Dictionary<string, string>
                {
                    [OneSayConsentAttributes.ContentDelivery] = "granted",
                });
                TestAssert.Equal(VisitorContentConsentState.Granted, bridge.StateMachine.EffectiveState);
                TestAssert.Equal(2L, bridge.StateMachine.EffectiveEpoch);

                // Unrelated remote participant with empty identity ignored.
                roomAdapter.EmitAttributesChanged(remoteEmptyId, new Dictionary<string, string>
                {
                    [OneSayConsentAttributes.ContentDelivery] = "withdrawn",
                    [OneSayConsentAttributes.Epoch] = "99",
                });
                TestAssert.Equal(2L, bridge.StateMachine.EffectiveEpoch);

                // Reconnecting MUST have ZERO side effects (state unchanged, still subscribed).
                roomAdapter.EmitReconnecting();
                TestAssert.False(bridge.IsDetached);
                TestAssert.Equal(VisitorContentConsentState.Granted, bridge.StateMachine.EffectiveState);
                TestAssert.Equal(2L, bridge.StateMachine.EffectiveEpoch);

                // Reconnected syncs updated local attributes.
                local.MutableAttributes[OneSayConsentAttributes.ContentDelivery] = "withdrawn";
                roomAdapter.EmitReconnected();
                TestAssert.Equal(VisitorContentConsentState.Withdrawn, bridge.StateMachine.EffectiveState);

                // Direct seat Grant & Withdraw advance monotonic state machine.
                await bridge.GrantVisitorConsentAsync("v1").ConfigureAwait(false);
                TestAssert.Equal(VisitorContentConsentState.Granted, bridge.StateMachine.EffectiveState);
                TestAssert.Equal(3L, bridge.StateMachine.EffectiveEpoch);

                await bridge.WithdrawVisitorConsentAsync().ConfigureAwait(false);
                TestAssert.Equal(VisitorContentConsentState.Withdrawn, bridge.StateMachine.EffectiveState);
                TestAssert.Equal(3L, bridge.StateMachine.EffectiveEpoch);

                // NIT-5: Accept 19-digit signed 64-bit long.MaxValue epoch and reject overflow (9223372036854775808).
                OneSayVisitorConsentSnapshot? maxEpochSnap = OneSayVisitorConsentSnapshot.ParseAttributes(
                    new Dictionary<string, string>
                    {
                        [OneSayConsentAttributes.ContentDelivery] = "granted",
                        [OneSayConsentAttributes.Epoch] = "9223372036854775807",
                    });
                TestAssert.NotNull(maxEpochSnap);
                TestAssert.Equal(long.MaxValue, maxEpochSnap!.Epoch);
                TestAssert.Null(OneSayVisitorConsentSnapshot.ParseAttributes(
                    new Dictionary<string, string>
                    {
                        [OneSayConsentAttributes.ContentDelivery] = "granted",
                        [OneSayConsentAttributes.Epoch] = "9223372036854775808",
                    }));
            }
        }

        private static async Task TestTokenSourceSurrogateAndInterruptedTransport()
        {
            // NIT-3: Lone UTF-16 surrogate in guest joinSecret wraps EncoderFallbackException as OneSayException.InvalidInput.
            TestAssert.Throws<OneSayException>(() => OneSayTokenSource.CreateGuest("\uD800" + new string('A', 42), "Guest"));

            // P2-1: ClearSecrets() while transport throws non-OCE (e.g. IOException) surfaces sdk.request_cancelled.
            var ioStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var ioStub = new StubHttpTransport(async (_, ct) =>
            {
                ioStarted.TrySetResult(true);
                var wait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (ct.Register(() => wait.TrySetResult(true)))
                {
                    await wait.Task.ConfigureAwait(false);
                }
                throw new System.IO.IOException("Simulated aborted socket on ClearSecrets");
            });
            using (var ioSource = OneSayTokenSource.CreateGuest(new string('M', 43), "IO Guest", transport: ioStub))
            {
                Task<OneSayConnectionMaterial> fetchTask = ioSource.FetchAsync();
                await ioStarted.Task.ConfigureAwait(false);
                ioSource.ClearSecrets();
                OneSayException cancelled = await TestAssert.ThrowsAsync<OneSayException>(() => fetchTask).ConfigureAwait(false);
                TestAssert.Equal("sdk.request_cancelled", cancelled.ErrorType);
            }
        }

        private const string KeysConnectionId = "conn_keys_1";
        private const string KeysRoomId = "room_keys_1";
        private const long KeysGeneration = 3;
        private const string LocalIdentity = "0123456789abcdef0123456789abcdef";
        private const string PeerA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        private const string PeerB = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        private const string PeerC = "cccccccccccccccccccccccccccccccc";

        private static async Task TestMediaKeysGenerationOrder()
        {
            long peerAGeneration = 0;
            long senderGeneration = 2;
            var harness = new MediaKeyHarness(_ => GenerationKeys(
                new RTCMediaKeySender(LocalIdentity, currentKey: KeyAt(Interlocked.Read(ref senderGeneration), 0x22)),
                new[]
                {
                    new RTCMediaKeyReceiver(PeerA, currentKey: KeyAt(Interlocked.Read(ref peerAGeneration), 0x0A)),
                    new RTCMediaKeyReceiver(PeerB, publicationId: "pub_b", currentKey: KeyAt(5, 0x0B)),
                }));

            // Receivers first, sender last at gen % 16, then one activation of the sender's index.
            await harness.Controller.RefreshAsync().ConfigureAwait(false);
            TestAssert.SequenceEqual(
                new[] { $"install:{PeerA}:0", $"install:{PeerB}:5", $"install:{LocalIdentity}:2", $"activate:{LocalIdentity}:2" },
                harness.Sink.Events());
            IReadOnlyList<byte[]> copies = harness.Sink.Copies();
            TestAssert.Equal(3, copies.Count);
            byte[] expectedFills = { 0x0A, 0x0B, 0x22 };
            for (int i = 0; i < copies.Count; i++)
            {
                TestAssert.Equal(32, copies[i].Length);
                TestAssert.SequenceEqual(EnumerableByteFill(expectedFills[i], 32), copies[i]);
            }
            foreach (byte[] passed in harness.Sink.PassedBuffers())
            {
                TestAssert.SequenceEqual(new byte[32], passed, "decoded key buffers are zeroed after install");
            }
            TestAssert.Equal(2, harness.Controller.ActiveSenderKeyIndex);

            // The same generations install nothing.
            await harness.Controller.RefreshAsync().ConfigureAwait(false);
            TestAssert.Equal(4, harness.Sink.Events().Count);

            // A receiver bump installs that receiver and installs and activates the sender again.
            Interlocked.Exchange(ref peerAGeneration, 17);
            await harness.Controller.RefreshAsync().ConfigureAwait(false);
            TestAssert.SequenceEqual(
                new[] { $"install:{PeerA}:1", $"install:{LocalIdentity}:2", $"activate:{LocalIdentity}:2" },
                Tail(harness.Sink.Events(), 3));

            // A sender bump installs and activates only the sender.
            Interlocked.Exchange(ref senderGeneration, 3);
            await harness.Controller.RefreshAsync().ConfigureAwait(false);
            TestAssert.SequenceEqual(
                new[] { $"install:{LocalIdentity}:3", $"activate:{LocalIdentity}:3" },
                Tail(harness.Sink.Events(), 2));
            TestAssert.Equal(3, harness.Controller.ActiveSenderKeyIndex);

            // A local track published later gets the active sender index again.
            int before = harness.Sink.Events().Count;
            harness.Controller.OnLocalTrackPublished();
            await WaitForAsync(() => harness.Sink.Events().Count == before + 1, "re-activation on local track").ConfigureAwait(false);
            TestAssert.Equal($"activate:{LocalIdentity}:3", Tail(harness.Sink.Events(), 1)[0]);

            // No polling: nothing is scheduled and nothing is read after successful refreshes.
            await SettleAsync().ConfigureAwait(false);
            TestAssert.Equal(4, harness.Reads);
            TestAssert.Equal(0, harness.Delays().Count);
            TestAssert.Equal(0, harness.Failures().Count);
            harness.Controller.Dispose();
        }

        private static async Task TestMediaKeysFailClosed()
        {
            string legacyStart = "2026-12-08T12:00:00Z";
            string legacyEnd = "2026-12-08T12:00:30Z";
            var invalid = new List<KeyValuePair<string, RTCMediaKeysResource>>
            {
                new KeyValuePair<string, RTCMediaKeysResource>("receiver with only keys", GenerationKeys(
                    new RTCMediaKeySender(LocalIdentity, currentKey: KeyAt(1, 0x21)),
                    new[] { new RTCMediaKeyReceiver(PeerA, keys: new[] { new RTCMediaKeyEntry(0, 0, legacyStart, legacyEnd, KeyBase64(0x01)) }) })),
                new KeyValuePair<string, RTCMediaKeysResource>("sender with only keys", GenerationKeys(
                    new RTCMediaKeySender(LocalIdentity, keys: new[] { new RTCMediaKeyEntry(0, 0, legacyStart, legacyEnd, KeyBase64(0x01)) }),
                    new[] { new RTCMediaKeyReceiver(PeerA, currentKey: KeyAt(0, 0x0A)) })),
                new KeyValuePair<string, RTCMediaKeysResource>("no key at all", GenerationKeys(
                    null,
                    new[] { new RTCMediaKeyReceiver(PeerA) })),
                new KeyValuePair<string, RTCMediaKeysResource>("key_index != gen % 16 after a valid receiver", GenerationKeys(
                    null,
                    new[]
                    {
                        new RTCMediaKeyReceiver(PeerA, currentKey: KeyAt(0, 0x0A)),
                        new RTCMediaKeyReceiver(PeerB, currentKey: new RTCMediaKeyGeneration(5, 4, KeyBase64(0x0B))),
                    })),
                new KeyValuePair<string, RTCMediaKeysResource>("unknown key_model", GenerationKeys(
                    null,
                    new[] { new RTCMediaKeyReceiver(PeerA, currentKey: KeyAt(0, 0x0A)) },
                    keyModel: "epoch")),
                new KeyValuePair<string, RTCMediaKeysResource>("duplicate receiver", GenerationKeys(
                    null,
                    new[]
                    {
                        new RTCMediaKeyReceiver(PeerA, currentKey: KeyAt(0, 0x0A)),
                        new RTCMediaKeyReceiver(PeerA, currentKey: KeyAt(1, 0x0B)),
                    })),
                new KeyValuePair<string, RTCMediaKeysResource>("sender collides with receiver", GenerationKeys(
                    new RTCMediaKeySender(PeerA, currentKey: KeyAt(1, 0x21)),
                    new[] { new RTCMediaKeyReceiver(PeerA, currentKey: KeyAt(0, 0x0A)) })),
                new KeyValuePair<string, RTCMediaKeysResource>("key decodes to 33 bytes", GenerationKeys(
                    null,
                    new[] { new RTCMediaKeyReceiver(PeerA, currentKey: new RTCMediaKeyGeneration(0, 0, Convert.ToBase64String(new byte[33]))) })),
                new KeyValuePair<string, RTCMediaKeysResource>("key is not base64", GenerationKeys(
                    null,
                    new[] { new RTCMediaKeyReceiver(PeerA, currentKey: new RTCMediaKeyGeneration(0, 0, new string('*', 44))) })),
                new KeyValuePair<string, RTCMediaKeysResource>("identity is not 32 lowercase hex", GenerationKeys(
                    null,
                    new[] { new RTCMediaKeyReceiver(PeerA.ToUpperInvariant(), currentKey: KeyAt(0, 0x0A)) })),
                new KeyValuePair<string, RTCMediaKeysResource>("negative generation", GenerationKeys(
                    null,
                    new[] { new RTCMediaKeyReceiver(PeerA, currentKey: new RTCMediaKeyGeneration(-16, 0, KeyBase64(0x0A))) })),
                new KeyValuePair<string, RTCMediaKeysResource>("generation above 2^53-1", GenerationKeys(
                    null,
                    new[] { new RTCMediaKeyReceiver(PeerA, currentKey: new RTCMediaKeyGeneration(9007199254740992, 0, KeyBase64(0x0A))) })),
                new KeyValuePair<string, RTCMediaKeysResource>("other connection", GenerationKeys(
                    null,
                    new[] { new RTCMediaKeyReceiver(PeerA, currentKey: KeyAt(0, 0x0A)) },
                    connectionId: "conn_other")),
                new KeyValuePair<string, RTCMediaKeysResource>("other connection generation", GenerationKeys(
                    null,
                    new[] { new RTCMediaKeyReceiver(PeerA, currentKey: KeyAt(0, 0x0A)) },
                    connectionGeneration: KeysGeneration + 1)),
                new KeyValuePair<string, RTCMediaKeysResource>("media encryption is not e2ee", GenerationKeys(
                    null,
                    new[] { new RTCMediaKeyReceiver(PeerA, currentKey: KeyAt(0, 0x0A)) },
                    mediaEncryption: "none")),
                new KeyValuePair<string, RTCMediaKeysResource>("issued_at without offset", GenerationKeys(
                    null,
                    new[] { new RTCMediaKeyReceiver(PeerA, currentKey: KeyAt(0, 0x0A)) },
                    issuedAt: "2026-12-08T12:00:00")),
                new KeyValuePair<string, RTCMediaKeysResource>("65 receivers", GenerationKeys(null, ManyReceivers(65))),
            };

            foreach (KeyValuePair<string, RTCMediaKeysResource> testCase in invalid)
            {
                RTCMediaKeysResource response = testCase.Value;
                var harness = new MediaKeyHarness(_ => response);
                OneSayException error = await TestAssert.ThrowsAsync<OneSayException>(
                    () => harness.Controller.RefreshAsync(),
                    testCase.Key).ConfigureAwait(false);
                TestAssert.Equal("sdk.rtc_encryption", error.ErrorType, testCase.Key);
                TestAssert.Equal("resource_state_invalid", error.RawCode, testCase.Key);
                TestAssert.False(error.Retryable, testCase.Key);
                TestAssert.Equal(0, harness.Sink.Events().Count, testCase.Key + ": zero installs");
                TestAssert.Null(harness.Controller.ActiveSenderKeyIndex, testCase.Key);
                harness.Controller.Dispose();
            }

            // 64 receivers are accepted.
            var bounded = new MediaKeyHarness(_ => GenerationKeys(null, ManyReceivers(64)));
            await bounded.Controller.RefreshAsync().ConfigureAwait(false);
            TestAssert.Equal(64, bounded.Sink.Events().Count);
            bounded.Controller.Dispose();
        }

        private static async Task TestMediaKeysSingleFlight()
        {
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            MediaKeyHarness harness = MediaKeyHarness.Gated(async read =>
            {
                await gate.Task.ConfigureAwait(false);
                return GenerationKeys(
                    new RTCMediaKeySender(LocalIdentity, currentKey: KeyAt(1, 0x21)),
                    new[] { new RTCMediaKeyReceiver(PeerA, currentKey: KeyAt(read == 1 ? 0 : 1, 0x0A)) });
            });

            Task first = harness.Controller.RefreshAsync();
            Task second = harness.Controller.RefreshAsync();
            TestAssert.Equal(1, harness.Reads, "concurrent refreshes share one read");

            // A notice during the read is kept as a pending target and read once afterwards.
            harness.Controller.OnRotationNotice(Notice(KeysRoomId, PeerA, "1"));
            TestAssert.Equal(1, harness.Reads);
            gate.TrySetResult(true);
            await first.ConfigureAwait(false);
            await second.ConfigureAwait(false);
            await WaitForAsync(() => harness.Sink.Events().Contains($"install:{PeerA}:1"), "pending notice target read").ConfigureAwait(false);
            await SettleAsync().ConfigureAwait(false);
            TestAssert.Equal(2, harness.Reads);
            harness.Controller.Dispose();
        }

        private static async Task TestMediaKeysRotationNotices()
        {
            long peerAGeneration = 0;
            var harness = new MediaKeyHarness(_ => GenerationKeys(
                new RTCMediaKeySender(LocalIdentity, currentKey: KeyAt(1, 0x21)),
                new[] { new RTCMediaKeyReceiver(PeerA, currentKey: KeyAt(Interlocked.Read(ref peerAGeneration), 0x0A)) }));
            await harness.Controller.RefreshAsync().ConfigureAwait(false);
            TestAssert.Equal(1, harness.Reads);

            // A valid notice with a newer generation reads exactly once.
            Interlocked.Exchange(ref peerAGeneration, 1);
            harness.Controller.OnRotationNotice(Notice(KeysRoomId, PeerA, "1"));
            await WaitForAsync(() => harness.Sink.Events().Contains($"install:{PeerA}:1"), "newer notice").ConfigureAwait(false);
            await SettleAsync().ConfigureAwait(false);
            TestAssert.Equal(2, harness.Reads);

            string valid = Encoding.UTF8.GetString(Notice(KeysRoomId, PeerA, "9"));
            var ignored = new List<byte[]>
            {
                Notice(KeysRoomId, PeerA, "1"),
                Notice(KeysRoomId, PeerA, "0"),
                Notice("room_other", PeerA, "9"),
                Notice(KeysRoomId, PeerA.ToUpperInvariant(), "9"),
                Notice(KeysRoomId, PeerA, "true"),
                Notice(KeysRoomId, PeerA, "9.0"),
                Notice(KeysRoomId, PeerA, "9e0"),
                Notice(KeysRoomId, PeerA, "\"9\""),
                Notice(KeysRoomId, PeerA, "-1"),
                Notice(KeysRoomId, PeerA, "9007199254740992"),
                Notice(KeysRoomId, PeerA, "{\"n\":9}"),
                Notice(KeysRoomId, PeerA, "9", reason: "rotated"),
                Notice(KeysRoomId, PeerA, "9", version: "2"),
                Notice(KeysRoomId, PeerA, "9", version: "\"1\""),
                Notice(KeysRoomId, PeerA, "9", version: "1.0"),
                Encoding.UTF8.GetBytes(valid.Substring(0, valid.Length - 1) + ",\"extra\":1}"),
                Encoding.UTF8.GetBytes(valid.Replace(",\"reason\":\"publisher_joined\"", string.Empty)),
                Encoding.UTF8.GetBytes("{\"v\":1," + valid.Substring(1)),
                Encoding.UTF8.GetBytes("{\"\\u0076\":1," + valid.Substring(1)),
                Encoding.UTF8.GetBytes(valid + "x"),
                Encoding.UTF8.GetBytes(valid + "{}"),
                Encoding.UTF8.GetBytes("[" + valid + "]"),
                Encoding.UTF8.GetBytes("{not json"),
                Encoding.UTF8.GetBytes(valid.PadRight(513)),
                Array.Empty<byte>(),
            };
            foreach (byte[] payload in ignored)
            {
                harness.Controller.OnRotationNotice(payload);
            }
            await SettleAsync().ConfigureAwait(false);
            TestAssert.Equal(2, harness.Reads, "invalid, stale or duplicate notices never read");

            // Exactly 512 bytes is accepted, and an unknown publisher's notice reads once.
            harness.Controller.OnRotationNotice(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Notice(KeysRoomId, PeerA, "2")).PadRight(512)));
            await WaitForAsync(() => harness.Reads == 3, "512-byte notice").ConfigureAwait(false);
            harness.Controller.OnRotationNotice(Notice(KeysRoomId, PeerC, "4", reason: "member_revoked"));
            await WaitForAsync(() => harness.Reads == 4, "unknown publisher notice").ConfigureAwait(false);
            await SettleAsync().ConfigureAwait(false);
            TestAssert.Equal(4, harness.Reads);
            TestAssert.Equal(0, harness.Failures().Count);
            harness.Controller.Dispose();

            // A subscribe-only connection ignores notices about its own identity.
            var subscribeOnly = new MediaKeyHarness(
                _ => GenerationKeys(null, new[] { new RTCMediaKeyReceiver(PeerA, currentKey: KeyAt(0, 0x0A)) }),
                localIdentity: () => LocalIdentity);
            await subscribeOnly.Controller.RefreshAsync().ConfigureAwait(false);
            subscribeOnly.Controller.OnRotationNotice(Notice(KeysRoomId, LocalIdentity, "7", reason: "permission_downgraded"));
            await SettleAsync().ConfigureAwait(false);
            TestAssert.Equal(1, subscribeOnly.Reads);
            subscribeOnly.Controller.OnRotationNotice(Notice(KeysRoomId, PeerB, "7"));
            await WaitForAsync(() => subscribeOnly.Reads == 2, "peer notice on subscribe-only connection").ConfigureAwait(false);
            subscribeOnly.Controller.Dispose();
        }

        private static async Task TestMediaKeysLegacyEpochs()
        {
            long issuedMs = new DateTimeOffset(2026, 12, 8, 12, 0, 10, TimeSpan.Zero).ToUnixTimeMilliseconds();
            long current = issuedMs / 30000;
            int currentIndex = (int)(current % 16);
            int nextIndex = (int)((current + 1) % 16);
            RTCMediaKeysResource Legacy(long windowMs, string? firstStartOverride = null, int entries = 2) => new RTCMediaKeysResource(
                KeysConnectionId,
                KeysGeneration,
                "e2ee",
                "root-1",
                Rfc3339(issuedMs),
                new[] { new RTCMediaKeyReceiver(PeerA, keys: LegacyEntries(current, 0x31, entries, firstStartOverride)) },
                keyModel: null,
                expiresAt: Rfc3339(issuedMs + windowMs),
                sender: new RTCMediaKeySender(LocalIdentity, keys: LegacyEntries(current, 0x41, entries, null)));

            var harness = new MediaKeyHarness(_ => Legacy(60000));
            await harness.Controller.RefreshAsync().ConfigureAwait(false);
            TestAssert.SequenceEqual(
                new[]
                {
                    $"install:{PeerA}:{currentIndex}",
                    $"install:{PeerA}:{nextIndex}",
                    $"install:{LocalIdentity}:{nextIndex}",
                    $"install:{LocalIdentity}:{currentIndex}",
                    $"activate:{LocalIdentity}:{currentIndex}",
                },
                harness.Sink.Events());
            TestAssert.Equal(currentIndex, harness.Controller.ActiveSenderKeyIndex);
            await harness.Controller.RefreshAsync().ConfigureAwait(false);
            TestAssert.Equal(5, harness.Sink.Events().Count, "installed epochs are not installed again");
            harness.Controller.Dispose();

            var invalid = new List<KeyValuePair<string, RTCMediaKeysResource>>
            {
                new KeyValuePair<string, RTCMediaKeysResource>("window above 60 s", Legacy(60001)),
                new KeyValuePair<string, RTCMediaKeysResource>("window not after issued_at", Legacy(0)),
                new KeyValuePair<string, RTCMediaKeysResource>("starts_at off the epoch grid", Legacy(60000, Rfc3339((current * 30000) + 1000))),
                new KeyValuePair<string, RTCMediaKeysResource>("three epochs", Legacy(60000, null, 3)),
            };
            foreach (KeyValuePair<string, RTCMediaKeysResource> testCase in invalid)
            {
                RTCMediaKeysResource response = testCase.Value;
                var rejected = new MediaKeyHarness(_ => response);
                OneSayException error = await TestAssert.ThrowsAsync<OneSayException>(
                    () => rejected.Controller.RefreshAsync(),
                    testCase.Key).ConfigureAwait(false);
                TestAssert.Equal("sdk.rtc_encryption", error.ErrorType, testCase.Key);
                TestAssert.Equal(0, rejected.Sink.Events().Count, testCase.Key);
                rejected.Controller.Dispose();
            }
        }

        private static async Task TestMediaKeysBackoff()
        {
            // A retryable failure retries after 1, 2, 4, 8 and 16 s (one one-shot delay at a time), then reports once.
            var harness = new MediaKeyHarness(_ => throw new OneSayException(
                OneSayErrorCode.RateLimited,
                "busy",
                httpStatus: 429,
                retryable: true));
            await TestAssert.ThrowsAsync<OneSayException>(() => harness.Controller.RefreshAsync()).ConfigureAwait(false);
            TestAssert.Equal(0, harness.Delays().Count, "a failed join refresh raises and schedules nothing");

            harness.Controller.OnReconnected();
            for (int i = 0; i < 5; i++)
            {
                int expected = i + 1;
                await WaitForAsync(() => harness.Delays().Count == expected, "backoff " + expected).ConfigureAwait(false);
                TestAssert.Equal(expected + 1, harness.Reads);
                harness.ReleaseDelay(i);
            }
            await WaitForAsync(() => harness.Failures().Count == 1, "failed after the fifth retry").ConfigureAwait(false);
            await SettleAsync().ConfigureAwait(false);
            TestAssert.SequenceEqual(
                new[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(16) },
                harness.Delays());
            TestAssert.Equal(7, harness.Reads);
            TestAssert.Equal(1, harness.Failures().Count);
            TestAssert.Equal(OneSayErrorCode.RateLimited, harness.Failures()[0].Code);
            TestAssert.True(harness.Failures()[0].Retryable);

            // Exhausted: an encryption error starts nothing until a reconnect or a notice resets the state.
            harness.Controller.OnEncryptionError(PeerA);
            await SettleAsync().ConfigureAwait(false);
            TestAssert.Equal(7, harness.Reads);
            TestAssert.Equal(5, harness.Delays().Count);
            harness.Controller.Dispose();

            // A non-retryable failure reports once and never retries.
            var denied = new MediaKeyHarness(_ => throw OneSayException.ResponseInvalid("denied", errorType: "sdk.rtc_encryption"));
            denied.Controller.OnReconnected();
            await WaitForAsync(() => denied.Failures().Count == 1, "non-retryable failure").ConfigureAwait(false);
            await SettleAsync().ConfigureAwait(false);
            TestAssert.Equal(1, denied.Reads);
            TestAssert.Equal(0, denied.Delays().Count);
            TestAssert.Equal(1, denied.Failures().Count);
            denied.Controller.Dispose();
        }

        private static async Task TestMediaKeysSelfHealAndDispose()
        {
            var harness = new MediaKeyHarness(_ => GenerationKeys(
                new RTCMediaKeySender(LocalIdentity, currentKey: KeyAt(1, 0x21)),
                new[] { new RTCMediaKeyReceiver(PeerA, currentKey: KeyAt(0, 0x0A)) }));
            await harness.Controller.RefreshAsync().ConfigureAwait(false);

            // A known publisher or an identity that is no LiveKit identity starts nothing.
            harness.Controller.OnTrackSubscribed(PeerA);
            harness.Controller.OnTrackSubscribed("not-a-native-identity");
            await SettleAsync().ConfigureAwait(false);
            TestAssert.Equal(1, harness.Reads);

            // An unknown publisher reads once at once; a read without progress makes the next self-heal wait 1 s.
            harness.Controller.OnTrackSubscribed(PeerB);
            await WaitForAsync(() => harness.Reads == 2, "self-heal read").ConfigureAwait(false);
            await SettleAsync().ConfigureAwait(false);
            harness.Controller.OnEncryptionError(PeerB);
            await WaitForAsync(() => harness.Delays().Count == 1, "self-heal backoff").ConfigureAwait(false);
            TestAssert.Equal(TimeSpan.FromSeconds(1), harness.Delays()[0]);
            TestAssert.Equal(2, harness.Reads);
            harness.ReleaseDelay(0);
            await WaitForAsync(() => harness.Reads == 3, "self-heal after backoff").ConfigureAwait(false);
            await SettleAsync().ConfigureAwait(false);
            harness.Controller.OnEncryptionError();
            await WaitForAsync(() => harness.Delays().Count == 2, "second self-heal backoff").ConfigureAwait(false);
            TestAssert.Equal(TimeSpan.FromSeconds(2), harness.Delays()[1]);

            // A reconnect cancels the pending delay and reads at once.
            harness.Controller.OnReconnected();
            await WaitForAsync(() => harness.Reads == 4, "reconnect read").ConfigureAwait(false);
            harness.ReleaseDelay(1);
            await SettleAsync().ConfigureAwait(false);
            TestAssert.Equal(4, harness.Reads, "a cancelled delay never reads");

            // After dispose nothing reads, a released delay does nothing and a join refresh fails closed.
            harness.Controller.OnEncryptionError();
            await WaitForAsync(() => harness.Reads == 5, "self-heal after reconnect").ConfigureAwait(false);
            await SettleAsync().ConfigureAwait(false);
            harness.Controller.OnEncryptionError();
            await WaitForAsync(() => harness.Delays().Count == 3, "pending delay before dispose").ConfigureAwait(false);
            harness.Controller.Dispose();
            TestAssert.True(harness.Controller.IsDisposed);
            TestAssert.Null(harness.Controller.ActiveSenderKeyIndex);
            harness.ReleaseDelay(2);
            harness.Controller.OnRotationNotice(Notice(KeysRoomId, PeerA, "5"));
            harness.Controller.OnReconnected();
            harness.Controller.OnEncryptionError();
            harness.Controller.OnTrackSubscribed(PeerC);
            harness.Controller.OnLocalTrackPublished();
            await SettleAsync().ConfigureAwait(false);
            TestAssert.Equal(5, harness.Reads);
            OneSayException closed = await TestAssert.ThrowsAsync<OneSayException>(() => harness.Controller.RefreshAsync()).ConfigureAwait(false);
            TestAssert.Equal("sdk.rtc_encryption", closed.ErrorType);
            TestAssert.Equal(0, harness.Failures().Count);
        }

        private static Task TestMediaKeysServerOriginFilter()
        {
            byte[] payload = Encoding.UTF8.GetBytes("{}");
            string topic = OneSayMediaKeyController.RotationTopic;
            TestAssert.Equal("onesay.e2ee.rotate", topic);
            TestAssert.True(OneSayMediaKeyController.IsServerRotationNotice(false, true, topic, payload));
            TestAssert.True(OneSayMediaKeyController.IsServerRotationNotice(false, true, topic, new byte[1]));
            TestAssert.True(OneSayMediaKeyController.IsServerRotationNotice(false, true, topic, new byte[512]));
            TestAssert.False(OneSayMediaKeyController.IsServerRotationNotice(true, true, topic, payload), "a peer participant");
            TestAssert.False(OneSayMediaKeyController.IsServerRotationNotice(false, false, topic, payload), "lossy");
            TestAssert.False(OneSayMediaKeyController.IsServerRotationNotice(false, true, "onesay.e2ee.other", payload), "other topic");
            TestAssert.False(OneSayMediaKeyController.IsServerRotationNotice(false, true, topic + " ", payload), "topic not exact");
            TestAssert.False(OneSayMediaKeyController.IsServerRotationNotice(false, true, null, payload), "no topic");
            TestAssert.False(OneSayMediaKeyController.IsServerRotationNotice(false, true, topic, Array.Empty<byte>()), "empty");
            TestAssert.False(OneSayMediaKeyController.IsServerRotationNotice(false, true, topic, new byte[513]), "over 512 bytes");
            TestAssert.False(OneSayMediaKeyController.IsServerRotationNotice(false, true, topic, null), "no payload");

            TestAssert.Equal(16, OneSayMediaKeyController.KeyRingSize);
            TestAssert.Equal(5, OneSayMediaKeyController.MaxRetries);
            TestAssert.Equal(64, OneSayMediaKeyController.MaxReceivers);
            TestAssert.Equal(512, OneSayMediaKeyController.MaxRotationNoticeBytes);
            TestAssert.Equal(32, OneSayMediaKeyController.MediaKeyByteLength);
            TestAssert.SequenceEqual(
                new[] { 1.0, 2.0, 4.0, 8.0, 16.0, 30.0 },
                new List<TimeSpan>(OneSayMediaKeyController.BackoffDelays).ConvertAll(d => d.TotalSeconds));
            return Task.CompletedTask;
        }

        private static async Task TestMediaKeysFromControl()
        {
            string body = "{\"data\":{\"connection_id\":\"" + KeysConnectionId + "\",\"connection_generation\":" + KeysGeneration
                + ",\"media_encryption\":\"e2ee\",\"key_model\":\"generation\",\"root_version\":\"root-1\",\"issued_at\":\"2026-12-08T12:00:00.123456789Z\""
                + ",\"sender\":{\"publisher_identity\":\"" + LocalIdentity + "\",\"current_key\":{\"key_generation\":18,\"key_index\":2,\"key\":\"" + KeyBase64(0x21) + "\"}}"
                + ",\"receivers\":[{\"publisher_identity\":\"" + PeerA + "\",\"publication_id\":\"pub_a\",\"current_key\":{\"key_generation\":0,\"key_index\":0,\"key\":\"" + KeyBase64(0x0A) + "\"}}]}}";
            var stub = new StubHttpTransport((req, _) => Task.FromResult(new OneSayHttpResponse(200, null, Encoding.UTF8.GetBytes(body))));
            var sink = new MediaKeySinkRecorder();
            using (var control = new OneSayControlClient(bearerToken: "short_lived_keys_token", transport: stub))
            using (OneSayMediaKeyController controller = OneSayMediaKeyController.FromControl(
                control,
                KeysConnectionId,
                KeysRoomId,
                KeysGeneration,
                sink))
            {
                await controller.RefreshAsync().ConfigureAwait(false);
                TestAssert.Equal(1, stub.CapturedRequests.Count);
                TestAssert.Equal(OneSayHttpMethod.Get, stub.CapturedRequests[0].Method);
                TestAssert.True(stub.CapturedRequests[0].Url.EndsWith("/v1/rtc/connections/" + KeysConnectionId + "/media-keys", StringComparison.Ordinal));
                TestAssert.SequenceEqual(
                    new[] { $"install:{PeerA}:0", $"install:{LocalIdentity}:2", $"activate:{LocalIdentity}:2" },
                    sink.Events());
            }
        }

        private static async Task TestMediaKeysActivationFailureAndSinkErrors()
        {
            string sampleB64 = KeyBase64(0x22);
            var sink = new MediaKeySinkRecorder();
            int activateFailures = 1;
            sink.OnActivate = () =>
            {
                if (activateFailures > 0)
                {
                    activateFailures--;
                    throw new InvalidOperationException("raw cryptor failure " + sampleB64);
                }
            };

            int reads = 0;
            using (var controller = new OneSayMediaKeyController(
                KeysConnectionId,
                KeysRoomId,
                KeysGeneration,
                _ =>
                {
                    Interlocked.Increment(ref reads);
                    return Task.FromResult(GenerationKeys(
                        new RTCMediaKeySender(LocalIdentity, currentKey: KeyAt(2, 0x22)),
                        new[] { new RTCMediaKeyReceiver(PeerA, currentKey: KeyAt(0, 0x0A)) }));
                },
                sink))
            {
                OneSayException firstErr = await TestAssert.ThrowsAsync<OneSayException>(() => controller.RefreshAsync()).ConfigureAwait(false);
                TestAssert.Equal("sdk.rtc_encryption", firstErr.ErrorType);
                TestAssert.False(firstErr.Retryable);
                TestAssert.Null(firstErr.InnerException);
                TestAssert.False(firstErr.Message.Contains(sampleB64.Substring(0, 8), StringComparison.Ordinal));
                TestAssert.Null(controller.ActiveSenderKeyIndex);

                // Receiver stays recorded; sender is installed and activated again on the next refresh.
                await controller.RefreshAsync().ConfigureAwait(false);
                TestAssert.Equal(2, controller.ActiveSenderKeyIndex);
                List<string> events = sink.Events();
                TestAssert.SequenceEqual(
                    new[] { $"install:{PeerA}:0", $"install:{LocalIdentity}:2", $"activate:{LocalIdentity}:2", $"install:{LocalIdentity}:2", $"activate:{LocalIdentity}:2" },
                    events);
            }

            // Raw install exception maps to fixed non-retryable sdk.rtc_encryption with zero retries and no key leak.
            var rawSink = new MediaKeySinkRecorder
            {
                OnInstall = () => throw new InvalidOperationException("raw install failure " + sampleB64),
            };
            var failures = new List<OneSayException>();
            var delays = new List<TimeSpan>();
            using (var rawController = new OneSayMediaKeyController(
                KeysConnectionId,
                KeysRoomId,
                KeysGeneration,
                _ => Task.FromResult(GenerationKeys(
                    new RTCMediaKeySender(LocalIdentity, currentKey: KeyAt(2, 0x22)),
                    new[] { new RTCMediaKeyReceiver(PeerA, currentKey: KeyAt(0, 0x0A)) })),
                rawSink,
                failed: err => { lock (failures) { failures.Add(err); } },
                delayAsync: (wait, _) => { lock (delays) { delays.Add(wait); } return Task.CompletedTask; }))
            {
                OneSayException installErr = await TestAssert.ThrowsAsync<OneSayException>(() => rawController.RefreshAsync()).ConfigureAwait(false);
                TestAssert.Equal("sdk.rtc_encryption", installErr.ErrorType);
                TestAssert.False(installErr.Retryable);
                TestAssert.Null(installErr.InnerException);
                TestAssert.False(installErr.Message.Contains(sampleB64.Substring(0, 8), StringComparison.Ordinal));

                rawController.OnReconnected();
                await WaitForAsync(() => { lock (failures) { return failures.Count == 1; } }, "non-retryable sink failure report").ConfigureAwait(false);
                await SettleAsync().ConfigureAwait(false);
                TestAssert.Equal(0, delays.Count);
                TestAssert.False(failures[0].Retryable);
                TestAssert.False(failures[0].Message.Contains(sampleB64.Substring(0, 8), StringComparison.Ordinal));
            }
        }

        private static async Task TestCallDiagnosisAndBridge()
        {
            var stub = new StubHttpTransport((req, _) =>
            {
                if (req.Url.Contains("/v1/devices/dev_diag_1/agent-calls", StringComparison.Ordinal))
                {
                    return Task.FromResult(new OneSayHttpResponse(200, null, Encoding.UTF8.GetBytes(
                        "{\"data\":[{\"id\":\"call_old\",\"state\":\"ended\",\"room_id\":\"room_old_1\",\"end_reason\":\"idle_timeout\"},{\"id\":\"call_cur\",\"state\":\"ended\",\"room_id\":\"room_cur_2\",\"end_reason\":\"quota_exhausted\"}]}")));
                }
                if (req.Url.Contains("/v1/rtc/connections/conn_rev_1", StringComparison.Ordinal))
                {
                    return Task.FromResult(new OneSayHttpResponse(200, null, Encoding.UTF8.GetBytes(
                        "{\"data\":{\"connection_id\":\"conn_rev_1\",\"room_id\":\"room_auth_9\",\"participant_id\":\"p1\",\"app_session_id\":\"as1\",\"service_kind\":\"livekit\",\"connection_generation\":1,\"state\":\"revoked\",\"expires_at\":\"2026-12-08T18:00:00Z\",\"revoked_at\":\"2026-12-08T17:30:00Z\"}}")));
                }
                string jwt = TestAssert.BuildSyntheticJwt("{\"sub\":\"v1\",\"attributes\":{\"onesay.consent.content_delivery\":\"granted\",\"onesay.consent.epoch\":\"4\"}}");
                return Task.FromResult(new OneSayHttpResponse(200, null, Encoding.UTF8.GetBytes(
                    "{\"data\":{\"agent_call_link_id\":\"acl_1\",\"connection_id\":\"conn_b_1\",\"room_id\":\"room_b_1\",\"participant_id\":\"v1\",\"service_kind\":\"livekit\",\"connection_generation\":1,\"state\":\"prepared\",\"expires_at\":\"2026-12-08T18:00:00Z\",\"connection_material\":{\"type\":\"livekit.v1\",\"server_url\":\"wss://realtime.onesay.com\",\"access_token\":\"" + jwt + "\",\"expires_at\":\"2026-12-08T18:00:00Z\"},\"capabilities\":{\"audio\":true,\"data_packets\":true,\"data_tracks\":false,\"e2ee\":false},\"microphone_publication\":{\"publication_id\":\"pub_1\",\"binding_material\":{\"type\":\"livekit.v1\",\"bind_handle\":\"mic\",\"expires_at\":\"2026-12-08T18:00:00Z\"}}}}")));
            });

            using (var control = new OneSayControlClient(bearerToken: "short_lived_diag_token", transport: stub))
            {
                // Exact roomId match returns that room's end_reason.
                OneSayCallEndInfo? matched = await OneSayCallDiagnosis.FetchCallEndReasonAsync(
                    control: control,
                    deviceId: "dev_diag_1",
                    roomId: "room_cur_2").ConfigureAwait(false);
                TestAssert.NotNull(matched);
                TestAssert.Equal("room_cur_2", matched!.RoomId);
                TestAssert.Equal("quota_exhausted", matched.EndReason);

                // Non-matching explicit roomId MUST return null (never fall back to unrelated historical call room_old_1!).
                OneSayCallEndInfo? unmatched = await OneSayCallDiagnosis.FetchCallEndReasonAsync(
                    control: control,
                    deviceId: "dev_diag_1",
                    roomId: "room_does_not_exist").ConfigureAwait(false);
                TestAssert.Null(unmatched);

                // Authenticated connection revocation diagnosis.
                OneSayCallEndInfo? revoked = await OneSayCallDiagnosis.FetchCallEndReasonAsync(
                    control: control,
                    connectionId: "conn_rev_1").ConfigureAwait(false);
                TestAssert.NotNull(revoked);
                TestAssert.Equal("revoked", revoked!.EndReason);
                TestAssert.Equal("2026-12-08T17:30:00Z", revoked.RevokedAt);
            }

            // Portable OneSayLiveKitBridge.ConnectAsync returns caller's room verbatim and applies JWT consent.
            var fakeRoom = new FakePortableRoom();
            var consent = new OneSayConsentStateMachine();
            using (var source = OneSayTokenSource.CreateGuest(new string('Q', 43), "Bridge Guest", transport: stub))
            {
                FakePortableRoom returned = await OneSayLiveKitBridge.ConnectAsync(
                    fakeRoom,
                    source,
                    (r, url, tok) =>
                    {
                        r.ConnectedUrl = url;
                        r.ConnectedTokenLength = tok.Length;
                        return Task.CompletedTask;
                    },
                    consentStateMachine: consent).ConfigureAwait(false);

                TestAssert.True(ReferenceEquals(fakeRoom, returned), "Bridge must return caller-owned Room verbatim");
                TestAssert.Equal("wss://realtime.onesay.com", fakeRoom.ConnectedUrl);
                TestAssert.True(fakeRoom.ConnectedTokenLength > 20);
                TestAssert.Equal(VisitorContentConsentState.Granted, consent.EffectiveState);
                TestAssert.Equal(4L, consent.EffectiveEpoch);
            }

            // VoiceAgentController sample compiles and resolves Production & Custom environments cleanly.
            var sample = new VoiceAgentController();
            TestAssert.Equal("https://api.onesay.com", sample.ResolveEnvironment().BaseUrl);
            sample.CustomBaseUrl = "https://regional.example.invalid/v1";
            TestAssert.Equal("https://regional.example.invalid", sample.ResolveEnvironment().BaseUrl);
        }

        private static RTCMediaKeysResource GenerationKeys(
            RTCMediaKeySender? sender,
            RTCMediaKeyReceiver[] receivers,
            string? keyModel = "generation",
            string connectionId = KeysConnectionId,
            long connectionGeneration = KeysGeneration,
            string mediaEncryption = "e2ee",
            string issuedAt = "2026-12-08T12:00:00.123456789Z")
        {
            return new RTCMediaKeysResource(
                connectionId,
                connectionGeneration,
                mediaEncryption,
                "root-1",
                issuedAt,
                receivers,
                keyModel: keyModel,
                sender: sender);
        }

        private static RTCMediaKeyGeneration KeyAt(long keyGeneration, byte fill)
        {
            return new RTCMediaKeyGeneration(keyGeneration, (int)(keyGeneration % 16), KeyBase64(fill));
        }

        private static string KeyBase64(byte fill)
        {
            return Convert.ToBase64String(EnumerableByteFill(fill, 32));
        }

        private static RTCMediaKeyReceiver[] ManyReceivers(int count)
        {
            var receivers = new RTCMediaKeyReceiver[count];
            for (int i = 0; i < count; i++)
            {
                receivers[i] = new RTCMediaKeyReceiver(i.ToString("x32", System.Globalization.CultureInfo.InvariantCulture), currentKey: KeyAt(i, (byte)i));
            }
            return receivers;
        }

        private static RTCMediaKeyEntry[] LegacyEntries(long currentEpoch, byte fill, int count, string? firstStartOverride)
        {
            var entries = new RTCMediaKeyEntry[count];
            for (int i = 0; i < count; i++)
            {
                long epoch = currentEpoch + i;
                string startsAt = i == 0 && firstStartOverride is not null ? firstStartOverride : Rfc3339(epoch * 30000);
                entries[i] = new RTCMediaKeyEntry(epoch, (int)(epoch % 16), startsAt, Rfc3339((epoch + 1) * 30000), KeyBase64((byte)(fill + i)));
            }
            return entries;
        }

        private static string Rfc3339(long unixMilliseconds)
        {
            return DateTimeOffset.FromUnixTimeMilliseconds(unixMilliseconds)
                .ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);
        }

        private static byte[] Notice(string roomId, string publisherIdentity, string keyGenerationJson, string reason = "publisher_joined", string version = "1")
        {
            return Encoding.UTF8.GetBytes(
                "{\"v\":" + version
                + ",\"room_id\":\"" + roomId
                + "\",\"publisher_identity\":\"" + publisherIdentity
                + "\",\"key_generation\":" + keyGenerationJson
                + ",\"reason\":\"" + reason + "\"}");
        }

        private static string[] Tail(IReadOnlyList<string> items, int count)
        {
            var tail = new string[count];
            for (int i = 0; i < count; i++)
            {
                tail[i] = items[items.Count - count + i];
            }
            return tail;
        }

        private static byte[] EnumerableByteFill(byte value, int length)
        {
            var data = new byte[length];
            for (int i = 0; i < length; i++) data[i] = value;
            return data;
        }

        private sealed class FakePortableRoom
        {
            public string? ConnectedUrl { get; set; }
            public int ConnectedTokenLength { get; set; }
        }

        private sealed class FakeConsentParticipant : IOneSayConsentParticipant
        {
            public FakeConsentParticipant(string? identity, Dictionary<string, string> attrs)
            {
                Identity = identity;
                MutableAttributes = attrs;
            }

            public string? Identity { get; }
            public Dictionary<string, string> MutableAttributes { get; }
            public IReadOnlyDictionary<string, string>? Attributes => MutableAttributes;
        }

        private sealed class FakeConsentRoomAdapter : IOneSayConsentRoomAdapter
        {
            public FakeConsentRoomAdapter(IOneSayConsentParticipant local)
            {
                LocalParticipant = local;
            }

            public IOneSayConsentParticipant? LocalParticipant { get; }
            public event Action<IOneSayConsentParticipant, IReadOnlyDictionary<string, string>>? ParticipantAttributesChanged;
            public event Action? Connected;
            public event Action? Reconnected;
            public event Action? Reconnecting;

            public void EmitAttributesChanged(IOneSayConsentParticipant p, IReadOnlyDictionary<string, string> changed)
                => ParticipantAttributesChanged?.Invoke(p, changed);
            public void EmitConnected() => Connected?.Invoke();
            public void EmitReconnected() => Reconnected?.Invoke();
            public void EmitReconnecting() => Reconnecting?.Invoke();
        }

        private sealed class MediaKeySinkRecorder : IOneSayMediaKeySink
        {
            private readonly object _gate = new object();
            private readonly List<string> _events = new List<string>();
            private readonly List<byte[]> _copies = new List<byte[]>();
            private readonly List<byte[]> _passed = new List<byte[]>();

            public List<string> Events()
            {
                lock (_gate)
                {
                    return new List<string>(_events);
                }
            }

            public List<byte[]> Copies()
            {
                lock (_gate)
                {
                    return new List<byte[]>(_copies);
                }
            }

            public List<byte[]> PassedBuffers()
            {
                lock (_gate)
                {
                    return new List<byte[]>(_passed);
                }
            }

            public Action? OnInstall { get; set; }

            public Action? OnActivate { get; set; }

            public Task InstallMediaKeyAsync(
                byte[] keyData,
                string participantIdentity,
                int keyIndex,
                CancellationToken cancellationToken = default)
            {
                lock (_gate)
                {
                    _events.Add($"install:{participantIdentity}:{keyIndex}");
                    _copies.Add((byte[])keyData.Clone());
                    _passed.Add(keyData);
                }
                OnInstall?.Invoke();
                return Task.CompletedTask;
            }

            public Task ActivateSenderKeyIndexAsync(
                int keyIndex,
                string participantIdentity,
                CancellationToken cancellationToken = default)
            {
                lock (_gate)
                {
                    _events.Add($"activate:{participantIdentity}:{keyIndex}");
                }
                OnActivate?.Invoke();
                return Task.CompletedTask;
            }
        }

        /// <summary>A controller over a scripted read, a recording sink and a manual one-shot delay hook.</summary>
        private sealed class MediaKeyHarness
        {
            private readonly object _gate = new object();
            private readonly Func<int, Task<RTCMediaKeysResource>> _respond;
            private readonly List<TimeSpan> _delays = new List<TimeSpan>();
            private readonly List<TaskCompletionSource<bool>> _pendingDelays = new List<TaskCompletionSource<bool>>();
            private readonly List<OneSayException> _failures = new List<OneSayException>();
            private int _reads;

            public MediaKeyHarness(Func<int, RTCMediaKeysResource> respond, Func<string?>? localIdentity = null)
                : this(read =>
                {
                    try
                    {
                        return Task.FromResult(respond(read));
                    }
                    catch (Exception error)
                    {
                        return Task.FromException<RTCMediaKeysResource>(error);
                    }
                }, localIdentity, gated: true)
            {
            }

            private MediaKeyHarness(Func<int, Task<RTCMediaKeysResource>> respond, Func<string?>? localIdentity, bool gated)
            {
                _respond = respond;
                Controller = new OneSayMediaKeyController(
                    KeysConnectionId,
                    KeysRoomId,
                    KeysGeneration,
                    _ => _respond(Interlocked.Increment(ref _reads)),
                    Sink,
                    localIdentity: localIdentity,
                    failed: error =>
                    {
                        lock (_gate)
                        {
                            _failures.Add(error);
                        }
                    },
                    delayAsync: (wait, token) =>
                    {
                        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        token.Register(() => pending.TrySetCanceled());
                        lock (_gate)
                        {
                            _delays.Add(wait);
                            _pendingDelays.Add(pending);
                        }
                        return pending.Task;
                    });
            }

            public static MediaKeyHarness Gated(Func<int, Task<RTCMediaKeysResource>> respond)
            {
                return new MediaKeyHarness(respond, null, gated: true);
            }

            public MediaKeySinkRecorder Sink { get; } = new MediaKeySinkRecorder();

            public OneSayMediaKeyController Controller { get; }

            public int Reads => Volatile.Read(ref _reads);

            public List<TimeSpan> Delays()
            {
                lock (_gate)
                {
                    return new List<TimeSpan>(_delays);
                }
            }

            public List<OneSayException> Failures()
            {
                lock (_gate)
                {
                    return new List<OneSayException>(_failures);
                }
            }

            public void ReleaseDelay(int index)
            {
                TaskCompletionSource<bool> pending;
                lock (_gate)
                {
                    pending = _pendingDelays[index];
                }
                pending.TrySetResult(true);
            }
        }

        private static async Task WaitForAsync(Func<bool> condition, string message)
        {
            for (int attempt = 0; attempt < 500; attempt++)
            {
                if (condition())
                {
                    return;
                }
                await Task.Delay(10).ConfigureAwait(false);
            }
            throw new TestAssertionException("Timed out waiting for " + message + ".");
        }

        private static Task SettleAsync()
        {
            return Task.Delay(80);
        }
    }
}
