# 快速入门：在Unity C#中接入AI Agent通话与硬件配对

[English](QUICKSTART.md) | [简体中文](QUICKSTART.zh-CN.md)

在Unity 2022.3 LTS+场景或`.NET 8`应用中通过未修改的上游`LiveKit.Room`（`io.livekit.livekit-sdk`）接入OneSay AI Agent语音通话，观察并更新访客内容同意，按需接入E2EE媒体密钥轮询，查询通话结束原因，以及通过RFC 8628二维码配对OneSay OS硬件设备。

## 准备工作

- **Unity 2022.3 LTS及以上版本**（UPM包`com.onesay.sdk`，C# 9.0），或`.NET SDK 8.0+`用于独立编译与离线自验证。
- **`System.Text.Json`运行库说明：** `.NET 8+`与Unity 6+（`.NET` CoreCLR）内置`System.Text.Json`，零外部NuGet依赖。在Unity 2022.3 LTS（`.NET Standard 2.1`）中请通过NuGetForUnity安装`System.Text.Json`或将托管`System.Text.Json.dll`放入`Assets/Plugins/`。
- 为目标Unity平台配置麦克风权限（iOS `NSMicrophoneUsageDescription`、Android `RECORD_AUDIO`、macOS麦克风使用说明）。
- OneSay账号和项目。默认连接`OneSayEnvironment.Production`（`https://api.onesay.com`）；连接其他地域节点时传入`OneSayEnvironment.Custom("https://api.example.invalid")`。
- 访客AI Agent通话：由自有后端或通话链接签发的43位`join_secret`。
- 已认证房间通话与硬件配对：由`OneSayTokenProvider`委托返回的短期用户Bearer Token（切勿使用`osp_*`服务端API密钥）。

## 1. 通过Unity Package Manager（UPM）安装

在Unity项目的`Packages/manifest.json`中同时添加上游LiveKit与OneSay包：

```json
{
  "dependencies": {
    "io.livekit.livekit-sdk": "https://github.com/livekit/client-sdk-unity.git",
    "com.onesay.sdk": "https://github.com/OneSay-AI/onesay-unity-sdk.git#v0.1.0"
  }
}
```

检测到`io.livekit.livekit-sdk`后，`Runtime/LiveKit/OneSay.Sdk.LiveKit.asmdef`会通过`versionDefines`自动定义`ONESAY_LIVEKIT_UNITY`，启用`OneSayLiveKitBridge.ConnectAsync(Room, ...)`与`OneSayLiveKitBridge.AttachConsentBridge(Room, ...)`，同时核心`Runtime/OneSay.Sdk.asmdef`保持零LiveKit依赖。

## 2. 加入访客AI Agent通话

创建`OneSayTokenSource`，并通过`OneSayLiveKitBridge`直接连接你自己持有的标准`LiveKit.Room`：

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

// 直接传入标准 LiveKit.Room.Connect，不叠加外层 WebRTC 超时。
await OneSayLiveKitBridge.ConnectAsync(
    room,
    tokenSource,
    consentStateMachine: consentState);
```

`OneSayTokenSource`向`POST /v1/agent-calls/join`请求入房凭据，仅在可清零的内存`byte[]`缓冲中保存`rejoin_secret`以支持重连，并将`serverUrl`与`participantToken`直接交给标准`room.Connect(url, token, options)`。`room`上的全部上游音频轨道、视频轨道、数据轨道、文本/字节流与RPC接口均可直接使用。

## 3. 观察与更新访客内容同意

订阅`OneSayConsentStateMachine`的单调`(state, epoch)`更新，并在当前访客席位上授予或撤回同意：

```csharp
using var subscription = consentState.Subscribe(snapshot =>
{
    // snapshot.State（Granted / Denied / Withdrawn）与 snapshot.Epoch
});

