# 更新日志

[English](CHANGELOG.md) | [简体中文](CHANGELOG.zh-CN.md)

## 0.2.2（预览版）

### 修复

- **软件包带上了Unity的`.meta`文件**。包里的每个脚本、程序集定义和文件夹都需要`.meta`文件，而项目无法为从Git地址引入的包补上这些文件。0.2.1及更早版本一个都没有。现在Unity会读取的每个文件和文件夹都有`.meta`，GUID在各版本之间保持不变。如需使用0.2.1或更早版本，请克隆仓库，再在Unity中添加该文件夹（菜单项**Add package from disk...**），让Unity自己写入这些文件。
- **文档写明Unity需要另行安装`System.Text.Json`**。此前的文字说Unity 6已内置，实际上Unity 2022.3 LTS和Unity 6都不自带：请通过NuGetForUnity安装NuGet包，或以DLL方式引入。`.NET 8+`已内置。

### 变更

- **接口约定协议9和10**。`OneSaySpecMetadata.ServedContractProtocols`现为`[5, 6, 7, 8, 9, 10]`，`CurrentContractProtocol`为10。`DeviceSummary`新增可选属性`CallSetup`（`call_setup`）。目前已提供服务的接口约定协议都还不会返回`CallSetup`。
- **快速入门的用户同意示例改为由访客按下触发**。按一次只发一次请求；失败或没有收到答复时显示“未确认”，代码不重发。之前的示例会直接调用授予和撤回方法，如果你照抄过，请检查自己的代码。
- **.NET测试工程移到`dotnet~/`，README的图片移到`assets~/`**。Unity会忽略名称以`~`结尾的文件夹，因此不会把它们导入你的项目。如需构建测试工程，请使用新路径：`dotnet~/OneSay.Sdk.Tests/OneSay.Sdk.Tests.csproj`。

### 已知限制

- 此软件包使用.NET SDK构建和测试。Unity编辑器导入、IL2CPP构建和真机通话都没有运行过。

## 0.2.1（预览版）

### 变更

- **`OneSayMediaKeyController`取代`OneSayE2eeKeyPoller`**。媒体密钥在加入时读取一次（`RefreshAsync`，失败时加入流程直接失败），之后只在三种情况下重新读取：收到服务端轮换通知（主题为`onesay.e2ee.rotate`、可靠传输且没有发送方参与者的LiveKit数据包）、房间重连，或在加密错误、出现尚无密钥的发布者轨道后做有限次自愈。移除了15秒轮询循环、`Start`/`Stop`、轮询间隔、按计划激活发送方密钥以及HKDF重新派生选项（`DeriveHkdfSha256`）：上游LiveKit直接接收服务端下发的32字节密钥。`IOneSayMediaKeySink`保持不变。后台读取失败后按1、2、4、8、16秒的一次性延迟重试，仍然失败时只调用一次`failed`；已安装的密钥保留，通话不会被断开。
- **LiveKit媒体密钥接收器与事件桥接**。`OneSayLiveKitMediaKeySink`通过`Room.E2EEManager.KeyProvider.SetKey`安装密钥，并通过`FrameCryptor.SetKeyIndex`激活发送方密钥索引。`OneSayLiveKitMediaKeyBridge.Attach(room, controller)`把房间自身的`DataReceived`、`E2EeStateChanged`、`TrackSubscribed`、`LocalTrackPublished`、`Reconnected`和`Disconnected`事件转给控制器。
- **E2EE加入在连接之前被明确拒绝**。已发布的`io.livekit.livekit-sdk`（2.1.1、2.2.0）都无法按参与者安装密钥，因此设置了`RoomOptions.E2EE`或令牌来源请求`e2ee`时，`OneSayLiveKitBridge.ConnectAsync`会在发出准入请求之前抛出不可重试的`sdk.rtc_encryption`错误；不会创建准入，也不会调用`Room.Connect`。新增的`OneSayLiveKitE2ee.IsSupported`与`OneSayLiveKitE2ee.EnsureSupported()`为自行调用`room.Connect`的应用提供同一道检查；`OneSayLiveKitMediaKeySink`也同样直接拒绝、不调用上游，不再依赖上游`KeyProvider.SetKey`的失败。新增的`OneSayTokenSource.MediaEncryption`返回令牌来源请求的媒体加密方式。

### 修复

- **轮次模型响应的E2EE密钥**。从接口协议7开始，`getRTCMediaKeys`返回`key_model: "generation"`，并为发送方和每个接收方提供`current_key`。此前SDK对这类响应一个密钥也没有安装，却仍报告成功。现在会按`key_generation % 16`的密钥索引安装每个`current_key`，先安装接收方、最后安装本地发送方；轮次条目缺少可用的`current_key`时抛出`sdk.rtc_encryption`，不会在零密钥的情况下加入通话。接口协议5和6的纪元响应仍然支持。

