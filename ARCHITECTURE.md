# WATCH architecture

WATCH uses C# and WPF on .NET 10. WPF provides a single desktop UI stack, direct HWND interop, Windows accessibility and access to the existing SDK. WinUI 3 adds Windows App SDK deployment requirements. Tauri adds Rust and a WebView surface with separate overlay interop, while Electron adds a bundled Chromium runtime.

The desktop process hosts a bounded monitoring scheduler, adapters, a condition evaluator, a SQLite store and a separate notification delivery loop. Source calls run away from the UI thread. A check commits its updated state, event and delivery queue together. The durable event record is a possible future integration boundary for FLOW.

## Quick watches

The global hotkey opens a per-monitor selection surface. Win32 window metadata associates a region with a top-level window when the region fits it. A window-relative watch stores proportional coordinates and verifies the window identity again on every check. A region spanning windows stays fixed and verifies its original window footprint and display topology before sampling.

The resolver uses Shell Windows for whole File Explorer windows when an ordinary local directory can be resolved. The resulting watch uses the existing folder adapter and filesystem events. Other windows use a bounded UI Automation probe. It can read controls in some background windows and identify supported browser address bars. WATCH uses that address to identify the page and offer Open. Selected browser regions are sampled through accessibility or visible pixels. The separate advanced website adapter still supports HTTP and CSS selectors.

When accessibility cannot supply the selected value, the quick adapter samples only the selected rectangle, with a capped bitmap size, OCR and a small perceptual fingerprint. WATCH rejects minimized targets, covered pixel capture and detectable protected input. It adds a bounded backoff while content is unavailable. Rebinding after restart requires a unique window with matching process, class and original title when the original handle no longer exists.

Quick Watch interpretation and change detection run locally in Watch.Core. A stable baseline, normalized text, targeted state transitions and cooldown reduce repeated alerts. Fixed-region watches and window-bound pixel capture require visible content. Visual watches store short text observations and fingerprints in SQLite. Bitmaps stay in memory during checks.

The island and contextual toolbar use Desktop Acrylic through DWM on supported Windows builds, with a solid fallback. Notification settings supply defaults for new watches. Integrations use credentials stored in a separate per-user directory and protected by Windows DPAPI.

References are available from the [DWM material documentation](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/ne-dwmapi-dwm_systembackdrop_type), [GitHub workflow API](https://docs.github.com/en/rest/actions/workflow-runs), [ntfy publishing API](https://docs.ntfy.sh/publish/) and [Telegram Bot API](https://core.telegram.org/bots/api#sendmessage).

The [UI Automation tree documentation](https://learn.microsoft.com/en-us/dotnet/framework/ui-automation/ui-automation-tree-overview) and [Shell Windows reference](https://learn.microsoft.com/en-us/windows/win32/shell/shell-windows) describe the Windows interfaces used for source resolution.

