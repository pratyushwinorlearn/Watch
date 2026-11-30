# WATCH architecture

WATCH uses C# and WPF, the existing bounded scheduler and a SQLite store. The compact window, source picker, island and history share persisted state. The scheduler commits the observation, detected event and outbox together. Notification history links delivery attempts to the original detection time. Legacy records remain readable.

## Source selection

The picker lists desktop windows with Win32 metadata and requests browser tab snapshots while open. A selected desktop window uses an existing adapter, Windows accessibility or window-relative OCR and image comparison. File Explorer can resolve a local directory to native filesystem monitoring. Legacy adapters and optional AI drafts are internal to the application.

The Manifest V3 extension lists browser tabs on request and samples explicitly selected tabs through the browser scripting API after an exact site grant. It checks the selected tab and its origin before injecting a bounded reader into the main frame. Extension session IDs survive worker restarts and change when the browser session ends. Browser sampling uses the same baseline and debounce engine as existing sources.

Browser/native-host messages use the Chrome/Edge native messaging format. The host forwards bounded frames to a named pipe limited to the signed-in Windows user. The registered host permits only the bundled extension ID. The extension polls selected tabs in response to desktop requests and leaves no persistent page scripts after a check. Browser tabs use the session ID, tab ID and origin as their source identity.

The windows and island use WPF per-pixel transparency with tinted glass surfaces. They use solid surfaces when transparency is disabled. The opt-in shortcut launcher registers the Add Watch key with Windows. It signals a running instance through a per-profile named event or launches WATCH directly. It does not initialize the monitoring engine. Phone destinations are opted in once and inherited by new watches. Windows DPAPI protects tokens and chat IDs. A Windows toast Open action passes a watch ID back to the running application.

See the [Chrome native messaging](https://developer.chrome.com/docs/extensions/develop/concepts/native-messaging), [Edge native messaging](https://learn.microsoft.com/en-us/microsoft-edge/extensions/developer-guide/native-messaging) and [Chrome optional permissions](https://developer.chrome.com/docs/extensions/reference/api/permissions) documentation.

