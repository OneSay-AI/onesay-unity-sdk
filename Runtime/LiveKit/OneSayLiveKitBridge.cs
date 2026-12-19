#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using OneSay.Sdk.Control;
#if ONESAY_LIVEKIT_UNITY
using LiveKit;
#endif

namespace OneSay.Sdk.Rtc
{
    /// <summary>
    /// Thin LiveKit-native bridge composing <see cref="OneSayTokenSource"/> with unmodified upstream
    /// LiveKit.Room (io.livekit.livekit-sdk). Never wraps or hides Room, never injects outer
    /// connect timeouts over WebRTC negotiation, and never mutates Unity or OS audio singletons.
    /// </summary>
    public static class OneSayLiveKitBridge
    {
#if ONESAY_LIVEKIT_UNITY
        private static readonly IReadOnlyDictionary<string, string> EmptyAttributes =
            new ReadOnlyDictionary<string, string>(new Dictionary<string, string>());
#endif

        /// <summary>
        /// Portable pre-join handoff invoking the caller's connect delegate directly and returning
        /// the caller-owned room instance verbatim. Drops participant token memory immediately after handoff.
        /// </summary>
        public static async Task<TRoom> ConnectAsync<TRoom>(
            TRoom room,
            OneSayTokenSource tokenSource,
            Func<TRoom, string, string, Task> connectFunc,
            OneSayConsentStateMachine? consentStateMachine = null,
            string? participantName = null,
            CancellationToken cancellationToken = default)
            where TRoom : class
        {
            if (room is null)
            {
                throw new ArgumentNullException(nameof(room));
            }
            if (tokenSource is null)
            {
                throw new ArgumentNullException(nameof(tokenSource));
            }
            if (connectFunc is null)
            {
                throw new ArgumentNullException(nameof(connectFunc));
            }

            OneSayConnectionMaterial material = await tokenSource.FetchAsync(participantName, cancellationToken).ConfigureAwait(false);
            string serverUrl = material.ServerUrl;
            string token = material.ParticipantToken;
            try
            {
                if (consentStateMachine is not null)
                {
                    if (material.Admission?.Consent is not null)
                    {
                        consentStateMachine.Apply(material.Admission.Consent);
                    }
                    else
                    {
                        consentStateMachine.ApplyJwt(token);
                    }
                }
                material.ClearToken();
                await connectFunc(room, serverUrl, token).ConfigureAwait(false);
            }
            finally
            {
                material.ClearToken();
            }
            return room;
        }

#if ONESAY_LIVEKIT_UNITY
        /// <summary>
        /// Connects a caller-owned unmodified upstream <see cref="LiveKit.Room"/> using OneSay pre-join
        /// credentials and returns the exact same <see cref="LiveKit.Room"/> instance verbatim.
        /// Preserves the caller's synchronization context (Unity main thread) across the pre-join fetch
        /// and awaits upstream <see cref="ConnectInstruction"/> natively.
        /// An end-to-end encrypted join (<c>options.E2EE</c> set, or a token source whose
        /// <c>MediaEncryption</c> is any non-empty value other than <c>"none"</c>) is refused with a
        /// non-retryable <c>sdk.rtc_encryption</c> error before anything is admitted, fetched or
        /// connected while <see cref="OneSayLiveKitE2ee.IsSupported"/> is false.
        /// </summary>
        public static async Task<Room> ConnectAsync(
            Room room,
            OneSayTokenSource tokenSource,
            RoomOptions? options = null,
            OneSayConsentStateMachine? consentStateMachine = null,
            string? participantName = null,
            CancellationToken cancellationToken = default)
        {
            if (room is null)
            {
                throw new ArgumentNullException(nameof(room));
            }
            if (tokenSource is null)
            {
                throw new ArgumentNullException(nameof(tokenSource));
            }
            if (options?.E2EE is not null
                || (!string.IsNullOrEmpty(tokenSource.MediaEncryption)
                    && !string.Equals(tokenSource.MediaEncryption, "none", StringComparison.Ordinal)))
            {
                OneSayLiveKitE2ee.EnsureSupported();
            }

            // Preserve Unity main-thread SynchronizationContext so Room.Connect runs on the main thread.
            OneSayConnectionMaterial material = await tokenSource.FetchAsync(participantName, cancellationToken);
            string serverUrl = material.ServerUrl;
            string token = material.ParticipantToken;
            try
            {
                if (consentStateMachine is not null)
                {
                    if (material.Admission?.Consent is not null)
                    {
                        consentStateMachine.Apply(material.Admission.Consent);
                    }
                    else
                    {
                        consentStateMachine.ApplyJwt(token);
                    }
                }
                material.ClearToken();
                // Direct stock upstream LiveKit Room.Connect(url, token, options) call:
                // non-null RoomOptions (upstream 3-arg signature), native YieldInstruction await, zero outer timeout.
                var connectOp = room.Connect(serverUrl, token, options ?? new RoomOptions());
                await connectOp;
                if (connectOp.IsError)
                {
                    throw OneSayException.NetworkUnavailable(
                        "Upstream LiveKit Room.Connect reported a connection error.",
                        retryable: true);
                }
                if (consentStateMachine is not null && room.LocalParticipant?.Attributes is not null)
                {
                    consentStateMachine.ApplyAttributes(room.LocalParticipant.Attributes);
                }
            }
            finally
            {
                material.ClearToken();
            }
            return room;
        }

