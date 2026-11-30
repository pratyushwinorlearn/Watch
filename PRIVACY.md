# WATCH privacy

WATCH monitors content the user selects or sources the user configures. Quick watches use Windows accessibility or read a limited area of the screen. The watch list and island identify active monitoring. Use Stop all in the tray or island to stop it.

The browser extension lists tab names and sanitized addresses when WATCH opens the source picker. It reads page text from selected running watches after the site's permission is granted. Browsing in private windows is excluded. WATCH removes URL queries and fragments from browser links and does not read browser form values.

WATCH keeps its database under `%LOCALAPPDATA%\WATCH`. The database can contain names, file paths, window titles, selected text, numeric values, visual fingerprints and timestamps. Screen bitmaps used by WATCH stay in memory during checks. Authentication credentials are stored separately and encrypted with Windows DPAPI. Recognized protected input fields are skipped. A source may render sensitive text as ordinary content, so select only the content you intend to monitor.

WATCH has no telemetry. Existing website, API and GitHub watches contact their selected services. Phone notifications require user setup and a configured destination. Quick Watch interpretation and browser change detection run locally.

History can be cleared from the History window or Settings. The previous and current observation remain attached to the watch until the watch is deleted or edited to reset its baseline. Exports may contain source paths, URLs and other watch configuration details. Review an export before sharing.

