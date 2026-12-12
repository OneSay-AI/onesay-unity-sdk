# 更新日志

[English](CHANGELOG.md) | [简体中文](CHANGELOG.zh-CN.md)

## 0.2.0（预览版）

### 变更

- **设备模式默认使用Agent预设`call`**。`OneSayTokenSource.DefaultDeviceAgentProfile`现为`call`，即所在环境的实时AI Agent，也是OneSay提供的唯一Agent预设。之前的默认值`voice.realtime.v1`不是Agent预设，所以这类通话不会有Agent加入。对于其他预设，服务会在创建任何内容之前拒绝，返回404 `resource_not_found`（`details.resource`为`agent_profile`）。
- **生成的OpenAPI契约与模型更新至接口协议5–8**。重新生成`OneSayGeneratedSpec.cs`与`OneSayGeneratedModels.cs`，包含已提供服务的接口协议`{ 5, 6, 7, 8 }`、`getRTCMediaKeys`协议声明支持、已发布的Agent预设错误码与授权，以及基于代次的`RtcMediaKeysResource`（`KeyModel`、`CurrentKey`、可空`Keys`与`ExpiresAt`）DTO更新。
- **E2EE密钥轮询器空安全处理与`0.2.0` UPM清单版本标记**。`OneSayE2eeKeyPoller`现可安全处理基于代次的`RtcMediaKeysResource`响应中的可空`Keys`集合，导出的UPM `package.json`已标记`"version": "0.2.0"`。

## 0.1.0（预览版）

OneSay Unity SDK（UPM包`com.onesay.sdk`，`.NET 8` / C# 9.0）首个预览版本。0.x期间API可能调整。

### 新增

- **`OneSay.Sdk.Control`（C# 9.0 / `.NET` BCL，`.NET 8+`与Unity 6+零NuGet依赖）：** 基于OpenAPI生成的确定性操作描述符与不可变DTO（`OneSay.Sdk.Control.Generated`）、`OneSayControlClient`（在构造时与每次`tokenProvider`回调时拒绝`osp_*`服务端密钥和嵌入空白）、有界流式`OneSayHttpClientTransport`（Control `1 MiB` / RTC与访客`64 KiB`上限、`AllowAutoRedirect = false`、仅允许`http`/`https`、读体取消无死锁）、`OneSayCanonicalJson`、`OneSayConsentDigest`、`OneSayAuthorityRevision`、`OneSayIdempotency`、带RFC 9110 `Retry-After`解析的结构化`OneSayException`，以及RFC 8628硬件伴侣配对工具（`OneSayHardwarePairing.ParsePairingQrUrl`、Crockford Base32规范化、零密钥响应守卫、`LookupDevicePairingAsync`、`ClaimDevicePairingAsync`、`ListMyDevicesAsync`）。
- **`OneSay.Sdk.Rtc`与`OneSay.Sdk.LiveKit`（LiveKit原生组合）：** `OneSayTokenSource`支持访客通话链接（可清零`byte[]` `rejoin_secret`轮换与防竞态`ClearSecrets()`）、已认证房间准入（HTTP 202 `<key>:ready-<n>`重试轮询、255字节预检与委托守卫）及设备发起通话（零`OneSay-Registry-Digest`）；独立`Runtime/LiveKit/OneSay.Sdk.LiveKit.asmdef`程序集与薄桥接`OneSayLiveKitBridge`在`#if ONESAY_LIVEKIT_UNITY`下直接连接未修改上游`LiveKit.Room`；单调`(state, epoch)`状态机`OneSayConsentStateMachine`与非侵入式`OneSayConsentBridge`（对称订阅`Connected`/`Reconnected`/`ParticipantAttributesChanged`，`Reconnecting`零副作用）；可选15秒`OneSayE2eeKeyPoller`（纯BCL RFC 5869 HKDF-SHA256、未来轮次预装及瞬态HTTP/429保活）；以及断线后`OneSayCallDiagnosis.FetchCallEndReasonAsync`。
- **Unity示例（`Samples~/VoiceAgentStarter/VoiceAgentController.cs`）：** 完整`MonoBehaviour`样板，组合`OneSayTokenSource`、标准`LiveKit.Room`、`OneSayConsentBridge`与RFC 8628硬件伴侣二维码配对。

### 已知限制

- 实时WebRTC媒体连接需要在Unity 2022.3 LTS+项目中安装上游[`livekit/client-sdk-unity`](https://github.com/livekit/client-sdk-unity)（`io.livekit.livekit-sdk`）。
- 在Unity 2022.3 LTS（`.NET Standard 2.1`）中使用时，需通过NuGetForUnity或`Assets/Plugins/`下的`System.Text.Json.dll`提供`System.Text.Json`；`.NET 8+`与Unity 6+已原生内置。
- 核心包有意不包含非LiveKit旧版Task WebSocket二进制听写协议。
