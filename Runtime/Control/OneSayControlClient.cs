#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OneSay.Sdk.Control.Generated;

namespace OneSay.Sdk.Control
{
    /// <summary>Async delegate returning a short-lived user or device bearer token.</summary>
    public delegate Task<string> OneSayTokenProvider(CancellationToken cancellationToken);

    /// <summary>Typed wrapper pairing a decoded response payload with HTTP status, headers, and X-OneSay-Request-ID.</summary>
    public sealed class OneSayResponse<T>
    {
        public OneSayResponse(
            T value,
            int statusCode,
            string? requestId,
            IReadOnlyDictionary<string, string> headers)
        {
            Value = value;
            StatusCode = statusCode;
            RequestId = requestId;
            Headers = headers ?? throw new ArgumentNullException(nameof(headers));
        }

        public T Value { get; }
        public int StatusCode { get; }
        public string? RequestId { get; }
        public IReadOnlyDictionary<string, string> Headers { get; }
    }

    /// <summary>Result of POST /v1/rtc/connections: either immediate 200/201 admission or 202 room preparation.</summary>
    public sealed class OneSayRtcConnectionCreateResult
    {
        public OneSayRtcConnectionCreateResult(
            RTCConnectionAdmissionResource? admitted = null,
            RTCRoomPreparationAcceptedResource? preparing = null)
        {
            Admitted = admitted;
            Preparing = preparing;
        }

        public RTCConnectionAdmissionResource? Admitted { get; }
        public RTCRoomPreparationAcceptedResource? Preparing { get; }
        public bool IsAdmitted => Admitted is not null;
        public bool IsPreparing => Preparing is not null;
    }

    /// <summary>Result of POST /v1/devices/{device_id}/agent-calls: either 200/201 active call or 202 room preparation.</summary>
    public sealed class OneSayDeviceAgentCallStartResult
    {
        public OneSayDeviceAgentCallStartResult(
            DeviceAgentCallResource? started = null,
            RTCRoomPreparationAcceptedResource? preparing = null)
        {
            Started = started;
            Preparing = preparing;
        }

        public DeviceAgentCallResource? Started { get; }
        public RTCRoomPreparationAcceptedResource? Preparing { get; }
        public bool IsStarted => Started is not null;
        public bool IsPreparing => Preparing is not null;
    }

    /// <summary>
    /// Strict OneSay Control API client for Unity and .NET client applications.
    /// Rejects server-only osp_* credentials at construction and on every tokenProvider invocation,
    /// enforces OneSay-Registry-Digest / Idempotency-Key / OneSay-Delegation-Id rules, omits
    /// Authorization on anonymous endpoints, and enforces bounded non-redirecting HTTP responses.
    /// </summary>
    public sealed class OneSayControlClient : IDisposable
    {
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = false,
            AllowTrailingCommas = false,
            ReadCommentHandling = JsonCommentHandling.Disallow,
        };

        private static readonly HashSet<int> DefaultRtcAcceptedStatuses = new HashSet<int> { 200, 201, 202 };

        private readonly string? _staticToken;
        private readonly OneSayTokenProvider? _tokenProvider;
        private readonly bool _ownsTransport;
        private bool _disposed;

        public OneSayControlClient(
            OneSayEnvironment? environment = null,
            string? bearerToken = null,
            OneSayTokenProvider? tokenProvider = null,
            IOneSayHttpTransport? transport = null,
            OneSayContractProtocol? contractProtocol = null,
            string? registryDigest = null,
            double defaultTimeoutSeconds = OneSayResponseLimits.DefaultHttpTimeoutSeconds,
            int defaultMaxResponseBytes = OneSayResponseLimits.ControlDefaultMaxBytes)
        {
            OneSayEnvironment resolvedEnv = environment ?? OneSayEnvironment.Production;
            // Re-validate base URL through OneSayEnvironment.Custom unless it is the canonical Production singleton.
            if (!resolvedEnv.Equals(OneSayEnvironment.Production))
            {
                try
                {
                    OneSayEnvironment.Custom(resolvedEnv.BaseUrl);
                }
                catch (ArgumentException ex)
                {
                    throw OneSayException.InvalidInput(ex.Message, innerException: ex);
                }
            }

            if (double.IsNaN(defaultTimeoutSeconds)
                || double.IsInfinity(defaultTimeoutSeconds)
                || defaultTimeoutSeconds <= 0.0
                || defaultTimeoutSeconds > OneSayResponseLimits.MaxHttpTimeoutSeconds)
            {
                throw OneSayException.InvalidInput(
                    $"DefaultTimeoutSeconds must be > 0 and <= {OneSayResponseLimits.MaxHttpTimeoutSeconds}.");
            }
            if (defaultMaxResponseBytes < 1)
            {
                throw OneSayException.InvalidInput("DefaultMaxResponseBytes must be >= 1.");
            }
            if (bearerToken is not null && tokenProvider is not null)
            {
                throw OneSayException.InvalidInput("Provide either bearerToken or tokenProvider, not both.");
            }

            string? validatedStatic = null;
            if (bearerToken is not null)
            {
                validatedStatic = ValidateClientBearerToken(bearerToken);
            }

            string? resolvedDigest = ResolveProtocolDigest(contractProtocol, registryDigest);

            Environment = resolvedEnv;
            if (transport is null)
            {
                Transport = new OneSayHttpClientTransport();
                _ownsTransport = true;
            }
            else
            {
                Transport = transport;
                _ownsTransport = false;
            }
            ContractProtocol = contractProtocol;
            RegistryDigest = resolvedDigest;
            DefaultTimeoutSeconds = defaultTimeoutSeconds;
            DefaultMaxResponseBytes = defaultMaxResponseBytes;
            _staticToken = validatedStatic;
            _tokenProvider = tokenProvider;
        }

