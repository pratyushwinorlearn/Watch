# Changelog

## 0.4.1

- Restored the compact UI with solid surfaces and native title bars.
- Kept the opt-in Ctrl+Shift+W launcher.

## 0.4.0

- Applied translucent glass and high-contrast controls to the compact window, picker, settings, history and island.
- Added an opt-in Windows launcher that opens Add Watch with Ctrl+Shift+W after WATCH exits.
- Refreshed the README screenshot and Windows quick-start instructions.

## 0.3.0

- Replaced the dashboard and technical editor with a compact window and a multi-select picker for open tabs and apps.
- Added a bundled Chrome and Edge extension with native messaging and per-site grants.
- Added a single phone setup flow. New watches inherit the enabled phone destination.
- Added event-linked delivery history, exact local detection times and individual history clearing.

## 0.2.0

- The primary shortcut opens a region and window picker. The adjacent toolbar starts a watch with defaults.
- Quick watches identify the source window, follow relative coordinates, and use Windows accessibility, local OCR or visual comparison as appropriate.
- Optional local instructions cover common visible conditions. Unsupported instructions offer an explicit fallback.
- The island starts watches and manages open, pause and stop actions. Detailed configuration remains under Advanced watch.
- Phone setup is shared across new watches, with a global delivery switch and optional per-watch overrides.
- Added automated tests for quick conditions, visual noise, local instruction matching and delivery defaults.

## 0.1.0

- Initial WPF monitoring app with SQLite persistence, an acrylic island, source adapters and desktop and mobile notifications.

