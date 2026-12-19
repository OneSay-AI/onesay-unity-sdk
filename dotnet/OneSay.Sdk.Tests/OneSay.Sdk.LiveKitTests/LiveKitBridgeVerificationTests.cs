#nullable enable

using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LiveKit;
using OneSay.Sdk.Control;
using OneSay.Sdk.Control.Generated;
using OneSay.Sdk.Rtc;
using OneSay.Sdk.Samples.VoiceAgentStarter;

namespace OneSay.Sdk.LiveKitTests
{
    public static class LiveKitBridgeVerificationTests
    {
        public static async Task RunConnectAsyncSyncContextAndErrorVerificationAsync()
        {
            string jwt = BuildSyntheticJwt("{\"sub\":\"guest_lk\",\"attributes\":{\"onesay.consent.content_delivery\":\"denied\",\"onesay.consent.epoch\":\"1\"}}");
            var stub = new InlineStubTransport((req, _) =>
            {
                string json = "{\"data\":{\"agent_call_link_id\":\"acl_lk_1\",\"connection_id\":\"conn_lk_1\",\"room_id\":\"room_lk_1\",\"participant_id\":\"part_lk_1\",\"service_kind\":\"livekit\",\"connection_generation\":1,\"state\":\"active\",\"expires_at\":\"2026-12-08T18:00:00Z\",\"connection_material\":{\"type\":\"livekit.v1\",\"server_url\":\"wss://realtime.onesay.com\",\"access_token\":\""
                    + jwt + "\",\"expires_at\":\"2026-12-08T18:00:00Z\"},\"capabilities\":{\"audio\":true,\"data_packets\":true,\"data_tracks\":false,\"e2ee\":false},\"microphone_publication\":{\"publication_id\":\"pub_lk_1\",\"binding_material\":{\"type\":\"livekit.v1\",\"bind_handle\":\"mic\",\"expires_at\":\"2026-12-08T18:00:00Z\"}},\"rejoin_secret\":\""
                    + new string('R', 43) + "\"}}";
                return Task.FromResult(new OneSayHttpResponse(200, null, Encoding.UTF8.GetBytes(json)));
            });

            // 1. Verify SynchronizationContext preservation (Unity main thread), 3-arg non-null RoomOptions,
            // native YieldInstruction await, verbatim Room return, and LocalParticipant attribute sync.
            var mainThreadCtx = new RecordingSynchronizationContext();
            SynchronizationContext? previousCtx = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(mainThreadCtx);
            try
            {
                var room = new Room
                {
                    LocalParticipant = new LocalParticipant(
                        "part_lk_1",
                        new Dictionary<string, string>
                        {
                            [OneSayConsentAttributes.ContentDelivery] = "granted",
                            [OneSayConsentAttributes.Epoch] = "2",
                        }),
                };
                var consent = new OneSayConsentStateMachine();
                using (var source = OneSayTokenSource.CreateGuest(new string('J', 43), "Unity Guest", transport: stub))
                {
                    Room returned = await OneSayLiveKitBridge.ConnectAsync(
                        room,
                        source,
                        options: null,
                        consentStateMachine: consent);

                    AssertTrue(ReferenceEquals(room, returned), "ConnectAsync must return exact caller Room instance");
                    AssertTrue(room.ConnectCallCount == 1, "Room.Connect must be invoked once");
                    AssertTrue(room.LastConnectedOptions is not null, "ConnectAsync must pass non-null RoomOptions to 3-arg Room.Connect");
                    AssertTrue(ReferenceEquals(mainThreadCtx, room.LastConnectSynchronizationContext), "ConnectAsync must preserve Unity main-thread SynchronizationContext");
                    AssertTrue(room.LastConnectedUrl == "wss://realtime.onesay.com", "Room.Connect must receive admission server_url");
                    AssertTrue(consent.EffectiveState == VisitorContentConsentState.Granted && consent.EffectiveEpoch == 2L,
                        "ConnectAsync must sync consent from room.LocalParticipant.Attributes after connect");
                }

                // 2. Verify async YieldInstruction completion (non-synchronous IsDone) and IsError propagation.
                var errorRoom = new Room { CompleteConnectSynchronously = false };
                using (var errSource = OneSayTokenSource.CreateGuest(new string('K', 43), "Unity Guest 2", transport: stub))
                {
                    Task<Room> pending = OneSayLiveKitBridge.ConnectAsync(errorRoom, errSource);
                    await Task.Delay(10);
                    AssertTrue(errorRoom.LastConnectInstruction is not null, "Pending ConnectInstruction must exist");
                    errorRoom.LastConnectInstruction!.Complete(isError: true);

                    bool threwNetworkError = false;
                    try
                    {
                        await pending;
                    }
                    catch (OneSayException ex) when (ex.ErrorType == "sdk.network")
                    {
                        threwNetworkError = true;
                    }
                    AssertTrue(threwNetworkError, "ConnectInstruction.IsError must raise OneSayException.NetworkUnavailable");
                }
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previousCtx);
            }
        }

