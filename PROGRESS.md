# WATCH progress

## 0.4.1 compact appearance restored

- Restored opaque compact windows and the earlier Windows acrylic for the island and region toolbar. The shortcut launcher remains available in Settings.
- Checked the restored Windows UI and captured it for the README. The release build completed with zero warnings and errors, and all 66 tests passed.

## 0.4.0 glass interface and shortcut launcher

- Replaced the flat window surfaces with tinted, per-pixel transparency. Checked the compact window and Add Watch picker over a visible Windows test backdrop. The README screenshot shows the actual app with sample watches and notifications.
- Verified that Ctrl+Shift+W opened Add Watch from the freshly extracted ZIP with only the launcher running. A second press reopened the picker in the same WATCH process. The launcher was exercised in an isolated profile. Windows sign-in and the startup registry setting were left untouched during testing.
- The release build completed with zero warnings and errors. All 66 .NET tests passed, and both browser extension scripts passed Node syntax checks. The self-contained executable, portable ZIP and MSI matched their SHA-256 checksums. Removed the 0.1.0, 0.2.0 and 0.3.0 packages from `artifacts`.

## 0.3.0 compact notification manager

- Replaced the dashboard and Create Watch forms with the compact watch list, source picker, phone connection, settings and chronological history.
- Added a bundled Chromium extension, native host registration and same-user named pipe transport.
- Preserved the existing SQLite database, scheduler, source adapters, DPAPI and phone providers.
- Release build completed with zero warnings and errors. All 66 automated tests passed. The extension scripts passed Node syntax checks and the NuGet audit reported no known vulnerable packages from its configured sources.

## Live Windows verification

1. **Browser selection and alerts.** The compact window opened the Add Watch list with actual titles and Chrome icons. Selecting two tabs and pressing Start Watching created two watches. The first reads established baselines. Both inactive Chrome-for-Testing tabs generated island alerts when their text changed with Notepad in front. The unselected tab generated no alert. The fixture's hidden text and password input value were excluded from stored observations. Open returned to the exact Alpha tab.
2. **Terminal and phone.** The picker added the Windows Terminal window without a form. After skipping scrollbar accessibility labels and taking an OCR baseline, observable completion output generated a completion alert. Connect Phone saved mock credentials through the actual Windows UI. The new terminal watch inherited ntfy and published through a localhost fixture. The mock payload omitted the raw terminal output.
3. **History and restart.** The UI displayed both browser notification times with seconds in the machine's local timezone. The exact executable extracted from the final ZIP restored all three watches and their prior history. After reconnecting to the same browser session, it delivered another inactive-tab alert. Closing the test browser changed both tab watches to unavailable.
4. **Shortcut and ordinary creation.** The installed older WATCH held Ctrl+Shift+W. An alternate shortcut in the isolated profile opened the new picker from Notepad and preselected that foreground window. All ordinary creation paths in the new build use the picker or region selection. The old form is removed.
5. **Release integrity.** The win-x64 portable ZIP was extracted and launched. The ZIP includes the executable and bundled extension. The shipped manifest has no pregranted host permissions. The standalone executable, ZIP and MSI match `artifacts/SHA256SUMS.txt`.

## Remaining checks

- Install the bundled extension manually into a regular Chrome or Edge profile and exercise the browser's interactive site-access prompt. The live test used a fresh Chrome-for-Testing profile whose extension copy was granted only the loopback fixture site.
- Exercise Windows notification display and toast Open in a normal profile. The isolated UI profile verified island and local publishing only. The installer was built and hash-checked without installing over the existing WATCH.
- Use authorized credentials to test a real phone endpoint. Local ntfy was verified through the actual setup and scheduler. Telegram transport is covered by mocked tests.

