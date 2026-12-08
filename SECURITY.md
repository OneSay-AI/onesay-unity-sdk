# Security

[English](SECURITY.md) | [简体中文](SECURITY.zh-CN.md)

## Reporting a vulnerability

Report it privately to `security@onesay.com`. Please do not open a public issue.

Include the SDK version, the Unity Editor / `.NET` SDK version and target platform, the steps to reproduce, and the impact. Do not send credentials, join secrets, or access tokens. OneSay acknowledges receipt within 3 working days.

## Supported versions

During the preview, security fixes go to the latest published version only.

| Version | Security fixes |
| --- | --- |
| Latest published version | Yes |
| Earlier versions | No |

## What this SDK assumes

- **The client is public.** Anything in a distributed Unity build or `.NET` client assembly can be inspected and modified. Every authorization, consent, delegation, and quota check is enforced on OneSay's servers, also for a client that bypasses this SDK.
- **No long-lived secret belongs in client code.** Issue short-lived user tokens from your own backend and never embed `osp_*` server API keys in Unity builds. `OneSayControlClient` rejects `osp_*` credentials both at initialization and whenever returned by `tokenProvider`.
- **Zeroize call secrets on hangup.** Call `tokenSource.ClearSecrets()` (and `Dispose()`) when a call ends and allocate a fresh `OneSayTokenSource` and `LiveKit.Room` for the next call.
- **No automatic redirects or cookies.** The default `OneSayHttpClientTransport` refuses HTTP 3xx redirects, enforces strict response byte caps (`1 MiB` Control / `64 KiB` RTC & Guest), restricts URLs to `http`/`https`, and disables cookies.
- **Treat logs with care.** Do not log tokens, join secrets, rejoin secrets, connection material, media keys, or user content.

## Dependencies

The core `OneSay.Sdk.Control` and `OneSay.Sdk.Rtc` namespaces rely solely on C# 9.0 and the standard `.NET` BCL (with `System.Text.Json` built in on `.NET 8+` / Unity 6+, or supplied via NuGetForUnity / managed DLL on Unity 2022.3 LTS). For live WebRTC audio and video in Unity, apps install unmodified upstream [`livekit/client-sdk-unity`](https://github.com/livekit/client-sdk-unity) (`io.livekit.livekit-sdk`), listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md). Your Unity project's `Packages/packages-lock.json` records the exact package revisions resolved for your build. If you find a problem that you believe lies in a dependency, report it to OneSay as above; you may also report it to its maintainers.

## Your responsibilities

Your backend's credential issuing, secure local token storage, Unity platform microphone permissions (iOS `NSMicrophoneUsageDescription`, Android `RECORD_AUDIO`, desktop/XR entitlements), and your users' data are yours.