        public static Task RunConsentBridgeSymmetricEventsVerificationAsync()
        {
            var local = new LocalParticipant(
                "visitor_livekit_1",
                new Dictionary<string, string>
                {
                    [OneSayConsentAttributes.ContentDelivery] = "denied",
                    [OneSayConsentAttributes.Epoch] = "1",
                });
            var room = new Room { LocalParticipant = local };
            var state = new OneSayConsentStateMachine();

            using (OneSayConsentBridge bridge = OneSayLiveKitBridge.AttachConsentBridge(room, state))
            {
                AssertTrue(room.ConnectedHandlerCount == 1, "Connected event must be subscribed symmetrically");
                AssertTrue(room.ReconnectedHandlerCount == 1, "Reconnected event must be subscribed");
                AssertTrue(room.ParticipantAttributesChangedHandlerCount == 1, "ParticipantAttributesChanged must be subscribed");
                AssertTrue(room.ReconnectingHandlerCount == 0, "Reconnecting must have ZERO listeners (reconnect isolation)");

                // Connected event syncs LocalParticipant.Attributes.
                local.Attributes = new Dictionary<string, string>
                {
                    [OneSayConsentAttributes.ContentDelivery] = "granted",
                    [OneSayConsentAttributes.Epoch] = "3",
                };
                room.RaiseConnected();
                AssertTrue(state.EffectiveState == VisitorContentConsentState.Granted && state.EffectiveEpoch == 3L,
                    "Connected must sync local participant consent attributes");

                // Single-parameter ParticipantDelegate(Participant) updates consent.
                local.Attributes = new Dictionary<string, string>
                {
                    [OneSayConsentAttributes.ContentDelivery] = "withdrawn",
                    [OneSayConsentAttributes.Epoch] = "3",
                };
                room.RaiseParticipantAttributesChanged(local);
                AssertTrue(state.EffectiveState == VisitorContentConsentState.Withdrawn && state.EffectiveEpoch == 3L,
                    "Single-arg ParticipantAttributesChanged must advance consent monotonically");

                // Reconnecting produces zero side effects.
                room.RaiseReconnecting();
                AssertTrue(state.EffectiveState == VisitorContentConsentState.Withdrawn && state.EffectiveEpoch == 3L,
                    "Reconnecting must not mutate consent state");

                // Reconnected syncs 19-digit long.MaxValue epoch (NIT-5).
                local.Attributes = new Dictionary<string, string>
                {
                    [OneSayConsentAttributes.ContentDelivery] = "granted",
                    [OneSayConsentAttributes.Epoch] = "9223372036854775807",
                };
                room.RaiseReconnected();
                AssertTrue(state.EffectiveState == VisitorContentConsentState.Granted && state.EffectiveEpoch == long.MaxValue,
                    "Reconnected must accept 64-bit long.MaxValue epoch");
            }

            AssertTrue(room.ConnectedHandlerCount == 0, "Dispose must unsubscribe Connected");
            AssertTrue(room.ReconnectedHandlerCount == 0, "Dispose must unsubscribe Reconnected");
            AssertTrue(room.ParticipantAttributesChangedHandlerCount == 0, "Dispose must unsubscribe ParticipantAttributesChanged");
            return Task.CompletedTask;
        }

