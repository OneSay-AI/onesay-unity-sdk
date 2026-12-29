# Quickstart: AI Agent calls and hardware pairing in Unity C#

[English](QUICKSTART.md) | [简体中文](QUICKSTART.zh-CN.md)

Connect a Unity 2022.3 LTS+ scene or `.NET 8` app to a OneSay AI Agent voice call using unmodified upstream `LiveKit.Room` (`io.livekit.livekit-sdk`), observe and update visitor content consent, opt into E2EE media keys, diagnose post-disconnect reasons, and pair OneSay OS hardware via RFC 8628 QR codes.

## Prerequisites

- **Unity 2022.3 LTS or later** (UPM package `com.onesay.sdk`, C# 9.0) or **`.NET SDK 8.0+`** for standalone builds and offline test verification.
- **`System.Text.Json` in Unity:** Unity does not include it, neither Unity 2022.3 LTS nor Unity 6. Install the NuGet package `System.Text.Json` 8.0.5 with NuGetForUnity, or place its `.NET Standard 2.0` DLL and the DLLs it depends on in `Assets/Plugins/`. `.NET 8+` has it built in.
- Microphone permissions configured for your Unity target platforms (iOS `NSMicrophoneUsageDescription`, Android `RECORD_AUDIO`, macOS microphone usage description).
- A OneSay account and project. Defaults to `OneSayEnvironment.Production` (`https://api.onesay.com`); pass `OneSayEnvironment.Custom("https://api.example.invalid")` for another regional node.
- For guest AI Agent calls: a 43-character `join_secret` minted by your backend or Agent Call Link.
- For authenticated Room calls and hardware pairing: a short-lived user bearer token returned by your `OneSayTokenProvider` delegate (never an `osp_*` server API key).

## 1. Install packages via Unity Package Manager (UPM)

Add both upstream LiveKit and OneSay to your Unity project's `Packages/manifest.json`:

```json
{
  "dependencies": {
    "io.livekit.livekit-sdk": "https://github.com/livekit/client-sdk-unity.git",
    "com.onesay.sdk": "https://github.com/OneSay-AI/onesay-unity-sdk.git#v0.2.2"
  }
}
```

When `io.livekit.livekit-sdk` is installed, `Runtime/LiveKit/OneSay.Sdk.LiveKit.asmdef` automatically defines `ONESAY_LIVEKIT_UNITY` through `versionDefines`, enabling `OneSayLiveKitBridge.ConnectAsync(Room, ...)` and `OneSayLiveKitBridge.AttachConsentBridge(Room, ...)` while core `Runtime/OneSay.Sdk.asmdef` remains completely decoupled from LiveKit.

## 2. Join a guest AI Agent call

Create a `OneSayTokenSource` and connect your own stock `LiveKit.Room` directly via `OneSayLiveKitBridge`:

```csharp
using System.Threading.Tasks;
using LiveKit;
using OneSay.Sdk.Control;
using OneSay.Sdk.Control.Generated;
using OneSay.Sdk.Rtc;

using var tokenSource = OneSayTokenSource.CreateGuest(
    joinSecret: joinSecret,
    displayName: "Unity Visitor",
    environment: OneSayEnvironment.Production);

var room = new Room();
var consentState = new OneSayConsentStateMachine();
using var consentBridge = OneSayLiveKitBridge.AttachConsentBridge(room, consentState, tokenSource);

// Direct handoff into stock LiveKit.Room.Connect with zero outer WebRTC timeout.
await OneSayLiveKitBridge.ConnectAsync(
    room,
    tokenSource,
    consentStateMachine: consentState);
```

`OneSayTokenSource` requests pre-join admission from `POST /v1/agent-calls/join`, stores the returned `rejoin_secret` solely in a zeroizable in-memory `byte[]` buffer for reconnects, and hands `serverUrl` + `participantToken` directly to stock `room.Connect(url, token, options)`. All upstream audio tracks, video tracks, data tracks, text/byte streams, and RPC APIs on `room` stay directly accessible.

## 3. Observe and update visitor content consent

Subscribe to monotonic `(state, epoch)` updates on `OneSayConsentStateMachine`, and grant or withdraw consent on the active guest seat:

```csharp
using var subscription = consentState.Subscribe(snapshot =>
{
    // snapshot.State (Granted / Denied / Withdrawn) and snapshot.Epoch
});

// The visitor's own press sends one request; a failure is shown and never repeated by code.
allowButton.onClick.AddListener(async () =>
{
    try
    {
        _ = await consentBridge.GrantVisitorConsentAsync(noticeVersion: "v1");
    }
    catch (OneSayException)
    {
        ShowMessage("We couldn't confirm your choice. Please press again.");
    }
});
withdrawButton.onClick.AddListener(async () =>
{
    try
    {
        _ = await consentBridge.WithdrawVisitorConsentAsync();
    }
    catch (OneSayException)
    {
        ShowMessage("We couldn't confirm the withdrawal. Please press again.");
    }
});
```

**Only the visitor's own press gives or withdraws Consent.** Call the grant and withdraw methods only in the handler of that press: never at the join, on a reconnect, on a timer or in the background. One press sends one request. When it fails or no answer arrives, say that it is not confirmed and let the visitor press again; code never repeats it, even when the error is marked retryable. Until then, show Consent as unconfirmed, not as declined: the request may already have taken effect. Show Consent as withdrawn only after the request has succeeded.

`OneSayConsentBridge` refreshes from `room.LocalParticipant.Attributes` on `Connected` and `Reconnected` and performs zero teardown or mutation during `Reconnecting`.

## 4. End the call cleanly

Disconnect your stock `LiveKit.Room` synchronously, dispose the consent bridge, and zeroize in-memory seat secrets on hangup. Allocate a fresh `OneSayTokenSource` and `Room` for the next call:

```csharp
room.Disconnect();
tokenSource.ClearSecrets();
```

## 5. Authenticated Room admission and post-disconnect diagnosis

For signed-in users joining an authorized Room (`POST /v1/rtc/connections`):

```csharp
using var control = new OneSayControlClient(
    environment: OneSayEnvironment.Production,
    tokenProvider: FetchShortLivedUserBearerTokenAsync);

using var tokenSource = OneSayTokenSource.CreateAuthenticated(
    control: control,
    roomId: roomId,
    appSessionId: appSessionId,
    microphoneSourceId: microphoneSourceId);

var room = new Room();
await OneSayLiveKitBridge.ConnectAsync(room, tokenSource);

// After room disconnects, read the authoritative OneSay call end reason:
OneSayCallEndInfo? endInfo = await OneSayCallDiagnosis.FetchCallEndReasonAsync(
    tokenSource: tokenSource);
```

`OneSayTokenSource` automatically retries HTTP `202 Accepted` Room preparation responses using bounded `<key>:ready-<n>` idempotency keys (validated within the 255-byte OpenAPI ceiling).

## 6. Device-initiated calls and opt-in E2EE media keys

For OneSay OS device principals (`POST /v1/devices/{device_id}/agent-calls`; omits `OneSay-Registry-Digest` automatically):

```csharp
using var deviceTokenSource = OneSayTokenSource.CreateDevice(
    deviceId: deviceId,
    deviceAccessTokenProvider: FetchDeviceAccessTokenAsync,
    environment: OneSayEnvironment.Production);

var room = new Room();
await OneSayLiveKitBridge.ConnectAsync(room, deviceTokenSource);

// After disconnect, query matching room end_reason (returns null when no entry matches roomId):
OneSayCallEndInfo? diagnosis = await OneSayCallDiagnosis.FetchCallEndReasonAsync(
    tokenSource: deviceTokenSource);
```

End-to-end media encryption is not available with LiveKit Unity yet: no released `io.livekit.livekit-sdk` version (2.1.1, 2.2.0) can install per-participant keys. An E2EE join is therefore refused before anything is admitted or connected, with a non-retryable `sdk.rtc_encryption` error:

- `OneSayLiveKitBridge.ConnectAsync` refuses before its admission request when `RoomOptions.E2EE` is set or the token source requests `mediaEncryption: "e2ee"` (`OneSayTokenSource.MediaEncryption`); `Room.Connect` is never called.
- `OneSayLiveKitE2ee.EnsureSupported()` raises the same error (`OneSayLiveKitE2ee.IsSupported` is the check). Call it before your own `room.Connect` if you connect without `OneSayLiveKitBridge.ConnectAsync`.
- `OneSayLiveKitMediaKeySink` refuses the same way without calling upstream, so `RefreshAsync` fails closed for any Room.
- `io.livekit.livekit-sdk` 2.1.1 and 2.2.0 also cannot select the key-derivation function: their `KeyProviderOptions` has no such option and `E2EEOptions` sends empty options to the native layer, which then derives frame keys with PBKDF2. The other OneSay SDKs derive them with HKDF, so a Unity client could not decrypt their media or be decrypted by them. E2EE stays refused until an upstream Unity release can select HKDF.

```csharp
try
{
    await OneSayLiveKitBridge.ConnectAsync(room, tokenSource, new RoomOptions { E2EE = new E2EEOptions() });
}
catch (OneSayException error) when (error.ErrorType == "sdk.rtc_encryption")
{
    // Refused before admission: join without e2ee instead. A call never continues without its keys.
    Debug.LogWarning(error.Message);
}
```

The gate opens only for a LiveKit Unity version that OneSay has verified to install keys. Then the connection's media keys go to upstream LiveKit through `OneSayMediaKeyController` before you publish the microphone:

```csharp
OneSayAdmissionSnapshot admission = tokenSource.LastAdmission!;
var keys = OneSayMediaKeyController.FromControl(
    control,
    admission.ConnectionId!,
    admission.RoomId!,
    admission.ConnectionGeneration!.Value,
    new OneSayLiveKitMediaKeySink(room),
    localIdentity: () => room.LocalParticipant?.Identity,
    failed: error => Debug.LogWarning($"E2EE media keys: {error.ErrorType}"));
var keyBridge = OneSayLiveKitMediaKeyBridge.Attach(room, keys);
try
{
    await keys.RefreshAsync();
}
catch (OneSayException)
{
    // Never continue a call without its keys.
    keyBridge.Dispose();
    room.Disconnect();
    throw;
}
```

- `RefreshAsync` reads `GET /v1/rtc/connections/{id}/media-keys` once. It installs every receiver key first and the local sender's key last through `Room.E2EEManager.KeyProvider.SetKey`, then activates the sender's key index with `FrameCryptor.SetKeyIndex`. An invalid response raises `sdk.rtc_encryption` and installs nothing.
- `OneSayLiveKitMediaKeyBridge` listens to the Room's own events. A reliable data packet on topic `onesay.e2ee.rotate` that has no sender participant (only the server sends these) reads the keys again. A reconnect reads them again. An encryption failure (`E2EeStateChanged`) or a track from a publisher without keys triggers a self-heal read; self-heal reads that install nothing stop after five. A local track published later gets the active sender key index. `Disconnected` disposes the controller.
- There is no polling and no local clock. A failed background read is retried after one-shot delays of 1, 2, 4, 8 and 16 seconds. If it still fails, or the error is not retryable, `failed` is called once. The installed keys stay and the Room is never disconnected.

## 7. Hardware companion QR pairing (RFC 8628)

```csharp
ParsedPairingQrCode parsed = OneSayHardwarePairing.ParsePairingQrUrl(scannedUrl);
using var control = new OneSayControlClient(
    environment: OneSayEnvironment.Production,
    tokenProvider: FetchShortLivedUserBearerTokenAsync);

OneSayResponse<DevicePairingLookupResource> preview =
    await control.LookupDevicePairingAsync(parsed.UserCode);

OneSayResponse<DevicePairingClaimResource> claimed =
    await control.ClaimDevicePairingAsync(
        new DevicePairingConfirmRequest(
            userCode: parsed.UserCode,
            workspaceMode: "personal_default"));

OneSayResponse<IReadOnlyList<MyDeviceSummary>> devices =
    await control.ListMyDevicesAsync();
```

`ParsePairingQrUrl` enforces the exact path whitelist (`/pair`, `/pair/`, `/cloud/pair`, `/cloud/pair/`), rejects `#fragment` and duplicate `code`/`user_code` parameters, normalizes 6-character Crockford Base32 codes, and rejects companion responses that contain forbidden device secret fields.

## 8. Audio routing hygiene in Unity

Never call Unity `AudioSettings.Reset()` and never mutate native iOS `AVAudioSession` or Android `AudioManager` directly while a LiveKit call is active. Unmodified upstream `livekit/client-sdk-unity` owns native WebRTC audio session routing and acoustic echo cancellation.

## Troubleshooting

| Error / symptom | Meaning and action |
| --- | --- |
| `sdk.forbidden_server_credential` | An `osp_*` server API key was passed into `OneSayControlClient` — return a short-lived user bearer token from `tokenProvider` instead |
| `grant_missing` (403) or `room_closed` (409) | Admission was refused or the Room closed — obtain fresh authorization instead of retrying |
| `pairing_code_invalid` (400) or `pairing_session_expired` (410) | The 6-character pairing code is malformed or expired — restart pairing on the hardware device |
| `device_already_claimed` (409) | The device is already bound to another owner — unbind or revoke it first |
| `OneSayTokenSource.FetchAsync` fails with `sdk.request_cancelled` after `ClearSecrets()` | Expected — allocate a fresh `OneSayTokenSource` and `LiveKit.Room` for each new call |
| `OneSayLiveKitBridge.ConnectAsync` or `OneSayMediaKeyController.RefreshAsync` fails with `sdk.rtc_encryption` | E2EE was requested, and the installed LiveKit Unity version cannot install per-participant keys (`OneSayLiveKitE2ee.IsSupported` is false); or the media-key response was invalid, the Room was connected without `RoomOptions.E2EE`, or upstream LiveKit refused the key — join without e2ee, or disconnect; the call must not continue without encryption |

## Next

- [Unity MonoBehaviour starter sample](../Samples~/VoiceAgentStarter/VoiceAgentController.cs)
- [SDK README](../README.md)
- [Security guidance](../SECURITY.md)
- [OneSay Developer Portal & API Reference](https://developers.onesay.com)
- [OneSay Swift SDK](https://github.com/OneSay-AI/onesay-swift-sdk)
- [OneSay Android SDK](https://github.com/OneSay-AI/onesay-android-sdk)
