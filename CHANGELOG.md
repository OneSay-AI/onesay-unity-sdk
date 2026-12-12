# Changelog

[English](CHANGELOG.md) | [简体中文](CHANGELOG.zh-CN.md)

## 0.2.0 (preview)

### Changed

- **Device mode defaults to the Agent profile `call`.** `OneSayTokenSource.DefaultDeviceAgentProfile` is now `call`: the Environment's realtime AI Agent and the one Agent profile OneSay offers. The earlier default, `voice.realtime.v1`, is not an Agent profile, so no Agent joined those calls. The service refuses any other profile with 404 `resource_not_found` (`details.resource` is `agent_profile`) before it creates anything.
- **Generated OpenAPI spec and models updated for Contract Protocols 5–8.** Regenerated `OneSayGeneratedSpec.cs` and `OneSayGeneratedModels.cs` with served Contract Protocols `{ 5, 6, 7, 8 }`, `getRTCMediaKeys` protocol declaration support, published Agent Profile error codes and grants, and generation-based `RtcMediaKeysResource` (`KeyModel`, `CurrentKey`, nullable `Keys` and `ExpiresAt`) DTO updates.
- **Null-safe E2EE key poller and stamped `0.2.0` UPM manifest.** `OneSayE2eeKeyPoller` now safely handles nullable `Keys` collections in generation-based `RtcMediaKeysResource` responses, and exported UPM `package.json` stamps `"version": "0.2.0"`.

## 0.1.0 (preview)

The initial preview release of OneSay Unity SDK (UPM package `com.onesay.sdk`, `.NET 8` / C# 9.0). APIs may change during 0.x.

### Added

- **`OneSay.Sdk.Control` (C# 9.0 / `.NET` BCL, zero NuGet dependencies on `.NET 8+` / Unity 6+):** Deterministic OpenAPI-generated operation descriptors and immutable DTOs (`OneSay.Sdk.Control.Generated`), `OneSayControlClient` (rejecting `osp_*` server keys and internal whitespace at initialization and on every `tokenProvider` invocation), bounded streaming `OneSayHttpClientTransport` (`1 MiB` Control / `64 KiB` RTC & Guest, `AllowAutoRedirect = false`, `http`/`https`-only scheme enforcement, deadlock-free cancellation), `OneSayCanonicalJson`, `OneSayConsentDigest`, `OneSayAuthorityRevision`, `OneSayIdempotency`, structured `OneSayException` with RFC 9110 `Retry-After` parsing, and RFC 8628 hardware companion pairing (`OneSayHardwarePairing.ParsePairingQrUrl`, Crockford Base32 normalization, zero-secret response guard, `LookupDevicePairingAsync`, `ClaimDevicePairingAsync`, `ListMyDevicesAsync`).
- **`OneSay.Sdk.Rtc` & `OneSay.Sdk.LiveKit` (LiveKit-native composition):** `OneSayTokenSource` supporting Guest call links (with zeroizable `byte[]` `rejoin_secret` rotation and race-safe `ClearSecrets()`), Authenticated Room admission (with HTTP 202 `<key>:ready-<n>` retry polling, 255-byte pre-check, and delegated guard), and Device-initiated calls (zero `OneSay-Registry-Digest`); separate `Runtime/LiveKit/OneSay.Sdk.LiveKit.asmdef` assembly with thin `OneSayLiveKitBridge` connecting unmodified upstream `LiveKit.Room` directly under `#if ONESAY_LIVEKIT_UNITY`; monotonic `(state, epoch)` `OneSayConsentStateMachine` and non-intrusive `OneSayConsentBridge` (symmetric `Connected`/`Reconnected`/`ParticipantAttributesChanged` subscriptions, zero side effects in `Reconnecting`); opt-in 15 s `OneSayE2eeKeyPoller` with pure BCL RFC 5869 HKDF-SHA256, future-epoch preloading, and transient HTTP/429 key retention; and post-disconnect `OneSayCallDiagnosis.FetchCallEndReasonAsync`.
- **Unity sample (`Samples~/VoiceAgentStarter/VoiceAgentController.cs`):** Complete `MonoBehaviour` starter composing `OneSayTokenSource`, stock `LiveKit.Room`, `OneSayConsentBridge`, and RFC 8628 hardware companion QR pairing.

### Known limits

- Live WebRTC media connections require installing upstream [`livekit/client-sdk-unity`](https://github.com/livekit/client-sdk-unity) (`io.livekit.livekit-sdk`) inside a Unity 2022.3 LTS+ project.
- On Unity 2022.3 LTS (`.NET Standard 2.1`), add `System.Text.Json` via NuGetForUnity or managed `System.Text.Json.dll` in `Assets/Plugins/`; `.NET 8+` and Unity 6+ include `System.Text.Json` built in.
- Legacy non-LiveKit Task WebSocket binary dictation is intentionally excluded from the SDK core.
