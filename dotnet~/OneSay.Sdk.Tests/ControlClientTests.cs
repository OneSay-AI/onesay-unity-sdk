#nullable enable

using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using OneSay.Sdk.Control;
using OneSay.Sdk.Control.Generated;

namespace OneSay.Sdk.Tests
{
    internal static class ControlClientTests
    {
        public static void Register(TestSuiteRunner runner)
        {
            runner.AddAsync("Control.RejectsServerApiKeysAndWhitespaceAtInitAndProvider", TestRejectsServerApiKeys);
            runner.AddAsync("Control.RegistryDigestHeaderAndUnservedProtocolGate", TestRegistryDigestHeaderGate);
            runner.AddAsync("Control.AnonymousEndpointsOmitAuthorizationAndSupport204", TestAnonymousAnd204);
            runner.Add("Control.EnvironmentValidationAndErrorDecoding", TestEnvironmentAndErrors);
            runner.AddAsync("Control.HardwarePairingQrParsingCrockfordAndZeroSecretGuard", TestHardwarePairing);
        }

        private static async Task TestRejectsServerApiKeys()
        {
            string fakeLiveKey = "osp" + "_" + "live" + "_" + "abc1234567890";
            string fakeDevKey = "osp" + "_" + "dev" + "_" + "xyz9876543210";

            foreach (string bad in new[]
            {
                fakeLiveKey,
                fakeDevKey,
                "OSP_LIVE_UPPERCASE",
                "Bearer " + fakeLiveKey,
                "bearer   " + fakeLiveKey,
                "BEARER  Bearer\t" + fakeLiveKey,
                "  " + fakeLiveKey + "  ",
                "osp_custom_prefix",
            })
            {
                TestAssert.True(OneSayControlClient.IsForbiddenClientCredential(bad), $"Expected forbidden: {bad}");
                OneSayException initErr = TestAssert.Throws<OneSayException>(() => new OneSayControlClient(bearerToken: bad));
                TestAssert.Equal("sdk.forbidden_server_credential", initErr.ErrorType);
            }

            // Internal whitespace & control chars must also be rejected.
            foreach (string badToken in new[] { "token with space", "token\tvalue", "token\r\nInjected: 1", "   " })
            {
                TestAssert.Throws<OneSayException>(() => new OneSayControlClient(bearerToken: badToken));
            }

            // Dynamic tokenProvider returning osp_* or Bearer osp_* must fail closed on invocation.
            var stub = new StubHttpTransport((_, __) =>
                Task.FromResult(new OneSayHttpResponse(200, null, Encoding.UTF8.GetBytes("{\"data\":[]}"))));

            int calls = 0;
            using (var client = new OneSayControlClient(
                tokenProvider: _ =>
                {
                    calls++;
                    return Task.FromResult(calls == 1 ? "Bearer   " + fakeLiveKey : "token with internal space");
                },
                transport: stub))
            {
                OneSayException firstErr = await TestAssert.ThrowsAsync<OneSayException>(
                    () => client.ListMyDevicesAsync()).ConfigureAwait(false);
                TestAssert.Equal("sdk.forbidden_server_credential", firstErr.ErrorType);

                OneSayException secondErr = await TestAssert.ThrowsAsync<OneSayException>(
                    () => client.ListMyDevicesAsync()).ConfigureAwait(false);
                TestAssert.Equal(OneSayErrorCode.TokenInvalid, secondErr.Code);

                TestAssert.Equal(0, stub.CapturedRequests.Count);
            }
        }

