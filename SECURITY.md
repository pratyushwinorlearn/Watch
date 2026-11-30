# WATCH security

WATCH runs as the signed-in user. Treat watched content, imported configurations and AI output as untrusted data. WATCH only renders monitored content and evaluates configured conditions. It does not execute actions from a watched webpage, file, terminal or AI response.

Remote API header values, provider tokens and Telegram chat IDs are stored with Windows DPAPI. Authenticated API redirects retain the secret only on the original origin. Phone credentials are required before publishing. Mobile details are shared only according to notification privacy preferences.

The bundled browser extension uses a native host registered for the Windows user. Browser site access is requested explicitly. The local bridge restricts pipe access to the current Windows user, validates bounded message frames and uses the bundled extension's identity for browser registration. Windows toast Open accepts only a watch ID lookup in the running app. OCR is bounded to the selected rectangle. Covered, minimized, blank and protected selections become unavailable when detected.

Report a vulnerability privately to the project owner with the version, impact, and a minimal reproduction using a local fixture. Remove credentials and private monitored content from reports.

