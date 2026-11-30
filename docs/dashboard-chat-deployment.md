# 7Pi Dashboard Chat Service Deployment

This guide packages the independent dashboard chat service and configures it on `10.10.1.153`. The service listens on HTTPS port `5443` by default. It talks to the chat database on local MySQL and to the existing `aes_datastore.empdb` employee directory; dashboard clients do not connect to either database.

## Build the service package

From a Windows machine with the .NET 9 SDK:

```powershell
.\scripts\Publish-SevenPiChatService.ps1
```

Copy the resulting `artifacts\SevenPiChatService` folder to `10.10.1.153`, for example `C:\Program Files\7Pi\ChatService`. The dashboard client is configured for `https://10.10.1.153:5443` by default. If a DNS name is used instead, set `SEVENPI_CHAT_SERVICE_URL` on client machines and issue the TLS certificate for that name.

## Create the MySQL schema and service account

Connect to the local MySQL instance on `.153` as an administrator and run these statements. Replace the password with a unique generated secret; do not commit it or pass it in a command line.

```sql
CREATE DATABASE sevenpi_chat
  CHARACTER SET utf8mb4
  COLLATE utf8mb4_0900_ai_ci;

CREATE USER 'sevenpi_chat_app'@'127.0.0.1' IDENTIFIED BY '<unique-generated-password>';
GRANT SELECT, INSERT, UPDATE, DELETE, CREATE, INDEX, REFERENCES
  ON sevenpi_chat.* TO 'sevenpi_chat_app'@'127.0.0.1';
```

On first service start, the service creates its three tables. It retries schema initialization while MySQL is unavailable. MySQL is expected to remain bound to loopback; do not open port `3306` to the LAN for this service.

## Protect service credentials

Run `scripts\Initialize-SevenPiChatSecrets.ps1` locally on `.153` from an elevated PowerShell prompt after the SQL account is created. It preserves the existing protected MySQL chat credential, prompts securely for the employee database connection string, writes machine-DPAPI encrypted files in `C:\ProgramData\SevenPi\Chat`, and grants read access to `NETWORK SERVICE`. The service requires TLS for this employee database connection. It only runs `SELECT` queries for authentication and directory lookup. This deployment reuses the dashboard AES account, whose database grant currently includes broader privileges; replace it with a dedicated read-only account before expanding beyond the pilot.

## TLS and Windows service

Run `scripts\New-SevenPiChatCertificate.ps1` elevated on `.153` to reuse or create a self-signed server certificate for `10.10.1.153`. This workgroup deployment uses that certificate. The dashboard client checks its SHA-256 fingerprint and still rejects hostname mismatch and expired certificates. The pin is in `ChatClientService.cs`; changing the server certificate requires updating that pin and publishing the dashboard client. Grant `NETWORK SERVICE` read access to the certificate's private key.

The service installer sets its certificate thumbprint and port in the Windows service environment. A custom organization certificate can replace the self-signed one later; the client URL and pin must match the certificate.

The chat service is installed at `C:\Program Files\7Pi\ChatService` on `.153`. The published self-contained package is staged at `C:\ProgramData\SevenPi\Chat\packages\2026.11.25`. Its Windows service runs under `NetworkService`; the firewall allows port `5443` from the local subnet. The installer script can be used for future package updates after review.

The server currently has PowerShell execution policy `Restricted`. Do not lower that machine policy to run an unsigned script. Use the approved signed deployment method or an authorized remoting script block after reviewing the commands.

For manual installation on another approved server, run `scripts\Install-SevenPiChatService.ps1` elevated after copying the package and creating the secrets:

```powershell
.\Install-SevenPiChatService.ps1 `
  -PackagePath 'C:\Program Files\7Pi\ChatService-Package' `
  -TlsThumbprint '<certificate-thumbprint>'
```

The installer copies the package, registers the service under `NETWORK SERVICE`, grants access to its certificate private key and protected credentials, and adds a Windows Firewall rule for TCP `5443` from the local subnet. Do not expose the service or MySQL to the internet.

From a workstation, `https://10.10.1.153:5443/health` returns `databaseReady=true`. The client validates the exact pinned certificate and rejects expiry or hostname mismatch. Then sign into the dashboard and open Messages. The chat service performs a separate HTTPS sign-in against the same employee username and password used by the dashboard.

Dashboard release `2026.11.25.1917` is now live in the shared update feed at `\\10.10.1.5\Softwares\applications\SevenPiDashboard\Current`. It includes the Messenger tray menu and the chat sign-in response fix. Restart the dashboard so its updater loads the release, then sign in and open Messages to begin the pilot.

## Rollback

Stop and remove the `SevenPiChatService` Windows service to disable chat. The dashboard remains usable; its Messages feature will report the unavailable service. Preserve the `sevenpi_chat` database when rolling back the service package.
