# 快速入门：在Unity C#中接入AI Agent通话与硬件配对

[English](QUICKSTART.md) | [简体中文](QUICKSTART.zh-CN.md)

在Unity 2022.3 LTS+场景或`.NET 8`应用中通过未修改的上游`LiveKit.Room`（`io.livekit.livekit-sdk`）接入OneSay AI Agent语音通话，观察并更新访客内容同意，按需接入E2EE媒体密钥，查询通话结束原因，以及通过RFC 8628二维码配对OneSay OS硬件设备。

## 准备工作

- **Unity 2022.3 LTS及以上版本**（UPM包`com.onesay.sdk`，C# 9.0），或`.NET SDK 8.0+`用于独立编译与离线自验证。
- **Unity中的`System.Text.Json`：** Unity 2022.3 LTS和Unity 6都不自带。请通过NuGetForUnity安装NuGet包`System.Text.Json` 8.0.5，或把它的`.NET Standard 2.0`版DLL及所依赖的DLL放入`Assets/Plugins/`。`.NET 8+`已内置。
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
    "com.onesay.sdk": "https://github.com/OneSay-AI/onesay-unity-sdk.git#v0.2.2"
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

// 由访客自己按下，按一次只发一次请求；失败时告诉访客，代码不重发。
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

**只有访客自己按下，才能给出或撤回用户同意。** 授予和撤回方法只能在访客按下按钮的处理函数里调用，不能在加入、重连、定时器或后台调用。按一次只发一次请求。请求失败或没有收到答复时，告诉访客尚未确认，由访客再按一次；即使错误标记为可重试，也不要用代码自动重发。收到确认之前，状态应显示为“未确认”，不要显示为“未同意”，因为请求可能已经生效。只有撤回请求成功后，才能显示已撤回。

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

## 6. 设备发起通话与可选E2EE媒体密钥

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

LiveKit Unity目前还不支持端到端媒体加密：已发布的`io.livekit.livekit-sdk`版本（2.1.1、2.2.0）都无法按参与者安装密钥。因此E2EE加入会在准入和连接之前被拒绝，抛出不可重试的`sdk.rtc_encryption`错误：

- 设置了`RoomOptions.E2EE`，或令牌来源请求`mediaEncryption: "e2ee"`（`OneSayTokenSource.MediaEncryption`）时，`OneSayLiveKitBridge.ConnectAsync`在发出准入请求之前就拒绝，不会调用`Room.Connect`。
- `OneSayLiveKitE2ee.EnsureSupported()`抛出同样的错误（检查结果见`OneSayLiveKitE2ee.IsSupported`）。不经过`OneSayLiveKitBridge.ConnectAsync`、自行调用`room.Connect`时，请先调用它。
- `OneSayLiveKitMediaKeySink`同样直接拒绝、不调用上游，因此任何房间的`RefreshAsync`都会直接失败。
- `io.livekit.livekit-sdk` 2.1.1和2.2.0也无法选择密钥派生函数：它们的`KeyProviderOptions`没有这个选项，`E2EEOptions`向原生层发送空选项，原生层于是用PBKDF2派生帧密钥。其他OneSay SDK用HKDF派生帧密钥，因此Unity客户端既无法解密它们的媒体，它们也无法解密Unity客户端的媒体。在上游Unity版本能够选择HKDF之前，E2EE保持拒绝。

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

只有OneSay验证过能安装密钥的LiveKit Unity版本才会打开这道检查。届时在发布麦克风之前，由`OneSayMediaKeyController`把该连接的媒体密钥交给上游LiveKit：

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
    // 没有密钥就不能继续通话。
    keyBridge.Dispose();
    room.Disconnect();
    throw;
}
```

- `RefreshAsync`读取一次`GET /v1/rtc/connections/{id}/media-keys`，通过`Room.E2EEManager.KeyProvider.SetKey`先安装全部接收方密钥，最后安装本地发送方密钥，再用`FrameCryptor.SetKeyIndex`激活发送方的密钥索引。响应无效时抛出`sdk.rtc_encryption`，且不安装任何密钥。
- `OneSayLiveKitMediaKeyBridge`监听房间自身的事件。收到主题为`onesay.e2ee.rotate`、可靠传输且没有发送方参与者的数据包（只有服务端会这样发送）时重新读取密钥；房间重连时也重新读取。出现加密失败（`E2EeStateChanged`）或尚无密钥的发布者轨道时触发自愈读取；连续五次自愈读取都没有安装新密钥后停止。之后发布的本地轨道会应用当前的发送方密钥索引。`Disconnected`时释放控制器。
- 不做轮询，也不读取本地时钟。后台读取失败后按1、2、4、8、16秒的一次性延迟重试；仍然失败或错误不可重试时，只调用一次`failed`。已安装的密钥保留，房间不会被断开。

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
| `OneSayLiveKitBridge.ConnectAsync`或`OneSayMediaKeyController.RefreshAsync`报`sdk.rtc_encryption` | 请求了E2EE，但已安装的LiveKit Unity版本无法按参与者安装密钥（`OneSayLiveKitE2ee.IsSupported`为false）；或媒体密钥响应无效、房间连接时未设置`RoomOptions.E2EE`、上游LiveKit拒绝了密钥——请改为不启用E2EE加入，或断开连接；没有加密不能继续通话 |

## 下一步

- [Unity MonoBehaviour示例脚本](../Samples~/VoiceAgentStarter/VoiceAgentController.cs)
- [SDK说明文档](../README.zh-CN.md)
- [安全指南](../SECURITY.zh-CN.md)
- [OneSay开发者文档与API参考](https://developers.onesay.com/zh-CN/)
- [OneSay Swift SDK](https://github.com/OneSay-AI/onesay-swift-sdk)
- [OneSay Android SDK](https://github.com/OneSay-AI/onesay-android-sdk)
