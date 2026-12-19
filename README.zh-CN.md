<picture><source media="(prefers-color-scheme: dark) and (max-width: 600px)" srcset="assets/banner-dark-640.png"><source media="(prefers-color-scheme: light) and (max-width: 600px)" srcset="assets/banner-light-640.png"><source media="(prefers-color-scheme: dark)" srcset="assets/banner-dark-1280.png"><img alt="OneSay Unity SDK：面向Unity C#与.NET应用的实时语音和Control API" src="assets/banner-light-1280.png" width="100%"></picture>

# OneSay Unity SDK

为Unity 2022.3 LTS+游戏、XR场景及`.NET 8`应用接入OneSay实时语音、访客内容同意与RFC 8628硬件伴侣配对：基于OpenAPI生成的Control API契约层（在`.NET 8+` / Unity 6+下零外部NuGet依赖），与未修改上游[`livekit/client-sdk-unity`](https://github.com/livekit/client-sdk-unity)（`io.livekit.livekit-sdk`：`LiveKit.Room` / `Room.Connect(url, token, options)`）透明组合。

**预览版** · Unity 2022.3 LTS+（`com.onesay.sdk`） · C# 9.0 / `.NET 8` · [English](README.md) | [简体中文](README.zh-CN.md)

> 预览期间API可能变化。

## 功能

| 能力 | 说明 |
| --- | --- |
| LiveKit原生组合 | `OneSayTokenSource`与`OneSayLiveKitBridge.ConnectAsync(room, tokenSource, options)`直接连接调用方持有的标准`LiveKit.Room`（三参`Room.Connect(url, token, options ?? new RoomOptions())`、原生`await connectOp`并保留Unity主线程上下文）并原样返回，不封装也不隐藏上游音频、视频、数据轨道或RPC接口 |
| 双程序集解耦设计 | 核心`Runtime/OneSay.Sdk.asmdef`零LiveKit依赖（`"references": []`）；`Runtime/LiveKit/OneSay.Sdk.LiveKit.asmdef`在检测到`io.livekit.livekit-sdk`时通过`versionDefines`自动启用 |
| 加入前准入模式 | 支持访客通话链接（`POST /v1/agent-calls/join`，可清零内存`byte[]` `rejoin_secret`轮换）、已认证房间准入（`POST /v1/rtc/connections`，内置HTTP 202 `<key>:ready-<n>`重试）及设备发起通话（`POST /v1/devices/{device_id}/agent-calls`） |
| 精简标准库实现 | `OneSay.Sdk.Control`与`OneSay.Sdk.Rtc`仅基于C# 9.0 / `.NET`标准库编译（`<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`，在`.NET 8+` / Unity 6+下零NuGet包），内置禁止3xx重定向与严格字节上限的有界`HttpClient`传输（Control `1 MiB` / RTC与访客`64 KiB`） |
| Unity音频规范 | 绝不调用`AudioSettings.Reset()`，绝不触碰iOS `AVAudioSession`或Android `AudioManager`；由上游LiveKit FFI统一管理原生音频管线与硬件回声消除 |
| 访客内容同意 | 提供线程安全单调`(state, epoch)`状态机`OneSayConsentStateMachine`、非侵入式`OneSayConsentBridge`（对称订阅`Connected` / `Reconnected` / `ParticipantAttributesChanged`，`Reconnecting`期间零副作用）以及直接席位`GrantVisitorConsentAsync`/`WithdrawVisitorConsentAsync` |
| 可选E2EE媒体密钥 | `OneSayMediaKeyController`在加入时读取一次密钥，之后只在三种情况下重新读取：收到经LiveKit数据通道下发的服务端轮换通知、房间重连，或在加密错误、出现尚无密钥的发布者轨道后做有限次自愈；不做轮询。先安装接收方密钥，再安装本地发送方密钥，最后激活发送方密钥索引。后台刷新失败时保留已安装的密钥，不会挂断通话。使用LiveKit Unity时，E2EE加入会在准入和连接之前被拒绝并报`sdk.rtc_encryption`（`OneSayLiveKitE2ee`），因为已发布的`io.livekit.livekit-sdk`都无法按参与者安装密钥 |
| 硬件伴侣配对 | 提供RFC 8628二维码URL解析（`OneSayHardwarePairing.ParsePairingQrUrl`，精确路径白名单`/pair`与`/cloud/pair`、Crockford Base32规范化、零密钥响应守卫）及`LookupDevicePairingAsync`、`ClaimDevicePairingAsync`、`ListMyDevicesAsync` |

## 架构

| 程序集 / 命名空间 | 依赖 | 职责 |
| --- | --- | --- |
| `OneSay.Sdk`（`OneSay.Sdk.Control`、`OneSay.Sdk.Rtc`） | C# 9.0 / `.NET` BCL + `System.Text.Json`（`.NET 8+` / Unity 6+内置；Unity 2022.3 LTS需通过NuGetForUnity或DLL引入） | 生成的OpenAPI操作描述与不可变DTO（`OneSay.Sdk.Control.Generated`）、`OneSayControlClient`、有界`OneSayHttpClientTransport`、`OneSayCanonicalJson`、`OneSayConsentDigest`、`OneSayAuthorityRevision`、`OneSayIdempotency`、`OneSayException`、`OneSayHardwarePairing`、`OneSayTokenSource`、`OneSayConsentStateMachine`、`OneSayConsentBridge`、`OneSayMediaKeyController`及`OneSayCallDiagnosis` |
| `OneSay.Sdk.LiveKit`（`Runtime/LiveKit/`） | `OneSay.Sdk` + 上游`LiveKit`（`io.livekit.livekit-sdk`，`ONESAY_LIVEKIT_UNITY`） | 薄桥接`OneSayLiveKitBridge.ConnectAsync(Room, ...)`与`OneSayLiveKitBridge.AttachConsentBridge(Room, ...)`；明确的E2EE检查`OneSayLiveKitE2ee`；`OneSayLiveKitMediaKeySink`（`Room.E2EEManager.KeyProvider.SetKey`、`FrameCryptor.SetKeyIndex`）与`OneSayLiveKitMediaKeyBridge.Attach(Room, controller)`（订阅房间自身的`DataReceived`、`E2EeStateChanged`、`TrackSubscribed`、`LocalTrackPublished`、`Reconnected`和`Disconnected`事件） |

## 环境要求

- **Unity 2022.3 LTS或更高版本**（UPM包`com.onesay.sdk`，C# 9.0），或`.NET SDK 8.0+`用于独立编译与离线自测。
- **`System.Text.Json`前置说明：** `.NET 8+`与Unity 6+（`.NET` CoreCLR）内置`System.Text.Json`，无需任何外部NuGet包。在**Unity 2022.3 LTS**（`.NET Standard 2.1`配置）中使用时，请通过NuGetForUnity安装`System.Text.Json`，或在`Assets/Plugins/`下放入兼容的托管`System.Text.Json.dll`及其运行库依赖。
- **上游LiveKit Unity SDK（仅使用Control API时可选，接入实时WebRTC语音时必需）：** 安装[`livekit/client-sdk-unity`](https://github.com/livekit/client-sdk-unity)（`io.livekit.livekit-sdk`）。当项目中存在该包时，`Runtime/LiveKit/OneSay.Sdk.LiveKit.asmdef`会通过`versionDefines`自动定义`ONESAY_LIVEKIT_UNITY`。
- **OneSay账号和项目。** 默认连接`OneSayEnvironment.Production`（`https://api.onesay.com`）。如需连接其他地域节点，请传入`OneSayEnvironment.Custom(url)`；实时媒体地址由加入前准入响应动态下发。

## 安装

### Unity Package Manager（UPM）

在Unity编辑器中打开**Window -> Package Manager -> + -> Add package from git URL...**，通过HTTPS依次添加两个包：

```text
https://github.com/livekit/client-sdk-unity.git
https://github.com/OneSay-AI/onesay-unity-sdk.git#v0.2.1
```

或直接将依赖写入Unity项目的`Packages/manifest.json`：

```json
{
  "dependencies": {
    "io.livekit.livekit-sdk": "https://github.com/livekit/client-sdk-unity.git",
    "com.onesay.sdk": "https://github.com/OneSay-AI/onesay-unity-sdk.git#v0.2.1"
  }
}
```

### 独立`.NET 8`编译与自验证

```bash
dotnet build dotnet/OneSay.Sdk.Tests/OneSay.Sdk.Tests.csproj -warnaserror
dotnet run --no-build --project dotnet/OneSay.Sdk.Tests/OneSay.Sdk.Tests.csproj
```

## 快速入门

### 使用未修改上游`LiveKit.Room`加入访客AI Agent通话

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

// 直接将加入前凭据交给标准LiveKit.Room.Connect，不套外层WebRTC超时。
await OneSayLiveKitBridge.ConnectAsync(room, tokenSource, consentStateMachine: consentState);

// 挂断时同步断开标准Room并清零内存中的席位密钥：
room.Disconnect();
tokenSource.ClearSecrets();
```

### 硬件伴侣二维码配对（RFC 8628）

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

关键说明：

- **默认环境：** 省略`environment`（或传入`OneSayEnvironment.Production`）默认连接`https://api.onesay.com`。连接其他地域节点时传入`OneSayEnvironment.Custom(url)`。
- **仅使用短期客户端Token：** Unity构建产物中绝不能嵌入`osp_*`服务端API密钥。`OneSayControlClient`在构造时和每次`tokenProvider`回调时均强制拒绝`osp_*`。
- **服务端权威校验JWT过期：** SDK不在本地拿系统时钟比对JWT `exp`，避免时钟偏差导致误拒。
- **音频控制权：** 切勿直接调用`AudioSettings.Reset()`或修改原生系统音频单例，原生音频路由由上游LiveKit FFI统一负责。

包含`VoiceAgentController`、访客内容同意、E2EE媒体密钥与断线后诊断的完整说明请阅读[快速入门](docs/QUICKSTART.zh-CN.md)。

## 示例

| 示例 | 说明 |
| --- | --- |
| [`Samples~/VoiceAgentStarter/VoiceAgentController.cs`](Samples~/VoiceAgentStarter/VoiceAgentController.cs) | 完整Unity `MonoBehaviour`样板，组合`OneSayTokenSource`、标准`LiveKit.Room`、`OneSayConsentBridge`、挂断密钥清零及RFC 8628硬件伴侣二维码配对 |

## 文档

- [快速入门：在Unity C#中接入AI Agent通话与硬件配对](docs/QUICKSTART.zh-CN.md)
- [Voice Agent Unity示例脚本（英文）](Samples~/VoiceAgentStarter/VoiceAgentController.cs)
- [OneSay开发者文档与API参考](https://developers.onesay.com/zh-CN/)
- [更新日志](CHANGELOG.zh-CN.md)

## 安全

请假定客户端代码、游戏二进制、协议及离开受信任服务器后的连接材料均可被不受信任的客户端观察和复现。客户端内的检查不授予任何权限，所有鉴权、用户同意、委托与额度检查均由OneSay服务端统一执行。

切勿在分发的Unity构建中嵌入`osp_*`服务端API密钥，也不要在日志中输出真实凭据、join secret或rejoin secret。

报告安全漏洞请见[SECURITY.zh-CN.md](SECURITY.zh-CN.md)。

## 参与贡献

请见[CONTRIBUTING.zh-CN.md](CONTRIBUTING.zh-CN.md)。

## 联系方式

- SDK咨询：`sdk@onesay.com`
- 安全报告：`security@onesay.com`（见[SECURITY.zh-CN.md](SECURITY.zh-CN.md)）

## 许可证

OneSay自身源代码采用Apache License 2.0，详见[LICENSE](LICENSE)与[NOTICE](NOTICE)。

第三方软件包保留各自许可证（包括`livekit/client-sdk-unity`），列于[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