        public static async Task RunVoiceAgentControllerVerificationAsync()
        {
            string jwt = BuildSyntheticJwt("{\"sub\":\"guest_ctrl\"}");
            var stub = new InlineStubTransport((req, _) =>
            {
                if (req.Url.EndsWith("/v1/agent-calls/join", StringComparison.Ordinal))
                {
                    string json = "{\"data\":{\"agent_call_link_id\":\"acl_c1\",\"connection_id\":\"conn_c1\",\"room_id\":\"room_c1\",\"participant_id\":\"part_c1\",\"service_kind\":\"livekit\",\"connection_generation\":1,\"state\":\"active\",\"expires_at\":\"2026-12-08T18:00:00Z\",\"connection_material\":{\"type\":\"livekit.v1\",\"server_url\":\"wss://realtime.onesay.com\",\"access_token\":\""
                        + jwt + "\",\"expires_at\":\"2026-12-08T18:00:00Z\"},\"capabilities\":{\"audio\":true,\"data_packets\":true,\"data_tracks\":false,\"e2ee\":false},\"microphone_publication\":{\"publication_id\":\"pub_c1\",\"binding_material\":{\"type\":\"livekit.v1\",\"bind_handle\":\"mic\",\"expires_at\":\"2026-12-08T18:00:00Z\"}},\"rejoin_secret\":\""
                        + new string('S', 43) + "\"}}";
                    return Task.FromResult(new OneSayHttpResponse(200, null, Encoding.UTF8.GetBytes(json)));
                }
                if (req.Url.EndsWith("/v1/agent-calls/visitor-consent/grant", StringComparison.Ordinal))
                {
                    return Task.FromResult(new OneSayHttpResponse(
                        200,
                        null,
                        Encoding.UTF8.GetBytes("{\"data\":{\"visitor_content_consent_id\":\"vcc_c1\",\"room_id\":\"room_c1\",\"purpose\":\"conv\",\"state\":\"granted\",\"consent_epoch\":2,\"updated_at\":\"2026-12-08T18:00:00Z\"}}")));
                }
                if (req.Url.EndsWith("/v1/agent-calls/visitor-consent/withdraw", StringComparison.Ordinal))
                {
                    return Task.FromResult(new OneSayHttpResponse(
                        200,
                        null,
                        Encoding.UTF8.GetBytes("{\"data\":{\"visitor_content_consent_id\":\"vcc_c1\",\"room_id\":\"room_c1\",\"purpose\":\"conv\",\"state\":\"withdrawn\",\"consent_epoch\":2,\"updated_at\":\"2026-12-08T18:00:00Z\"}}")));
                }
                throw new InvalidOperationException("Unexpected URL: " + req.Url);
            });

            var controller = new VoiceAgentController();
            var observed = new List<OneSayVisitorConsentSnapshot>();
            controller.ConsentChanged += snap => observed.Add(snap);

            Room room = await controller.JoinGuestAgentCallAsync(
                joinSecret: new string('T', 43),
                transport: stub);
            AssertTrue(ReferenceEquals(room, controller.ActiveRoom), "ActiveRoom must transparently expose stock Room");
            AssertTrue(room.ConnectCallCount == 1, "Controller must connect Room via OneSayLiveKitBridge");

            VisitorContentConsentResource granted = await controller.GrantVisitorConsentAsync("v1");
            AssertTrue(granted.State == VisitorContentConsentState.Granted && granted.ConsentEpoch == 2L, "GrantVisitorConsentAsync must advance state");

            VisitorContentConsentResource withdrawn = await controller.WithdrawVisitorConsentAsync();
            AssertTrue(withdrawn.State == VisitorContentConsentState.Withdrawn && withdrawn.ConsentEpoch == 2L, "WithdrawVisitorConsentAsync must withdraw");
            AssertTrue(observed.Count >= 2, "ConsentChanged event must emit monotonic snapshots");

            // Synchronous void Disconnect() (P0-4) + secret zeroization.
            controller.DisconnectCall();
            AssertTrue(room.DisconnectCallCount == 1, "DisconnectCall must call synchronous void Room.Disconnect()");
            AssertTrue(controller.ActiveRoom is null, "ActiveRoom must be cleared after DisconnectCall");
        }

