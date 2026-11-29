# WATCH progress

## 0.2.0 selection-first release

- The primary shortcut and New watch actions open the picker and adjacent Watch this toolbar. New watches infer a name, selected source, check cadence and notification destinations. Advanced watch creation remains available in the dashboard.
- The resolver uses window-relative coordinates and Windows accessibility where possible. It falls back to bounded OCR and perceptual comparison, detects covering windows, and uses native folder monitoring when an entire File Explorer window can be resolved to a local folder.
- Optional instructions run locally. The default ignores common visual noise, classifies observed terminal lines, coalesces updates, and slows down stable checks. The dashboard shows the current and last distinct values.
- The island shows real alerts and provides open, pause, resume, stop and stop-all actions. Phone destinations are configured once and applied to new watches when enabled.

## Verified on Windows 11 x64

- Release build completed with zero warnings and zero errors. All 61 automated tests passed. The NuGet audit reported no vulnerable packages from its configured sources.
- Ctrl+Shift+Alt+W opened the actual picker. A drag over Windows Terminal produced the contextual toolbar with the correct application name. Clicking Watch this with an empty instruction started OCR monitoring. Unchanged output stayed quiet. The fixture's completion text and a subsequent error each triggered an island event.
- A region in a Chrome page served from loopback used Windows accessibility. The page changed while Notepad was foreground and WATCH recorded the trigger and delivered it to the island. A covered OCR terminal became unavailable and generated no false trigger.
- The final portable ZIP was extracted to a new directory and its executable matched the published SHA-256. The extracted app restored both watches, monitored another Chrome update and preserved the previous text in the trigger. The final app was also used to dismiss an alert, expand the island, pause and resume Chrome, and stop both watches. Both stopped states persisted.
- A whole-window click selected the Chrome fixture and showed the toolbar. Escape dismissed it without creating a watch.
- The final portable executable used 5.97% of one logical core during a 12-second steady-state sample on a 16-logical-processor machine, with one accessibility watch and one blocked OCR watch. Working set was 350.7 MiB and private memory was 174.9 MiB. This describes the measured window and workload.
- Release artifacts are under `artifacts`. The 0.2.0 executable, portable ZIP and MSI match `SHA256SUMS.txt`. The executable is unsigned.

## Remaining verification

- Exercise physical mixed-DPI displays and window movement across monitors. Exercise the File Explorer resolver on representative local directories and Explorer tab arrangements.
- Run a normal-profile Windows toast activation smoke test and an MSI installation and uninstall test. The isolated UI profile verified island and sound delivery. An MSI build and checksum verification were completed.
- Verify real phone delivery only after the user supplies and authorizes an ntfy or Telegram destination. The provider protocol and errors were exercised with mocked HTTP.
- Accessibility coverage varies by application. Pixel fallback needs visible content. Terminal process exit codes and inactive browser tabs are outside the quick watch's visibility.

