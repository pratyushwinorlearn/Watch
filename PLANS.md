# WATCH release plan

| Focus | Verification |
| --- | --- |
| Compact window | Launch WATCH and inspect the watch list, Add Watch, recent alerts and phone status. Confirm ordinary creation opens a source picker. |
| Browser tabs | Connect an isolated Chromium profile over native messaging, choose two actual tabs, and verify inactive DOM changes without collecting the control tab. |
| Terminal and apps | Choose a live terminal from the picker and verify a visible output change. Mark covered or unavailable sources accurately. |
| Delivery and history | Verify local timestamps, delivery attempts and persistence. Configure phone once against a local provider fixture and test inheritance. |
| Release | Run automated tests and inspect the real Windows UI, package the executable and extension, and launch a fresh portable extraction. |

Keep legacy adapters and AI internals available to stored watches. Keep their configuration out of ordinary creation and navigation.

