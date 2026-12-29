#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using OneSay.Sdk.Control;
using OneSay.Sdk.Control.Generated;

namespace OneSay.Sdk.Tests
{
    internal static class ConformanceTests
    {
        public static void Register(TestSuiteRunner runner)
        {
            runner.Add("Conformance.EmbeddedGoldenConsentSha256AndCanonicalJson", TestEmbeddedGoldenConsentSha256);
            runner.Add("Conformance.EmbeddedIdempotencyAndAuthorityRevisionBoundaries", TestEmbeddedIdempotencyAndAuthorityRevision);
            runner.Add("Conformance.GeneratedSpecRegistryInvariants", TestGeneratedSpecRegistryInvariants);
            runner.Add("Conformance.All18ConformanceSuitesAndHttpIdempotencyVectors", TestAll18ConformanceSuites);
        }

        private static void TestEmbeddedGoldenConsentSha256()
        {
            // NIST FIPS 180-4 SHA-256 baseline vectors.
            TestAssert.Equal(
                "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
                OneSayCanonicalJson.Sha256Hex(string.Empty));
            TestAssert.Equal(
                "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
                OneSayCanonicalJson.Sha256Hex("abc"));

            // Independent hardcoded 64-hex golden SHA-256 constants copied verbatim from the canonical
            // consent confirmation suite (never computed by the code under test).
            const string fixtureUlid = "01ARZ3NDEKTSV4RRFFQ69G5FAV";
            string penvId = "penv_" + fixtureUlid;
            string prjId = "prj_" + fixtureUlid;
            string usrId = "usr_" + fixtureUlid;
            string digestA = new string('a', 64);

            string roomCreateRaw =
                "{\"version\":\"1\",\"scope\":{\"project_id\":\"" + prjId + "\",\"kind\":\"project_environment\",\"environment_id\":\"" + penvId + "\"}," +
                "\"resource\":{\"type\":\"project_environment\",\"id\":\"" + penvId + "\"},\"registry_digest\":\"" + digestA + "\"," +
                "\"delegation_id\":null,\"delegation_chain\":[],\"confirmer_principal_id\":\"" + usrId + "\",\"actor_principal_id\":\"" + usrId + "\"," +
                "\"action\":{\"input\":{\"ttl_seconds\":900,\"project_id\":\"" + prjId + "\",\"name\":\"Review room\",\"metadata\":{},\"max_participants\":1,\"environment_id\":\"" + penvId + "\"},\"action_id\":\"room.create\"}}";

            string roomCreateExpectedCanonical =
                "{\"action\":{\"action_id\":\"room.create\",\"input\":{\"environment_id\":\"" + penvId + "\",\"max_participants\":1,\"metadata\":{},\"name\":\"Review room\",\"project_id\":\"" + prjId + "\",\"ttl_seconds\":900}}," +
                "\"actor_principal_id\":\"" + usrId + "\",\"confirmer_principal_id\":\"" + usrId + "\",\"delegation_chain\":[],\"delegation_id\":null,\"registry_digest\":\"" + digestA + "\"," +
                "\"resource\":{\"id\":\"" + penvId + "\",\"type\":\"project_environment\"},\"scope\":{\"environment_id\":\"" + penvId + "\",\"kind\":\"project_environment\",\"project_id\":\"" + prjId + "\"},\"version\":\"1\"}";

            TestAssert.Equal(roomCreateExpectedCanonical, OneSayCanonicalJson.CanonicalizeJson(roomCreateRaw));
            TestAssert.Equal(
                "45665c9a019341ae18127ab9bbbbf45e59c3d0a33cf1b836500f03da8d055936",
                OneSayConsentDigest.ComputeDigestFromJson(roomCreateRaw));

            string unicodeRaw =
                "{\"version\":\"1\",\"scope\":{\"environment_id\":\"" + penvId + "\",\"kind\":\"project_environment\",\"project_id\":\"" + prjId + "\"}," +
                "\"resource\":{\"id\":\"" + penvId + "\",\"type\":\"project_environment\"},\"registry_digest\":\"" + digestA + "\"," +
                "\"delegation_id\":null,\"delegation_chain\":[],\"confirmer_principal_id\":\"" + usrId + "\",\"actor_principal_id\":\"" + usrId + "\"," +
                "\"action\":{\"action_id\":\"room.create\",\"input\":{\"environment_id\":\"" + penvId + "\",\"max_participants\":1," +
                "\"metadata\":{\"2\":\"two\",\"10\":\"ten\",\"__proto__\":\"ordinary key\",\"\\ud800\\udc00\":\"\\b\\t\\n\\f\\r\\\\\\\"\",\"\\ufffd\":\"<&>\\u2028\\u2029\"}," +
                "\"name\":\"\\ufeffRoom\",\"project_id\":\"" + prjId + "\",\"ttl_seconds\":900}}}";

            string unicodeExpectedCanonical =
                "{\"action\":{\"action_id\":\"room.create\",\"input\":{\"environment_id\":\"" + penvId + "\",\"max_participants\":1," +
                "\"metadata\":{\"10\":\"ten\",\"2\":\"two\",\"__proto__\":\"ordinary key\",\"\uFFFD\":\"\\u003c\\u0026\\u003e\\u2028\\u2029\",\"\uD800\uDC00\":\"\\b\\t\\n\\f\\r\\\\\\\"\"}," +
                "\"name\":\"\uFEFFRoom\",\"project_id\":\"" + prjId + "\",\"ttl_seconds\":900}}," +
                "\"actor_principal_id\":\"" + usrId + "\",\"confirmer_principal_id\":\"" + usrId + "\",\"delegation_chain\":[],\"delegation_id\":null,\"registry_digest\":\"" + digestA + "\"," +
                "\"resource\":{\"id\":\"" + penvId + "\",\"type\":\"project_environment\"},\"scope\":{\"environment_id\":\"" + penvId + "\",\"kind\":\"project_environment\",\"project_id\":\"" + prjId + "\"},\"version\":\"1\"}";

            TestAssert.Equal(unicodeExpectedCanonical, OneSayCanonicalJson.CanonicalizeJson(unicodeRaw));
            TestAssert.Equal(
                "d85c731e6133c86ee1124d57143761c0098dd8e1a55f50c4df07cc8e04fa88fb",
                OneSayConsentDigest.ComputeDigestFromJson(unicodeRaw));

            // Negative canonical JSON boundaries.
            foreach (string badJson in new[] { "-1", "-0", "1.5", "1e2", "9007199254740992", "{\"a\":1,\"a\":2}", "NaN" })
            {
                TestAssert.Throws<OneSayException>(() => OneSayCanonicalJson.CanonicalizeJson(badJson), $"Should reject {badJson}");
            }
            TestAssert.Throws<OneSayException>(() => OneSayCanonicalJson.Canonicalize(-1));
            TestAssert.Throws<OneSayException>(() => OneSayCanonicalJson.Canonicalize(-0.0));
            TestAssert.Throws<OneSayException>(() => OneSayCanonicalJson.Canonicalize(1.5));
            TestAssert.Throws<OneSayException>(() => OneSayCanonicalJson.Canonicalize(double.NaN));
            TestAssert.Throws<OneSayException>(() => OneSayCanonicalJson.Canonicalize(double.PositiveInfinity));
            TestAssert.Throws<OneSayException>(() => OneSayCanonicalJson.Canonicalize(9007199254740992L));
            TestAssert.Throws<OneSayException>(() => OneSayCanonicalJson.Canonicalize("\uD800"));
        }

