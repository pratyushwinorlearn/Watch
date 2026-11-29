# Changelog

## 0.2.0

- The primary shortcut opens a region and window picker. The adjacent toolbar starts a watch with defaults.
- Quick watches identify the source window, follow relative coordinates, and use Windows accessibility, local OCR or visual comparison as appropriate.
- Optional local instructions cover common visible conditions. Unsupported instructions offer an explicit fallback.
- The island starts watches and manages open, pause and stop actions. Detailed configuration remains under Advanced watch.
- Phone setup is shared across new watches, with a global delivery switch and optional per-watch overrides.
- Added automated tests for quick conditions, visual noise, local instruction matching and delivery defaults.

## 0.1.0

- Initial WPF monitoring app with SQLite persistence, an acrylic island, source adapters and desktop and mobile notifications.

