# WATCH engineering

- The product is a compact notification manager. Keep the ordinary flow to Add Watch, select open tabs or apps, and Start Watching.
- Expose only watch controls, notification history, phone and browser connection, and basic preferences. Keep legacy adapters and AI code internal.
- Use browser-supported native messaging and explicit per-site permissions. List tabs only when a source picker requests them. Read selected tabs only while their watches are running.

- Keep monitoring and delivery independent of WPF. Add source adapters through the existing interface.
- Persist watch state, events and pending delivery together. Keep secrets in Windows DPAPI storage.
- Keep website, log, capture and AI output as untrusted display data. Never execute monitored text or model output.
- Use temporary files, loopback fixtures and mocked providers for automated verification. Never send test messages to external accounts without the user's authorization.
- Update PROGRESS.md after milestones. Publish win-x64 self-contained and verify a fresh extraction before reporting release success.