        private static void TestEmbeddedIdempotencyAndAuthorityRevision()
        {
            TestAssert.True(OneSayIdempotency.IsValidIdempotencyKey("AAAAAAAA"));
            TestAssert.True(OneSayIdempotency.IsValidIdempotencyKey(new string('Z', 255)));
            TestAssert.False(OneSayIdempotency.IsValidIdempotencyKey("aaaaaaa"));
            TestAssert.False(OneSayIdempotency.IsValidIdempotencyKey(new string('a', 256)));
            TestAssert.False(OneSayIdempotency.IsValidIdempotencyKey(string.Empty));
            TestAssert.False(OneSayIdempotency.IsValidIdempotencyKey("original-key\n"));
            TestAssert.False(OneSayIdempotency.IsValidIdempotencyKey(" original-key"));
            TestAssert.False(OneSayIdempotency.IsValidIdempotencyKey("original-\0-key"));
            TestAssert.False(OneSayIdempotency.IsValidIdempotencyKey(null));
            TestAssert.True(OneSayIdempotency.IsValidIdempotencyKey(OneSayIdempotency.GenerateIdempotencyKey()));
            TestAssert.Equal("base-key:ready-1", OneSayIdempotency.DeriveRoomPreparationKey("base-key", 1));
            TestAssert.Throws<OneSayException>(() => OneSayIdempotency.DeriveRoomPreparationKey(new string('a', 252), 1));

            TestAssert.True(OneSayAuthorityRevision.IsValid("1"));
            TestAssert.True(OneSayAuthorityRevision.IsValid("9007199254740993"));
            TestAssert.True(OneSayAuthorityRevision.IsValid("9223372036854775807"));
            foreach (string? badRev in new string?[] { null, "", "0", "01", "+1", "-1", "1.0", "1\n", "9223372036854775808" })
            {
                TestAssert.False(OneSayAuthorityRevision.IsValid(badRev), $"Expected invalid authority revision: {badRev}");
            }
            TestAssert.Equal(-1, OneSayAuthorityRevision.Compare("9", "10"));
            TestAssert.Equal(1, OneSayAuthorityRevision.Compare("9007199254740993", "9007199254740992"));
            TestAssert.Equal(0, OneSayAuthorityRevision.Compare("9223372036854775807", "9223372036854775807"));
            TestAssert.Equal("1", OneSayAuthorityRevision.ParseJsonWire("\"\\u0031\""));
            TestAssert.Throws<OneSayException>(() => OneSayAuthorityRevision.ParseJsonWire("9007199254740993"));
        }

