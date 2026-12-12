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
            runner.AddAsync("Rtc.E2eeHkdfRfc5869FutureFirstOrderCopyStopAndTransientFaults", TestE2eeKeyPoller);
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

        private static async Task TestE2eeKeyPoller()
        {
            // RFC 5869 Appendix A.1 (Test Case 1) exact golden vector for HKDF-SHA256.
            byte[] ikm1 = FromHex("0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b");
            byte[] salt1 = FromHex("000102030405060708090a0b0c");
            byte[] info1 = FromHex("f0f1f2f3f4f5f6f7f8f9");
            byte[] okm1 = OneSayE2eeKeyPoller.DeriveHkdfSha256(ikm1, 42, salt1, info1);
            TestAssert.Equal(
                "3cb25f25faacd57a90434f64d0362f2a2d2d0a90cf1a5a4c5db02d56ecc4c5bf34007208d5b887185865",
                ToLowerHex(okm1));

            // RFC 5869 Appendix A.3 (Test Case 3 — zero-length salt/info).
            byte[] okm3 = OneSayE2eeKeyPoller.DeriveHkdfSha256(ikm1, 42, Array.Empty<byte>(), Array.Empty<byte>());
            TestAssert.Equal(
                "8da4e775a563c18f715f802a063c5a31b8a11f5c5ee1879ec3454e5f3c738d2d9d201395faa4b61a96c8",
                ToLowerHex(okm3));

            var now = new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
            string keyRecv = Convert.ToBase64String(EnumerableByteFill(0x11, 32));
            string keyActive = Convert.ToBase64String(EnumerableByteFill(0x22, 32));
            string keyFuture = Convert.ToBase64String(EnumerableByteFill(0x33, 32));

            bool failNext = false;
            var sink = new RecordingMediaKeySink();
            var errors = new List<OneSayE2eeKeyPollErrorEvent>();
            var activationGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            using (var poller = new OneSayE2eeKeyPoller(
                connectionId: "conn_e2ee_1",
                connectionGeneration: 2,
                fetchKeys: _ =>
                {
                    if (failNext)
                    {
                        throw new OneSayException(OneSayErrorCode.RateLimited, "429 transient", httpStatus: 429, retryable: true);
                    }
                    return Task.FromResult(new RTCMediaKeysResource(
                        connectionId: "conn_e2ee_1",
                        connectionGeneration: 2,
                        mediaEncryption: "e2ee",
                        rootVersion: "1",
                        issuedAt: "2026-12-08T11:59:00Z",
                        expiresAt: "2026-12-08T12:15:00Z",
                        receivers: new[]
                        {
                            new RTCMediaKeyReceiver(
                                publisherIdentity: "agent_1",
                                publicationId: "pub_remote",
                                keys: new[]
                                {
                                    new RTCMediaKeyEntry(4, 4, "2026-12-08T11:55:00Z", "2026-12-08T12:15:00Z", keyRecv),
                                }),
                        },
                        sender: new RTCMediaKeySender(
                            publisherIdentity: "local_1",
                            keys: new[]
                            {
                                new RTCMediaKeyEntry(1, 1, "2026-12-08T11:55:00Z", "2026-12-08T12:05:00Z", keyActive),
                                new RTCMediaKeyEntry(2, 2, "2026-12-08T12:05:00Z", "2026-12-08T12:15:00Z", keyFuture),
                            })));
                },
                sink: sink,
                onError: e => errors.Add(e),
                sleepAsync: async (_, ct) =>
                {
                    using (ct.Register(() => activationGate.TrySetCanceled(ct)))
                    {
                        await activationGate.Task.ConfigureAwait(false);
                    }
                },
                nowProvider: () => now))
            {
                bool ok = await poller.RefreshOnceAsync().ConfigureAwait(false);
                TestAssert.True(ok);
                TestAssert.Equal(3, poller.InstalledKeyCount);
                TestAssert.Equal(1L, poller.ActiveSenderEpoch);
                TestAssert.Equal(1, poller.ActiveSenderKeyIndex);

                // Verify install order: receiver (idx 4) -> future sender epoch (idx 2) -> active sender epoch (idx 1) -> activate (idx 1).
                TestAssert.SequenceEqual(
                    new[] { "install:agent_1:4", "install:local_1:2", "install:local_1:1", "activate:local_1:1" },
                    sink.Events);

                // Sink received independent copy bytes (mutating them must succeed and match expected key values).
                TestAssert.Equal((byte)0x11, sink.InstalledCopies[0][0]);
                TestAssert.Equal((byte)0x33, sink.InstalledCopies[1][0]);
                TestAssert.Equal((byte)0x22, sink.InstalledCopies[2][0]);

                // Transient HTTP 429 must retain installed keys and active sender epoch without throwing.
                failNext = true;
                bool okAfter429 = await poller.RefreshOnceAsync().ConfigureAwait(false);
                TestAssert.False(okAfter429);
                TestAssert.Equal(1, errors.Count);
                TestAssert.True(errors[0].RetainedExistingKeys);
                TestAssert.Equal(3, poller.InstalledKeyCount);
                TestAssert.Equal(1L, poller.ActiveSenderEpoch);

                // Stop cancels scheduled activation timer so releasing activationGate never triggers leaked activation!
                poller.Stop();
                TestAssert.True(poller.IsStopped);
                activationGate.TrySetResult(true);
                await Task.Delay(50).ConfigureAwait(false);
                TestAssert.Equal(4, sink.Events.Count);
            }

            // P2-4 + P1-3: Salt-only HKDF configuration (hkdfSalt != null, hkdfInfo == null) derives keys instead of raw bytes.
            byte[] saltOnly = FromHex("0102030405060708");
            byte[] rawRecv = EnumerableByteFill(0x44, 32);
            byte[] expectedDerived = OneSayE2eeKeyPoller.DeriveHkdfSha256(rawRecv, 32, saltOnly, null);
            var saltSink = new RecordingMediaKeySink();
            using (var saltPoller = new OneSayE2eeKeyPoller(
                connectionId: "conn_e2ee_salt",
                connectionGeneration: 1,
                fetchKeys: _ => Task.FromResult(new RTCMediaKeysResource(
                    connectionId: "conn_e2ee_salt",
                    connectionGeneration: 1,
                    mediaEncryption: "e2ee",
                    rootVersion: "1",
                    issuedAt: "2026-12-08T11:59:00Z",
                    expiresAt: "2026-12-08T12:15:00Z",
                    receivers: new[]
                    {
                        new RTCMediaKeyReceiver("pub_r", "agent_salt", new[]
                        {
                            new RTCMediaKeyEntry(0, 0, "2026-12-08T11:55:00Z", "2026-12-08T12:15:00Z", Convert.ToBase64String(rawRecv)),
                        }),
                    })),
                sink: saltSink,
                nowProvider: () => now,
                hkdfSalt: saltOnly,
                hkdfInfo: null))
            {
                TestAssert.True(await saltPoller.RefreshOnceAsync().ConfigureAwait(false));
                TestAssert.Equal(1, saltSink.InstalledCopies.Count);
                TestAssert.Equal(ToLowerHex(expectedDerived), ToLowerHex(saltSink.InstalledCopies[0]));
            }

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

        private static string ToLowerHex(byte[] bytes)
        {
            const string hexChars = "0123456789abcdef";
            var chars = new char[bytes.Length * 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                byte b = bytes[i];
                chars[i * 2] = hexChars[b >> 4];
                chars[(i * 2) + 1] = hexChars[b & 0x0F];
            }
            return new string(chars);
        }

        private static byte[] FromHex(string hex)
        {
            var bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            }
            return bytes;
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

        private sealed class RecordingMediaKeySink : IOneSayMediaKeySink
        {
            public List<string> Events { get; } = new List<string>();
            public List<byte[]> InstalledCopies { get; } = new List<byte[]>();

            public Task InstallMediaKeyAsync(
                byte[] keyData,
                string participantIdentity,
                int keyIndex,
                CancellationToken cancellationToken = default)
            {
                Events.Add($"install:{participantIdentity}:{keyIndex}");
                InstalledCopies.Add(keyData);
                return Task.CompletedTask;
            }

            public Task ActivateSenderKeyIndexAsync(
                int keyIndex,
                string participantIdentity,
                CancellationToken cancellationToken = default)
            {
                Events.Add($"activate:{participantIdentity}:{keyIndex}");
                return Task.CompletedTask;
            }
        }
    }
}
