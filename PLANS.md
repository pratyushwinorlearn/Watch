# WATCH implementation milestones

| Milestone | Deliverable and validation |
| --- | --- |
| Foundation | WPF, SQLite, DPAPI, bounded scheduler, source adapters, advanced editor, desktop and phone delivery |
| Quick creation | Register the selection shortcut, draw a region or pick a window, show an adjacent toolbar, and start a watch from defaults |
| Source resolution | Resolve the original window and relative coordinates, prefer Windows accessibility or File Explorer folder metadata, and use bounded local OCR or visual comparison as fallback |
| Conditions | Parse supported optional instructions locally, debounce meaningful changes, retain the previous distinct value, and report what WATCH observed |
| Daily management | Put start, open, pause and stop actions on the island, expose advanced configuration in the dashboard, and configure phone alert defaults once |
| Verification | Exercise Windows Terminal, a local browser page, foreground switching, multiple watches, persistence, and mocked phone transport |
| Distribution | Build a self-contained Windows x64 release, verify its hashes and launch after extracting the portable ZIP |