        private static async Task TestRegistryDigestHeaderGate()
        {
            var stub = new StubHttpTransport((req, _) =>
            {
                if (req.Url.Contains("/v1/rtc/connections/conn_demo_1", StringComparison.Ordinal))
                {
                    return Task.FromResult(new OneSayHttpResponse(200, null, Encoding.UTF8.GetBytes(
                        "{\"data\":{\"connection_id\":\"conn_demo_1\",\"room_id\":\"room_demo_1\",\"participant_id\":\"part_demo_1\",\"app_session_id\":\"appsess_demo_1\",\"service_kind\":\"livekit\",\"connection_generation\":1,\"state\":\"active\",\"expires_at\":\"2026-12-08T18:00:00Z\"}}")));
                }
                if (req.Url.Contains("/v1/devices/dev_demo_1/agent-calls", StringComparison.Ordinal)
                    || req.Url.Contains("/v1/me/devices", StringComparison.Ordinal))
                {
                    return Task.FromResult(new OneSayHttpResponse(200, null, Encoding.UTF8.GetBytes("{\"data\":[]}")));
                }
                return Task.FromResult(new OneSayHttpResponse(200, null, Encoding.UTF8.GetBytes(
                    "{\"data\":{\"connection_id\":\"conn_demo_1\",\"room_id\":\"room_demo_1\",\"participant_id\":\"part_demo_1\",\"app_session_id\":\"appsess_demo_1\",\"service_kind\":\"livekit\",\"connection_generation\":1,\"state\":\"prepared\",\"expires_at\":\"2026-12-08T18:00:00Z\",\"connection_material\":{\"type\":\"livekit.v1\",\"server_url\":\"wss://realtime.onesay.com\",\"access_token\":\"" + TestAssert.BuildSyntheticJwt("{\"sub\":\"u1\"}") + "\",\"expires_at\":\"2026-12-08T18:00:00Z\"},\"capabilities\":{\"audio\":true,\"data_packets\":true,\"data_tracks\":false,\"e2ee\":false}}}")));
            });

            // Unserved contract protocol (e.g. V7 when present in generated spec) must fail closed at init and per-call.
            OneSayContractProtocol? unservedV7 = OneSayContractProtocol.FromVersion(7);
            if (unservedV7 is not null && !unservedV7.Served)
            {
                TestAssert.Throws<OneSayException>(() => new OneSayControlClient(
                    bearerToken: "short_lived_user_token_abc",
                    contractProtocol: unservedV7,
                    transport: stub));
                TestAssert.Throws<OneSayException>(() => new OneSayControlClient(
                    bearerToken: "short_lived_user_token_abc",
                    registryDigest: unservedV7.Digest,
                    transport: stub));
            }

            OneSayContractProtocol servedCurrent = OneSayContractProtocol.Current;
            TestAssert.True(servedCurrent.Served);

            using (var client = new OneSayControlClient(
                bearerToken: "short_lived_user_token_abc",
                contractProtocol: servedCurrent,
                transport: stub))
            {
                // 1. AdmitsRegistryDigest == true && !IsDevicePrincipal -> sends OneSay-Registry-Digest + Delegation + Idempotency-Key.
                await client.CreateRtcConnectionAsync(
                    new RTCConnectionCreateRequest("room_demo_1", "appsess_demo_1"),
                    idempotencyKey: "onesay-test-key-0001",
                    delegationId: "dlg_demo_1").ConfigureAwait(false);

                OneSayHttpRequest createReq = stub.CapturedRequests[0];
                TestAssert.Equal("Bearer short_lived_user_token_abc", createReq.Headers["Authorization"]);
                TestAssert.Equal(servedCurrent.Digest, createReq.Headers[OneSaySpecMetadata.RegistryDigestHeader]);
                TestAssert.Equal("onesay-test-key-0001", createReq.Headers[OneSaySpecMetadata.IdempotencyKeyHeader]);
                TestAssert.Equal("dlg_demo_1", createReq.Headers[OneSaySpecMetadata.DelegationIdHeader]);

                // 2. AdmitsRegistryDigest == false -> MUST NOT send OneSay-Registry-Digest; explicit override rejected.
                await client.GetRtcConnectionAsync("conn_demo_1").ConfigureAwait(false);
                TestAssert.False(stub.CapturedRequests[1].Headers.ContainsKey(OneSaySpecMetadata.RegistryDigestHeader));
                await TestAssert.ThrowsAsync<OneSayException>(
                    () => client.ExecuteRawAsync(
                        OneSayOperationId.GetRtcConnection,
                        pathParams: new Dictionary<string, string> { ["connection_id"] = "conn_demo_1" },
                        registryDigest: servedCurrent.Digest)).ConfigureAwait(false);

                // 3. Device-principal op -> MUST NOT send OneSay-Registry-Digest; explicit override rejected.
                await client.GetDeviceAgentCallAsync("dev_demo_1").ConfigureAwait(false);
                TestAssert.False(stub.CapturedRequests[2].Headers.ContainsKey(OneSaySpecMetadata.RegistryDigestHeader));
                await TestAssert.ThrowsAsync<OneSayException>(
                    () => client.ExecuteRawAsync(
                        OneSayOperationId.GetDeviceAgentCall,
                        pathParams: new Dictionary<string, string> { ["device_id"] = "dev_demo_1" },
                        registryDigest: servedCurrent.Digest)).ConfigureAwait(false);

                // 4. Explicit unserved V7 digest rejected per-call.
                if (unservedV7 is not null && !unservedV7.Served)
                {
                    await TestAssert.ThrowsAsync<OneSayException>(
                        () => client.CreateRtcConnectionAsync(
                            new RTCConnectionCreateRequest("room_demo_1", "appsess_demo_1"),
                            registryDigest: unservedV7.Digest)).ConfigureAwait(false);
                }

                // 5. ListMyDevices has minimumProtocol 7. While protocol 7 is unserved it must NOT auto-attach the digest; once it
                //    is served it carries the client's declared digest, as every served operation that admits the declaration does.
                await client.ListMyDevicesAsync().ConfigureAwait(false);
                OneSayContractProtocol? pairingProtocol = OneSayContractProtocol.FromVersion(7);
                if (pairingProtocol is not null && pairingProtocol.Served)
                {
                    TestAssert.Equal(servedCurrent.Digest, stub.CapturedRequests[3].Headers[OneSaySpecMetadata.RegistryDigestHeader]);
                }
                else
                {
                    TestAssert.False(stub.CapturedRequests[3].Headers.ContainsKey(OneSaySpecMetadata.RegistryDigestHeader));
                }
            }
        }