## 0.2.0（预览版）

### 变更

- **设备模式默认使用Agent预设`call`**。`OneSayTokenSource.DefaultDeviceAgentProfile`现为`call`，即所在环境的实时AI Agent，也是OneSay提供的唯一Agent预设。之前的默认值`voice.realtime.v1`不是Agent预设，所以这类通话不会有Agent加入。对于其他预设，服务会在创建任何内容之前拒绝，返回404 `resource_not_found`（`details.resource`为`agent_profile`）。
- **生成的OpenAPI契约与模型更新至接口协议5–8**。重新生成`OneSayGeneratedSpec.cs`与`OneSayGeneratedModels.cs`，包含已提供服务的接口协议`{ 5, 6, 7, 8 }`、`getRTCMediaKeys`协议声明支持、已发布的Agent预设错误码与授权，以及基于轮次的`RtcMediaKeysResource`（`KeyModel`、`CurrentKey`、可空`Keys`与`ExpiresAt`）DTO更新。
- **E2EE密钥轮询器空安全处理与`0.2.0` UPM清单版本标记**。`OneSayE2eeKeyPoller`现可安全处理基于轮次的`RtcMediaKeysResource`响应中的可空`Keys`集合，导出的UPM `package.json`已标记`"version": "0.2.0"`。

## 0.1.0（预览版）

OneSay Unity SDK（UPM包`com.onesay.sdk`，`.NET 8` / C# 9.0）首个预览版本。0.x期间API可能调整。

### 新增

- **`OneSay.Sdk.Control`（C# 9.0 / `.NET` BCL，`.NET 8+`零NuGet依赖）：** 基于OpenAPI生成的确定性操作描述符与不可变DTO（`OneSay.Sdk.Control.Generated`）、`OneSayControlClient`（在构造时与每次`tokenProvider`回调时拒绝`osp_*`服务端密钥和嵌入空白）、有界流式`OneSayHttpClientTransport`（Control `1 MiB` / RTC与访客`64 KiB`上限、`AllowAutoRedirect = false`、仅允许`http`/`https`、读体取消无死锁）、`OneSayCanonicalJson`、`OneSayConsentDigest`、`OneSayAuthorityRevision`、`OneSayIdempotency`、带RFC 9110 `Retry-After`解析的结构化`OneSayException`，以及RFC 8628硬件伴侣配对工具（`OneSayHardwarePairing.ParsePairingQrUrl`、Crockford Base32规范化、零密钥响应守卫、`LookupDevicePairingAsync`、`ClaimDevicePairingAsync`、`ListMyDevicesAsync`）。
- **`OneSay.Sdk.Rtc`与`OneSay.Sdk.LiveKit`（LiveKit原生组合）：** `OneSayTokenSource`支持访客通话链接（可清零`byte[]` `rejoin_secret`轮换与防竞态`ClearSecrets()`）、已认证房间准入（HTTP 202 `<key>:ready-<n>`重试轮询、255字节预检与委托守卫）及设备发起通话（零`OneSay-Registry-Digest`）；独立`Runtime/LiveKit/OneSay.Sdk.LiveKit.asmdef`程序集与薄桥接`OneSayLiveKitBridge`在`#if ONESAY_LIVEKIT_UNITY`下直接连接未修改上游`LiveKit.Room`；单调`(state, epoch)`状态机`OneSayConsentStateMachine`与非侵入式`OneSayConsentBridge`（对称订阅`Connected`/`Reconnected`/`ParticipantAttributesChanged`，`Reconnecting`零副作用）；可选15秒`OneSayE2eeKeyPoller`（纯BCL RFC 5869 HKDF-SHA256、未来轮次预装及瞬态HTTP/429保活）；以及断线后`OneSayCallDiagnosis.FetchCallEndReasonAsync`。
- **Unity示例（`Samples~/VoiceAgentStarter/VoiceAgentController.cs`）：** 完整`MonoBehaviour`样板，组合`OneSayTokenSource`、标准`LiveKit.Room`、`OneSayConsentBridge`与RFC 8628硬件伴侣二维码配对。

### 已知限制

- 实时WebRTC媒体连接需要在Unity 2022.3 LTS+项目中安装上游[`livekit/client-sdk-unity`](https://github.com/livekit/client-sdk-unity)（`io.livekit.livekit-sdk`）。
- 在Unity中使用时，需通过NuGetForUnity或`Assets/Plugins/`下的DLL提供`System.Text.Json`；`.NET 8+`已内置。
- 核心包有意不包含非LiveKit旧版Task WebSocket二进制听写协议。