        /// <summary>
        /// An end-to-end encrypted join is refused explicitly before anything is admitted, fetched or connected:
        /// <c>RoomOptions.E2EE</c> set, or an authenticated token source that requests <c>"e2ee"</c>.
        /// </summary>
        public static async Task RunE2eeJoinRefusedBeforeConnectAsync()
        {
            AssertTrue(!OneSayLiveKitE2ee.IsSupported, "no verified LiveKit Unity version opens the E2EE gate in this build");
            int requests = 0;
            var stub = new InlineStubTransport((req, _) =>
            {
                Interlocked.Increment(ref requests);
                throw new InvalidOperationException("an E2EE join must not reach the Control API: " + req.Url);
            });

            // 1. RoomOptions.E2EE on a guest join.
            var guestRoom = new Room();
            using (var guest = OneSayTokenSource.CreateGuest(new string('E', 43), "Unity Guest E2EE", transport: stub))
            {
                OneSayException error = await ExpectRefusalAsync(() => OneSayLiveKitBridge.ConnectAsync(
                    guestRoom,
                    guest,
                    new RoomOptions { E2EE = new E2EEOptions() }));
                AssertTrue(error.Code == OneSayErrorCode.ResourceStateInvalid, "the refusal is resource_state_invalid");
                AssertTrue(guest.LastAdmission is null, "nothing was admitted");
            }
            AssertTrue(guestRoom.ConnectCallCount == 0, "Room.Connect is never called for a refused E2EE join");

            // 2. An authenticated token source that requests "e2ee" or any non-empty mode other than "none" fails closed.
            var authRoom = new Room();
            using (var control = new OneSayControlClient(bearerToken: "short_lived_user_token", transport: stub))
            {
                foreach (string mode in new[] { "e2ee", "E2EE", "e2ee_v2" })
                {
                    using (var auth = OneSayTokenSource.CreateAuthenticated(
                        control: control,
                        roomId: "room_e2ee_1",
                        appSessionId: "appsess_e2ee_1",
                        mediaEncryption: mode))
                    {
                        AssertTrue(auth.MediaEncryption == mode, "the token source reports the requested media encryption: " + mode);
                        await ExpectRefusalAsync(() => OneSayLiveKitBridge.ConnectAsync(authRoom, auth, new RoomOptions()));
                        AssertTrue(auth.LastAdmission is null, "nothing was admitted for mode: " + mode);
                    }
                }

                // 3. Explicit "none" or null requests no media encryption, so the E2EE gate does not refuse before transport.
                foreach (string? mode in new[] { (string?)null, "none" })
                {
                    int reachedTransport = 0;
                    var passThroughTransport = new InlineStubTransport((req, _) =>
                    {
                        Interlocked.Increment(ref reachedTransport);
                        throw OneSayException.NetworkUnavailable("sentinel after E2EE gate", retryable: false);
                    });
                    using (var plainControl = new OneSayControlClient(bearerToken: "short_lived_user_token", transport: passThroughTransport))
                    using (var plain = OneSayTokenSource.CreateAuthenticated(
                        control: plainControl,
                        roomId: "room_plain_1",
                        appSessionId: "appsess_plain_1",
                        mediaEncryption: mode))
                    {
                        AssertTrue(plain.MediaEncryption == mode, "plain source preserves media encryption mode");
                        bool sawTransportSentinel = false;
                        try
                        {
                            await OneSayLiveKitBridge.ConnectAsync(authRoom, plain, new RoomOptions());
                        }
                        catch (OneSayException err) when (err.ErrorType == "sdk.network")
                        {
                            sawTransportSentinel = true;
                        }
                        AssertTrue(sawTransportSentinel && reachedTransport == 1, "plain mode passes E2EE gate and reaches admission");
                    }
                }
            }
            AssertTrue(authRoom.ConnectCallCount == 0, "Room.Connect is never called for a refused E2EE admission");
            AssertTrue(Volatile.Read(ref requests) == 0, "a refused E2EE join sends no Control API request");
        }

        private static async Task<OneSayException> ExpectRefusalAsync(Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (OneSayException error)
            {
                AssertTrue(error.ErrorType == "sdk.rtc_encryption", "the refusal is sdk.rtc_encryption");
                AssertTrue(!error.Retryable, "the refusal is not retryable");
                AssertTrue(error.InnerException is null, "the refusal is OneSay's own, not a mapped upstream error");
                return error;
            }
            throw new InvalidOperationException("Assertion failed: expected an sdk.rtc_encryption refusal.");
        }

        private static string BuildSyntheticJwt(string payloadJson)
        {
            string header = Base64Url("{\"alg\":\"HS256\",\"typ\":\"JWT\"}");
            string payload = Base64Url(payloadJson);
            return header + "." + payload + ".c2ln";
        }

        private static string Base64Url(string text)
        {
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(text))
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
        }

        private static void AssertTrue(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException("Assertion failed: " + message);
            }
        }

        private sealed class InlineStubTransport : IOneSayHttpTransport
        {
            private readonly Func<OneSayHttpRequest, CancellationToken, Task<OneSayHttpResponse>> _handler;

            public InlineStubTransport(Func<OneSayHttpRequest, CancellationToken, Task<OneSayHttpResponse>> handler)
            {
                _handler = handler;
            }

            public Task<OneSayHttpResponse> SendAsync(OneSayHttpRequest request, CancellationToken cancellationToken = default)
                => _handler(request, cancellationToken);
        }

        private sealed class RecordingSynchronizationContext : SynchronizationContext
        {
            public override void Post(SendOrPostCallback d, object? state)
            {
                SynchronizationContext? previous = Current;
                SetSynchronizationContext(this);
                try
                {
                    d(state);
                }
                finally
                {
                    SetSynchronizationContext(previous);
                }
            }
        }
    }
}