        /// <summary>Attaches a non-intrusive <see cref="OneSayConsentBridge"/> to an unmodified upstream <see cref="LiveKit.Room"/>.</summary>
        public static OneSayConsentBridge AttachConsentBridge(
            Room room,
            OneSayConsentStateMachine? stateMachine = null,
            OneSayTokenSource? tokenSource = null)
        {
            if (room is null)
            {
                throw new ArgumentNullException(nameof(room));
            }
            var roomBridge = new OneSayLiveKitConsentRoomBridge(room);
            return new OneSayConsentBridge(
                roomBridge,
                stateMachine: stateMachine,
                tokenSource: tokenSource,
                extraCleanup: roomBridge.Detach);
        }

        private sealed class OneSayLiveKitConsentRoomBridge : IOneSayConsentRoomAdapter
        {
            public Room Room { get; }

            public OneSayLiveKitConsentRoomBridge(Room room)
            {
                Room = room;
                Room.Connected += HandleConnected;
                Room.Reconnected += HandleReconnected;
                Room.ParticipantAttributesChanged += HandleAttributesChanged;
                // Deliberately zero teardown or disconnect handlers registered on Room.Reconnecting.
            }

            public IOneSayConsentParticipant? LocalParticipant =>
                Room.LocalParticipant is not null
                    ? new OneSayLiveKitParticipantView(Room.LocalParticipant)
                    : null;

            public event Action<IOneSayConsentParticipant, IReadOnlyDictionary<string, string>>? ParticipantAttributesChanged;
            public event Action? Connected;
            public event Action? Reconnected;
            public event Action? Reconnecting
            {
                add { }
                remove { }
            }

            public void Detach()
            {
                Room.Connected -= HandleConnected;
                Room.Reconnected -= HandleReconnected;
                Room.ParticipantAttributesChanged -= HandleAttributesChanged;
            }

            private void HandleConnected(Room _)
            {
                Connected?.Invoke();
            }

            private void HandleReconnected(Room _)
            {
                Reconnected?.Invoke();
            }

            // Matches upstream io.livekit.livekit-sdk Room.ParticipantDelegate(Participant participant).
            private void HandleAttributesChanged(Participant participant)
            {
                if (participant is null)
                {
                    return;
                }
                IReadOnlyDictionary<string, string> attrs = participant.Attributes ?? EmptyAttributes;
                ParticipantAttributesChanged?.Invoke(new OneSayLiveKitParticipantView(participant), attrs);
            }
        }

        private sealed class OneSayLiveKitParticipantView : IOneSayConsentParticipant
        {
            public Participant Participant { get; }

            public OneSayLiveKitParticipantView(Participant participant)
            {
                Participant = participant;
            }

            public string? Identity => Participant.Identity;
            public IReadOnlyDictionary<string, string>? Attributes => Participant.Attributes;
        }
#endif
    }
}