        private static async Task TestAnonymousAnd204()
        {
            string guestSecret = new string('A', 43);
            string rejoinSecret = new string('B', 43);
            string jwt = TestAssert.BuildSyntheticJwt("{\"sub\":\"guest_1\"}");

            var stub = new StubHttpTransport((req, _) =>
            {
                if (req.Url.EndsWith("/v1/agent-calls/join", StringComparison.Ordinal))
                {
                    string body = "{\"data\":{\"agent_call_link_id\":\"acl_demo_1\",\"connection_id\":\"conn_demo_1\",\"room_id\":\"room_demo_1\",\"participant_id\":\"part_demo_1\",\"service_kind\":\"livekit\",\"connection_generation\":1,\"state\":\"prepared\",\"expires_at\":\"2026-12-08T18:00:00Z\",\"connection_material\":{\"type\":\"livekit.v1\",\"server_url\":\"wss://realtime.onesay.com\",\"access_token\":\"" + jwt + "\",\"expires_at\":\"2026-12-08T18:00:00Z\"},\"capabilities\":{\"audio\":true,\"data_packets\":true,\"data_tracks\":false,\"e2ee\":false},\"microphone_publication\":{\"publication_id\":\"pub_demo_1\",\"binding_material\":{\"type\":\"livekit.v1\",\"bind_handle\":\"mic\",\"expires_at\":\"2026-12-08T18:00:00Z\"}},\"rejoin_secret\":\"" + rejoinSecret + "\"}}";
                    return Task.FromResult(new OneSayHttpResponse(200, null, Encoding.UTF8.GetBytes(body)));
                }
                if (req.Url.Contains("/v1/agent-calls/visitor-consent/", StringComparison.Ordinal))
                {
                    string state = req.Url.EndsWith("/grant", StringComparison.Ordinal) ? "granted" : "withdrawn";
                    string body = "{\"data\":{\"visitor_content_consent_id\":\"vcc_demo_1\",\"room_id\":\"room_demo_1\",\"purpose\":\"agent_conversation_memory\",\"state\":\"" + state + "\",\"consent_epoch\":2,\"updated_at\":\"2026-12-08T18:00:00Z\"}}";
                    return Task.FromResult(new OneSayHttpResponse(200, null, Encoding.UTF8.GetBytes(body)));
                }
                // Return HTTP 204 No Content with empty body for no-content test.
                return Task.FromResult(new OneSayHttpResponse(204, new Dictionary<string, string> { ["X-OneSay-Request-ID"] = "req_00000000000000000000000000" }, Array.Empty<byte>()));
            });

            // Even when initialized with a bearer token, anonymous /v1/agent-calls/* endpoints must NEVER send Authorization.
            using (var client = new OneSayControlClient(bearerToken: "short_lived_user_token_xyz", transport: stub))
            {
                await client.JoinAgentCallAsync(new AgentCallJoinRequest(guestSecret, "Visitor")).ConfigureAwait(false);
                await client.GrantVisitorContentConsentAsync(new VisitorConsentRequest(guestSecret, rejoinSecret, "v1")).ConfigureAwait(false);
                await client.WithdrawVisitorContentConsentAsync(new VisitorConsentWithdrawRequest(guestSecret, rejoinSecret)).ConfigureAwait(false);

                for (int i = 0; i < 3; i++)
                {
                    TestAssert.False(
                        stub.CapturedRequests[i].Headers.ContainsKey("Authorization"),
                        $"Anonymous endpoint #{i} must not send Authorization header");
                }
                // Grant and Withdraw attach protocol 6 digest automatically.
                OneSayContractProtocol v6 = OneSayContractProtocol.FromVersion(6)!;
                TestAssert.Equal(v6.Digest, stub.CapturedRequests[1].Headers[OneSaySpecMetadata.RegistryDigestHeader]);
                TestAssert.Equal(v6.Digest, stub.CapturedRequests[2].Headers[OneSaySpecMetadata.RegistryDigestHeader]);

                // HTTP 204 No Content must decode cleanly to null JsonElement without error.
                OneSayResponse<JsonElement?> noContent = await client.ExecuteJsonOrNoContentAsync(
                    OneSayOperationId.GetRtcConnection,
                    pathParams: new Dictionary<string, string> { ["connection_id"] = "conn_204" }).ConfigureAwait(false);
                TestAssert.Equal(204, noContent.StatusCode);
                TestAssert.Null(noContent.Value);
                TestAssert.Equal("req_00000000000000000000000000", noContent.RequestId);
            }
        }