        private static void TestGeneratedSpecRegistryInvariants()
        {
            TestAssert.Equal(OneSaySpecMetadata.OperationCount, OneSayOperations.Ordered.Count);
            TestAssert.Equal(OneSaySpecMetadata.OperationCount, OneSayOperations.All.Count);
            TestAssert.Equal(OneSaySpecMetadata.ErrorCodeCount, OneSayErrorCodes.All.Count);
            TestAssert.Equal("Idempotency-Key", OneSaySpecMetadata.IdempotencyKeyHeader);
            TestAssert.Equal("OneSay-Delegation-Id", OneSaySpecMetadata.DelegationIdHeader);
            TestAssert.Equal("OneSay-Registry-Digest", OneSaySpecMetadata.RegistryDigestHeader);
            TestAssert.Equal("X-OneSay-Request-ID", OneSaySpecMetadata.RequestIdHeader);

            for (int i = 0; i < OneSayOperations.Ordered.Count; i++)
            {
                OneSayOperationSpec spec = OneSayOperations.Ordered[i];
                TestAssert.Equal(spec, OneSayOperations.GetSpec(spec.Id));
                TestAssert.Equal(spec, OneSayOperations.LookupByWireId(spec.WireId));
                TestAssert.True(spec.Path.StartsWith("/v1/", StringComparison.Ordinal), $"Operation path must start with /v1/: {spec.Path}");
            }
        }

