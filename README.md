<picture><source media="(prefers-color-scheme: dark) and (max-width: 600px)" srcset="assets/banner-dark-640.png"><source media="(prefers-color-scheme: light) and (max-width: 600px)" srcset="assets/banner-light-640.png"><source media="(prefers-color-scheme: dark)" srcset="assets/banner-dark-1280.png"><img alt="OneSay Unity SDK: realtime voice and Control API for Unity C# and .NET apps" src="assets/banner-light-1280.png" width="100%"></picture>

# OneSay Unity SDK

Add OneSay realtime voice, visitor content consent, and RFC 8628 hardware companion workflows to Unity 2022.3 LTS+ games, XR scenes, and `.NET 8` applications: OpenAPI-generated Control API contracts with zero external NuGet dependencies on `.NET 8+` / Unity 6+, paired transparently with unmodified upstream [`livekit/client-sdk-unity`](https://github.com/livekit/client-sdk-unity) (`io.livekit.livekit-sdk`: `LiveKit.Room` / `Room.Connect(url, token, options)`).

**Preview** · Unity 2022.3 LTS+ (`com.onesay.sdk`) · C# 9.0 / `.NET 8` · [English](README.md) | [简体中文](README.zh-CN.md)

> APIs may change while this SDK is in preview.

## Features

| Capability | Summary |
| --- | --- |
| LiveKit-native composition | `OneSayTokenSource` and `OneSayLiveKitBridge.ConnectAsync(room, tokenSource, options)` connect caller-owned stock `LiveKit.Room` instances (3-arg `Room.Connect(url, token, options ?? new RoomOptions())`, native `await connectOp`, Unity main-thread context preserved) and return `Room` verbatim without wrapping or hiding native audio, video, data tracks, or RPC |
| Dual Unity assembly split | `Runtime/OneSay.Sdk.asmdef` has zero LiveKit references (`"references": []`); `Runtime/LiveKit/OneSay.Sdk.LiveKit.asmdef` activates automatically via `versionDefines` when `io.livekit.livekit-sdk` is installed |
| Pre-join admission modes | Guest call links (`POST /v1/agent-calls/join` with zeroizable in-memory `byte[]` `rejoin_secret` rotation), authenticated Room admission (`POST /v1/rtc/connections` with HTTP 202 `<key>:ready-<n>` retry), and device-initiated calls (`POST /v1/devices/{device_id}/agent-calls`) |
| Minimal standard-library footprint | `OneSay.Sdk.Control` and `OneSay.Sdk.Rtc` compile cleanly under C# 9.0 / `.NET 8` BCL (`<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`, zero NuGet packages on `.NET 8+` / Unity 6+) with bounded non-redirecting `HttpClient` transport (`1 MiB` Control / `64 KiB` RTC & Guest) |
| Unity audio hygiene | Never calls `AudioSettings.Reset()` and never touches native iOS `AVAudioSession` or Android `AudioManager`; upstream LiveKit FFI owns native audio routing and acoustic echo cancellation |
| Visitor content consent | Thread-safe monotonic `(state, epoch)` `OneSayConsentStateMachine`, non-intrusive `OneSayConsentBridge` (symmetric `Connected` / `Reconnected` / `ParticipantAttributesChanged` subscriptions, zero side effects during `Reconnecting`), and direct-seat `GrantVisitorConsentAsync` / `WithdrawVisitorConsentAsync` |
| Opt-in E2EE media keys | `OneSayMediaKeyController` reads the keys once at join, then again only on a server rotation notice over LiveKit data, a reconnect, or a bounded self-heal after an encryption error or a track from a publisher without keys; no polling. It installs receiver keys first, then the local sender's key, then activates the sender's key index. A failed background refresh keeps the installed keys and never disconnects the call. With LiveKit Unity an E2EE join is refused before admission and connect with `sdk.rtc_encryption` (`OneSayLiveKitE2ee`), because no released `io.livekit.livekit-sdk` can install per-participant keys |
| Hardware companion pairing | RFC 8628 QR URL parser (`OneSayHardwarePairing.ParsePairingQrUrl`, exact `/pair` & `/cloud/pair` path whitelist, Crockford Base32 normalization, zero-secret response guard) plus `LookupDevicePairingAsync`, `ClaimDevicePairingAsync`, and `ListMyDevicesAsync` |

## Architecture

| Assembly / Namespace | Dependencies | Purpose |
| --- | --- | --- |
| `OneSay.Sdk` (`OneSay.Sdk.Control`, `OneSay.Sdk.Rtc`) | C# 9.0 / `.NET` BCL + `System.Text.Json` (built into `.NET 8+` / Unity 6+; add via NuGetForUnity or DLL on Unity 2022.3 LTS) | Generated OpenAPI operation descriptors and immutable DTOs (`OneSay.Sdk.Control.Generated`), `OneSayControlClient`, bounded `OneSayHttpClientTransport`, `OneSayCanonicalJson`, `OneSayConsentDigest`, `OneSayAuthorityRevision`, `OneSayIdempotency`, `OneSayException`, `OneSayHardwarePairing`, `OneSayTokenSource`, `OneSayConsentStateMachine`, `OneSayConsentBridge`, `OneSayMediaKeyController`, and `OneSayCallDiagnosis` |
| `OneSay.Sdk.LiveKit` (`Runtime/LiveKit/`) | `OneSay.Sdk` + upstream `LiveKit` (`io.livekit.livekit-sdk`, `ONESAY_LIVEKIT_UNITY`) | Thin `OneSayLiveKitBridge.ConnectAsync(Room, ...)` and `OneSayLiveKitBridge.AttachConsentBridge(Room, ...)`; the explicit E2EE gate `OneSayLiveKitE2ee`; `OneSayLiveKitMediaKeySink` (`Room.E2EEManager.KeyProvider.SetKey`, `FrameCryptor.SetKeyIndex`) and `OneSayLiveKitMediaKeyBridge.Attach(Room, controller)` (the Room's own `DataReceived`, `E2EeStateChanged`, `TrackSubscribed`, `LocalTrackPublished`, `Reconnected` and `Disconnected` events) |

## Requirements

- **Unity 2022.3 LTS or later** (UPM package `com.onesay.sdk`, C# 9.0) or **`.NET SDK 8.0+`** for standalone builds and offline test verification.
- **`System.Text.Json` runtime note:** `.NET 8+` and Unity 6+ (`.NET` CoreCLR) include `System.Text.Json` built in with zero external NuGet dependencies. On **Unity 2022.3 LTS (`.NET Standard 2.1` profile)**, install `System.Text.Json` via NuGetForUnity or place a compatible managed `System.Text.Json.dll` (and its runtime dependencies) in `Assets/Plugins/`.
- **Upstream LiveKit Unity SDK (optional for Control-only apps, required for live WebRTC audio):** install [`livekit/client-sdk-unity`](https://github.com/livekit/client-sdk-unity) (`io.livekit.livekit-sdk`). `Runtime/LiveKit/OneSay.Sdk.LiveKit.asmdef` automatically defines `ONESAY_LIVEKIT_UNITY` via `versionDefines` when `io.livekit.livekit-sdk` is present.
- **OneSay account and project.** Defaults to `OneSayEnvironment.Production` (`https://api.onesay.com`). Pass `OneSayEnvironment.Custom(url)` to target another regional node; realtime media URLs come dynamically from pre-join admission.

## Installation

### Unity Package Manager (UPM)

Open **Window -> Package Manager -> + -> Add package from git URL...** and add both packages over HTTPS:

```text
https://github.com/livekit/client-sdk-unity.git
https://github.com/OneSay-AI/onesay-unity-sdk.git#v0.2.1
```

Or add the entry directly to your Unity project's `Packages/manifest.json`:

```json
{
  "dependencies": {
    "io.livekit.livekit-sdk": "https://github.com/livekit/client-sdk-unity.git",
    "com.onesay.sdk": "https://github.com/OneSay-AI/onesay-unity-sdk.git#v0.2.1"
  }
}
```

### Standalone `.NET 8` build and self-verification

```bash
dotnet build dotnet/OneSay.Sdk.Tests/OneSay.Sdk.Tests.csproj -warnaserror
dotnet run --no-build --project dotnet/OneSay.Sdk.Tests/OneSay.Sdk.Tests.csproj
```

## Quick start

### Guest AI Agent call with unmodified `LiveKit.Room`

```csharp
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

// Direct pre-join handoff into stock LiveKit.Room.Connect with zero outer WebRTC timeout.
await OneSayLiveKitBridge.ConnectAsync(room, tokenSource, consentStateMachine: consentState);

// On hangup, disconnect stock Room synchronously and zeroize in-memory seat secrets:
room.Disconnect();
tokenSource.ClearSecrets();
```

### Hardware companion QR pairing (RFC 8628)

```csharp
using OneSay.Sdk.Control;
using OneSay.Sdk.Control.Generated;

ParsedPairingQrCode parsed = OneSayHardwarePairing.ParsePairingQrUrl(scannedUrl);
using var client = new OneSayControlClient(
    environment: OneSayEnvironment.Production,
    tokenProvider: FetchShortLivedUserTokenAsync);

var lookup = await client.LookupDevicePairingAsync(parsed.UserCode);
var claimed = await client.ClaimDevicePairingAsync(
    new DevicePairingConfirmRequest(parsed.UserCode, "personal_default"));
var devices = await client.ListMyDevicesAsync();
```

Key notes:

- **Default environment:** Omitting `environment` (or passing `OneSayEnvironment.Production`) targets `https://api.onesay.com`. Use `OneSayEnvironment.Custom(url)` for another regional node.
- **Short-lived client tokens only:** Unity builds must never embed `osp_*` server API keys. `OneSayControlClient` rejects `osp_*` credentials both at initialization and whenever returned by `tokenProvider`.
- **Server-authoritative JWT expiry:** The SDK never compares JWT `exp` claims against the local device wall clock, avoiding false failures under clock skew.
- **Audio ownership:** Never call `AudioSettings.Reset()` or mutate native OS audio singletons directly; upstream LiveKit FFI owns native audio routing.

For a full walkthrough including `VoiceAgentController`, visitor content consent, E2EE media keys, and post-disconnect call diagnosis, see the [Quickstart](docs/QUICKSTART.md).

## Samples

| Sample | Shows |
| --- | --- |
| [`Samples~/VoiceAgentStarter/VoiceAgentController.cs`](Samples~/VoiceAgentStarter/VoiceAgentController.cs) | Unity `MonoBehaviour` combining `OneSayTokenSource`, stock `LiveKit.Room`, `OneSayConsentBridge`, hangup secret zeroization, and RFC 8628 hardware companion QR pairing |

## Documentation

- [Quickstart: AI Agent calls and hardware pairing in Unity C#](docs/QUICKSTART.md)
- [Voice Agent Unity sample](Samples~/VoiceAgentStarter/VoiceAgentController.cs)
- [OneSay Developer Portal & API Reference](https://developers.onesay.com)
- [Changelog](CHANGELOG.md)

## Security

Assume client code, game binaries, protocols, and any connection material handled on device can be inspected and reproduced by untrusted clients. Client-side checks grant no authority; OneSay enforces all authorization, consent, delegation, and quota checks on the server.

Never embed `osp_*` server API keys in distributed Unity builds, and never log real credentials, join secrets, or rejoin secrets.

To report a vulnerability, see [SECURITY.md](SECURITY.md).

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md).

## Contact

- SDK questions: `sdk@onesay.com`
- Security reports: `security@onesay.com` (see [SECURITY.md](SECURITY.md))

## License

OneSay's own source code is licensed under the Apache License 2.0. See [LICENSE](LICENSE) and [NOTICE](NOTICE).

Third-party packages retain their own licenses (including `livekit/client-sdk-unity`) and are listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
