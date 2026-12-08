# Third-party notices

This SDK's own source is licensed under Apache-2.0; see `LICENSE`. Its core Control API and RTC state-machine layers (`OneSay.Sdk.Control` and `OneSay.Sdk.Rtc`) compile with zero external NuGet dependencies on `.NET 8+` and Unity 6+ (`.NET` CoreCLR), and include no vendored third-party source code. On Unity 2022.3 LTS (`.NET Standard 2.1`), apps additionally supply `System.Text.Json` (for example via NuGetForUnity or managed DLLs in `Assets/Plugins/`). When you install the upstream LiveKit Unity UPM package for live WebRTC room connections, Unity Package Manager resolves the upstream package below under its own license. Applications that bundle or distribute it must keep its notices.

| Package | UPM Identifier | License | Source |
| --- | --- | --- | --- |
| LiveKit Unity SDK (`livekit/client-sdk-unity`, optional UPM peer package) | `io.livekit.livekit-sdk` | Apache-2.0 | https://github.com/livekit/client-sdk-unity |

`io.livekit.livekit-sdk` brings in its own native `livekit-ffi` runtime binaries and transitive dependencies according to its upstream packaging metadata. Read the upstream repository's `LICENSE` and `NOTICE` files for full transitive license terms.
