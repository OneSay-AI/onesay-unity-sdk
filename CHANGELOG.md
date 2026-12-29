# Changelog

[English](CHANGELOG.md) | [简体中文](CHANGELOG.zh-CN.md)

## 0.2.2 (preview)

### Fixed

- **The package carries Unity's `.meta` files.** Unity needs a `.meta` file for every script, assembly definition and folder of a package, and a project cannot add them to a package it takes from a Git address. 0.2.1 and earlier had none. Every file and folder that Unity reads now has one, and its GUID stays the same from release to release. To use 0.2.1 or earlier, clone the repository and add the folder with **Add package from disk...**, so that Unity can write the files itself.
- **The documents say that Unity needs `System.Text.Json`.** Earlier texts said that Unity 6 has it built in. Unity does not include it, neither Unity 2022.3 LTS nor Unity 6: add the NuGet package with NuGetForUnity or as DLLs. `.NET 8+` has it built in.

### Changed

- **Contract Protocols 9 and 10.** `OneSaySpecMetadata.ServedContractProtocols` is now `[5, 6, 7, 8, 9, 10]` and `CurrentContractProtocol` is 10. `DeviceSummary` has the new optional property `CallSetup` (`call_setup`). No served Contract Protocol returns `CallSetup` yet.
- **The Quickstart's Consent example runs only when the visitor presses.** One press sends one request, and a failure or a missing answer is shown as not confirmed, never repeated by code. Check your own code if you copied the earlier example, which called both methods directly.
- **The .NET test projects are in `dotnet~/` and the README's pictures in `assets~/`.** Unity ignores a folder whose name ends in `~`, so it does not import them into your project. If you build them, use the new path: `dotnet~/OneSay.Sdk.Tests/OneSay.Sdk.Tests.csproj`.

### Known limits

- The package is built and tested with the .NET SDK. Its import in the Unity Editor, IL2CPP builds and calls on devices have not been run.

## 0.2.1 (preview)

### Changed

- **`OneSayMediaKeyController` replaces `OneSayE2eeKeyPoller`.** Media keys are read once at join (`RefreshAsync`, which fails the join closed) and again only on a server rotation notice (reliable LiveKit data on topic `onesay.e2ee.rotate` with no sender participant), a reconnect, or a bounded self-heal after an encryption error or a track from a publisher without keys. The 15-second polling loop, `Start`/`Stop`, the poll interval, the scheduled sender activation and the HKDF re-derivation option (`DeriveHkdfSha256`) are removed: upstream LiveKit receives the 32-byte key as delivered. `IOneSayMediaKeySink` is unchanged. A failed background read retries after one-shot delays of 1, 2, 4, 8 and 16 seconds, then calls `failed` once; installed keys stay and the call is never disconnected.
- **LiveKit media-key sink and event bridge.** `OneSayLiveKitMediaKeySink` installs keys with `Room.E2EEManager.KeyProvider.SetKey` and activates the sender's key index with `FrameCryptor.SetKeyIndex`. `OneSayLiveKitMediaKeyBridge.Attach(room, controller)` feeds the Room's own `DataReceived`, `E2EeStateChanged`, `TrackSubscribed`, `LocalTrackPublished`, `Reconnected` and `Disconnected` events to the controller.
- **E2EE joins are refused explicitly before connect.** No released `io.livekit.livekit-sdk` (2.1.1, 2.2.0) can install per-participant keys, so `OneSayLiveKitBridge.ConnectAsync` now raises a non-retryable `sdk.rtc_encryption` error before its admission request when `RoomOptions.E2EE` is set or the token source requests `e2ee`; nothing is admitted and `Room.Connect` is not called. The new `OneSayLiveKitE2ee.IsSupported` and `OneSayLiveKitE2ee.EnsureSupported()` expose the same gate for apps that call `room.Connect` themselves, and `OneSayLiveKitMediaKeySink` refuses the same way without calling upstream, instead of relying on the upstream `KeyProvider.SetKey` failure. The new `OneSayTokenSource.MediaEncryption` reports the media encryption a source requests.

### Fixed

- **E2EE keys for generation-model responses.** For Contract Protocol 7 and later, `getRTCMediaKeys` answers with `key_model: "generation"` and a `current_key` per sender and receiver. The SDK installed nothing from these responses and still reported success. It now installs each `current_key` at key index `key_generation % 16`, receivers first and the local sender last, and rejects a generation entry without a usable `current_key` with `sdk.rtc_encryption` instead of joining with zero keys. Protocol 5 and 6 epoch responses are still accepted.

