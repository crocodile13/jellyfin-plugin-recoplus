# Security

## Reporting a vulnerability

Please don't open a public issue for a security problem. Report it privately instead: on this repository, go to
**Security → Report a vulnerability** (GitHub's private vulnerability reporting). Only I can see the report. I'll answer
there, and I'll credit you in the release notes if you want.

Useful in a report: the Reco+ and Jellyfin versions, what an attacker needs to start with (no account, a normal user
account, an administrator, control of the Seerr server…), and what they can reach.

## Supported versions

Only the latest Reco+ version gets security fixes. A fix ships as a new version, and Jellyfin's "Update Plugins" task
installs it automatically.

## What Reco+ does to stay safe

- Settings and administration routes need a Jellyfin administrator; a user only reads and changes their own data.
- The Seerr API key and the webhook token live in a separate file readable by the server only. They never appear in
  the settings, the logs or the API (only their last 4 characters), and are only sent to the address they were saved
  with. Redirects are never followed.
- Nothing from Seerr, TMDb or other plugins is inserted into a page as HTML.
- Every change is checked by CodeQL, and by the integration tests on a real Jellyfin (rights, secrets, absurd values).