        private static void TestEnvironmentAndErrors()
        {
            TestAssert.Equal("https://api.onesay.com", OneSayEnvironment.Production.BaseUrl);
            TestAssert.Equal("https://api.onesay.com/v1", OneSayEnvironment.Production.ApiBaseUrl);

            OneSayEnvironment custom1 = OneSayEnvironment.Custom("https://api.example.invalid/v1/");
            OneSayEnvironment custom2 = OneSayEnvironment.Custom("https://API.EXAMPLE.INVALID");
            TestAssert.Equal("https://api.example.invalid", custom1.BaseUrl);
            TestAssert.True(custom1.Equals(custom2));

            OneSayEnvironment local = OneSayEnvironment.Custom("http://127.0.0.1:8080/v1");
            TestAssert.Equal("http://127.0.0.1:8080", local.BaseUrl);

            string retiredDomain = string.Join(".", new[] { "onesay", "io" });
            foreach (string badUrl in new[]
            {
                "",
                "http://api.example.invalid",
                "https://user:pass@api.example.invalid",
                "https://api.example.invalid?x=1",
                "https://api.example.invalid#frag",
                "https://api." + retiredDomain,
                "https://" + retiredDomain,
                "https://api.example.invalid:99999",
            })
            {
                TestAssert.Throws<ArgumentException>(() => OneSayEnvironment.Custom(badUrl), $"Expected invalid URL: {badUrl}");
            }

            // Retry-After parsing (delta-seconds and IMF-fixdate).
            TestAssert.Equal(2500L, OneSayException.ParseRetryAfterMs("2.5"));
            TestAssert.Equal(86400000L, OneSayException.ParseRetryAfterMs("999999"));
            TestAssert.Null(OneSayException.ParseRetryAfterMs("-5"));
            var reference = new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
            TestAssert.Equal(30000L, OneSayException.ParseRetryAfterMs("Tue, 08 Dec 2026 12:00:30 GMT", reference));

            // Canonical error decoding.
            byte[] envJson = Encoding.UTF8.GetBytes(
                "{\"error\":{\"code\":\"rate_limited\",\"message\":\"Too many requests\",\"type\":\"rate_limit_error\",\"request_id\":\"req_00000000000000000000000000\",\"retryable\":true,\"details\":{\"retry_after_ms\":1500}}}");
            OneSayException err = OneSayException.Decode(envJson, 429);
            TestAssert.Equal(OneSayErrorCode.RateLimited, err.Code);
            TestAssert.Equal("rate_limited", err.RawCode);
            TestAssert.Equal(1500L, err.RetryAfterMs);
            TestAssert.True(err.Retryable);

            // Non-JSON 302 -> sdk.redirect_refused.
            OneSayException redirErr = OneSayException.Decode(Array.Empty<byte>(), 302);
            TestAssert.Equal("sdk.redirect_refused", redirErr.ErrorType);
            TestAssert.False(redirErr.Retryable);

            // NIT-1: Path parameters "." and ".." are explicitly rejected fail-closed.
            using (var pathClient = new OneSayControlClient(bearerToken: "short_lived_user_token_path", transport: new StubHttpTransport((_, _) =>
                Task.FromResult(new OneSayHttpResponse(200, null, Encoding.UTF8.GetBytes("{}"))))))
            {
                foreach (string dotSeg in new[] { ".", ".." })
                {
                    TestAssert.Throws<OneSayException>(() =>
                        pathClient.GetRtcConnectionAsync(dotSeg).GetAwaiter().GetResult());
                }
            }
        }

