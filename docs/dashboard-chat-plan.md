# 7Pi Dashboard Chat

## Product direction

Build an independent company chat for signed-in 7Pi Dashboard users. It does not connect to Spark or Openfire.

## First release

- Direct and group conversations.
- Employee directory and online status.
- Persistent message history, unread counts, and read receipts.
- Real-time message delivery and typing indicators.
- Dashboard notifications when a new message arrives.

## Deployment shape

- Add a C# WPF chat window to `SevenPi.Dashboard`.
- Run a separate ASP.NET Core service on `10.10.1.153`; clients connect to the service and never connect directly to the chat database.
- Use SignalR for live delivery and HTTP APIs for sign-in, conversation lists, history, and membership operations.
- Store chat conversations and messages in a dedicated MySQL database hosted on `.153`.
- Authenticate chat against the existing employee identity source from the service, then issue short-lived access tokens. Require HTTPS for credentials and tokens.
- Keep file sharing, message editing/deletion, reactions, and search as follow-on features after the first release is accepted.

## Deployment prerequisites

- MySQL chat schema and least-privilege service account on `.153` — complete.
- Employee directory connectivity over required TLS — complete.
- Self-signed HTTPS certificate and client fingerprint pin for the workgroup host — complete for the pilot.
- Windows service, DPAPI secrets, and local-subnet firewall rule — complete.

## MySQL host setup status — 2026-11-25

- Installed MySQL Community Server 8.4.13 LTS on `10.10.1.153` (Windows 10 Pro).
- `SevenPiChatMySQL` is configured for automatic startup under `NT AUTHORITY\NetworkService`.
- MySQL listens only on `127.0.0.1:3306`; its data directory is `D:\SevenPiChatData\ready` and the InnoDB buffer pool is capped at 256 MB.
- The `sevenpi_chat` database and `sevenpi_chat_app@127.0.0.1` account are provisioned. The account has chat-schema data and table-creation privileges only. Its generated password is in a machine-DPAPI encrypted file readable by `NetworkService`.
- The root password remains machine-encrypted in `C:\ProgramData\SevenPi\Chat\mysql-root.dpapi`.
- The chat service created its conversation, member, and message tables. HTTPS health returned 200 with `databaseReady=true`; a rejected login probe also confirmed the employee database responds.
- The employee connection is protected with machine DPAPI and the service forces TLS. The existing AES account has broad database privileges; the chat code only reads it, but replace it with a dedicated read-only account before broad rollout.
- `.153` uses a self-signed IP certificate, pinned by SHA-256 in the dashboard client. Windows service `SevenPiChatService` is running under `NetworkService` on port 5443; the firewall permits the local subnet.
- Dashboard release `2026.11.25.1917` is published to the shared `Current` update feed. It includes the chat login response fix and the **Open Messenger** tray menu item. Restart the dashboard client to load it.

## Existing dashboard integration point

The Messages entry now opens the independent authenticated chat window; the existing dashboard summary message panel remains separate.

## Rollout

1. Implement the service API, persistence schema, and deployment package — complete.
2. Implement the WPF chat experience and connect it to the service — complete and solution build succeeds.
3. Deploy the service to `.153` and publish dashboard build `2026.11.25.1917` — complete. Run a small pilot before enabling broadly — pending.
