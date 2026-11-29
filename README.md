# WATCH

**Stop Checking. Start Watching.**

WATCH monitors a selected part of your Windows desktop and alerts you when something changes. It starts in the system tray with a floating island for everyday controls.

![WATCH compact island](docs/screenshots/island.jpg)

## Start a watch

1. Run `Watch.exe` on Windows 11 x64.
2. Press **Ctrl + Shift + Alt + W**. Drag over a region or click a window. Press **Esc** to cancel.
3. Click **Watch this**. WATCH names the watch and takes its first observation as the baseline.

![WATCH contextual toolbar in a Windows Terminal selection](docs/screenshots/watch-this.jpg)

Leave the instruction box empty to watch for meaningful changes. Supported instructions include:

| Instruction | What WATCH looks for |
| --- | --- |
| Tell me when this finishes | Recognizable completion text or 100% |
| Tell me when an error occurs | A visible error line |
| Tell me when this reaches 100% | A selected number or accessibility progress value |
| Tell me when “Results published” appears | The quoted text |
| Tell me when this product becomes available | Recognizable availability text |
| Tell me when this button becomes clickable | One button whose enabled state is exposed through Windows accessibility |
| Any change | Ordinary content changes with a lower visual threshold |

If WATCH can't translate an instruction, the toolbar offers meaningful-change monitoring as an explicit fallback.

Click the island to open, pause or stop an individual watch. Use **Stop all** in the island or tray to stop monitoring. Open the dashboard to see history, adjust preferences and use **All Watches → Advanced watch** for detailed configurations.

![WATCH notifying on a real terminal fixture](docs/screenshots/terminal-alert.jpg)

## What WATCH can read

| Selection | Automatic monitoring |
| --- | --- |
| Windows Terminal and supported consoles | Accessible output when the app exposes suitable text. Otherwise WATCH reads visible text with local OCR. It recognizes some completion and error messages and ignores common command prompt lines, clocks and cursor characters. |
| An active browser tab | Accessible text and controls when exposed. Other selections use visible pixels and OCR. WATCH can use a recognized address bar to identify the selected page and open it again. |
| A whole File Explorer window | When Windows exposes the matching local folder, WATCH monitors the folder for stable new files. Otherwise it watches the visible selection. |
| Other windows | Accessible controls or visible content, attached to the original window when possible. |
| A selection spanning unrelated windows | Fixed screen coordinates with checks for changes to the display and covering windows. |

Background checks work when a window keeps exposing the selected data through accessibility. OCR and pixel comparison need visible, unobscured content. Minimized windows, inactive browser tabs, protected surfaces and a locked desktop can make a selection unavailable. Terminal completion means text or progress that WATCH can observe. It does not infer the process exit code from pixels. Select a small result area for reliable OCR, especially with dense console output. Windows OCR requires a supported installed language.

The advanced editor retains file, folder, website, REST API, GitHub, system, process, log, training, and direct visual adapters. See the [training example](examples/training_metrics.py) for JSONL metrics. Optional OpenAI-compatible or Ollama drafts are configured in Integrations and used from the advanced editor. The quick flow uses local interpretation.

## Connect a phone

1. Open the dashboard and select **Settings → Connect phone**.
2. For ntfy, install ntfy on the phone, subscribe to an access-controlled topic, and enter the server, topic, and a publishing token in WATCH.
3. For Telegram, create a bot with BotFather, start the chat with the bot, and enter the bot token and numeric chat ID in WATCH.
4. Enable and save the destination, then use **Send test notification**. Check the phone separately to confirm arrival.
5. Use **Send WATCH alerts to my phone** in Settings to control phone delivery. New watches use enabled destinations automatically. The advanced editor provides per-watch overrides.

Watches and history are stored in `%LOCALAPPDATA%\WATCH`. DPAPI protects provider tokens for the signed-in Windows user. WATCH has no telemetry. Phone messages omit watch names, values and links by default. See [Privacy](PRIVACY.md).

## Install and build

Use the portable ZIP or current-user MSI in `artifacts`. The x64 distribution includes the .NET runtime. The MSI adds a Start menu entry and preserves user watch data on uninstall. The artifacts are unsigned, so Windows may show a reputation or publisher warning.

```powershell
dotnet build -c Release
dotnet test -c Release
./scripts/package.ps1
```

See [Architecture](ARCHITECTURE.md), [Progress](PROGRESS.md) and [Security](SECURITY.md).

