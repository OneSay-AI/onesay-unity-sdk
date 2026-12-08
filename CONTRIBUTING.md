# Contributing

[English](CONTRIBUTING.md) | [简体中文](CONTRIBUTING.zh-CN.md)

Issues are welcome. During the preview:

- **Issues:** include the steps to reproduce, the SDK version, your Unity Editor / `.NET` SDK version, target platform (Windows, macOS, Linux, iOS, Android, or XR), and the `OneSayException` error code.
- **Pull requests to the SDK core are not merged during 0.x.** Describe the problem or need in an issue; OneSay implements it and ships it in a later release.
- **Keep upstream LiveKit unmodified.** `OneSay.Sdk.LiveKit` composes stock `livekit/client-sdk-unity` (`io.livekit.livekit-sdk`) directly without wrapping `LiveKit.Room` and without mutating Unity `AudioSettings` or native OS audio singletons.
- **Sign your commits.** Any contribution must carry the Developer Certificate of Origin, with `git commit -s`, stating that you have the right to submit it. Contributions are under the Apache License 2.0.
- **Never attach credentials or tokens** to an issue or a log. Report a security problem privately, as [SECURITY.md](SECURITY.md) says.
