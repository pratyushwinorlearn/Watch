# WATCH privacy

WATCH monitors content the user selects or sources the user configures. Quick watches use Windows accessibility or read a limited area of the screen. The watch list and island identify active monitoring. Use Stop all in the tray or island to stop it.

WATCH keeps its database under `%LOCALAPPDATA%\WATCH`. The database can contain names, file paths, window titles, selected text, numeric values, visual fingerprints and timestamps. Screen bitmaps used by WATCH stay in memory during checks. Authentication credentials are stored separately and encrypted with Windows DPAPI. Recognized protected input fields are skipped. A source may render sensitive text as ordinary content, so select only the content you intend to monitor.

WATCH has no telemetry. Configured website, API and GitHub watches contact their selected services. Phone notifications require user setup and a configured destination. AI drafts send the instruction entered by the user to the configured provider. Quick Watch interpretation runs locally.

History can be cleared from the dashboard. The previous and current observation remain attached to the watch until the watch is deleted or edited to reset its baseline. Exports may contain source paths, URLs and other watch configuration details. Review an export before sharing.