        private static async Task TestHardwarePairing()
        {
            // Crockford Base32 normalization: O->0, I/L->1, separators stripped.
            TestAssert.Equal("011234", OneSayHardwarePairing.NormalizePairingUserCode("o-i l_2·3\u20144"));
            TestAssert.Equal("011-234", OneSayHardwarePairing.FormatPairingUserCode("oil234"));
            foreach (string badCode in new[] { "", "12345", "1234567", "ABCDEU", "AB12\u4E2D3" })
            {
                OneSayException ex = TestAssert.Throws<OneSayException>(
                    () => OneSayHardwarePairing.NormalizePairingUserCode(badCode),
                    $"Expected invalid code: {badCode}");
                TestAssert.Equal(OneSayErrorCode.PairingCodeInvalid, ex.Code);
            }

            // Valid exact path whitelist: /pair, /pair/, /cloud/pair, /cloud/pair/.
            ParsedPairingQrCode p1 = OneSayHardwarePairing.ParsePairingQrUrl(
                "https://pair.example.invalid/pair?code=ab-cd-12",
                allowedHosts: new[] { "pair.example.invalid" });
            TestAssert.Equal("pair.example.invalid", p1.Host);
            TestAssert.Equal("/pair", p1.Path);
            TestAssert.Equal("ABCD12", p1.UserCode);
            TestAssert.Equal("ABC-D12", p1.FormattedUserCode);

            ParsedPairingQrCode p2 = OneSayHardwarePairing.ParsePairingQrUrl("https://pair.example.invalid/cloud/pair/?user_code=o1l-234");
            TestAssert.Equal("/cloud/pair", p2.Path);
            TestAssert.Equal("011234", p2.UserCode);

            ParsedPairingQrCode p3 = OneSayHardwarePairing.ParsePairingQrUrl("http://localhost:3000/pair/?code=234567");
            TestAssert.Equal("localhost", p3.Host);
            TestAssert.Equal("/pair", p3.Path);

            // Reject #fragment, duplicate code/user_code, non-whitelisted paths (/pair///, /pair/extra), credentials, legacy domain.
            string retiredDomain = string.Join(".", new[] { "onesay", "io" });
            foreach (string badUrl in new[]
            {
                "https://pair.example.invalid/pair?code=ABCD12#fragment",
                "https://pair.example.invalid/pair?code=ABCD12&code=EFGH34",
                "https://pair.example.invalid/pair?code=ABCD12&user_code=ABCD12",
                "https://pair.example.invalid/pair///?code=ABCD12",
                "https://pair.example.invalid/pair/extra?code=ABCD12",
                "https://pair.example.invalid/other?code=ABCD12",
                "http://pair.example.invalid/pair?code=ABCD12",
                "https://user:pass@pair.example.invalid/pair?code=ABCD12",
                "https://app." + retiredDomain + "/pair?code=ABCD12",
                "https://pair.example.invalid/pair?code=",
            })
            {
                TestAssert.Throws<OneSayException>(
                    () => OneSayHardwarePairing.ParsePairingQrUrl(badUrl),
                    $"Expected ParsePairingQrUrl rejection for: {badUrl}");
            }

            // Host allowlist enforcement.
            TestAssert.Throws<OneSayException>(() =>
                OneSayHardwarePairing.ParsePairingQrUrl(
                    "https://other.example.invalid/pair?code=ABCD12",
                    allowedHosts: new[] { "pair.example.invalid" }));

            // Zero-secret response guard + full Lookup / Claim / ListMyDevices flow.
            bool leakSecret = false;
            var stub = new StubHttpTransport((req, _) =>
            {
                if (leakSecret)
                {
                    return Task.FromResult(new OneSayHttpResponse(200, null, Encoding.UTF8.GetBytes(
                        "{\"data\":{\"session_id\":\"ps_1\",\"device_secret\":\"leaked\"}}")));
                }
                if (req.Url.Contains("/v1/device-pairings/lookup", StringComparison.Ordinal))
                {
                    TestAssert.True(req.Url.EndsWith("?user_code=011234", StringComparison.Ordinal));
                    return Task.FromResult(new OneSayHttpResponse(200, null, Encoding.UTF8.GetBytes(
                        "{\"data\":{\"session_id\":\"ps_1\",\"status\":\"pending\",\"board_family\":\"esp32s3\",\"hardware_short_id\":\"hw1\",\"model\":\"box\",\"ownership_state\":\"unclaimed\",\"expires_at\":\"2026-12-08T18:00:00Z\",\"workspaces\":[]}}")));
                }
                if (req.Url.Contains("/v1/device-pairings/claim", StringComparison.Ordinal))
                {
                    return Task.FromResult(new OneSayHttpResponse(200, null, Encoding.UTF8.GetBytes(
                        "{\"data\":{\"session_id\":\"ps_1\",\"status\":\"claimed\",\"device\":{\"id\":\"dev_demo_1\",\"project_id\":\"prj_demo_1\",\"environment_id\":\"penv_demo_1\",\"application_id\":\"app_demo_1\",\"name\":\"My Speaker\",\"model\":\"box\",\"status\":\"active\",\"firmware_version\":\"0.1.0\",\"sdk_version\":\"0.1.0\",\"metadata\":{},\"created_at\":\"2026-12-08T18:00:00Z\",\"updated_at\":\"2026-12-08T18:00:00Z\"},\"organization_id\":\"org_1\",\"project_id\":\"prj_demo_1\",\"environment_id\":\"penv_demo_1\",\"application_id\":\"app_demo_1\",\"reused_existing_device\":false,\"standing_consent_required\":false}}")));
                }
                return Task.FromResult(new OneSayHttpResponse(200, null, Encoding.UTF8.GetBytes("{\"data\":[]}")));
            });

            using (var client = new OneSayControlClient(bearerToken: "short_lived_user_token_pair", transport: stub))
            {
                OneSayResponse<DevicePairingLookupResource> lookup = await OneSayHardwarePairing.LookupDevicePairingAsync(client, "o1l-234").ConfigureAwait(false);
                TestAssert.Equal("ps_1", lookup.Value.SessionId);

                OneSayResponse<DevicePairingClaimResource> claim = await OneSayHardwarePairing.ClaimDevicePairingAsync(
                    client,
                    new DevicePairingConfirmRequest("o1l-234", "personal_default")).ConfigureAwait(false);
                TestAssert.Equal("claimed", claim.Value.Status);

                OneSayResponse<IReadOnlyList<MyDeviceSummary>> list = await OneSayHardwarePairing.ListMyDevicesAsync(client).ConfigureAwait(false);
                TestAssert.Equal(0, list.Value.Count);

                leakSecret = true;
                OneSayException secretViolation = await TestAssert.ThrowsAsync<OneSayException>(
                    () => client.LookupDevicePairingAsync("ABCD12")).ConfigureAwait(false);
                TestAssert.Equal("sdk.pairing_secret_violation", secretViolation.ErrorType);
            }
        }
    }
}
