// Code generated from OneSay canonical specs (SHA-256: 678c54d4c06dfe7db4c5d11409c624c0a33413ab2b4f1641c927b83c2187f71a). DO NOT EDIT.

#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OneSay.Sdk.Control.Generated
{
    internal static class OneSayModelCollections
    {
        internal static IReadOnlyList<T> CopyReadOnlyList<T>(IReadOnlyList<T> items, string paramName)
        {
            if (items is null) throw new ArgumentNullException(paramName);
            if (items.Count == 0) return Array.AsReadOnly(Array.Empty<T>());
            var copy = new T[items.Count];
            for (int i = 0; i < items.Count; i++)
            {
                copy[i] = items[i];
            }
            return Array.AsReadOnly(copy);
        }

        internal static IReadOnlyList<T>? CopyOptionalReadOnlyList<T>(IReadOnlyList<T>? items)
        {
            if (items is null) return null;
            if (items.Count == 0) return Array.AsReadOnly(Array.Empty<T>());
            var copy = new T[items.Count];
            for (int i = 0; i < items.Count; i++)
            {
                copy[i] = items[i];
            }
            return Array.AsReadOnly(copy);
        }

        internal static IReadOnlyDictionary<string, string> CopyReadOnlyStringMap(IReadOnlyDictionary<string, string> items, string paramName)
        {
            if (items is null) throw new ArgumentNullException(paramName);
            var copy = new Dictionary<string, string>(items.Count, StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> kvp in items)
            {
                copy[kvp.Key] = kvp.Value;
            }
            return new ReadOnlyDictionary<string, string>(copy);
        }

        internal static IReadOnlyDictionary<string, JsonElement>? CopyOptionalReadOnlyJsonObject(IReadOnlyDictionary<string, JsonElement>? items)
        {
            if (items is null) return null;
            var copy = new Dictionary<string, JsonElement>(items.Count, StringComparer.Ordinal);
            foreach (KeyValuePair<string, JsonElement> kvp in items)
            {
                copy[kvp.Key] = kvp.Value.Clone();
            }
            return new ReadOnlyDictionary<string, JsonElement>(copy);
        }
    }

    /// <summary>Source schema: VisitorContentConsentResource.properties.state</summary>
    [JsonConverter(typeof(VisitorContentConsentStateJsonConverter))]
    public enum VisitorContentConsentState
    {
        Granted,
        Denied,
        Withdrawn,
    }

    public static class VisitorContentConsentStateExtensions
    {
        public static string ToWireValue(this VisitorContentConsentState value)
        {
            switch (value)
            {
                case VisitorContentConsentState.Granted: return "granted";
                case VisitorContentConsentState.Denied: return "denied";
                case VisitorContentConsentState.Withdrawn: return "withdrawn";
                default: throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown VisitorContentConsentState value.");
            }
        }

        public static VisitorContentConsentState FromWireValue(string wireValue)
        {
            switch (wireValue)
            {
                case "granted": return VisitorContentConsentState.Granted;
                case "denied": return VisitorContentConsentState.Denied;
                case "withdrawn": return VisitorContentConsentState.Withdrawn;
                default: throw new JsonException($"Unknown VisitorContentConsentState wire value '{wireValue}'.");
            }
        }
    }

    public sealed class VisitorContentConsentStateJsonConverter : JsonConverter<VisitorContentConsentState>
    {
        public override VisitorContentConsentState Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String)
            {
                throw new JsonException("Expected string wire value for VisitorContentConsentState.");
            }
            string? raw = reader.GetString();
            if (raw is null)
            {
                throw new JsonException("Expected string wire value for VisitorContentConsentState.");
            }
            return VisitorContentConsentStateExtensions.FromWireValue(raw);
        }

        public override void Write(Utf8JsonWriter writer, VisitorContentConsentState value, JsonSerializerOptions options)
        {
            writer.WriteStringValue(value.ToWireValue());
        }
    }

    /// <summary>Source schema: ErrorEnvelope.properties.error</summary>
    public sealed class OneSayErrorDetail
    {
        [JsonConstructor]
        public OneSayErrorDetail(
            string code,
            string message,
            string type,
            string requestId,
            bool retryable,
            IReadOnlyDictionary<string, JsonElement>? details = null)
        {
            Code = code ?? throw new ArgumentNullException(nameof(code));
            Message = message ?? throw new ArgumentNullException(nameof(message));
            Type = type ?? throw new ArgumentNullException(nameof(type));
            RequestId = requestId ?? throw new ArgumentNullException(nameof(requestId));
            Retryable = retryable;
            Details = OneSayModelCollections.CopyOptionalReadOnlyJsonObject(details);
        }

        [JsonPropertyName("code")]
        public string Code { get; }

        [JsonPropertyName("message")]
        public string Message { get; }

        [JsonPropertyName("type")]
        public string Type { get; }

        [JsonPropertyName("request_id")]
        public string RequestId { get; }

        [JsonPropertyName("retryable")]
        public bool Retryable { get; }

        [JsonPropertyName("details")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyDictionary<string, JsonElement>? Details { get; }
    }

    /// <summary>Source schema: ErrorEnvelope</summary>
    public sealed class OneSayErrorEnvelope
    {
        [JsonConstructor]
        public OneSayErrorEnvelope(
            OneSayErrorDetail error)
        {
            Error = error ?? throw new ArgumentNullException(nameof(error));
        }

        [JsonPropertyName("error")]
        public OneSayErrorDetail Error { get; }
    }

    /// <summary>Source schema: VisitorContentConsentDecisionInput</summary>
    public sealed class VisitorContentConsentDecisionInput
    {
        [JsonConstructor]
        public VisitorContentConsentDecisionInput(
            string decision,
            string? noticeVersion = null)
        {
            Decision = decision ?? throw new ArgumentNullException(nameof(decision));
            NoticeVersion = noticeVersion;
        }

        [JsonPropertyName("decision")]
        public string Decision { get; }

        [JsonPropertyName("notice_version")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? NoticeVersion { get; }
    }

    /// <summary>Source schema: JoinAgentCallRequest</summary>
    public sealed class AgentCallJoinRequest
    {
        [JsonConstructor]
        public AgentCallJoinRequest(
            string joinSecret,
            string displayName,
            string? rejoinSecret = null,
            VisitorContentConsentDecisionInput? visitorContentConsent = null)
        {
            JoinSecret = joinSecret ?? throw new ArgumentNullException(nameof(joinSecret));
            DisplayName = displayName ?? throw new ArgumentNullException(nameof(displayName));
            RejoinSecret = rejoinSecret;
            VisitorContentConsent = visitorContentConsent;
        }

        [JsonPropertyName("join_secret")]
        public string JoinSecret { get; }

        [JsonPropertyName("display_name")]
        public string DisplayName { get; }

        [JsonPropertyName("rejoin_secret")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? RejoinSecret { get; }

        [JsonPropertyName("visitor_content_consent")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public VisitorContentConsentDecisionInput? VisitorContentConsent { get; }
    }

    /// <summary>Source schema: RTCConnectionMaterial</summary>
    public sealed class RTCConnectionMaterial
    {
        [JsonConstructor]
        public RTCConnectionMaterial(
            string type,
            string serverUrl,
            string accessToken,
            string expiresAt)
        {
            Type = type ?? throw new ArgumentNullException(nameof(type));
            ServerUrl = serverUrl ?? throw new ArgumentNullException(nameof(serverUrl));
            AccessToken = accessToken ?? throw new ArgumentNullException(nameof(accessToken));
            ExpiresAt = expiresAt ?? throw new ArgumentNullException(nameof(expiresAt));
        }

        [JsonPropertyName("type")]
        public string Type { get; }

        [JsonPropertyName("server_url")]
        public string ServerUrl { get; }

        [JsonPropertyName("access_token")]
        public string AccessToken { get; }

        [JsonPropertyName("expires_at")]
        public string ExpiresAt { get; }
    }

    /// <summary>Source schema: RTCConnectionCapabilities</summary>
    public sealed class RTCConnectionCapabilities
    {
        [JsonConstructor]
        public RTCConnectionCapabilities(
            bool audio,
            bool dataPackets,
            bool dataTracks,
            bool e2ee)
        {
            Audio = audio;
            DataPackets = dataPackets;
            DataTracks = dataTracks;
            E2ee = e2ee;
        }

        [JsonPropertyName("audio")]
        public bool Audio { get; }

        [JsonPropertyName("data_packets")]
        public bool DataPackets { get; }

        [JsonPropertyName("data_tracks")]
        public bool DataTracks { get; }

        [JsonPropertyName("e2ee")]
        public bool E2ee { get; }
    }

    /// <summary>Source schema: RTCPublicationBindingMaterial</summary>
    public sealed class RTCPublicationBindingMaterial
    {
        [JsonConstructor]
        public RTCPublicationBindingMaterial(
            string type,
            string bindHandle,
            string expiresAt)
        {
            Type = type ?? throw new ArgumentNullException(nameof(type));
            BindHandle = bindHandle ?? throw new ArgumentNullException(nameof(bindHandle));
            ExpiresAt = expiresAt ?? throw new ArgumentNullException(nameof(expiresAt));
        }

        [JsonPropertyName("type")]
        public string Type { get; }

        [JsonPropertyName("bind_handle")]
        public string BindHandle { get; }

        [JsonPropertyName("expires_at")]
        public string ExpiresAt { get; }
    }

    /// <summary>Source schema: AgentCallJoinResource.properties.microphone_publication</summary>
    public sealed class RTCMicrophonePublication
    {
        [JsonConstructor]
        public RTCMicrophonePublication(
            string publicationId,
            RTCPublicationBindingMaterial bindingMaterial)
        {
            PublicationId = publicationId ?? throw new ArgumentNullException(nameof(publicationId));
            BindingMaterial = bindingMaterial ?? throw new ArgumentNullException(nameof(bindingMaterial));
        }

        [JsonPropertyName("publication_id")]
        public string PublicationId { get; }

        [JsonPropertyName("binding_material")]
        public RTCPublicationBindingMaterial BindingMaterial { get; }
    }

    /// <summary>Source schema: AgentCallJoinResource</summary>
    public sealed class AgentCallJoinResource
    {
        [JsonConstructor]
        public AgentCallJoinResource(
            string agentCallLinkId,
            string connectionId,
            string roomId,
            string participantId,
            string serviceKind,
            long connectionGeneration,
            string state,
            string expiresAt,
            RTCConnectionMaterial connectionMaterial,
            RTCConnectionCapabilities capabilities,
            RTCMicrophonePublication microphonePublication,
            string? revokedAt = null,
            string? rejoinSecret = null,
            VisitorContentConsentState? contentConsentState = null,
            long? contentConsentEpoch = null)
        {
            AgentCallLinkId = agentCallLinkId ?? throw new ArgumentNullException(nameof(agentCallLinkId));
            ConnectionId = connectionId ?? throw new ArgumentNullException(nameof(connectionId));
            RoomId = roomId ?? throw new ArgumentNullException(nameof(roomId));
            ParticipantId = participantId ?? throw new ArgumentNullException(nameof(participantId));
            ServiceKind = serviceKind ?? throw new ArgumentNullException(nameof(serviceKind));
            ConnectionGeneration = connectionGeneration;
            State = state ?? throw new ArgumentNullException(nameof(state));
            ExpiresAt = expiresAt ?? throw new ArgumentNullException(nameof(expiresAt));
            ConnectionMaterial = connectionMaterial ?? throw new ArgumentNullException(nameof(connectionMaterial));
            Capabilities = capabilities ?? throw new ArgumentNullException(nameof(capabilities));
            MicrophonePublication = microphonePublication ?? throw new ArgumentNullException(nameof(microphonePublication));
            RevokedAt = revokedAt;
            RejoinSecret = rejoinSecret;
            ContentConsentState = contentConsentState;
            ContentConsentEpoch = contentConsentEpoch;
        }

        [JsonPropertyName("agent_call_link_id")]
        public string AgentCallLinkId { get; }

        [JsonPropertyName("connection_id")]
        public string ConnectionId { get; }

        [JsonPropertyName("room_id")]
        public string RoomId { get; }

        [JsonPropertyName("participant_id")]
        public string ParticipantId { get; }

        [JsonPropertyName("service_kind")]
        public string ServiceKind { get; }

        [JsonPropertyName("connection_generation")]
        public long ConnectionGeneration { get; }

        [JsonPropertyName("state")]
        public string State { get; }

        [JsonPropertyName("expires_at")]
        public string ExpiresAt { get; }

        [JsonPropertyName("revoked_at")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? RevokedAt { get; }

        [JsonPropertyName("connection_material")]
        public RTCConnectionMaterial ConnectionMaterial { get; }

        [JsonPropertyName("capabilities")]
        public RTCConnectionCapabilities Capabilities { get; }

        [JsonPropertyName("microphone_publication")]
        public RTCMicrophonePublication MicrophonePublication { get; }

        [JsonPropertyName("rejoin_secret")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? RejoinSecret { get; }

        [JsonPropertyName("content_consent_state")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public VisitorContentConsentState? ContentConsentState { get; }

        [JsonPropertyName("content_consent_epoch")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? ContentConsentEpoch { get; }
    }

    /// <summary>Source schema: AgentCallJoinResponse</summary>
    public sealed class AgentCallJoinResponse
    {
        [JsonConstructor]
        public AgentCallJoinResponse(
            AgentCallJoinResource data)
        {
            Data = data ?? throw new ArgumentNullException(nameof(data));
        }

        [JsonPropertyName("data")]
        public AgentCallJoinResource Data { get; }
    }

    /// <summary>Source schema: SeatSecretGrantVisitorContentConsentRequest</summary>
    public sealed class VisitorConsentRequest
    {
        [JsonConstructor]
        public VisitorConsentRequest(
            string joinSecret,
            string rejoinSecret,
            string? noticeVersion = null)
        {
            JoinSecret = joinSecret ?? throw new ArgumentNullException(nameof(joinSecret));
            RejoinSecret = rejoinSecret ?? throw new ArgumentNullException(nameof(rejoinSecret));
            NoticeVersion = noticeVersion;
        }

        [JsonPropertyName("join_secret")]
        public string JoinSecret { get; }

        [JsonPropertyName("rejoin_secret")]
        public string RejoinSecret { get; }

        [JsonPropertyName("notice_version")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? NoticeVersion { get; }
    }

    /// <summary>Source schema: SeatSecretWithdrawVisitorContentConsentRequest</summary>
    public sealed class VisitorConsentWithdrawRequest
    {
        [JsonConstructor]
        public VisitorConsentWithdrawRequest(
            string joinSecret,
            string rejoinSecret)
        {
            JoinSecret = joinSecret ?? throw new ArgumentNullException(nameof(joinSecret));
            RejoinSecret = rejoinSecret ?? throw new ArgumentNullException(nameof(rejoinSecret));
        }

        [JsonPropertyName("join_secret")]
        public string JoinSecret { get; }

        [JsonPropertyName("rejoin_secret")]
        public string RejoinSecret { get; }
    }

    /// <summary>Source schema: VisitorContentConsentResource</summary>
    public sealed class VisitorContentConsentResource
    {
        [JsonConstructor]
        public VisitorContentConsentResource(
            string visitorContentConsentId,
            string roomId,
            string purpose,
            VisitorContentConsentState state,
            long consentEpoch,
            string updatedAt,
            string? agentCallLinkId = null,
            string? noticeVersion = null,
            string? grantedAt = null,
            string? withdrawnAt = null)
        {
            VisitorContentConsentId = visitorContentConsentId ?? throw new ArgumentNullException(nameof(visitorContentConsentId));
            RoomId = roomId ?? throw new ArgumentNullException(nameof(roomId));
            Purpose = purpose ?? throw new ArgumentNullException(nameof(purpose));
            State = state;
            ConsentEpoch = consentEpoch;
            UpdatedAt = updatedAt ?? throw new ArgumentNullException(nameof(updatedAt));
            AgentCallLinkId = agentCallLinkId;
            NoticeVersion = noticeVersion;
            GrantedAt = grantedAt;
            WithdrawnAt = withdrawnAt;
        }

        [JsonPropertyName("visitor_content_consent_id")]
        public string VisitorContentConsentId { get; }

        [JsonPropertyName("room_id")]
        public string RoomId { get; }

        [JsonPropertyName("agent_call_link_id")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? AgentCallLinkId { get; }

        [JsonPropertyName("purpose")]
        public string Purpose { get; }

        [JsonPropertyName("state")]
        public VisitorContentConsentState State { get; }

        [JsonPropertyName("consent_epoch")]
        public long ConsentEpoch { get; }

        [JsonPropertyName("notice_version")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? NoticeVersion { get; }

        [JsonPropertyName("granted_at")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? GrantedAt { get; }

        [JsonPropertyName("withdrawn_at")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? WithdrawnAt { get; }

        [JsonPropertyName("updated_at")]
        public string UpdatedAt { get; }
    }

    /// <summary>Source schema: VisitorContentConsentResponse</summary>
    public sealed class VisitorConsentResponse
    {
        [JsonConstructor]
        public VisitorConsentResponse(
            VisitorContentConsentResource data)
        {
            Data = data ?? throw new ArgumentNullException(nameof(data));
        }

        [JsonPropertyName("data")]
        public VisitorContentConsentResource Data { get; }
    }

    /// <summary>Source schema: RtcConnectionCreateInput.properties.agent</summary>
    public sealed class RTCConnectionAgentOptions
    {
        [JsonConstructor]
        public RTCConnectionAgentOptions(
            string mode)
        {
            Mode = mode ?? throw new ArgumentNullException(nameof(mode));
        }

        [JsonPropertyName("mode")]
        public string Mode { get; }
    }

    /// <summary>Source schema: RtcConnectionCreateInput</summary>
    public sealed class RTCConnectionCreateRequest
    {
        [JsonConstructor]
        public RTCConnectionCreateRequest(
            string roomId,
            string appSessionId,
            string? mediaEncryption = null,
            string? microphoneSourceId = null,
            RTCConnectionAgentOptions? agent = null)
        {
            RoomId = roomId ?? throw new ArgumentNullException(nameof(roomId));
            AppSessionId = appSessionId ?? throw new ArgumentNullException(nameof(appSessionId));
            MediaEncryption = mediaEncryption;
            MicrophoneSourceId = microphoneSourceId;
            Agent = agent;
        }

        [JsonPropertyName("room_id")]
        public string RoomId { get; }

        [JsonPropertyName("app_session_id")]
        public string AppSessionId { get; }

        [JsonPropertyName("media_encryption")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? MediaEncryption { get; }

        [JsonPropertyName("microphone_source_id")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? MicrophoneSourceId { get; }

        [JsonPropertyName("agent")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public RTCConnectionAgentOptions? Agent { get; }
    }

    /// <summary>Source schema: RTCConnectionResource</summary>
    public sealed class RTCConnectionResource
    {
        [JsonConstructor]
        public RTCConnectionResource(
            string connectionId,
            string roomId,
            string participantId,
            string appSessionId,
            string serviceKind,
            long connectionGeneration,
            string state,
            string expiresAt,
            string? revokedAt = null)
        {
            ConnectionId = connectionId ?? throw new ArgumentNullException(nameof(connectionId));
            RoomId = roomId ?? throw new ArgumentNullException(nameof(roomId));
            ParticipantId = participantId ?? throw new ArgumentNullException(nameof(participantId));
            AppSessionId = appSessionId ?? throw new ArgumentNullException(nameof(appSessionId));
            ServiceKind = serviceKind ?? throw new ArgumentNullException(nameof(serviceKind));
            ConnectionGeneration = connectionGeneration;
            State = state ?? throw new ArgumentNullException(nameof(state));
            ExpiresAt = expiresAt ?? throw new ArgumentNullException(nameof(expiresAt));
            RevokedAt = revokedAt;
        }

        [JsonPropertyName("connection_id")]
        public string ConnectionId { get; }

        [JsonPropertyName("room_id")]
        public string RoomId { get; }

        [JsonPropertyName("participant_id")]
        public string ParticipantId { get; }

        [JsonPropertyName("app_session_id")]
        public string AppSessionId { get; }

        [JsonPropertyName("service_kind")]
        public string ServiceKind { get; }

        [JsonPropertyName("connection_generation")]
        public long ConnectionGeneration { get; }

        [JsonPropertyName("state")]
        public string State { get; }

        [JsonPropertyName("expires_at")]
        public string ExpiresAt { get; }

        [JsonPropertyName("revoked_at")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? RevokedAt { get; }
    }

    /// <summary>Source schema: RTCConnectionResponse</summary>
    public sealed class RTCConnectionResponse
    {
        [JsonConstructor]
        public RTCConnectionResponse(
            RTCConnectionResource data)
        {
            Data = data ?? throw new ArgumentNullException(nameof(data));
        }

        [JsonPropertyName("data")]
        public RTCConnectionResource Data { get; }
    }

    /// <summary>Source schema: RTCConnectionAdmissionResource</summary>
    public sealed class RTCConnectionAdmissionResource
    {
        [JsonConstructor]
        public RTCConnectionAdmissionResource(
            string connectionId,
            string roomId,
            string participantId,
            string appSessionId,
            string serviceKind,
            long connectionGeneration,
            string state,
            string expiresAt,
            RTCConnectionMaterial connectionMaterial,
            RTCConnectionCapabilities capabilities,
            string? revokedAt = null,
            RTCMicrophonePublication? microphonePublication = null,
            string? agentExecutionId = null)
        {
            ConnectionId = connectionId ?? throw new ArgumentNullException(nameof(connectionId));
            RoomId = roomId ?? throw new ArgumentNullException(nameof(roomId));
            ParticipantId = participantId ?? throw new ArgumentNullException(nameof(participantId));
            AppSessionId = appSessionId ?? throw new ArgumentNullException(nameof(appSessionId));
            ServiceKind = serviceKind ?? throw new ArgumentNullException(nameof(serviceKind));
            ConnectionGeneration = connectionGeneration;
            State = state ?? throw new ArgumentNullException(nameof(state));
            ExpiresAt = expiresAt ?? throw new ArgumentNullException(nameof(expiresAt));
            ConnectionMaterial = connectionMaterial ?? throw new ArgumentNullException(nameof(connectionMaterial));
            Capabilities = capabilities ?? throw new ArgumentNullException(nameof(capabilities));
            RevokedAt = revokedAt;
            MicrophonePublication = microphonePublication;
            AgentExecutionId = agentExecutionId;
        }

        [JsonPropertyName("connection_id")]
        public string ConnectionId { get; }

        [JsonPropertyName("room_id")]
        public string RoomId { get; }

        [JsonPropertyName("participant_id")]
        public string ParticipantId { get; }

        [JsonPropertyName("app_session_id")]
        public string AppSessionId { get; }

        [JsonPropertyName("service_kind")]
        public string ServiceKind { get; }

        [JsonPropertyName("connection_generation")]
        public long ConnectionGeneration { get; }

        [JsonPropertyName("state")]
        public string State { get; }

        [JsonPropertyName("expires_at")]
        public string ExpiresAt { get; }

        [JsonPropertyName("revoked_at")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? RevokedAt { get; }

        [JsonPropertyName("connection_material")]
        public RTCConnectionMaterial ConnectionMaterial { get; }

        [JsonPropertyName("capabilities")]
        public RTCConnectionCapabilities Capabilities { get; }

        [JsonPropertyName("microphone_publication")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public RTCMicrophonePublication? MicrophonePublication { get; }

        [JsonPropertyName("agent_execution_id")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? AgentExecutionId { get; }
    }

    /// <summary>Source schema: RTCConnectionAdmissionResponse</summary>
    public sealed class RTCConnectionCreateResponse
    {
        [JsonConstructor]
        public RTCConnectionCreateResponse(
            RTCConnectionAdmissionResource data)
        {
            Data = data ?? throw new ArgumentNullException(nameof(data));
        }

        [JsonPropertyName("data")]
        public RTCConnectionAdmissionResource Data { get; }
    }

    /// <summary>Source schema: RTCRoomPreparationAcceptedResource</summary>
    public sealed class RTCRoomPreparationAcceptedResource
    {
        [JsonConstructor]
        public RTCRoomPreparationAcceptedResource(
            string roomId,
            string state,
            int retryAfterMs)
        {
            RoomId = roomId ?? throw new ArgumentNullException(nameof(roomId));
            State = state ?? throw new ArgumentNullException(nameof(state));
            RetryAfterMs = retryAfterMs;
        }

        [JsonPropertyName("room_id")]
        public string RoomId { get; }

        [JsonPropertyName("state")]
        public string State { get; }

        [JsonPropertyName("retry_after_ms")]
        public int RetryAfterMs { get; }
    }

    /// <summary>Source schema: RTCRoomPreparationAcceptedResponse</summary>
    public sealed class RTCRoomPreparationAcceptedResponse
    {
        [JsonConstructor]
        public RTCRoomPreparationAcceptedResponse(
            RTCRoomPreparationAcceptedResource data)
        {
            Data = data ?? throw new ArgumentNullException(nameof(data));
        }

        [JsonPropertyName("data")]
        public RTCRoomPreparationAcceptedResource Data { get; }
    }

    /// <summary>Source schema: RTCPublicationAdmissionResource</summary>
    public sealed class RTCPublicationAdmissionResource
    {
        [JsonConstructor]
        public RTCPublicationAdmissionResource(
            string publicationId,
            string signalId,
            string roomId,
            string participantId,
            string sourceId,
            string connectionId,
            long connectionGeneration,
            long publicationGeneration,
            string profile,
            string mediaDirection,
            string desiredState,
            string state,
            string authorityExpiresAt,
            RTCPublicationBindingMaterial bindingMaterial,
            string? requestedEndAt = null,
            string? startedAt = null,
            string? endedAt = null)
        {
            PublicationId = publicationId ?? throw new ArgumentNullException(nameof(publicationId));
            SignalId = signalId ?? throw new ArgumentNullException(nameof(signalId));
            RoomId = roomId ?? throw new ArgumentNullException(nameof(roomId));
            ParticipantId = participantId ?? throw new ArgumentNullException(nameof(participantId));
            SourceId = sourceId ?? throw new ArgumentNullException(nameof(sourceId));
            ConnectionId = connectionId ?? throw new ArgumentNullException(nameof(connectionId));
            ConnectionGeneration = connectionGeneration;
            PublicationGeneration = publicationGeneration;
            Profile = profile ?? throw new ArgumentNullException(nameof(profile));
            MediaDirection = mediaDirection ?? throw new ArgumentNullException(nameof(mediaDirection));
            DesiredState = desiredState ?? throw new ArgumentNullException(nameof(desiredState));
            State = state ?? throw new ArgumentNullException(nameof(state));
            AuthorityExpiresAt = authorityExpiresAt ?? throw new ArgumentNullException(nameof(authorityExpiresAt));
            BindingMaterial = bindingMaterial ?? throw new ArgumentNullException(nameof(bindingMaterial));
            RequestedEndAt = requestedEndAt;
            StartedAt = startedAt;
            EndedAt = endedAt;
        }

        [JsonPropertyName("publication_id")]
        public string PublicationId { get; }

        [JsonPropertyName("signal_id")]
        public string SignalId { get; }

        [JsonPropertyName("room_id")]
        public string RoomId { get; }

        [JsonPropertyName("participant_id")]
        public string ParticipantId { get; }

        [JsonPropertyName("source_id")]
        public string SourceId { get; }

        [JsonPropertyName("connection_id")]
        public string ConnectionId { get; }

        [JsonPropertyName("connection_generation")]
        public long ConnectionGeneration { get; }

        [JsonPropertyName("publication_generation")]
        public long PublicationGeneration { get; }

        [JsonPropertyName("profile")]
        public string Profile { get; }

        [JsonPropertyName("media_direction")]
        public string MediaDirection { get; }

        [JsonPropertyName("desired_state")]
        public string DesiredState { get; }

        [JsonPropertyName("state")]
        public string State { get; }

        [JsonPropertyName("authority_expires_at")]
        public string AuthorityExpiresAt { get; }

        [JsonPropertyName("requested_end_at")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? RequestedEndAt { get; }

        [JsonPropertyName("started_at")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? StartedAt { get; }

        [JsonPropertyName("ended_at")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? EndedAt { get; }

        [JsonPropertyName("binding_material")]
        public RTCPublicationBindingMaterial BindingMaterial { get; }
    }

    /// <summary>Source schema: RTCMediaKeyEpoch</summary>
    public sealed class RTCMediaKeyEntry
    {
        [JsonConstructor]
        public RTCMediaKeyEntry(
            long epoch,
            int keyIndex,
            string startsAt,
            string endsAt,
            string key)
        {
            Epoch = epoch;
            KeyIndex = keyIndex;
            StartsAt = startsAt ?? throw new ArgumentNullException(nameof(startsAt));
            EndsAt = endsAt ?? throw new ArgumentNullException(nameof(endsAt));
            Key = key ?? throw new ArgumentNullException(nameof(key));
        }

        [JsonPropertyName("epoch")]
        public long Epoch { get; }

        [JsonPropertyName("key_index")]
        public int KeyIndex { get; }

        [JsonPropertyName("starts_at")]
        public string StartsAt { get; }

        [JsonPropertyName("ends_at")]
        public string EndsAt { get; }

        [JsonPropertyName("key")]
        public string Key { get; }
    }

    /// <summary>Source schema: RTCMediaKeyGeneration</summary>
    public sealed class RTCMediaKeyGeneration
    {
        [JsonConstructor]
        public RTCMediaKeyGeneration(
            long keyGeneration,
            int keyIndex,
            string key)
        {
            KeyGeneration = keyGeneration;
            KeyIndex = keyIndex;
            Key = key ?? throw new ArgumentNullException(nameof(key));
        }

        [JsonPropertyName("key_generation")]
        public long KeyGeneration { get; }

        [JsonPropertyName("key_index")]
        public int KeyIndex { get; }

        [JsonPropertyName("key")]
        public string Key { get; }
    }

    /// <summary>Source schema: RTCMediaKeySender</summary>
    public sealed class RTCMediaKeySender
    {
        [JsonConstructor]
        public RTCMediaKeySender(
            string publisherIdentity,
            IReadOnlyList<RTCMediaKeyEntry>? keys = null,
            RTCMediaKeyGeneration? currentKey = null)
        {
            PublisherIdentity = publisherIdentity ?? throw new ArgumentNullException(nameof(publisherIdentity));
            Keys = OneSayModelCollections.CopyOptionalReadOnlyList<RTCMediaKeyEntry>(keys);
            CurrentKey = currentKey;
        }

        [JsonPropertyName("publisher_identity")]
        public string PublisherIdentity { get; }

        [JsonPropertyName("keys")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<RTCMediaKeyEntry>? Keys { get; }

        [JsonPropertyName("current_key")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public RTCMediaKeyGeneration? CurrentKey { get; }
    }

    /// <summary>Source schema: RTCMediaKeyReceiver</summary>
    public sealed class RTCMediaKeyReceiver
    {
        [JsonConstructor]
        public RTCMediaKeyReceiver(
            string publisherIdentity,
            string? publicationId = null,
            IReadOnlyList<RTCMediaKeyEntry>? keys = null,
            RTCMediaKeyGeneration? currentKey = null)
        {
            PublisherIdentity = publisherIdentity ?? throw new ArgumentNullException(nameof(publisherIdentity));
            PublicationId = publicationId;
            Keys = OneSayModelCollections.CopyOptionalReadOnlyList<RTCMediaKeyEntry>(keys);
            CurrentKey = currentKey;
        }

        [JsonPropertyName("publication_id")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? PublicationId { get; }

        [JsonPropertyName("publisher_identity")]
        public string PublisherIdentity { get; }

        [JsonPropertyName("keys")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<RTCMediaKeyEntry>? Keys { get; }

        [JsonPropertyName("current_key")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public RTCMediaKeyGeneration? CurrentKey { get; }
    }

    /// <summary>Source schema: RTCMediaKeysResource</summary>
    public sealed class RTCMediaKeysResource
    {
        [JsonConstructor]
        public RTCMediaKeysResource(
            string connectionId,
            long connectionGeneration,
            string mediaEncryption,
            string rootVersion,
            string issuedAt,
            IReadOnlyList<RTCMediaKeyReceiver> receivers,
            string? keyModel = null,
            string? expiresAt = null,
            RTCMediaKeySender? sender = null)
        {
            ConnectionId = connectionId ?? throw new ArgumentNullException(nameof(connectionId));
            ConnectionGeneration = connectionGeneration;
            MediaEncryption = mediaEncryption ?? throw new ArgumentNullException(nameof(mediaEncryption));
            RootVersion = rootVersion ?? throw new ArgumentNullException(nameof(rootVersion));
            IssuedAt = issuedAt ?? throw new ArgumentNullException(nameof(issuedAt));
            Receivers = OneSayModelCollections.CopyReadOnlyList<RTCMediaKeyReceiver>(receivers, nameof(receivers));
            KeyModel = keyModel;
            ExpiresAt = expiresAt;
            Sender = sender;
        }

        [JsonPropertyName("connection_id")]
        public string ConnectionId { get; }

        [JsonPropertyName("connection_generation")]
        public long ConnectionGeneration { get; }

        [JsonPropertyName("media_encryption")]
        public string MediaEncryption { get; }

        [JsonPropertyName("key_model")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? KeyModel { get; }

        [JsonPropertyName("root_version")]
        public string RootVersion { get; }

        [JsonPropertyName("issued_at")]
        public string IssuedAt { get; }

        [JsonPropertyName("expires_at")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ExpiresAt { get; }

        [JsonPropertyName("sender")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public RTCMediaKeySender? Sender { get; }

        [JsonPropertyName("receivers")]
        public IReadOnlyList<RTCMediaKeyReceiver> Receivers { get; }
    }

    /// <summary>Source schema: RTCMediaKeysResponse</summary>
    public sealed class RTCMediaKeysResponse
    {
        [JsonConstructor]
        public RTCMediaKeysResponse(
            RTCMediaKeysResource data)
        {
            Data = data ?? throw new ArgumentNullException(nameof(data));
        }

        [JsonPropertyName("data")]
        public RTCMediaKeysResource Data { get; }
    }

    /// <summary>Source schema: StartDeviceAgentCallRequest</summary>
    public sealed class DeviceAgentCallStartRequest
    {
        [JsonConstructor]
        public DeviceAgentCallStartRequest(
            string agentProfile,
            string? sourceId = null)
        {
            AgentProfile = agentProfile ?? throw new ArgumentNullException(nameof(agentProfile));
            SourceId = sourceId;
        }

        [JsonPropertyName("agent_profile")]
        public string AgentProfile { get; }

        [JsonPropertyName("source_id")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? SourceId { get; }
    }

    /// <summary>Source schema: DeviceAgentCallResponse.properties.data</summary>
    public sealed class DeviceAgentCallResource
    {
        [JsonConstructor]
        public DeviceAgentCallResource(
            string roomId,
            string appSessionId,
            RTCConnectionAdmissionResource connection,
            RTCPublicationAdmissionResource publication)
        {
            RoomId = roomId ?? throw new ArgumentNullException(nameof(roomId));
            AppSessionId = appSessionId ?? throw new ArgumentNullException(nameof(appSessionId));
            Connection = connection ?? throw new ArgumentNullException(nameof(connection));
            Publication = publication ?? throw new ArgumentNullException(nameof(publication));
        }

        [JsonPropertyName("room_id")]
        public string RoomId { get; }

        [JsonPropertyName("app_session_id")]
        public string AppSessionId { get; }

        [JsonPropertyName("connection")]
        public RTCConnectionAdmissionResource Connection { get; }

        [JsonPropertyName("publication")]
        public RTCPublicationAdmissionResource Publication { get; }
    }

    /// <summary>Source schema: DeviceAgentCallResponse</summary>
    public sealed class DeviceAgentCallResponse
    {
        [JsonConstructor]
        public DeviceAgentCallResponse(
            DeviceAgentCallResource data)
        {
            Data = data ?? throw new ArgumentNullException(nameof(data));
        }

        [JsonPropertyName("data")]
        public DeviceAgentCallResource Data { get; }
    }

    /// <summary>Source schema: DeviceAgentCallState</summary>
    public sealed class DeviceAgentCallState
    {
        [JsonConstructor]
        public DeviceAgentCallState(
            string id,
            string state,
            string roomId,
            string? endReason = null)
        {
            Id = id ?? throw new ArgumentNullException(nameof(id));
            State = state ?? throw new ArgumentNullException(nameof(state));
            RoomId = roomId ?? throw new ArgumentNullException(nameof(roomId));
            EndReason = endReason;
        }

        [JsonPropertyName("id")]
        public string Id { get; }

        [JsonPropertyName("state")]
        public string State { get; }

        [JsonPropertyName("room_id")]
        public string RoomId { get; }

        [JsonPropertyName("end_reason")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? EndReason { get; }
    }

    /// <summary>Source schema: DeviceAgentCallListResponse</summary>
    public sealed class DeviceAgentCallListResponse
    {
        [JsonConstructor]
        public DeviceAgentCallListResponse(
            IReadOnlyList<DeviceAgentCallState> data)
        {
            Data = OneSayModelCollections.CopyReadOnlyList<DeviceAgentCallState>(data, nameof(data));
        }

        [JsonPropertyName("data")]
        public IReadOnlyList<DeviceAgentCallState> Data { get; }
    }

    /// <summary>Source schema: DeviceResource</summary>
    public sealed class DeviceSummary
    {
        [JsonConstructor]
        public DeviceSummary(
            string id,
            string projectId,
            string environmentId,
            string applicationId,
            string name,
            string model,
            string status,
            string firmwareVersion,
            string sdkVersion,
            IReadOnlyDictionary<string, string> metadata,
            string createdAt,
            string updatedAt,
            string? lastSeenAt = null,
            string? revokedAt = null,
            IReadOnlyDictionary<string, JsonElement>? callSetup = null)
        {
            Id = id ?? throw new ArgumentNullException(nameof(id));
            ProjectId = projectId ?? throw new ArgumentNullException(nameof(projectId));
            EnvironmentId = environmentId ?? throw new ArgumentNullException(nameof(environmentId));
            ApplicationId = applicationId ?? throw new ArgumentNullException(nameof(applicationId));
            Name = name ?? throw new ArgumentNullException(nameof(name));
            Model = model ?? throw new ArgumentNullException(nameof(model));
            Status = status ?? throw new ArgumentNullException(nameof(status));
            FirmwareVersion = firmwareVersion ?? throw new ArgumentNullException(nameof(firmwareVersion));
            SdkVersion = sdkVersion ?? throw new ArgumentNullException(nameof(sdkVersion));
            Metadata = OneSayModelCollections.CopyReadOnlyStringMap(metadata, nameof(metadata));
            CreatedAt = createdAt ?? throw new ArgumentNullException(nameof(createdAt));
            UpdatedAt = updatedAt ?? throw new ArgumentNullException(nameof(updatedAt));
            LastSeenAt = lastSeenAt;
            RevokedAt = revokedAt;
            CallSetup = OneSayModelCollections.CopyOptionalReadOnlyJsonObject(callSetup);
        }

        [JsonPropertyName("id")]
        public string Id { get; }

        [JsonPropertyName("project_id")]
        public string ProjectId { get; }

        [JsonPropertyName("environment_id")]
        public string EnvironmentId { get; }

        [JsonPropertyName("application_id")]
        public string ApplicationId { get; }

        [JsonPropertyName("name")]
        public string Name { get; }

        [JsonPropertyName("model")]
        public string Model { get; }

        [JsonPropertyName("status")]
        public string Status { get; }

        [JsonPropertyName("firmware_version")]
        public string FirmwareVersion { get; }

        [JsonPropertyName("sdk_version")]
        public string SdkVersion { get; }

        [JsonPropertyName("metadata")]
        public IReadOnlyDictionary<string, string> Metadata { get; }

        [JsonPropertyName("created_at")]
        public string CreatedAt { get; }

        [JsonPropertyName("updated_at")]
        public string UpdatedAt { get; }

        [JsonPropertyName("last_seen_at")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? LastSeenAt { get; }

        [JsonPropertyName("revoked_at")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? RevokedAt { get; }

        [JsonPropertyName("call_setup")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyDictionary<string, JsonElement>? CallSetup { get; }
    }

    /// <summary>Source schema: DevicePageEnvelope</summary>
    public sealed class DeviceListResponse
    {
        [JsonConstructor]
        public DeviceListResponse(
            IReadOnlyList<DeviceSummary> data,
            bool hasMore,
            string? nextCursor = null)
        {
            Data = OneSayModelCollections.CopyReadOnlyList<DeviceSummary>(data, nameof(data));
            HasMore = hasMore;
            NextCursor = nextCursor;
        }

        [JsonPropertyName("data")]
        public IReadOnlyList<DeviceSummary> Data { get; }

        [JsonPropertyName("next_cursor")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? NextCursor { get; }

        [JsonPropertyName("has_more")]
        public bool HasMore { get; }
    }

    /// <summary>Source schema: MyDeviceSummary</summary>
    public sealed class MyDeviceSummary
    {
        [JsonConstructor]
        public MyDeviceSummary(
            DeviceSummary device,
            string organizationId,
            string organizationName,
            string projectName,
            string environmentKind,
            bool isPersonalWorkspace,
            string? hardwareBoardFamily = null,
            string? hardwareShortId = null,
            string? pairedByUserId = null,
            bool? standingDelegationActive = null)
        {
            Device = device ?? throw new ArgumentNullException(nameof(device));
            OrganizationId = organizationId ?? throw new ArgumentNullException(nameof(organizationId));
            OrganizationName = organizationName ?? throw new ArgumentNullException(nameof(organizationName));
            ProjectName = projectName ?? throw new ArgumentNullException(nameof(projectName));
            EnvironmentKind = environmentKind ?? throw new ArgumentNullException(nameof(environmentKind));
            IsPersonalWorkspace = isPersonalWorkspace;
            HardwareBoardFamily = hardwareBoardFamily;
            HardwareShortId = hardwareShortId;
            PairedByUserId = pairedByUserId;
            StandingDelegationActive = standingDelegationActive;
        }

        [JsonPropertyName("device")]
        public DeviceSummary Device { get; }

        [JsonPropertyName("organization_id")]
        public string OrganizationId { get; }

        [JsonPropertyName("organization_name")]
        public string OrganizationName { get; }

        [JsonPropertyName("project_name")]
        public string ProjectName { get; }

        [JsonPropertyName("environment_kind")]
        public string EnvironmentKind { get; }

        [JsonPropertyName("is_personal_workspace")]
        public bool IsPersonalWorkspace { get; }

        [JsonPropertyName("hardware_board_family")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? HardwareBoardFamily { get; }

        [JsonPropertyName("hardware_short_id")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? HardwareShortId { get; }

        [JsonPropertyName("paired_by_user_id")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? PairedByUserId { get; }

        [JsonPropertyName("standing_delegation_active")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? StandingDelegationActive { get; }
    }

    /// <summary>Source schema: MyDeviceListEnvelope</summary>
    public sealed class MyDeviceListResponse
    {
        [JsonConstructor]
        public MyDeviceListResponse(
            IReadOnlyList<MyDeviceSummary> data)
        {
            Data = OneSayModelCollections.CopyReadOnlyList<MyDeviceSummary>(data, nameof(data));
        }

        [JsonPropertyName("data")]
        public IReadOnlyList<MyDeviceSummary> Data { get; }
    }

    /// <summary>Source schema: ExchangeDeviceProvisioningRequest</summary>
    public sealed class DeviceProvisioningExchangeRequest
    {
        [JsonConstructor]
        public DeviceProvisioningExchangeRequest(
            string provisioningCode)
        {
            ProvisioningCode = provisioningCode ?? throw new ArgumentNullException(nameof(provisioningCode));
        }

        [JsonPropertyName("provisioning_code")]
        public string ProvisioningCode { get; }
    }

    /// <summary>Source schema: DeviceCredentialMetadata</summary>
    public sealed class DeviceCredentialMetadata
    {
        [JsonConstructor]
        public DeviceCredentialMetadata(
            string id,
            string prefix,
            string status,
            IReadOnlyList<string> scopes,
            string createdAt)
        {
            Id = id ?? throw new ArgumentNullException(nameof(id));
            Prefix = prefix ?? throw new ArgumentNullException(nameof(prefix));
            Status = status ?? throw new ArgumentNullException(nameof(status));
            Scopes = OneSayModelCollections.CopyReadOnlyList<string>(scopes, nameof(scopes));
            CreatedAt = createdAt ?? throw new ArgumentNullException(nameof(createdAt));
        }

        [JsonPropertyName("id")]
        public string Id { get; }

        [JsonPropertyName("prefix")]
        public string Prefix { get; }

        [JsonPropertyName("status")]
        public string Status { get; }

        [JsonPropertyName("scopes")]
        public IReadOnlyList<string> Scopes { get; }

        [JsonPropertyName("created_at")]
        public string CreatedAt { get; }
    }

    /// <summary>Source schema: DeviceCredentialResource</summary>
    public sealed class DeviceCredentialResource
    {
        [JsonConstructor]
        public DeviceCredentialResource(
            DeviceSummary device,
            DeviceCredentialMetadata credential,
            string deviceSecret)
        {
            Device = device ?? throw new ArgumentNullException(nameof(device));
            Credential = credential ?? throw new ArgumentNullException(nameof(credential));
            DeviceSecret = deviceSecret ?? throw new ArgumentNullException(nameof(deviceSecret));
        }

        [JsonPropertyName("device")]
        public DeviceSummary Device { get; }

        [JsonPropertyName("credential")]
        public DeviceCredentialMetadata Credential { get; }

        [JsonPropertyName("device_secret")]
        public string DeviceSecret { get; }
    }

    /// <summary>Source schema: DeviceCredentialEnvelope</summary>
    public sealed class DeviceProvisioningExchangeResponse
    {
        [JsonConstructor]
        public DeviceProvisioningExchangeResponse(
            DeviceCredentialResource data)
        {
            Data = data ?? throw new ArgumentNullException(nameof(data));
        }

        [JsonPropertyName("data")]
        public DeviceCredentialResource Data { get; }
    }

    /// <summary>Source schema: DeviceAccessTokenEnvelope.properties.data</summary>
    public sealed class DeviceAccessTokenResource
    {
        [JsonConstructor]
        public DeviceAccessTokenResource(
            string accessToken,
            string tokenType,
            string expiresAt)
        {
            AccessToken = accessToken ?? throw new ArgumentNullException(nameof(accessToken));
            TokenType = tokenType ?? throw new ArgumentNullException(nameof(tokenType));
            ExpiresAt = expiresAt ?? throw new ArgumentNullException(nameof(expiresAt));
        }

        [JsonPropertyName("access_token")]
        public string AccessToken { get; }

        [JsonPropertyName("token_type")]
        public string TokenType { get; }

        [JsonPropertyName("expires_at")]
        public string ExpiresAt { get; }
    }

    /// <summary>Source schema: DeviceAccessTokenEnvelope</summary>
    public sealed class DeviceAccessTokenResponse
    {
        [JsonConstructor]
        public DeviceAccessTokenResponse(
            DeviceAccessTokenResource data)
        {
            Data = data ?? throw new ArgumentNullException(nameof(data));
        }

        [JsonPropertyName("data")]
        public DeviceAccessTokenResource Data { get; }
    }

    /// <summary>Source schema: CreateDevicePairingSessionRequest</summary>
    public sealed class DevicePairingStartRequest
    {
        [JsonConstructor]
        public DevicePairingStartRequest(
            string hardwareId,
            string boardFamily,
            string model,
            string? gatewayHost = null,
            string? firmwareVersion = null,
            string? hardwareVariant = null,
            string? applicationType = null)
        {
            HardwareId = hardwareId ?? throw new ArgumentNullException(nameof(hardwareId));
            BoardFamily = boardFamily ?? throw new ArgumentNullException(nameof(boardFamily));
            Model = model ?? throw new ArgumentNullException(nameof(model));
            GatewayHost = gatewayHost;
            FirmwareVersion = firmwareVersion;
            HardwareVariant = hardwareVariant;
            ApplicationType = applicationType;
        }

        [JsonPropertyName("hardware_id")]
        public string HardwareId { get; }

        [JsonPropertyName("board_family")]
        public string BoardFamily { get; }

        [JsonPropertyName("model")]
        public string Model { get; }

        [JsonPropertyName("gateway_host")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? GatewayHost { get; }

        [JsonPropertyName("firmware_version")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? FirmwareVersion { get; }

        [JsonPropertyName("hardware_variant")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? HardwareVariant { get; }

        [JsonPropertyName("application_type")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ApplicationType { get; }
    }

    /// <summary>Source schema: DevicePairingSessionResource</summary>
    public sealed class DevicePairingSessionResource
    {
        [JsonConstructor]
        public DevicePairingSessionResource(
            string id,
            string deviceCode,
            string userCode,
            string verificationUri,
            string verificationUriComplete,
            string hardwareShortId,
            int expiresIn,
            int interval,
            string expiresAt)
        {
            Id = id ?? throw new ArgumentNullException(nameof(id));
            DeviceCode = deviceCode ?? throw new ArgumentNullException(nameof(deviceCode));
            UserCode = userCode ?? throw new ArgumentNullException(nameof(userCode));
            VerificationUri = verificationUri ?? throw new ArgumentNullException(nameof(verificationUri));
            VerificationUriComplete = verificationUriComplete ?? throw new ArgumentNullException(nameof(verificationUriComplete));
            HardwareShortId = hardwareShortId ?? throw new ArgumentNullException(nameof(hardwareShortId));
            ExpiresIn = expiresIn;
            Interval = interval;
            ExpiresAt = expiresAt ?? throw new ArgumentNullException(nameof(expiresAt));
        }

        [JsonPropertyName("id")]
        public string Id { get; }

        [JsonPropertyName("device_code")]
        public string DeviceCode { get; }

        [JsonPropertyName("user_code")]
        public string UserCode { get; }

        [JsonPropertyName("verification_uri")]
        public string VerificationUri { get; }

        [JsonPropertyName("verification_uri_complete")]
        public string VerificationUriComplete { get; }

        [JsonPropertyName("hardware_short_id")]
        public string HardwareShortId { get; }

        [JsonPropertyName("expires_in")]
        public int ExpiresIn { get; }

        [JsonPropertyName("interval")]
        public int Interval { get; }

        [JsonPropertyName("expires_at")]
        public string ExpiresAt { get; }
    }

    /// <summary>Source schema: DevicePairingSessionEnvelope</summary>
    public sealed class DevicePairingStartResponse
    {
        [JsonConstructor]
        public DevicePairingStartResponse(
            DevicePairingSessionResource data)
        {
            Data = data ?? throw new ArgumentNullException(nameof(data));
        }

        [JsonPropertyName("data")]
        public DevicePairingSessionResource Data { get; }
    }

    /// <summary>Source schema: PollDevicePairingSessionRequest</summary>
    public sealed class DevicePairingPollRequest
    {
        [JsonConstructor]
        public DevicePairingPollRequest(
            string deviceCode)
        {
            DeviceCode = deviceCode ?? throw new ArgumentNullException(nameof(deviceCode));
        }

        [JsonPropertyName("device_code")]
        public string DeviceCode { get; }
    }

    /// <summary>Source schema: DevicePairingPollResource</summary>
    public sealed class DevicePairingPollResource
    {
        [JsonConstructor]
        public DevicePairingPollResource(
            string status,
            int interval,
            string expiresAt,
            string? deviceId = null,
            string? deviceSecret = null,
            string? controlApiUrl = null,
            string? gatewayHost = null,
            string? environmentId = null,
            string? projectId = null)
        {
            Status = status ?? throw new ArgumentNullException(nameof(status));
            Interval = interval;
            ExpiresAt = expiresAt ?? throw new ArgumentNullException(nameof(expiresAt));
            DeviceId = deviceId;
            DeviceSecret = deviceSecret;
            ControlApiUrl = controlApiUrl;
            GatewayHost = gatewayHost;
            EnvironmentId = environmentId;
            ProjectId = projectId;
        }

        [JsonPropertyName("status")]
        public string Status { get; }

        [JsonPropertyName("interval")]
        public int Interval { get; }

        [JsonPropertyName("expires_at")]
        public string ExpiresAt { get; }

        [JsonPropertyName("device_id")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? DeviceId { get; }

        [JsonPropertyName("device_secret")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? DeviceSecret { get; }

        [JsonPropertyName("control_api_url")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ControlApiUrl { get; }

        [JsonPropertyName("gateway_host")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? GatewayHost { get; }

        [JsonPropertyName("environment_id")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? EnvironmentId { get; }

        [JsonPropertyName("project_id")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ProjectId { get; }
    }

    /// <summary>Source schema: DevicePairingPollEnvelope</summary>
    public sealed class DevicePairingPollResponse
    {
        [JsonConstructor]
        public DevicePairingPollResponse(
            DevicePairingPollResource data)
        {
            Data = data ?? throw new ArgumentNullException(nameof(data));
        }

        [JsonPropertyName("data")]
        public DevicePairingPollResource Data { get; }
    }

    /// <summary>Source schema: DevicePairingWorkspaceSummary</summary>
    public sealed class DevicePairingWorkspaceSummary
    {
        [JsonConstructor]
        public DevicePairingWorkspaceSummary(
            string organizationId,
            string organizationName,
            bool isPersonal,
            string projectId,
            string projectName,
            string environmentId,
            string environmentKind)
        {
            OrganizationId = organizationId ?? throw new ArgumentNullException(nameof(organizationId));
            OrganizationName = organizationName ?? throw new ArgumentNullException(nameof(organizationName));
            IsPersonal = isPersonal;
            ProjectId = projectId ?? throw new ArgumentNullException(nameof(projectId));
            ProjectName = projectName ?? throw new ArgumentNullException(nameof(projectName));
            EnvironmentId = environmentId ?? throw new ArgumentNullException(nameof(environmentId));
            EnvironmentKind = environmentKind ?? throw new ArgumentNullException(nameof(environmentKind));
        }

        [JsonPropertyName("organization_id")]
        public string OrganizationId { get; }

        [JsonPropertyName("organization_name")]
        public string OrganizationName { get; }

        [JsonPropertyName("is_personal")]
        public bool IsPersonal { get; }

        [JsonPropertyName("project_id")]
        public string ProjectId { get; }

        [JsonPropertyName("project_name")]
        public string ProjectName { get; }

        [JsonPropertyName("environment_id")]
        public string EnvironmentId { get; }

        [JsonPropertyName("environment_kind")]
        public string EnvironmentKind { get; }
    }

    /// <summary>Source schema: DevicePairingLookupResource</summary>
    public sealed class DevicePairingLookupResource
    {
        [JsonConstructor]
        public DevicePairingLookupResource(
            string sessionId,
            string status,
            string boardFamily,
            string hardwareShortId,
            string model,
            string ownershipState,
            string expiresAt,
            IReadOnlyList<DevicePairingWorkspaceSummary> workspaces,
            string? applicationType = null,
            string? firmwareVersion = null,
            string? hardwareVariant = null,
            string? existingDeviceId = null,
            string? existingProjectId = null,
            string? existingEnvironmentId = null)
        {
            SessionId = sessionId ?? throw new ArgumentNullException(nameof(sessionId));
            Status = status ?? throw new ArgumentNullException(nameof(status));
            BoardFamily = boardFamily ?? throw new ArgumentNullException(nameof(boardFamily));
            HardwareShortId = hardwareShortId ?? throw new ArgumentNullException(nameof(hardwareShortId));
            Model = model ?? throw new ArgumentNullException(nameof(model));
            OwnershipState = ownershipState ?? throw new ArgumentNullException(nameof(ownershipState));
            ExpiresAt = expiresAt ?? throw new ArgumentNullException(nameof(expiresAt));
            Workspaces = OneSayModelCollections.CopyReadOnlyList<DevicePairingWorkspaceSummary>(workspaces, nameof(workspaces));
            ApplicationType = applicationType;
            FirmwareVersion = firmwareVersion;
            HardwareVariant = hardwareVariant;
            ExistingDeviceId = existingDeviceId;
            ExistingProjectId = existingProjectId;
            ExistingEnvironmentId = existingEnvironmentId;
        }

        [JsonPropertyName("session_id")]
        public string SessionId { get; }

        [JsonPropertyName("status")]
        public string Status { get; }

        [JsonPropertyName("application_type")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ApplicationType { get; }

        [JsonPropertyName("board_family")]
        public string BoardFamily { get; }

        [JsonPropertyName("hardware_short_id")]
        public string HardwareShortId { get; }

        [JsonPropertyName("model")]
        public string Model { get; }

        [JsonPropertyName("firmware_version")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? FirmwareVersion { get; }

        [JsonPropertyName("hardware_variant")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? HardwareVariant { get; }

        [JsonPropertyName("ownership_state")]
        public string OwnershipState { get; }

        [JsonPropertyName("existing_device_id")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ExistingDeviceId { get; }

        [JsonPropertyName("existing_project_id")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ExistingProjectId { get; }

        [JsonPropertyName("existing_environment_id")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ExistingEnvironmentId { get; }

        [JsonPropertyName("expires_at")]
        public string ExpiresAt { get; }

        [JsonPropertyName("workspaces")]
        public IReadOnlyList<DevicePairingWorkspaceSummary> Workspaces { get; }
    }

    /// <summary>Source schema: DevicePairingLookupEnvelope</summary>
    public sealed class DevicePairingLookupResponse
    {
        [JsonConstructor]
        public DevicePairingLookupResponse(
            DevicePairingLookupResource data)
        {
            Data = data ?? throw new ArgumentNullException(nameof(data));
        }

        [JsonPropertyName("data")]
        public DevicePairingLookupResource Data { get; }
    }

    /// <summary>Source schema: ClaimDevicePairingSessionRequest</summary>
    public sealed class DevicePairingConfirmRequest
    {
        [JsonConstructor]
        public DevicePairingConfirmRequest(
            string userCode,
            string workspaceMode,
            string? projectId = null,
            string? environmentId = null,
            string? deviceName = null,
            bool? transferConfirmed = null,
            bool? copyConfiguration = null)
        {
            UserCode = userCode ?? throw new ArgumentNullException(nameof(userCode));
            WorkspaceMode = workspaceMode ?? throw new ArgumentNullException(nameof(workspaceMode));
            ProjectId = projectId;
            EnvironmentId = environmentId;
            DeviceName = deviceName;
            TransferConfirmed = transferConfirmed;
            CopyConfiguration = copyConfiguration;
        }

        [JsonPropertyName("user_code")]
        public string UserCode { get; }

        [JsonPropertyName("workspace_mode")]
        public string WorkspaceMode { get; }

        [JsonPropertyName("project_id")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ProjectId { get; }

        [JsonPropertyName("environment_id")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? EnvironmentId { get; }

        [JsonPropertyName("device_name")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? DeviceName { get; }

        [JsonPropertyName("transfer_confirmed")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? TransferConfirmed { get; }

        [JsonPropertyName("copy_configuration")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? CopyConfiguration { get; }
    }

    /// <summary>Source schema: DevicePairingClaimResource</summary>
    public sealed class DevicePairingClaimResource
    {
        [JsonConstructor]
        public DevicePairingClaimResource(
            string sessionId,
            string status,
            DeviceSummary device,
            string organizationId,
            string projectId,
            string environmentId,
            string applicationId,
            bool reusedExistingDevice,
            bool standingConsentRequired,
            string? sourceId = null)
        {
            SessionId = sessionId ?? throw new ArgumentNullException(nameof(sessionId));
            Status = status ?? throw new ArgumentNullException(nameof(status));
            Device = device ?? throw new ArgumentNullException(nameof(device));
            OrganizationId = organizationId ?? throw new ArgumentNullException(nameof(organizationId));
            ProjectId = projectId ?? throw new ArgumentNullException(nameof(projectId));
            EnvironmentId = environmentId ?? throw new ArgumentNullException(nameof(environmentId));
            ApplicationId = applicationId ?? throw new ArgumentNullException(nameof(applicationId));
            ReusedExistingDevice = reusedExistingDevice;
            StandingConsentRequired = standingConsentRequired;
            SourceId = sourceId;
        }

        [JsonPropertyName("session_id")]
        public string SessionId { get; }

        [JsonPropertyName("status")]
        public string Status { get; }

        [JsonPropertyName("device")]
        public DeviceSummary Device { get; }

        [JsonPropertyName("organization_id")]
        public string OrganizationId { get; }

        [JsonPropertyName("project_id")]
        public string ProjectId { get; }

        [JsonPropertyName("environment_id")]
        public string EnvironmentId { get; }

        [JsonPropertyName("application_id")]
        public string ApplicationId { get; }

        [JsonPropertyName("source_id")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? SourceId { get; }

        [JsonPropertyName("reused_existing_device")]
        public bool ReusedExistingDevice { get; }

        [JsonPropertyName("standing_consent_required")]
        public bool StandingConsentRequired { get; }
    }

    /// <summary>Source schema: DevicePairingClaimEnvelope</summary>
    public sealed class DevicePairingConfirmResponse
    {
        [JsonConstructor]
        public DevicePairingConfirmResponse(
            DevicePairingClaimResource data)
        {
            Data = data ?? throw new ArgumentNullException(nameof(data));
        }

        [JsonPropertyName("data")]
        public DevicePairingClaimResource Data { get; }
    }
}
