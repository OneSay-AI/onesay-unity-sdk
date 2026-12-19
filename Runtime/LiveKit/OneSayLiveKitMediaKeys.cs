#nullable enable

using System;
using System.Threading;
using System.Threading.Tasks;
using OneSay.Sdk.Control;
#if ONESAY_LIVEKIT_UNITY
using LiveKit;
using OneSay.Sdk.Control.Generated;
#endif

namespace OneSay.Sdk.Rtc
{
#if ONESAY_LIVEKIT_UNITY
    /// <summary>
    /// Explicit E2EE capability gate for upstream LiveKit Unity (<c>io.livekit.livekit-sdk</c>).
    /// <para>
    /// No released LiveKit Unity version can install per-participant E2EE keys: in 2.1.1 and 2.2.0 (and upstream
    /// <c>main</c> at the time of writing) <c>KeyProvider.SetKey</c> builds a bare <c>SetKeyRequest</c> that carries no key
    /// bytes and is never wrapped in an <c>E2eeRequest</c>, so the FFI rejects it before any native call. OneSay therefore
    /// refuses E2EE explicitly, before anything is admitted or connected, instead of relying on that upstream throw.
    /// </para>
    /// <para>
    /// The gate opens only when the <c>ONESAY_LIVEKIT_UNITY_E2EE_VERIFIED</c> define is set. OneSay sets it through a
    /// <c>versionDefines</c> entry of <c>OneSay.Sdk.LiveKit.asmdef</c> for an upstream version range it has verified end
    /// to end; no such range exists yet.
    /// </para>
    /// </summary>
    public static class OneSayLiveKitE2ee
    {
        /// <summary>
        /// True only when the installed upstream LiveKit Unity version is verified to install OneSay media keys.
        /// </summary>
        public static bool IsSupported =>
#if ONESAY_LIVEKIT_UNITY_E2EE_VERIFIED
            true;
#else
            false;
#endif

        /// <summary>
        /// Throws a non-retryable <c>sdk.rtc_encryption</c> <see cref="OneSayException"/> unless
        /// <see cref="IsSupported"/>. Call it before admitting or connecting an E2EE Room.
        /// </summary>
        public static void EnsureSupported()
        {
            if (!IsSupported)
            {
                throw Refusal();
            }
        }

        internal static OneSayException Refusal()
        {
            return new OneSayException(
                code: OneSayErrorCode.ResourceStateInvalid,
                errorMessage: "End-to-end media encryption is not available with io.livekit.livekit-sdk: its KeyProvider cannot install per-participant keys (2.1.1 and 2.2.0). Join without e2ee.",
                errorType: "sdk.rtc_encryption",
                retryable: false);
        }
    }

    /// <summary>
    /// <see cref="IOneSayMediaKeySink"/> on a caller-owned upstream <see cref="LiveKit.Room"/> connected with
    /// <c>RoomOptions.E2EE</c>.
    /// <para>
    /// While <see cref="OneSayLiveKitE2ee.IsSupported"/> is false (every released LiveKit Unity version), every call
    /// refuses with the explicit non-retryable <c>sdk.rtc_encryption</c> error of <see cref="OneSayLiveKitE2ee"/> and never
    /// calls an upstream API, so an app that connects with stock <c>Room.Connect</c> still fails closed at
    /// <c>RefreshAsync</c>.
    /// </para>
    /// <para>
    /// Once a verified upstream opens the gate, keys go to
    /// <c>Room.E2EEManager.KeyProvider.SetKey(participantIdentity, key, keyIndex)</c> and the sender key index to
    /// <c>FrameCryptor.SetKeyIndex(keyIndex)</c> on the participant's frame cryptors (<c>Room.E2EEManager.frameCryptors()</c>).
    /// An upstream error is raised as a non-retryable <c>sdk.rtc_encryption</c> error, so key installation fails closed.
    /// </para>
    /// </summary>
    public sealed class OneSayLiveKitMediaKeySink : IOneSayMediaKeySink
    {
        private readonly bool _keyInstallVerified;

        public OneSayLiveKitMediaKeySink(Room room)
            : this(room, OneSayLiveKitE2ee.IsSupported)
        {
        }

        internal OneSayLiveKitMediaKeySink(Room room, bool keyInstallVerified)
        {
            Room = room ?? throw new ArgumentNullException(nameof(room));
            _keyInstallVerified = keyInstallVerified;
        }

        public Room Room { get; }

        public Task InstallMediaKeyAsync(
            byte[] keyData,
            string participantIdentity,
            int keyIndex,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequireVerified();
            E2EEManager manager = RequireManager();
            try
            {
                KeyProvider provider = manager.KeyProvider ?? throw Unavailable("RTC media encryption is unavailable.", null);
                provider.SetKey(participantIdentity, keyData, keyIndex);
            }
            catch (Exception error) when (!(error is OneSayException))
            {
                throw Unavailable("Upstream LiveKit key provider rejected the media key.", error);
            }
            return Task.CompletedTask;
        }

        public Task ActivateSenderKeyIndexAsync(
            int keyIndex,
            string participantIdentity,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequireVerified();
            E2EEManager manager = RequireManager();
            try
            {
                foreach (FrameCryptor cryptor in manager.frameCryptors())
                {
                    if (string.Equals(cryptor.ParticipantIdentity, participantIdentity, StringComparison.Ordinal))
                    {
                        cryptor.SetKeyIndex(keyIndex);
                    }
                }
            }
            catch (Exception error) when (!(error is OneSayException))
            {
                throw Unavailable("Upstream LiveKit frame cryptor rejected the sender key index.", error);
            }
            return Task.CompletedTask;
        }

