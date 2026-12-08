# 安全

[English](SECURITY.md) | [简体中文](SECURITY.zh-CN.md)

## 报告漏洞

请私下发送到`security@onesay.com`，不要提交公开的issue。

请写明SDK版本、Unity Editor / `.NET` SDK版本与目标平台、复现步骤和影响。不要发送凭据、join secret或访问令牌。OneSay会在3个工作日内确认收到。

## 支持的版本

预览期间，安全修复只提供给最新发布的版本。

| 版本 | 安全修复 |
| --- | --- |
| 最新发布的版本 | 提供 |
| 更早的版本 | 不提供 |

## 本SDK的安全前提

- **客户端是公开的。** 分发的Unity构建产物或`.NET`客户端程序集中的任何内容都可能被检查和修改。所有授权、同意、委托与配额检查都在OneSay服务器端执行，对绕过本SDK的客户端也一样。
- **客户端代码中不放长期密钥。** 请由你自己的后端签发短期用户凭据，切勿在Unity客户端中嵌入`osp_*`服务端API密钥。`OneSayControlClient`会在构造时及每次`tokenProvider`回调中拒绝`osp_*`凭据。
- **挂断时清空通话凭据。** 通话结束时请调用`tokenSource.ClearSecrets()`（及`Dispose()`），并为下一次通话创建新的`OneSayTokenSource`与`LiveKit.Room`。
- **禁止自动重定向与Cookie。** 默认的`OneSayHttpClientTransport`拒绝HTTP 3xx重定向、强制响应体积上限（Control接口`1 MiB` / RTC与访客接口`64 KiB`）、仅允许`http`/`https`协议并关闭Cookie。
- **谨慎对待日志。** 不要记录令牌、join secret、rejoin secret、连接材料、媒体密钥或用户内容。

## 依赖

核心`OneSay.Sdk.Control`与`OneSay.Sdk.Rtc`命名空间仅依赖C# 9.0与标准`.NET` BCL（`.NET 8+`与Unity 6+已内置`System.Text.Json`，Unity 2022.3 LTS需通过NuGetForUnity或托管DLL引入`System.Text.Json`）。在Unity中使用实时WebRTC音视频时，应用直接安装未修改的上游[`livekit/client-sdk-unity`](https://github.com/livekit/client-sdk-unity)（`io.livekit.livekit-sdk`），列于[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。Unity项目的`Packages/packages-lock.json`记录构建时实际解析的包版本。如果你认为问题出在某个依赖中，请按上述方式告诉OneSay，也可以向其维护者报告。

## 你的责任

后端的凭据签发、本地令牌安全存储、Unity各平台麦克风权限配置（iOS `NSMicrophoneUsageDescription`、Android `RECORD_AUDIO`、桌面/XR权限）以及用户数据由你负责。