// 授予或撤回访客对话内容传递同意：
_ = await consentBridge.GrantVisitorConsentAsync(noticeVersion: "v1");
_ = await consentBridge.WithdrawVisitorConsentAsync();
```

`OneSayConsentBridge`会在`Connected`与`Reconnected`时同步`room.LocalParticipant.Attributes`，在`Reconnecting`期间不做任何断连或清理副作用。

## 4. 干净结束通话

挂断时同步断开标准`LiveKit.Room`、释放同意桥接器，并立即清零内存中的席位凭据。下一次通话请重新创建`OneSayTokenSource`与`Room`：

```csharp
room.Disconnect();
tokenSource.ClearSecrets();
```

## 5. 已认证房间准入与断连后诊断

已登录用户加入授权房间（`POST /v1/rtc/connections`）：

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

// 房间断开后，查询权威的 OneSay 通话结束原因：
OneSayCallEndInfo? endInfo = await OneSayCallDiagnosis.FetchCallEndReasonAsync(
    tokenSource: tokenSource);
```

`OneSayTokenSource`会自动使用受255字节OpenAPI上限保护的`<key>:ready-<n>`幂等键重试HTTP `202 Accepted`房间准备响应。

## 6. 设备发起通话与可选E2EE密钥轮询

用于OneSay OS设备主体（`POST /v1/devices/{device_id}/agent-calls`，自动不发送`OneSay-Registry-Digest`）：

```csharp
using var deviceTokenSource = OneSayTokenSource.CreateDevice(
    deviceId: deviceId,
    deviceAccessTokenProvider: FetchDeviceAccessTokenAsync,
    environment: OneSayEnvironment.Production);

var room = new Room();
await OneSayLiveKitBridge.ConnectAsync(room, deviceTokenSource);

// 断连后按当前 roomId 查询结束原因（若无匹配项返回 null，绝不误返回历史通话）：
OneSayCallEndInfo? diagnosis = await OneSayCallDiagnosis.FetchCallEndReasonAsync(
    tokenSource: deviceTokenSource);
```

当已认证房间启用`mediaEncryption: "e2ee"`时，可将`OneSayE2eeKeyPoller.FromControl(...)`连接到你的`IOneSayMediaKeySink`实现。它每15秒轮询`GET /v1/rtc/connections/{id}/media-keys`，先安装接收方密钥与未来发送方epoch再激活当前发送方epoch，内置纯BCL RFC 5869 HKDF-SHA256派生（`OneSayE2eeKeyPoller.DeriveHkdfSha256`），并在瞬态HTTP/429错误时保留当前已安装密钥而不断线。

## 7. 硬件伴侣二维码配对（RFC 8628）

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

`ParsePairingQrUrl`强制精确路径白名单（`/pair`、`/pair/`、`/cloud/pair`、`/cloud/pair/`），拒绝`#fragment`与重复`code`/`user_code`参数，归一化6位Crockford Base32配对码，并拦截任何包含敏感设备密钥字段的伴侣响应。

## 8. Unity音频路由规范

在LiveKit通话活跃期间，切勿调用Unity `AudioSettings.Reset()`，也不要直接修改iOS `AVAudioSession`或Android `AudioManager`。未修改的上游`livekit/client-sdk-unity`全权负责原生WebRTC音频会话路由与硬件回声消除。

## 常见问题

| 错误 / 现象 | 含义与处理 |
| --- | --- |
| `sdk.forbidden_server_credential` | 向`OneSayControlClient`传入了`osp_*`服务端API密钥——请由`tokenProvider`返回短期用户Bearer Token |
| `grant_missing`（403）或`room_closed`（409） | 准入被拒绝或房间已关闭——请先重新获取授权，不要直接重试 |
| `pairing_code_invalid`（400）或`pairing_session_expired`（410） | 6位配对码格式无效或已过期——请在硬件设备上重新发起配对 |
| `device_already_claimed`（409） | 设备已绑定其他所有者——需先解除绑定或撤销原设备 |
| 调用`ClearSecrets()`后再次调用`FetchAsync`报`sdk.request_cancelled` | 符合预期——每次新通话请创建新的`OneSayTokenSource`与`LiveKit.Room` |

## 下一步

- [Unity MonoBehaviour示例脚本](../Samples~/VoiceAgentStarter/VoiceAgentController.cs)
- [SDK说明文档](../README.zh-CN.md)
- [安全指南](../SECURITY.zh-CN.md)
- [OneSay开发者文档与API参考](https://developers.onesay.com/zh-CN/)
- [OneSay Swift SDK](https://github.com/OneSay-AI/onesay-swift-sdk)
- [OneSay Android SDK](https://github.com/OneSay-AI/onesay-android-sdk)