## 0.2.0 (preview)

### Changed

- **Device mode defaults to the Agent profile `call`.** `OneSayTokenSource.DefaultDeviceAgentProfile` is now `call`: the Environment's realtime AI Agent and the one Agent profile OneSay offers. The earlier default, `voice.realtime.v1`, is not an Agent profile, so no Agent joined those calls. The service refuses any other profile with 404 `resource_not_found` (`details.resource` is `agent_profile`) before it creates anything.
- **Generated OpenAPI spec and models updated for Contract Protocols 5–8.** Regenerated `OneSayGeneratedSpec.cs` and `OneSayGeneratedModels.cs` with served Contract Protocols `{ 5, 6, 7, 8 }`, `getRTCMediaKeys` protocol declaration support, published Agent Profile error codes and grants, and generation-based `RtcMediaKeysResource` (`KeyModel`, `CurrentKey`, nullable `Keys` and `ExpiresAt`) DTO updates.
- **Null-safe E2EE key poller and stamped `0.2.0` UPM manifest.** `OneSayE2eeKeyPoller` now safely handles nullable `Keys` collections in generation-based `RtcMediaKeysResource` responses, and exported UPM `package.json` stamps `"version": "0.2.0"`.

## 0.1.0 (preview)

The initial preview release of OneSay Unity SDK (UPM package `com.onesay.sdk`, `.NET 8` / C# 9.0). APIs may change during 0.x.

### Added

- **`OneSay.Sdk.Control` (C# 9.0 / `.NET` BCL, zero NuGet dependencies on `.NET 8+`):** Deterministic OpenAPI-generated operation descriptors and immutable DTOs (`OneSay.Sdk.Control.Generated`), `OneSayControlClient` (rejecting `osp_*` server keys and internal whitespace at initialization and on every `tokenProvider` invocation), bounded streaming `OneSayHttpClientTransport` (`1 MiB` Control / `64 KiB` RTC & Guest, `AllowAutoRedirect = false`, `http`/`https`-only scheme enforcement, deadlock-free cancellation), `OneSayCanonicalJson`, `OneSayConsentDigest`, `OneSayAuthorityRevision`, `OneSayIdempotency`, structured `OneSayException` with RFC 9110 `Retry-After` parsing, and RFC 8628 hardware companion pairing (`OneSayHardwarePairing.ParsePairingQrUrl`, Crockford Base32 normalization, zero-secret response guard, `LookupDevicePairingAsync`, `ClaimDevicePairingAsync`, `ListMyDevicesAsync`).
- **`OneSay.Sdk.Rtc` & `OneSay.Sdk.LiveKit` (LiveKit-native composition):** `OneSayTokenSource` supporting Guest call links (with zeroizable `byte[]` `rejoin_secret` rotation and race-safe `ClearSecrets()`), Authenticated Room admission (with HTTP 202 `<key>:ready-<n>` retry polling, 255-byte pre-check, and delegated guard), and Device-initiated calls (zero `OneSay-Registry-Digest`); separate `Runtime/LiveKit/OneSay.Sdk.LiveKit.asmdef` assembly with thin `OneSayLiveKitBridge` connecting unmodified upstream `LiveKit.Room` directly under `#if ONESAY_LIVEKIT_UNITY`; monotonic `(state, epoch)` `OneSayConsentStateMachine` and non-intrusive `OneSayConsentBridge` (symmetric `Connected`/`Reconnected`/`ParticipantAttributesChanged` subscriptions, zero side effects in `Reconnecting`); opt-in 15 s `OneSayE2eeKeyPoller` with pure BCL RFC 5869 HKDF-SHA256, future-epoch preloading, and transient HTTP/429 key retention; and post-disconnect `OneSayCallDiagnosis.FetchCallEndReasonAsync`.
- **Unity sample (`Samples~/VoiceAgentStarter/VoiceAgentController.cs`):** Complete `MonoBehaviour` starter composing `OneSayTokenSource`, stock `LiveKit.Room`, `OneSayConsentBridge`, and RFC 8628 hardware companion QR pairing.

### Known limits

- Live WebRTC media connections require installing upstream [`livekit/client-sdk-unity`](https://github.com/livekit/client-sdk-unity) (`io.livekit.livekit-sdk`) inside a Unity 2022.3 LTS+ project.
- In Unity, add `System.Text.Json` with NuGetForUnity or as DLLs in `Assets/Plugins/`; `.NET 8+` has it built in.
- Legacy non-LiveKit Task WebSocket binary dictation is intentionally excluded from the SDK core.