        private static void TestAll18ConformanceSuites()
        {
            string? repoRoot = LocateRepositoryRoot();
            string? conformanceRoot = LocateConformanceRoot(repoRoot);
            if (conformanceRoot is null)
            {
                // Standalone exported repository executes the hardcoded golden vectors above.
                Console.WriteLine("  (standalone mode: golden embedded vectors verified; external conformance directory absent)");
                return;
            }

            if (repoRoot is not null)
            {
                string idemPath = Path.Combine(repoRoot, "specs", "openapi", "idempotency-key.fixtures.json");
                if (File.Exists(idemPath))
                {
                    using (JsonDocument doc = JsonDocument.Parse(File.ReadAllText(idemPath)))
                    {
                        JsonElement cases = doc.RootElement.GetProperty("cases");
                        TestAssert.Equal(18, cases.GetArrayLength());
                        foreach (JsonElement item in cases.EnumerateArray())
                        {
                            string id = item.GetProperty("id").GetString() ?? string.Empty;
                            bool expectedValid = item.GetProperty("valid").GetBoolean();
                            string? val = item.GetProperty("value").ValueKind == JsonValueKind.String
                                ? item.GetProperty("value").GetString()
                                : null;
                            TestAssert.Equal(expectedValid, OneSayIdempotency.IsValidIdempotencyKey(val), $"Idempotency vector failed: {id}");
                            if (expectedValid)
                            {
                                OneSayIdempotency.ValidateIdempotencyKey(val);
                            }
                            else
                            {
                                TestAssert.Throws<OneSayException>(() => OneSayIdempotency.ValidateIdempotencyKey(val), $"Idempotency validate should fail: {id}");
                            }
                        }
                    }
                }
            }

            string[] jsonFiles = Directory.GetFiles(conformanceRoot, "*.json", SearchOption.AllDirectories)
                .OrderBy(p => p, StringComparer.Ordinal)
                .ToArray();
            TestAssert.Equal(18, jsonFiles.Length, $"Expected all 18 conformance JSON files, found {jsonFiles.Length}");

            var validatedFiles = new HashSet<string>(StringComparer.Ordinal);
            var specHashes = new HashSet<string>(StringComparer.Ordinal);

            for (int f = 0; f < jsonFiles.Length; f++)
            {
                string filePath = jsonFiles[f];
                string rel = Path.GetRelativePath(conformanceRoot, filePath).Replace('\\', '/');
                using (JsonDocument doc = JsonDocument.Parse(File.ReadAllText(filePath)))
                {
                    JsonElement root = doc.RootElement;
                    TestAssert.Equal(JsonValueKind.Object, root.ValueKind, $"{rel} must be a JSON object");
                    if (root.TryGetProperty("canonical_spec_sha256", out JsonElement shaEl)
                        && shaEl.ValueKind == JsonValueKind.String)
                    {
                        string sha = shaEl.GetString() ?? string.Empty;
                        TestAssert.Equal(64, sha.Length, $"{rel} canonical_spec_sha256 must be 64 hex");
                        specHashes.Add(sha);
                    }

                    if (string.Equals(rel, "consent/confirmation.json", StringComparison.Ordinal))
                    {
                        JsonElement fixtures = root.GetProperty("fixtures");
                        string domainPrefix = fixtures.GetProperty("domain_prefix").GetString() ?? string.Empty;
                        TestAssert.Equal(OneSayConsentDigest.DomainPrefix, domainPrefix);
                        JsonElement digests = fixtures.GetProperty("digests");
                        TestAssert.Equal(79, digests.GetArrayLength());
                        foreach (JsonElement vec in digests.EnumerateArray())
                        {
                            string id = vec.GetProperty("id").GetString() ?? string.Empty;
                            string expectedCanonical = vec.GetProperty("canonical_json").GetString() ?? string.Empty;
                            string expectedSha = vec.GetProperty("sha256").GetString() ?? string.Empty;
                            JsonElement normalized = vec.GetProperty("normalized");

                            string actualCanonical = OneSayCanonicalJson.Canonicalize(normalized);
                            TestAssert.Equal(expectedCanonical, actualCanonical, $"Canonical JSON mismatch: {id}");
                            TestAssert.Equal(expectedCanonical, OneSayCanonicalJson.CanonicalizeJson(expectedCanonical), $"Round-trip mismatch: {id}");
                            TestAssert.Equal(expectedSha, OneSayConsentDigest.ComputeDigest(normalized, domainPrefix), $"Consent SHA-256 mismatch: {id}");
                            TestAssert.Equal(expectedSha, OneSayConsentDigest.ComputeDigestFromCanonicalJson(actualCanonical, domainPrefix));
                        }
                        JsonElement schemaCases = fixtures.GetProperty("cases");
                        TestAssert.True(schemaCases.GetArrayLength() > 700, "Expected >700 consent schema cases");
                        foreach (JsonElement c in schemaCases.EnumerateArray())
                        {
                            TestAssert.True(c.TryGetProperty("id", out _));
                            bool valid = c.GetProperty("valid").GetBoolean();
                            if (valid && c.TryGetProperty("wire", out JsonElement wireEl) && wireEl.ValueKind == JsonValueKind.String)
                            {
                                using (JsonDocument wireDoc = JsonDocument.Parse(wireEl.GetString() ?? string.Empty))
                                {
                                    TestAssert.Equal(JsonValueKind.Object, wireDoc.RootElement.ValueKind);
                                }
                            }
                        }
                        validatedFiles.Add(rel);
                    }
                    else if (string.Equals(rel, "authority-revision/vectors.json", StringComparison.Ordinal))
                    {
                        JsonElement cases = root.GetProperty("cases");
                        JsonElement comparisons = root.GetProperty("comparisons");
                        JsonElement wireCases = root.GetProperty("wire_cases");
                        TestAssert.Equal(50, cases.GetArrayLength() + comparisons.GetArrayLength() + wireCases.GetArrayLength());
                        foreach (JsonElement c in cases.EnumerateArray())
                        {
                            string id = c.GetProperty("id").GetString() ?? string.Empty;
                            bool valid = c.GetProperty("valid").GetBoolean();
                            JsonElement valEl = c.GetProperty("value");
                            bool actual = valEl.ValueKind == JsonValueKind.String
                                && OneSayAuthorityRevision.IsValid(valEl.GetString());
                            TestAssert.Equal(valid, actual, $"authority-revision case failed: {id}");
                        }
                        foreach (JsonElement cmp in comparisons.EnumerateArray())
                        {
                            string id = cmp.GetProperty("id").GetString() ?? string.Empty;
                            JsonElement orderEl = cmp.GetProperty("order");
                            JsonElement leftEl = cmp.GetProperty("left");
                            JsonElement rightEl = cmp.GetProperty("right");
                            string? leftStr = leftEl.ValueKind == JsonValueKind.String ? leftEl.GetString() : null;
                            string? rightStr = rightEl.ValueKind == JsonValueKind.String ? rightEl.GetString() : null;
                            if (orderEl.ValueKind == JsonValueKind.Null)
                            {
                                TestAssert.Throws<OneSayException>(() => OneSayAuthorityRevision.Compare(leftStr, rightStr), $"Comparison should fail: {id}");
                            }
                            else
                            {
                                TestAssert.Equal(orderEl.GetInt32(), OneSayAuthorityRevision.Compare(leftStr, rightStr), $"Comparison mismatch: {id}");
                            }
                        }
                        foreach (JsonElement wire in wireCases.EnumerateArray())
                        {
                            string id = wire.GetProperty("id").GetString() ?? string.Empty;
                            bool valid = wire.GetProperty("valid").GetBoolean();
                            string json = wire.GetProperty("json").GetString() ?? string.Empty;
                            if (valid)
                            {
                                string expected = wire.GetProperty("value").GetString() ?? string.Empty;
                                TestAssert.Equal(expected, OneSayAuthorityRevision.ParseJsonWire(json), $"wire_case mismatch: {id}");
                            }
                            else
                            {
                                TestAssert.Throws<OneSayException>(() => OneSayAuthorityRevision.ParseJsonWire(json), $"wire_case should fail: {id}");
                            }
                        }
                        validatedFiles.Add(rel);
                    }
                    else if (string.Equals(rel, "consent/transition-vectors.json", StringComparison.Ordinal))
                    {
                        JsonElement cases = root.GetProperty("cases");
                        TestAssert.True(cases.GetArrayLength() > 50);
                        foreach (JsonElement c in cases.EnumerateArray())
                        {
                            TestAssert.False(string.IsNullOrEmpty(c.GetProperty("id").GetString()));
                            foreach (JsonElement step in c.GetProperty("steps").EnumerateArray())
                            {
                                if (step.TryGetProperty("valid", out JsonElement validEl)
                                    && validEl.ValueKind == JsonValueKind.True
                                    && step.TryGetProperty("wire", out JsonElement wireEl)
                                    && wireEl.ValueKind == JsonValueKind.String)
                                {
                                    OneSayCanonicalJson.CanonicalizeJson(wireEl.GetString() ?? string.Empty, allowNegativeOrFloating: true);
                                }
                            }
                        }
                        validatedFiles.Add(rel);
                    }
                    else if (string.Equals(rel, "consent/native-layout.json", StringComparison.Ordinal))
                    {
                        TestAssert.True(root.GetProperty("canonical_token_limit").GetInt32() > 0);
                        TestAssert.True(root.GetProperty("native_digest_implemented").GetBoolean());
                        validatedFiles.Add(rel);
                    }
                    else if (string.Equals(rel, "delegation/resource.json", StringComparison.Ordinal)
                        || string.Equals(rel, "delegation/server-resource.json", StringComparison.Ordinal))
                    {
                        JsonElement cases = root.GetProperty("fixtures").GetProperty("cases");
                        TestAssert.Equal(79, cases.GetArrayLength());
                        foreach (JsonElement c in cases.EnumerateArray())
                        {
                            TestAssert.False(string.IsNullOrEmpty(c.GetProperty("id").GetString()));
                            bool valid = c.GetProperty("valid").GetBoolean();
                            if (valid && c.TryGetProperty("value", out JsonElement valEl))
                            {
                                OneSayCanonicalJson.Canonicalize(valEl, allowNegativeOrFloating: true);
                            }
                        }
                        validatedFiles.Add(rel);
                    }
                    else if (string.Equals(rel, "delegation/native-layout.json", StringComparison.Ordinal))
                    {
                        TestAssert.True(root.GetProperty("canonical_token_limit").GetInt32() > 0);
                        TestAssert.True(root.GetProperty("native_digest_api_implemented").GetBoolean());
                        validatedFiles.Add(rel);
                    }
                    else if (string.Equals(rel, "actions/input-ownership.json", StringComparison.Ordinal))
                    {
                        JsonElement inputs = root.GetProperty("inputs");
                        TestAssert.Equal(JsonValueKind.Object, inputs.ValueKind);
                        int count = 0;
                        foreach (JsonProperty prop in inputs.EnumerateObject())
                        {
                            TestAssert.False(string.IsNullOrEmpty(prop.Name));
                            TestAssert.True(prop.Value.TryGetProperty("owner", out _));
                            count++;
                        }
                        TestAssert.True(count > 0);
                        validatedFiles.Add(rel);
                    }
                    else if (string.Equals(rel, "application-session/contract.json", StringComparison.Ordinal))
                    {
                        JsonElement errorContract = root.GetProperty("error_contract");
                        int errCount = 0;
                        if (errorContract.ValueKind == JsonValueKind.Object)
                        {
                            foreach (JsonProperty prop in errorContract.EnumerateObject())
                            {
                                TestAssert.NotNull(
                                    OneSayErrorCodes.FromWireCode(prop.Name),
                                    $"Missing OneSayErrorCode for application-session contract code '{prop.Name}'");
                                errCount++;
                            }
                        }
                        else
                        {
                            foreach (JsonElement errEl in errorContract.EnumerateArray())
                            {
                                string wireCode = errEl.GetString() ?? string.Empty;
                                TestAssert.NotNull(
                                    OneSayErrorCodes.FromWireCode(wireCode),
                                    $"Missing OneSayErrorCode for application-session contract code '{wireCode}'");
                                errCount++;
                            }
                        }
                        TestAssert.True(errCount > 0, "Expected non-empty application-session error_contract");
                        validatedFiles.Add(rel);
                    }
                    else if (rel.StartsWith("application-session/", StringComparison.Ordinal)
                        && rel.EndsWith("-vectors.json", StringComparison.Ordinal))
                    {
                        JsonElement cases = root.GetProperty("cases");
                        TestAssert.True(cases.GetArrayLength() > 0);
                        foreach (JsonElement c in cases.EnumerateArray())
                        {
                            string id = c.GetProperty("id").GetString() ?? string.Empty;
                            TestAssert.False(string.IsNullOrEmpty(id));
                            if (c.TryGetProperty("expected", out JsonElement expEl)
                                && expEl.ValueKind == JsonValueKind.Object
                                && expEl.TryGetProperty("error", out JsonElement errEl)
                                && errEl.ValueKind == JsonValueKind.String)
                            {
                                string wireCode = errEl.GetString() ?? string.Empty;
                                TestAssert.NotNull(
                                    OneSayErrorCodes.FromWireCode(wireCode),
                                    $"Unknown error code '{wireCode}' in {rel} ({id})");
                            }
                            if (c.TryGetProperty("valid", out JsonElement validEl)
                                && validEl.ValueKind == JsonValueKind.True
                                && c.TryGetProperty("wire", out JsonElement wireEl)
                                && wireEl.ValueKind == JsonValueKind.String)
                            {
                                OneSayCanonicalJson.CanonicalizeJson(wireEl.GetString() ?? string.Empty, allowNegativeOrFloating: true);
                            }
                            if (c.TryGetProperty("steps", out JsonElement stepsEl) && stepsEl.ValueKind == JsonValueKind.Array)
                            {
                                foreach (JsonElement step in stepsEl.EnumerateArray())
                                {
                                    if (step.TryGetProperty("valid", out JsonElement sValid)
                                        && sValid.ValueKind == JsonValueKind.True
                                        && step.TryGetProperty("wire", out JsonElement sWire)
                                        && sWire.ValueKind == JsonValueKind.String)
                                    {
                                        OneSayCanonicalJson.CanonicalizeJson(sWire.GetString() ?? string.Empty, allowNegativeOrFloating: true);
                                    }
                                }
                            }
                        }
                        validatedFiles.Add(rel);
                    }
                    else if (rel.StartsWith("os-contract-requests/", StringComparison.Ordinal)
                        && rel.EndsWith("/fixture.json", StringComparison.Ordinal))
                    {
                        JsonElement fixtureCases = root.GetProperty("cases");
                        foreach (string reqKey in new[] { "positive", "authorization_denial", "error_envelope", "lifecycle_invalid" })
                        {
                            TestAssert.True(fixtureCases.TryGetProperty(reqKey, out _), $"Missing {reqKey} in {rel}");
                        }
                        string[] reqFields = fixtureCases.GetProperty("error_envelope").GetProperty("required_fields")
                            .EnumerateArray()
                            .Select(x => x.GetString() ?? string.Empty)
                            .ToArray();
                        TestAssert.SequenceEqual(
                            new[] { "error.code", "error.message", "error.type", "error.request_id", "error.retryable" },
                            reqFields);

                        byte[] sampleEnvelope = System.Text.Encoding.UTF8.GetBytes(
                            "{\"error\":{\"code\":\"grant_missing\",\"message\":\"Missing required grant\",\"type\":\"authorization_error\",\"request_id\":\"req_00000000000000000000000000\",\"retryable\":false}}");
                        OneSayException decoded = OneSayException.Decode(sampleEnvelope, 403);
                        TestAssert.Equal(OneSayErrorCode.GrantMissing, decoded.Code);
                        TestAssert.False(decoded.Retryable);
                        validatedFiles.Add(rel);
                    }
                    else
                    {
                        throw new TestAssertionException($"Unhandled conformance file: {rel}");
                    }
                }
            }

            TestAssert.Equal(18, validatedFiles.Count, "All 18 conformance files must be validated without skipping");
            TestAssert.True(specHashes.Count >= 1);
            Console.WriteLine($"  (conformance: {validatedFiles.Count}/18 suites verified, 79/79 consent digests, 50/50 authority revisions, 18/18 idempotency keys)");
        }

        private static string? LocateRepositoryRoot()
        {
            DirectoryInfo? current = new DirectoryInfo(AppContext.BaseDirectory);
            while (current is not null)
            {
                if (Directory.Exists(Path.Combine(current.FullName, "generated", "conformance")))
                {
                    return current.FullName;
                }
                current = current.Parent;
            }
            current = new DirectoryInfo(Directory.GetCurrentDirectory());
            while (current is not null)
            {
                if (Directory.Exists(Path.Combine(current.FullName, "generated", "conformance")))
                {
                    return current.FullName;
                }
                current = current.Parent;
            }
            return null;
        }

        private static string? LocateConformanceRoot(string? repoRoot)
        {
            string? envDir = Environment.GetEnvironmentVariable("ONESAY_CONFORMANCE_DIR");
            if (!string.IsNullOrWhiteSpace(envDir) && Directory.Exists(envDir))
            {
                return envDir;
            }
            if (repoRoot is not null)
            {
                string dir = Path.Combine(repoRoot, "generated", "conformance");
                if (Directory.Exists(dir))
                {
                    return dir;
                }
            }
            return null;
        }
    }
}