        public OneSayEnvironment Environment { get; }
        public IOneSayHttpTransport Transport { get; }
        public OneSayContractProtocol? ContractProtocol { get; }
        public string? RegistryDigest { get; }
        public double DefaultTimeoutSeconds { get; }
        public int DefaultMaxResponseBytes { get; }

        /// <summary>Returns true if <paramref name="raw"/> matches a server-only osp_* API key (strips leading Bearer prefixes case-insensitively).</summary>
        public static bool IsForbiddenClientCredential(string? raw)
        {
            if (raw is null)
            {
                return false;
            }
            string normalized = StripLeadingBearer(raw).ToLowerInvariant();
            if (normalized.StartsWith("osp_", StringComparison.Ordinal))
            {
                return true;
            }
            IReadOnlyList<string> prefixes = OneSaySpecMetadata.ForbiddenClientCredentialPrefixes;
            for (int i = 0; i < prefixes.Count; i++)
            {
                if (normalized.StartsWith(prefixes[i].ToLowerInvariant(), StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>Validates a short-lived client bearer token and rejects osp_* server secrets, control chars, or internal whitespace.</summary>
        public static string ValidateClientBearerToken(string? raw)
        {
            if (raw is null)
            {
                throw new OneSayException(
                    code: OneSayErrorCode.AuthenticationRequired,
                    errorMessage: "Bearer token provider returned null.",
                    errorType: "sdk.auth_missing",
                    retryable: false);
            }
            string trimmed = raw.Trim();
            if (trimmed.Length == 0)
            {
                throw new OneSayException(
                    code: OneSayErrorCode.AuthenticationRequired,
                    errorMessage: "Bearer token provider returned an empty credential.",
                    errorType: "sdk.auth_missing",
                    retryable: false);
            }
            if (IsForbiddenClientCredential(trimmed))
            {
                throw OneSayException.ForbiddenServerCredential();
            }
            for (int i = 0; i < trimmed.Length; i++)
            {
                char ch = trimmed[i];
                if (ch < 0x20 || ch == 0x7F)
                {
                    throw OneSayException.InvalidInput(
                        "Bearer token contains invalid control characters.",
                        OneSayErrorCode.TokenInvalid);
                }
            }
            for (int i = 0; i < trimmed.Length; i++)
            {
                if (char.IsWhiteSpace(trimmed[i]))
                {
                    throw OneSayException.InvalidInput(
                        "Bearer token must not contain internal whitespace.",
                        OneSayErrorCode.TokenInvalid);
                }
            }
            return trimmed;
        }

        public async Task<OneSayHttpResponse> ExecuteRawAsync(
            OneSayOperationId operationId,
            IReadOnlyDictionary<string, string>? pathParams = null,
            IReadOnlyDictionary<string, string>? query = null,
            byte[]? bodyData = null,
            string? idempotencyKey = null,
            string? delegationId = null,
            string? registryDigest = null,
            int? maxResponseBytes = null,
            double? timeoutSeconds = null,
            ISet<int>? acceptedStatusCodes = null,
            CancellationToken cancellationToken = default)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(OneSayControlClient));
            }
            if (!OneSayOperations.All.TryGetValue(operationId, out OneSayOperationSpec? spec) || spec is null)
            {
                throw OneSayException.InvalidInput($"Unknown OneSay operation '{operationId}'.");
            }

            string url = BuildUrl(spec, pathParams, query);
            string? bearerToken = null;
            if (spec.Auth == OneSayAuthMode.Bearer || spec.Auth == OneSayAuthMode.DeviceSecret)
            {
                bearerToken = await ResolveBearerTokenAsync(cancellationToken).ConfigureAwait(false);
            }

            OneSayHttpRequest request = BuildHeadersAndRequest(
                spec,
                url,
                bearerToken,
                bodyData,
                idempotencyKey,
                delegationId,
                registryDigest,
                maxResponseBytes,
                timeoutSeconds);

            OneSayHttpResponse response = await Transport.SendAsync(request, cancellationToken).ConfigureAwait(false);
            return ValidateHttpResponse(response, request.MaxResponseBytes, acceptedStatusCodes);
        }

        public async Task<OneSayResponse<T>> ExecuteAsync<T>(
            OneSayOperationId operationId,
            IReadOnlyDictionary<string, string>? pathParams = null,
            IReadOnlyDictionary<string, string>? query = null,
            object? body = null,
            string? idempotencyKey = null,
            string? delegationId = null,
            string? registryDigest = null,
            int? maxResponseBytes = null,
            double? timeoutSeconds = null,
            CancellationToken cancellationToken = default)
        {
            byte[]? encoded = body is not null ? EncodeJsonBody(body) : null;
            OneSayHttpResponse raw = await ExecuteRawAsync(
                operationId,
                pathParams,
                query,
                encoded,
                idempotencyKey,
                delegationId,
                registryDigest,
                maxResponseBytes,
                timeoutSeconds,
                null,
                cancellationToken).ConfigureAwait(false);

            T decoded = DecodeJsonResponse<T>(raw);
            return new OneSayResponse<T>(decoded, raw.StatusCode, raw.RequestId, raw.Headers);
        }

        /// <summary>Executes an operation that may return HTTP 204 No Content or an optional JSON body.</summary>
        public async Task<OneSayResponse<JsonElement?>> ExecuteJsonOrNoContentAsync(
            OneSayOperationId operationId,
            IReadOnlyDictionary<string, string>? pathParams = null,
            IReadOnlyDictionary<string, string>? query = null,
            object? body = null,
            string? idempotencyKey = null,
            string? delegationId = null,
            string? registryDigest = null,
            int? maxResponseBytes = null,
            double? timeoutSeconds = null,
            CancellationToken cancellationToken = default)
        {
            byte[]? encoded = body is not null ? EncodeJsonBody(body) : null;
            OneSayHttpResponse raw = await ExecuteRawAsync(
                operationId,
                pathParams,
                query,
                encoded,
                idempotencyKey,
                delegationId,
                registryDigest,
                maxResponseBytes,
                timeoutSeconds,
                null,
                cancellationToken).ConfigureAwait(false);

            if (raw.StatusCode == 204 && IsEmptyOrWhitespace(raw.Body))
            {
                return new OneSayResponse<JsonElement?>(null, raw.StatusCode, raw.RequestId, raw.Headers);
            }
            JsonElement parsed = DecodeRawJsonElement(raw);
            return new OneSayResponse<JsonElement?>(parsed, raw.StatusCode, raw.RequestId, raw.Headers);
        }

        /// <summary>Executes a void / HTTP 204 No Content operation safely without requiring a response body.</summary>
        public async Task<OneSayResponse<bool>> ExecuteNoContentAsync(
            OneSayOperationId operationId,
            IReadOnlyDictionary<string, string>? pathParams = null,
            IReadOnlyDictionary<string, string>? query = null,
            object? body = null,
            string? idempotencyKey = null,
            string? delegationId = null,
            string? registryDigest = null,
            int? maxResponseBytes = null,
            double? timeoutSeconds = null,
            CancellationToken cancellationToken = default)
        {
            byte[]? encoded = body is not null ? EncodeJsonBody(body) : null;
            OneSayHttpResponse raw = await ExecuteRawAsync(
                operationId,
                pathParams,
                query,
                encoded,
                idempotencyKey,
                delegationId,
                registryDigest,
                maxResponseBytes,
                timeoutSeconds,
                null,
                cancellationToken).ConfigureAwait(false);
            return new OneSayResponse<bool>(true, raw.StatusCode, raw.RequestId, raw.Headers);
        }

        // ---- Strongly-Typed RTC Operations ----

        public async Task<OneSayResponse<OneSayRtcConnectionCreateResult>> CreateRtcConnectionAsync(
            RTCConnectionCreateRequest request,
            string? idempotencyKey = null,
            string? delegationId = null,
            string? registryDigest = null,
            double? timeoutSeconds = null,
            CancellationToken cancellationToken = default)
        {
            if (request is null)
            {
                throw new ArgumentNullException(nameof(request));
            }
            OneSayHttpResponse raw = await ExecuteRawAsync(
                OneSayOperationId.CreateRtcConnection,
                bodyData: EncodeJsonBody(request),
                idempotencyKey: idempotencyKey,
                delegationId: delegationId,
                registryDigest: registryDigest,
                maxResponseBytes: OneSayResponseLimits.RtcAndGuestMaxBytes,
                timeoutSeconds: timeoutSeconds,
                acceptedStatusCodes: DefaultRtcAcceptedStatuses,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (raw.StatusCode == 202)
            {
                RTCRoomPreparationAcceptedResponse prep = DecodeJsonResponse<RTCRoomPreparationAcceptedResponse>(raw);
                return new OneSayResponse<OneSayRtcConnectionCreateResult>(
                    new OneSayRtcConnectionCreateResult(preparing: prep.Data),
                    raw.StatusCode,
                    raw.RequestId,
                    raw.Headers);
            }

            RTCConnectionCreateResponse admitted = DecodeJsonResponse<RTCConnectionCreateResponse>(raw);
            return new OneSayResponse<OneSayRtcConnectionCreateResult>(
                new OneSayRtcConnectionCreateResult(admitted: admitted.Data),
                raw.StatusCode,
                raw.RequestId,
                raw.Headers);
        }

        public async Task<OneSayResponse<RTCConnectionResource>> GetRtcConnectionAsync(
            string connectionId,
            double? timeoutSeconds = null,
            CancellationToken cancellationToken = default)
        {
            OneSayResponse<RTCConnectionResponse> resp = await ExecuteAsync<RTCConnectionResponse>(
                OneSayOperationId.GetRtcConnection,
                pathParams: new Dictionary<string, string> { ["connection_id"] = connectionId },
                maxResponseBytes: OneSayResponseLimits.RtcAndGuestMaxBytes,
                timeoutSeconds: timeoutSeconds,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (!string.Equals(resp.Value.Data.ConnectionId, connectionId, StringComparison.Ordinal))
            {
                throw new OneSayException(
                    code: OneSayErrorCode.MessageInvalid,
                    errorMessage: "RTC get response targeted a different connection identifier.",
                    errorType: "sdk.rtc_connection_mismatch",
                    requestId: resp.RequestId,
                    httpStatus: resp.StatusCode,
                    retryable: false);
            }
            return new OneSayResponse<RTCConnectionResource>(resp.Value.Data, resp.StatusCode, resp.RequestId, resp.Headers);
        }

        public async Task<OneSayResponse<RTCConnectionResource>> RevokeRtcConnectionAsync(
            string connectionId,
            string? idempotencyKey = null,
            double? timeoutSeconds = null,
            CancellationToken cancellationToken = default)
        {
            OneSayResponse<RTCConnectionResponse> resp = await ExecuteAsync<RTCConnectionResponse>(
                OneSayOperationId.RevokeRtcConnection,
                pathParams: new Dictionary<string, string> { ["connection_id"] = connectionId },
                body: new Dictionary<string, object>(),
                idempotencyKey: idempotencyKey,
                maxResponseBytes: OneSayResponseLimits.RtcAndGuestMaxBytes,
                timeoutSeconds: timeoutSeconds,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (!string.Equals(resp.Value.Data.ConnectionId, connectionId, StringComparison.Ordinal))
            {
                throw new OneSayException(
                    code: OneSayErrorCode.MessageInvalid,
                    errorMessage: "RTC revoke response targeted a different connection identifier.",
                    errorType: "sdk.rtc_connection_mismatch",
                    requestId: resp.RequestId,
                    httpStatus: resp.StatusCode,
                    retryable: false);
            }
            return new OneSayResponse<RTCConnectionResource>(resp.Value.Data, resp.StatusCode, resp.RequestId, resp.Headers);
        }

        public async Task<OneSayResponse<RTCMediaKeysResource>> GetRtcMediaKeysAsync(
            string connectionId,
            double? timeoutSeconds = null,
            CancellationToken cancellationToken = default)
        {
            OneSayResponse<RTCMediaKeysResponse> resp = await ExecuteAsync<RTCMediaKeysResponse>(
                OneSayOperationId.GetRtcMediaKeys,
                pathParams: new Dictionary<string, string> { ["connection_id"] = connectionId },
                maxResponseBytes: OneSayResponseLimits.RtcAndGuestMaxBytes,
                timeoutSeconds: timeoutSeconds,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (!string.Equals(resp.Value.Data.ConnectionId, connectionId, StringComparison.Ordinal))
            {
                throw new OneSayException(
                    code: OneSayErrorCode.MessageInvalid,
                    errorMessage: "RTC media-keys response targeted a different connection identifier.",
                    errorType: "sdk.rtc_connection_mismatch",
                    requestId: resp.RequestId,
                    httpStatus: resp.StatusCode,
                    retryable: false);
            }
            return new OneSayResponse<RTCMediaKeysResource>(resp.Value.Data, resp.StatusCode, resp.RequestId, resp.Headers);
        }

        public async Task<OneSayResponse<OneSayDeviceAgentCallStartResult>> StartDeviceAgentCallAsync(
            string deviceId,
            DeviceAgentCallStartRequest request,
            string? idempotencyKey = null,
            double? timeoutSeconds = null,
            CancellationToken cancellationToken = default)
        {
            if (request is null)
            {
                throw new ArgumentNullException(nameof(request));
            }
            OneSayHttpResponse raw = await ExecuteRawAsync(
                OneSayOperationId.StartDeviceAgentCall,
                pathParams: new Dictionary<string, string> { ["device_id"] = deviceId },
                bodyData: EncodeJsonBody(request),
                idempotencyKey: idempotencyKey,
                maxResponseBytes: OneSayResponseLimits.RtcAndGuestMaxBytes,
                timeoutSeconds: timeoutSeconds,
                acceptedStatusCodes: DefaultRtcAcceptedStatuses,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (raw.StatusCode == 202)
            {
                RTCRoomPreparationAcceptedResponse prep = DecodeJsonResponse<RTCRoomPreparationAcceptedResponse>(raw);
                return new OneSayResponse<OneSayDeviceAgentCallStartResult>(
                    new OneSayDeviceAgentCallStartResult(preparing: prep.Data),
                    raw.StatusCode,
                    raw.RequestId,
                    raw.Headers);
            }

            DeviceAgentCallResponse started = DecodeJsonResponse<DeviceAgentCallResponse>(raw);
            return new OneSayResponse<OneSayDeviceAgentCallStartResult>(
                new OneSayDeviceAgentCallStartResult(started: started.Data),
                raw.StatusCode,
                raw.RequestId,
                raw.Headers);
        }

        public async Task<OneSayResponse<IReadOnlyList<DeviceAgentCallState>>> GetDeviceAgentCallAsync(
            string deviceId,
            double? timeoutSeconds = null,
            CancellationToken cancellationToken = default)
        {
            OneSayResponse<DeviceAgentCallListResponse> resp = await ExecuteAsync<DeviceAgentCallListResponse>(
                OneSayOperationId.GetDeviceAgentCall,
                pathParams: new Dictionary<string, string> { ["device_id"] = deviceId },
                maxResponseBytes: OneSayResponseLimits.RtcAndGuestMaxBytes,
                timeoutSeconds: timeoutSeconds,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            return new OneSayResponse<IReadOnlyList<DeviceAgentCallState>>(
                resp.Value.Data,
                resp.StatusCode,
                resp.RequestId,
                resp.Headers);
        }

        // ---- Strongly-Typed Guest Agent Call & Visitor Consent Operations (Anonymous) ----

        public async Task<OneSayResponse<AgentCallJoinResource>> JoinAgentCallAsync(
            AgentCallJoinRequest request,
            string? idempotencyKey = null,
            string? protocolDigest = null,
            double? timeoutSeconds = null,
            CancellationToken cancellationToken = default)
        {
            if (request is null)
            {
                throw new ArgumentNullException(nameof(request));
            }
            string? effectiveDigest = request.VisitorContentConsent is not null
                ? ResolveVisitorConsentProtocolDigest(protocolDigest)
                : protocolDigest;

            OneSayResponse<AgentCallJoinResponse> resp = await ExecuteAsync<AgentCallJoinResponse>(
                OneSayOperationId.JoinAgentCall,
                body: request,
                idempotencyKey: idempotencyKey,
                registryDigest: effectiveDigest,
                maxResponseBytes: OneSayResponseLimits.RtcAndGuestMaxBytes,
                timeoutSeconds: timeoutSeconds,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            return new OneSayResponse<AgentCallJoinResource>(resp.Value.Data, resp.StatusCode, resp.RequestId, resp.Headers);
        }

        public async Task<OneSayResponse<VisitorContentConsentResource>> GrantVisitorContentConsentAsync(
            VisitorConsentRequest request,
            string? idempotencyKey = null,
            string? protocolDigest = null,
            double? timeoutSeconds = null,
            CancellationToken cancellationToken = default)
        {
            if (request is null)
            {
                throw new ArgumentNullException(nameof(request));
            }
            string effectiveDigest = ResolveVisitorConsentProtocolDigest(protocolDigest);
            OneSayResponse<VisitorConsentResponse> resp = await ExecuteAsync<VisitorConsentResponse>(
                OneSayOperationId.GrantVisitorContentConsent,
                body: request,
                idempotencyKey: idempotencyKey,
                registryDigest: effectiveDigest,
                maxResponseBytes: OneSayResponseLimits.RtcAndGuestMaxBytes,
                timeoutSeconds: timeoutSeconds,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            return new OneSayResponse<VisitorContentConsentResource>(resp.Value.Data, resp.StatusCode, resp.RequestId, resp.Headers);
        }

        public async Task<OneSayResponse<VisitorContentConsentResource>> WithdrawVisitorContentConsentAsync(
            VisitorConsentWithdrawRequest request,
            string? idempotencyKey = null,
            string? protocolDigest = null,
            double? timeoutSeconds = null,
            CancellationToken cancellationToken = default)
        {
            if (request is null)
            {
                throw new ArgumentNullException(nameof(request));
            }
            string effectiveDigest = ResolveVisitorConsentProtocolDigest(protocolDigest);
            OneSayResponse<VisitorConsentResponse> resp = await ExecuteAsync<VisitorConsentResponse>(
                OneSayOperationId.WithdrawVisitorContentConsent,
                body: request,
                idempotencyKey: idempotencyKey,
                registryDigest: effectiveDigest,
                maxResponseBytes: OneSayResponseLimits.RtcAndGuestMaxBytes,
                timeoutSeconds: timeoutSeconds,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            return new OneSayResponse<VisitorContentConsentResource>(resp.Value.Data, resp.StatusCode, resp.RequestId, resp.Headers);
        }

        // ---- Strongly-Typed RFC 8628 Hardware Companion Pairing Operations ----

        public async Task<OneSayResponse<DevicePairingLookupResource>> LookupDevicePairingAsync(
            string userCode,
            double? timeoutSeconds = null,
            CancellationToken cancellationToken = default)
        {
            string normalized = OneSayHardwarePairing.NormalizePairingUserCode(userCode);
            OneSayHttpResponse raw = await ExecuteRawAsync(
                OneSayOperationId.LookupDevicePairingSession,
                query: new Dictionary<string, string> { ["user_code"] = normalized },
                timeoutSeconds: timeoutSeconds,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            OneSayHardwarePairing.AssertNoForbiddenSecretFields(raw.Body);
            DevicePairingLookupResponse envelope = DecodeJsonResponse<DevicePairingLookupResponse>(raw);
            return new OneSayResponse<DevicePairingLookupResource>(envelope.Data, raw.StatusCode, raw.RequestId, raw.Headers);
        }

        public async Task<OneSayResponse<DevicePairingClaimResource>> ClaimDevicePairingAsync(
            DevicePairingConfirmRequest request,
            string? idempotencyKey = null,
            double? timeoutSeconds = null,
            CancellationToken cancellationToken = default)
        {
            if (request is null)
            {
                throw new ArgumentNullException(nameof(request));
            }
            string normalizedCode = OneSayHardwarePairing.NormalizePairingUserCode(request.UserCode);
            var normalizedRequest = new DevicePairingConfirmRequest(
                userCode: normalizedCode,
                workspaceMode: request.WorkspaceMode,
                projectId: request.ProjectId,
                environmentId: request.EnvironmentId,
                deviceName: request.DeviceName,
                transferConfirmed: request.TransferConfirmed,
                copyConfiguration: request.CopyConfiguration);

            OneSayHttpResponse raw = await ExecuteRawAsync(
                OneSayOperationId.ClaimDevicePairingSession,
                bodyData: EncodeJsonBody(normalizedRequest),
                idempotencyKey: idempotencyKey,
                timeoutSeconds: timeoutSeconds,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            OneSayHardwarePairing.AssertNoForbiddenSecretFields(raw.Body);
            DevicePairingConfirmResponse envelope = DecodeJsonResponse<DevicePairingConfirmResponse>(raw);
            return new OneSayResponse<DevicePairingClaimResource>(envelope.Data, raw.StatusCode, raw.RequestId, raw.Headers);
        }

        public async Task<OneSayResponse<IReadOnlyList<MyDeviceSummary>>> ListMyDevicesAsync(
            bool includeRevoked = false,
            double? timeoutSeconds = null,
            CancellationToken cancellationToken = default)
        {
            IReadOnlyDictionary<string, string>? query = includeRevoked
                ? new Dictionary<string, string> { ["include_revoked"] = "true" }
                : null;
            OneSayHttpResponse raw = await ExecuteRawAsync(
                OneSayOperationId.ListMyDevices,
                query: query,
                timeoutSeconds: timeoutSeconds,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            OneSayHardwarePairing.AssertNoForbiddenSecretFields(raw.Body);
            MyDeviceListResponse envelope = DecodeJsonResponse<MyDeviceListResponse>(raw);
            return new OneSayResponse<IReadOnlyList<MyDeviceSummary>>(envelope.Data, raw.StatusCode, raw.RequestId, raw.Headers);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            if (_ownsTransport && Transport is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }

        private async Task<string> ResolveBearerTokenAsync(CancellationToken cancellationToken)
        {
            if (_staticToken is not null)
            {
                return ValidateClientBearerToken(_staticToken);
            }
            if (_tokenProvider is not null)
            {
                string raw = await _tokenProvider(cancellationToken).ConfigureAwait(false);
                return ValidateClientBearerToken(raw);
            }
            throw new OneSayException(
                code: OneSayErrorCode.AuthenticationRequired,
                errorMessage: "This operation requires a bearer token; client was initialized in anonymous mode.",
                errorType: "sdk.auth_required",
                retryable: false);
        }

        private string BuildUrl(
            OneSayOperationSpec spec,
            IReadOnlyDictionary<string, string>? pathParams,
            IReadOnlyDictionary<string, string>? query)
        {
            string resolvedPath = spec.Path;
            for (int i = 0; i < spec.PathParams.Count; i++)
            {
                string paramName = spec.PathParams[i];
                if (pathParams is null
                    || !pathParams.TryGetValue(paramName, out string? rawValue)
                    || string.IsNullOrEmpty(rawValue))
                {
                    throw OneSayException.InvalidInput(
                        $"Missing required path parameter '{paramName}' for {spec.WireId}.");
                }
                if (string.Equals(rawValue, ".", StringComparison.Ordinal)
                    || string.Equals(rawValue, "..", StringComparison.Ordinal))
                {
                    throw OneSayException.InvalidInput(
                        $"Path parameter '{paramName}' must not be '.' or '..'.");
                }
                string encoded = Uri.EscapeDataString(rawValue);
                resolvedPath = resolvedPath.Replace("{" + paramName + "}", encoded);
            }
            if (resolvedPath.IndexOf('{') >= 0 || resolvedPath.IndexOf('}') >= 0)
            {
                throw OneSayException.InvalidInput($"Unresolved path template parameter in '{resolvedPath}'.");
            }

            string url = Environment.ResolveUrl(resolvedPath);
            if (query is not null && query.Count > 0)
            {
                var pairs = new List<KeyValuePair<string, string>>(query.Count);
                foreach (KeyValuePair<string, string> kvp in query)
                {
                    if (kvp.Value is not null)
                    {
                        pairs.Add(kvp);
                    }
                }
                if (pairs.Count > 0)
                {
                    pairs.Sort((left, right) => string.CompareOrdinal(left.Key, right.Key));
                    var sb = new StringBuilder(url);
                    sb.Append('?');
                    for (int i = 0; i < pairs.Count; i++)
                    {
                        if (i > 0)
                        {
                            sb.Append('&');
                        }
                        sb.Append(Uri.EscapeDataString(pairs[i].Key));
                        sb.Append('=');
                        sb.Append(Uri.EscapeDataString(pairs[i].Value));
                    }
                    url = sb.ToString();
                }
            }
            return url;
        }

        private OneSayHttpRequest BuildHeadersAndRequest(
            OneSayOperationSpec spec,
            string url,
            string? bearerToken,
            byte[]? bodyData,
            string? idempotencyKey,
            string? delegationId,
            string? registryDigest,
            int? maxResponseBytes,
            double? timeoutSeconds)
        {
            int effectiveMaxBytes = maxResponseBytes ?? DefaultMaxResponseBytes;
            double effectiveTimeout = timeoutSeconds ?? DefaultTimeoutSeconds;
            if (effectiveMaxBytes < 1)
            {
                throw OneSayException.InvalidInput("MaxResponseBytes must be >= 1.");
            }
            if (double.IsNaN(effectiveTimeout)
                || double.IsInfinity(effectiveTimeout)
                || effectiveTimeout <= 0.0
                || effectiveTimeout > OneSayResponseLimits.MaxHttpTimeoutSeconds)
            {
                throw OneSayException.InvalidInput(
                    $"TimeoutSeconds must be > 0 and <= {OneSayResponseLimits.MaxHttpTimeoutSeconds}.");
            }

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Accept"] = "application/json",
            };

            // Authorization is strictly omitted for anonymous and provisioning-code endpoints.
            if (bearerToken is not null)
            {
                headers["Authorization"] = "Bearer " + bearerToken;
            }

            if (spec.Idempotency == OneSayIdempotencyMode.Required)
            {
                string key = idempotencyKey ?? OneSayIdempotency.GenerateIdempotencyKey();
                headers[OneSaySpecMetadata.IdempotencyKeyHeader] = OneSayIdempotency.ValidateIdempotencyKey(key);
            }
            else if (idempotencyKey is not null)
            {
                headers[OneSaySpecMetadata.IdempotencyKeyHeader] = OneSayIdempotency.ValidateIdempotencyKey(idempotencyKey);
            }

            if (delegationId is not null)
            {
                string trimmedDelegation = delegationId.Trim();
                if (trimmedDelegation.Length == 0)
                {
                    throw OneSayException.InvalidInput($"{OneSaySpecMetadata.DelegationIdHeader} must not be empty.");
                }
                for (int i = 0; i < trimmedDelegation.Length; i++)
                {
                    char ch = trimmedDelegation[i];
                    if (ch < 0x20 || ch == 0x7F)
                    {
                        throw OneSayException.InvalidInput($"{OneSaySpecMetadata.DelegationIdHeader} contains control characters.");
                    }
                }
                headers[OneSaySpecMetadata.DelegationIdHeader] = trimmedDelegation;
            }

            // Canonical OneSay-Registry-Digest header gate:
            // 1. NEVER sent on Device-principal operations.
            // 2. NEVER sent when AdmitsRegistryDigest is false.
            // 3. Rejects unserved contract protocols (such as V7) if passed explicitly.
            // 4. NEVER auto-attached on anonymous endpoints or unserved protocols.
            bool isDeviceOp = spec.IsDevicePrincipal
                || spec.Auth == OneSayAuthMode.DeviceSecret
                || spec.Auth == OneSayAuthMode.ProvisioningCode;

            if (isDeviceOp)
            {
                if (registryDigest is not null)
                {
                    throw OneSayException.InvalidInput(
                        $"Device-principal operation '{spec.WireId}' must not send {OneSaySpecMetadata.RegistryDigestHeader}.");
                }
            }
            else if (!spec.AdmitsRegistryDigest)
            {
                if (registryDigest is not null)
                {
                    throw OneSayException.InvalidInput(
                        $"Operation '{spec.WireId}' does not admit {OneSaySpecMetadata.RegistryDigestHeader}.");
                }
            }
            else
            {
                if (registryDigest is not null)
                {
                    headers[OneSaySpecMetadata.RegistryDigestHeader] = ValidateServedRegistryDigest(registryDigest);
                }
                else if (spec.Auth != OneSayAuthMode.Anonymous)
                {
                    OneSayContractProtocol? minProto = OneSayContractProtocol.FromVersion(spec.MinimumProtocol);
                    bool operationProtocolServed = spec.MinimumProtocol <= OneSaySpecMetadata.SdkContractProtocol
                        || (minProto is not null && minProto.Served);
                    if (operationProtocolServed)
                    {
                        if (RegistryDigest is not null)
                        {
                            headers[OneSaySpecMetadata.RegistryDigestHeader] = RegistryDigest;
                        }
                        else if (spec.MinimumProtocol > OneSaySpecMetadata.SdkContractProtocol
                            && minProto is not null
                            && minProto.Served)
                        {
                            headers[OneSaySpecMetadata.RegistryDigestHeader] = minProto.Digest;
                        }
                    }
                }
            }

            if (bodyData is not null)
            {
                headers["Content-Type"] = "application/json";
            }

            return new OneSayHttpRequest(
                spec.Method,
                url,
                new ReadOnlyDictionary<string, string>(headers),
                bodyData,
                effectiveTimeout,
                effectiveMaxBytes);
        }

        private static OneSayHttpResponse ValidateHttpResponse(
            OneSayHttpResponse response,
            int maxResponseBytes,
            ISet<int>? acceptedStatusCodes)
        {
            if (response is null)
            {
                throw OneSayException.ResponseInvalid("HTTP transport returned null response.");
            }
            if (response.Body.Length > maxResponseBytes)
            {
                throw OneSayException.ResponseTooLarge(maxResponseBytes, response.StatusCode, response.RequestId);
            }
            if (response.StatusCode >= 300 && response.StatusCode <= 399)
            {
                throw OneSayException.Decode(response.Body, response.StatusCode, response.RequestId, response.RetryAfterMs);
            }
            bool ok = acceptedStatusCodes is not null
                ? acceptedStatusCodes.Contains(response.StatusCode)
                : (response.StatusCode >= 200 && response.StatusCode <= 299);
            if (!ok)
            {
                throw OneSayException.Decode(response.Body, response.StatusCode, response.RequestId, response.RetryAfterMs);
            }
            return response;
        }

        private static byte[] EncodeJsonBody(object body)
        {
            try
            {
                return JsonSerializer.SerializeToUtf8Bytes(body, body.GetType(), JsonOptions);
            }
            catch (Exception ex) when (ex is JsonException || ex is NotSupportedException || ex is ArgumentException)
            {
                throw OneSayException.InvalidInput($"Unable to encode request body as JSON: {ex.Message}", innerException: ex);
            }
        }

        private static T DecodeJsonResponse<T>(OneSayHttpResponse response)
        {
            try
            {
                string json = StrictUtf8.GetString(response.Body);
                T? decoded = JsonSerializer.Deserialize<T>(json, JsonOptions);
                if (decoded is null)
                {
                    throw OneSayException.ResponseInvalid(
                        "OneSay API response decoded to null.",
                        response.StatusCode,
                        response.RequestId);
                }
                return decoded;
            }
            catch (OneSayException)
            {
                throw;
            }
            catch (Exception ex) when (ex is DecoderFallbackException || ex is JsonException || ex is ArgumentNullException || ex is NotSupportedException)
            {
                throw OneSayException.ResponseInvalid(
                    $"OneSay API response failed schema decoding: {ex.Message}",
                    response.StatusCode,
                    response.RequestId,
                    innerException: ex);
            }
        }

        private static JsonElement DecodeRawJsonElement(OneSayHttpResponse response)
        {
            try
            {
                string json = StrictUtf8.GetString(response.Body);
                using (JsonDocument doc = JsonDocument.Parse(
                    json,
                    new JsonDocumentOptions
                    {
                        AllowTrailingCommas = false,
                        CommentHandling = JsonCommentHandling.Disallow,
                    }))
                {
                    return doc.RootElement.Clone();
                }
            }
            catch (Exception ex) when (ex is DecoderFallbackException || ex is JsonException || ex is ArgumentException)
            {
                throw OneSayException.ResponseInvalid(
                    $"OneSay API response failed JSON decoding: {ex.Message}",
                    response.StatusCode,
                    response.RequestId,
                    innerException: ex);
            }
        }

        private static bool IsEmptyOrWhitespace(byte[] data)
        {
            for (int i = 0; i < data.Length; i++)
            {
                byte b = data[i];
                if (b != 0x20 && b != 0x09 && b != 0x0A && b != 0x0D)
                {
                    return false;
                }
            }
            return true;
        }

        private static string StripLeadingBearer(string raw)
        {
            string value = raw.Trim();
            while (value.Length >= 7)
            {
                if (value.StartsWith("bearer", StringComparison.OrdinalIgnoreCase)
                    && char.IsWhiteSpace(value[6]))
                {
                    value = value.Substring(6).Trim();
                    continue;
                }
                break;
            }
            return value;
        }

        private static string ValidateRegistryDigest(string raw)
        {
            if (raw.Length != 64)
            {
                throw OneSayException.InvalidInput(
                    $"{OneSaySpecMetadata.RegistryDigestHeader} must be a 64-character lowercase hex SHA-256 digest.");
            }
            for (int i = 0; i < 64; i++)
            {
                char ch = raw[i];
                bool isHex = (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f');
                if (!isHex)
                {
                    throw OneSayException.InvalidInput(
                        $"{OneSaySpecMetadata.RegistryDigestHeader} must be a 64-character lowercase hex SHA-256 digest.");
                }
            }
            return raw;
        }

        private static string ValidateServedRegistryDigest(string raw)
        {
            string valid = ValidateRegistryDigest(raw);
            OneSayContractProtocol? matched = OneSayContractProtocol.FromDigest(valid);
            if (matched is not null && !matched.Served)
            {
                throw OneSayException.InvalidInput(
                    $"Contract protocol v{matched.Version} registry digest is not currently served.");
            }
            return valid;
        }

        private static string? ResolveProtocolDigest(
            OneSayContractProtocol? contractProtocol,
            string? registryDigest)
        {
            if (contractProtocol is not null && !contractProtocol.Served)
            {
                throw OneSayException.InvalidInput(
                    $"Contract protocol v{contractProtocol.Version} is not currently served; choose a served protocol.");
            }
            if (registryDigest is not null)
            {
                string valid = ValidateServedRegistryDigest(registryDigest);
                if (contractProtocol is not null
                    && !string.Equals(contractProtocol.Digest, valid, StringComparison.Ordinal))
                {
                    throw OneSayException.InvalidInput(
                        "Configured contractProtocol and registryDigest refer to different contract protocols.");
                }
                return valid;
            }
            return contractProtocol?.Digest;
        }

        private static string ResolveVisitorConsentProtocolDigest(string? explicitDigest)
        {
            if (explicitDigest is not null)
            {
                string valid = ValidateServedRegistryDigest(explicitDigest);
                OneSayContractProtocol? matched = OneSayContractProtocol.FromDigest(valid);
                if (matched is not null && matched.Version <= 5)
                {
                    throw OneSayException.InvalidInput(
                        "Visitor content consent requires contract protocol 6 or newer.");
                }
                return valid;
            }
            OneSayContractProtocol? v6 = OneSayContractProtocol.FromVersion(6);
            return v6 is not null ? v6.Digest : OneSayContractProtocol.Current.Digest;
        }
    }
}
