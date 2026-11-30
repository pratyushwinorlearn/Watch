# WATCH

WATCH alerts you when something meaningful changes in a selected browser tab or Windows application.

![WATCH showing its translucent glass interface](docs/screenshots/watch-glass.jpg)

## Start watching

1. Run `Watch.exe` on Windows 11 x64.
2. Click **Add Watch** or press **Ctrl + Shift + W**. The shortcut selects the current source when WATCH can identify it.
3. Select one or more tabs or apps and click **Start Watching**. The first reading sets the baseline.

Use **Select screen region** in the picker for a specific area. The floating island shows running watches and briefly expands for alerts. Use the main window to open, pause or stop a watch and review notifications with local detection times and channel status.

In **Settings**, turn on **Keep shortcut available after Exit** to open Add Watch with **Ctrl + Shift + W** even after you quit WATCH from the tray. A small launcher runs in the background and starts at Windows sign-in. Monitoring starts when WATCH opens.

Glass follows the Windows transparency setting. You can also turn it off under **Settings → Advanced → Use glass effects**.

## Connect Chrome or Edge

1. Extract the full Windows ZIP. In WATCH, open **Settings → Connect Browser** and select **Register connection**.
2. In Chrome or Edge, open `chrome://extensions` or `edge://extensions`, turn on Developer mode, and select **Load unpacked**. Choose the `browser-extension` folder next to `Watch.exe`. The extension is bundled locally.
3. Select tabs in WATCH. When a site needs access, open the WATCH extension popup and choose **Allow** for that site.

The extension uses native messaging. It reads only tabs with running watches and site permission. Inactive tabs can be monitored while the browser still runs them. Closed, suspended, discarded and restricted tabs can become unavailable. After a browser restart, reselect tabs from the new session. The extension reads bounded main-frame text, so content in some iframes, canvas elements and custom page components may be inaccessible.

Register the connection again if you move the portable folder.

Desktop watches use Windows accessibility, selected pixels and local OCR as available. Pixel-based watches need the selected content visible. A terminal completion alert reflects readable output, such as “Build completed,” or a supported progress reading.

## Connect a phone

Choose **Connect Phone** in WATCH. Configure a private ntfy topic with its publishing token, or choose Telegram and enter the bot token and numeric chat ID. Select **Save and enable**, then **Send test**. The status reports the provider’s response. Check arrival separately on your phone.

New watches inherit the enabled destination. Source names and web links are optional. Detected text stays on the desktop by default. The PC must be running and the provider must be reachable.

## Release and development

Use the x64 portable ZIP from `artifacts`. The ZIP includes the .NET runtime and the browser extension. The executable and installer are unsigned. Exit an older WATCH instance before starting the new one so the global shortcut is available.

Watches and history are stored under `%LOCALAPPDATA%\WATCH`. Phone credentials use Windows DPAPI. See [Privacy](PRIVACY.md), [Architecture](ARCHITECTURE.md) and [Verification](PROGRESS.md).

```powershell
dotnet build -c Release
dotnet test -c Release
node --check browser-extension/worker.js
./scripts/package.ps1
```

