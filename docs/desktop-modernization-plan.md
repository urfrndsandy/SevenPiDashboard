# 7Pi Dashboard

This is the first desktop-exe replacement track for the legacy WinForms application.

## Direction

- WPF desktop executable on .NET 9.
- Modern welcome screen with login and daily work summary.
- Shipment workspace preview for calendar events, type, element, stage, and status.
- Project email and message panels ready for database-backed data.
- Message transport isolated behind `IMessageTransport` so the old TCP system can be replaced with SignalR, named pipes, gRPC, or another approved transport later.

## Not yet implemented

- MySQL reads and writes.
- Real authentication.
- Shipment create/modify workflows.
- Attachment handling.
- Production message server.
