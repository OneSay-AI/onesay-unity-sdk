#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OneSay.Sdk.Control;
using OneSay.Sdk.Control.Generated;

namespace OneSay.Sdk.Rtc
{
    /// <summary>Post-disconnect diagnostic summary read from OneSay Control after Room disconnection.</summary>
    public sealed class OneSayCallEndInfo
    {
        public OneSayCallEndInfo(
            string? connectionId,
            string? roomId,
            string state,
            string? endReason,
            string? revokedAt = null)
        {
            ConnectionId = connectionId;
            RoomId = roomId;
            State = state ?? throw new ArgumentNullException(nameof(state));
            EndReason = endReason;
            RevokedAt = revokedAt;
        }

        public string? ConnectionId { get; }
        public string? RoomId { get; }
        public string State { get; }
        public string? EndReason { get; }
        public string? RevokedAt { get; }
    }

    /// <summary>Post-disconnect call diagnosis helpers reading authoritative OneSay end_reason / revocation state.</summary>
    public static class OneSayCallDiagnosis
    {
        /// <summary>
        /// Reads the OneSay business end_reason AFTER stock LiveKit Room disconnects.
        /// When a specific <paramref name="roomId"/> is supplied (or cached on the device token source) and
        /// no entry matches that roomId, returns null instead of returning an unrelated historical call.
        /// </summary>
        public static async Task<OneSayCallEndInfo?> FetchCallEndReasonAsync(
            OneSayControlClient? control = null,
            string? connectionId = null,
            string? deviceId = null,
            string? roomId = null,
            OneSayTokenSource? tokenSource = null,
            CancellationToken cancellationToken = default)
        {
            if (tokenSource is not null && tokenSource.Mode == OneSayTokenSourceMode.Device)
            {
                if (string.IsNullOrEmpty(tokenSource.DeviceId) || tokenSource.DeviceAccessTokenProvider is null)
                {
                    throw OneSayException.InvalidInput("deviceId and deviceAccessTokenProvider are required for device diagnosis.");
                }
                var deviceClient = new OneSayControlClient(
                    environment: tokenSource.Environment,
                    tokenProvider: tokenSource.DeviceAccessTokenProvider,
                    transport: tokenSource.Transport);
                OneSayResponse<IReadOnlyList<DeviceAgentCallState>> listResp = await deviceClient.GetDeviceAgentCallAsync(
                    tokenSource.DeviceId,
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                string? targetRoomId = !string.IsNullOrEmpty(roomId)
                    ? roomId
                    : tokenSource.LastAdmission?.RoomId;
                DeviceAgentCallState? matched = SelectDeviceCallState(listResp.Value, targetRoomId);
                if (matched is null)
                {
                    return null;
                }
                return new OneSayCallEndInfo(
                    connectionId: tokenSource.LastAdmission?.ConnectionId,
                    roomId: matched.RoomId,
                    state: matched.State,
                    endReason: matched.EndReason);
            }

            if (!string.IsNullOrEmpty(deviceId))
            {
                if (control is null)
                {
                    throw OneSayException.InvalidInput("control client is required when querying by deviceId.");
                }
                OneSayResponse<IReadOnlyList<DeviceAgentCallState>> listResp = await control.GetDeviceAgentCallAsync(
                    deviceId,
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                DeviceAgentCallState? matched = SelectDeviceCallState(listResp.Value, roomId);
                if (matched is null)
                {
                    return null;
                }
                return new OneSayCallEndInfo(
                    connectionId: connectionId,
                    roomId: matched.RoomId,
                    state: matched.State,
                    endReason: matched.EndReason);
            }

            OneSayControlClient? resolvedControl = control;
            string? resolvedConnectionId = connectionId;
            if (tokenSource is not null && tokenSource.Mode == OneSayTokenSourceMode.Authenticated)
            {
                if (resolvedControl is null)
                {
                    resolvedControl = tokenSource.AuthenticatedControlClient;
                }
                if (string.IsNullOrEmpty(resolvedConnectionId))
                {
                    resolvedConnectionId = tokenSource.LastAdmission?.ConnectionId;
                }
            }

            if (resolvedControl is null || string.IsNullOrEmpty(resolvedConnectionId))
            {
                throw OneSayException.InvalidInput(
                    "Provide either (control, connectionId), (control, deviceId), or an authenticated/device tokenSource.");
            }

            OneSayResponse<RTCConnectionResource> connResp = await resolvedControl.GetRtcConnectionAsync(
                resolvedConnectionId,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            RTCConnectionResource conn = connResp.Value;
            string? inferredReason = (conn.RevokedAt is not null || string.Equals(conn.State, "revoked", StringComparison.Ordinal))
                ? "revoked"
                : null;
            return new OneSayCallEndInfo(
                connectionId: conn.ConnectionId,
                roomId: conn.RoomId,
                state: conn.State,
                endReason: inferredReason,
                revokedAt: conn.RevokedAt);
        }

        private static DeviceAgentCallState? SelectDeviceCallState(
            IReadOnlyList<DeviceAgentCallState> items,
            string? targetRoomId)
        {
            if (items.Count == 0)
            {
                return null;
            }
            if (!string.IsNullOrEmpty(targetRoomId))
            {
                for (int i = 0; i < items.Count; i++)
                {
                    if (string.Equals(items[i].RoomId, targetRoomId, StringComparison.Ordinal))
                    {
                        return items[i];
                    }
                }
                // Explicitly requested roomId was not found: never fall back to an unrelated historical call.
                return null;
            }
            return items[0];
        }
    }
}