        private void RequireVerified()
        {
            if (!_keyInstallVerified)
            {
                throw OneSayLiveKitE2ee.Refusal();
            }
        }

        private E2EEManager RequireManager()
        {
            return Room.E2EEManager ?? throw Unavailable("RTC media encryption is unavailable.", null);
        }

        private static OneSayException Unavailable(string message, Exception? innerException)
        {
            return new OneSayException(
                code: OneSayErrorCode.ResourceStateInvalid,
                errorMessage: message,
                errorType: "sdk.rtc_encryption",
                retryable: false,
                innerException: innerException);
        }
    }

    /// <summary>
    /// Feeds a caller-owned upstream <see cref="LiveKit.Room"/>'s own events to a <see cref="OneSayMediaKeyController"/>:
    /// <c>DataReceived</c> (server-origin rotation notices only), <c>E2EeStateChanged</c> (encryption failures),
    /// <c>TrackSubscribed</c>, <c>LocalTrackPublished</c> (re-applies the active sender key index to the new frame
    /// cryptor), <c>Reconnected</c>, and <c>Disconnected</c> (disposes the controller). It never wraps, replaces or
    /// disconnects the Room. Keys reach upstream only once <see cref="OneSayLiveKitE2ee.IsSupported"/> is true; until then
    /// the controller's reads fail closed in <see cref="OneSayLiveKitMediaKeySink"/>.
    /// </summary>
    public sealed class OneSayLiveKitMediaKeyBridge : IDisposable
    {
        private readonly object _gate = new object();
        private bool _detached;

        private OneSayLiveKitMediaKeyBridge(Room room, OneSayMediaKeyController controller)
        {
            Room = room;
            Controller = controller;
            Room.DataReceived += HandleDataReceived;
            Room.E2EeStateChanged += HandleE2eeStateChanged;
            Room.TrackSubscribed += HandleTrackSubscribed;
            Room.LocalTrackPublished += HandleLocalTrackPublished;
            Room.Reconnected += HandleReconnected;
            Room.Disconnected += HandleDisconnected;
        }

        public Room Room { get; }

        public OneSayMediaKeyController Controller { get; }

        /// <summary>Subscribes <paramref name="controller"/> to <paramref name="room"/>'s events.</summary>
        public static OneSayLiveKitMediaKeyBridge Attach(Room room, OneSayMediaKeyController controller)
        {
            if (room is null)
            {
                throw new ArgumentNullException(nameof(room));
            }
            if (controller is null)
            {
                throw new ArgumentNullException(nameof(controller));
            }
            return new OneSayLiveKitMediaKeyBridge(room, controller);
        }

        /// <summary>Unsubscribes from the Room and disposes the controller.</summary>
        public void Dispose()
        {
            bool detach;
            lock (_gate)
            {
                detach = !_detached;
                _detached = true;
            }
            if (detach)
            {
                Room.DataReceived -= HandleDataReceived;
                Room.E2EeStateChanged -= HandleE2eeStateChanged;
                Room.TrackSubscribed -= HandleTrackSubscribed;
                Room.LocalTrackPublished -= HandleLocalTrackPublished;
                Room.Reconnected -= HandleReconnected;
                Room.Disconnected -= HandleDisconnected;
            }
            Controller.Dispose();
        }

        // Upstream Room.DataDelegate(byte[] data, Participant participant, DataPacketKind kind, string topic):
        // a server-origin packet has no participant. LiveKit.Proto is not imported: it also defines FrameCryptor.
        private void HandleDataReceived(byte[] data, Participant? participant, LiveKit.Proto.DataPacketKind kind, string? topic)
        {
            if (OneSayMediaKeyController.IsServerRotationNotice(
                participant is not null,
                kind == LiveKit.Proto.DataPacketKind.KindReliable,
                topic,
                data))
            {
                Controller.OnRotationNotice(data);
            }
        }

        // Upstream Room.E2EeStateChangedDelegate(Participant participant, EncryptionState state).
        private void HandleE2eeStateChanged(Participant? participant, LiveKit.Proto.EncryptionState state)
        {
            if (state == LiveKit.Proto.EncryptionState.EncryptionFailed
                || state == LiveKit.Proto.EncryptionState.DecryptionFailed
                || state == LiveKit.Proto.EncryptionState.MissingKey
                || state == LiveKit.Proto.EncryptionState.InternalError)
            {
                Controller.OnEncryptionError(participant?.Identity);
            }
        }

        // Upstream Room.SubscribeDelegate(IRemoteTrack track, RemoteTrackPublication publication, RemoteParticipant participant).
        private void HandleTrackSubscribed(IRemoteTrack track, RemoteTrackPublication publication, RemoteParticipant? participant)
        {
            string? identity = participant?.Identity;
            if (!string.IsNullOrEmpty(identity))
            {
                Controller.OnTrackSubscribed(identity!);
            }
        }

        // Upstream Room.LocalPublishDelegate(TrackPublication publication, LocalParticipant participant).
        private void HandleLocalTrackPublished(TrackPublication publication, LocalParticipant participant)
        {
            Controller.OnLocalTrackPublished();
        }

        private void HandleReconnected(Room room)
        {
            Controller.OnReconnected();
        }

        private void HandleDisconnected(Room room)
        {
            Dispose();
        }
    }
#endif
}
