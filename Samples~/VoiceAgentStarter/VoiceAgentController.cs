#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OneSay.Sdk.Control;
using OneSay.Sdk.Control.Generated;
using OneSay.Sdk.Rtc;
#if UNITY_5_3_OR_NEWER
using UnityEngine;
#endif
#if ONESAY_LIVEKIT_UNITY
using LiveKit;
#endif

namespace OneSay.Sdk.Samples.VoiceAgentStarter
{
    /// <summary>
    /// Unity MonoBehaviour starter composing OneSayTokenSource, stock unmodified LiveKit.Room,
    /// OneSayConsentBridge, and RFC 8628 hardware companion QR pairing.
    ///
    /// Audio ownership note: this controller never mutates Unity AudioSettings or native OS audio
    /// singletons. Upstream LiveKit FFI owns native audio pipeline configuration.
    /// </summary>
#if UNITY_5_3_OR_NEWER
    public sealed class VoiceAgentController : MonoBehaviour
#else
    public sealed class VoiceAgentController
#endif
    {
        private OneSayConsentStateMachine _consentStateMachine = new OneSayConsentStateMachine();
#if ONESAY_LIVEKIT_UNITY
        private OneSayTokenSource? _tokenSource;
        private OneSayConsentBridge? _consentBridge;
        private IDisposable? _consentSubscription;
        private CancellationTokenSource? _callCts;

        /// <summary>Event raised whenever the monotonic visitor conversation content consent snapshot advances.</summary>
        public event Action<OneSayVisitorConsentSnapshot>? ConsentChanged;

        /// <summary>Transparent caller-owned upstream LiveKit.Room instance (never privately hidden).</summary>
        public Room? ActiveRoom { get; private set; }
#endif

        /// <summary>Optional custom regional OneSay Control API base URL; leave blank for Production (https://api.onesay.com).</summary>
        public string CustomBaseUrl = string.Empty;

        /// <summary>Display name sent when joining a guest AI Agent call link.</summary>
        public string DisplayName = "Unity Visitor";

        public OneSayEnvironment ResolveEnvironment()
        {
            return string.IsNullOrWhiteSpace(CustomBaseUrl)
                ? OneSayEnvironment.Production
                : OneSayEnvironment.Custom(CustomBaseUrl);
        }

        public OneSayConsentStateMachine ConsentStateMachine => _consentStateMachine;

#if ONESAY_LIVEKIT_UNITY
        /// <summary>Connects to a shareable OneSay AI Agent call link using stock LiveKit.Room.</summary>
        public async Task<Room> JoinGuestAgentCallAsync(
            string joinSecret,
            RoomOptions? roomOptions = null,
            VisitorContentConsentDecisionInput? initialConsent = null,
            IOneSayHttpTransport? transport = null)
        {
            DisconnectCall();

            _callCts = new CancellationTokenSource();
            _consentStateMachine = new OneSayConsentStateMachine();
            _consentSubscription = _consentStateMachine.Subscribe(snapshot => ConsentChanged?.Invoke(snapshot));

            _tokenSource = OneSayTokenSource.CreateGuest(
                joinSecret: joinSecret,
                displayName: DisplayName,
                environment: ResolveEnvironment(),
                visitorContentConsent: initialConsent,
                transport: transport);

            var room = new Room();
            _consentBridge = OneSayLiveKitBridge.AttachConsentBridge(room, _consentStateMachine, _tokenSource);

            // Direct pre-join handoff into stock LiveKit.Room.Connect with zero outer WebRTC timeout.
            ActiveRoom = await OneSayLiveKitBridge.ConnectAsync(
                room,
                _tokenSource,
                options: roomOptions,
                consentStateMachine: _consentStateMachine,
                cancellationToken: _callCts.Token);

            return ActiveRoom;
        }

        /// <summary>Grants visitor content delivery consent for the active guest seat.</summary>
        public Task<VisitorContentConsentResource> GrantVisitorConsentAsync(string? noticeVersion = null)
        {
            if (_consentBridge is null)
            {
                throw OneSayException.InvalidInput("Join an active guest call before granting visitor consent.");
            }
            return _consentBridge.GrantVisitorConsentAsync(noticeVersion: noticeVersion);
        }

        /// <summary>Withdraws visitor content delivery consent immediately for the active guest seat.</summary>
        public Task<VisitorContentConsentResource> WithdrawVisitorConsentAsync()
        {
            if (_consentBridge is null)
            {
                throw OneSayException.InvalidInput("Join an active guest call before withdrawing visitor consent.");
            }
            return _consentBridge.WithdrawVisitorConsentAsync();
        }

        /// <summary>Disconnects the stock LiveKit.Room synchronously and zeroizes all in-memory guest seat secrets.</summary>
        public void DisconnectCall()
        {
            if (_callCts is not null)
            {
                _callCts.Cancel();
                _callCts.Dispose();
                _callCts = null;
            }

            if (_consentSubscription is not null)
            {
                _consentSubscription.Dispose();
                _consentSubscription = null;
            }

            if (_consentBridge is not null)
            {
                _consentBridge.Dispose();
                _consentBridge = null;
            }

            if (ActiveRoom is not null)
            {
                ActiveRoom.Disconnect();
                ActiveRoom = null;
            }

            if (_tokenSource is not null)
            {
                _tokenSource.ClearSecrets();
                _tokenSource.Dispose();
                _tokenSource = null;
            }
        }
#endif

        /// <summary>
        /// End-to-end RFC 8628 hardware companion QR pairing helper:
        /// parses the scanned QR URL, looks up the pairing session, claims the device, and lists owned devices.
        /// </summary>
        public async Task<IReadOnlyList<MyDeviceSummary>> PairHardwareCompanionFromQrAsync(
            string scannedQrUrl,
            OneSayTokenProvider userTokenProvider,
            string workspaceMode = "personal_default",
            IEnumerable<string>? allowedHosts = null,
            CancellationToken cancellationToken = default)
        {
            ParsedPairingQrCode parsed = OneSayHardwarePairing.ParsePairingQrUrl(scannedQrUrl, allowedHosts);
            using (var client = new OneSayControlClient(
                environment: ResolveEnvironment(),
                tokenProvider: userTokenProvider))
            {
                await client.LookupDevicePairingAsync(parsed.UserCode, cancellationToken: cancellationToken);
                await client.ClaimDevicePairingAsync(
                    new DevicePairingConfirmRequest(
                        userCode: parsed.UserCode,
                        workspaceMode: workspaceMode),
                    cancellationToken: cancellationToken);
                OneSayResponse<IReadOnlyList<MyDeviceSummary>> devices = await client.ListMyDevicesAsync(
                    includeRevoked: false,
                    cancellationToken: cancellationToken);
                return devices.Value;
            }
        }

#if UNITY_5_3_OR_NEWER
        private void OnDestroy()
        {
#if ONESAY_LIVEKIT_UNITY
            DisconnectCall();
#endif
        }
#endif
    }
}
