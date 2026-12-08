# 7Pi Android App: Feature Plan

The app is mainly for chat. It also adds work allotment, review of shipment tasks, and email (personal mailbox plus
project emails, like the web dashboard's My Emails).

It sits on two existing backends. The app never connects to MySQL, IMAP or the file share directly.

| Backend | Code | What the app uses it for | Login token |
|---|---|---|---|
| **7Pi Chat service** | `D:\Projects\SevenPiDashboard\SevenPi.ChatService` | Chat (REST + SignalR `/hubs/chat`) | `POST /api/auth/login` → `Authorization: Bearer` |
| **7Pi web dashboard** | `C:\Users\user\source\repos\7PiDashboard\7PiDashboard` (ASP.NET, React `ClientApp`) | My Emails, project mail, tasks, calendar, work log approvals, to-dos, notifications | `POST /dash/api/Auth/login` → `sessionToken`, sent as `Authorization: Bearer` (30 days) |

Both check the same `aes_datastore.empdb` username/password, so the app asks once and signs in to both in the background.

## 1. What already exists

### Desktop dashboard (WPF, this repo)
Login, Today summary, my allotted shipments, Start Work hour timers, End of Day (Complete / Postpone), shipment
calendar, assign Modeler/Editor/Checker, create/edit shipment, project management, project email folders,
reports, progress-report reminders, and chat. All of it except chat runs SQL directly against MySQL, so none of it
can be reused by a phone.

### Web dashboard (7PiDashboard) — the API the app will mostly use
| Area | Endpoints (selection) |
|---|---|
| **My Emails** (hMailServer over IMAP/SMTP) | `api/my-emails/account`, `folders` (+create/rename/delete), `messages?…`, `messages/{uid}`, `/thread`, `/attachments/{i}` (+`/preview`), `messages/flags`, `/move`, `/delete`, `send`, `drafts`, `contacts`, `unread`, `quota`, `settings`, `out-of-office`, `messages/{uid}/invite`, `archive…` (+restore) |
| **Project mail** | `api/my-emails/project-mail`, `project-mail/{projectId}/messages`, `/{file}`, `/attachments/{i}`, `/move` |
| **Email → work** | `messages/{uid}/file-to-project`, `messages/{uid}/todo` |
| **Shipments / calendar** | `api/Calendar/shipments`, `/counts`; `api/Dashboard/shipment-calendar`, `create-shipment`, `shipments/{id}/complete` |
| **Work allotment** | `api/tasks/assigned-names`, `assign`, `assign-all` |
| **Work log + review** | `api/WorkLog/my-allotments/{userId}`, `available-shipments`, `monthly`, `add`, `approval-summary/{teamCode}`, `approval-items/{teamCode}`, `approval/approve-normal`, `approval/decision` |
| **To-do** | `api/todo/lists`, `items` |
| **Projects** | `api/project-status/*`, `project-management/overview`, `project-team/{id}`, progress reminders |
| **Notifications** | `api/Notification`, `{id}/read`; SignalR `/notificationHub` → `ReceiveNotification` (new mail already pushes here) |

So the **review flow already exists** on the web (work log approvals by team) and does not need a new schema.

## 2. Server work for the app (done in code, not deployed yet)

Changes are in the web dashboard (`C:\Users\user\source\repos\7PiDashboard`; the previous source is backed up in
`backup\pre-mobile-security-20261208\source.tgz`) and in this repo (chat service, desktop dashboard, nginx).

1. **Every web API call needs a session.** `DashboardSessionFilter` is now a global filter. Only login, logout,
   change-password and the interview-candidate endpoints (questions, register, submit answers) are open.
   The session is read from `X-SevenPi-Session-Token` (web site), `Authorization: Bearer` (mobile app), or, for GET
   only, an HttpOnly cookie set at sign-in (image tags, download links). Disabled employees (`emp_status` not `Y`)
   are refused at sign-in, and their sessions stop working within a minute.
2. **User and team values in requests are checked against the session** (`Services/DashboardAccess.cs`,
   `Services/AccessAttributes.cs`). This covers the work log, to-dos, notifications, KPI/workload, cadre, training,
   the personal action inbox and invoice reminders. You can act for yourself; the lead of your team (rank 1, e.g. `T1`
   for team T) can act for team members; an admin (`B1`) can act for anyone. Timesheet approvals need the lead of
   that team, and the approver's name comes from the session. Shipment complete/delete and Office Administration
   (B1/B2) also use the session instead of names sent by the browser.
3. **Passwords.** The web dashboard, chat service and desktop dashboard all accept hashed passwords
   (`EmployeePasswords`: PBKDF2-SHA256, 600k iterations) as well as today's plain text. Nothing is hashed until
   `Passwords:StoreHashed` is turned on (see rollout). Web sign-in now locks out after repeated failures (8 per name,
   30 per address, in 15 minutes) and no longer returns database error text.
4. **`chat.7pi.in/dash/`** publishes only the web API routes the app uses → `http://10.10.1.153:5000`, with a sign-in
   rate limit. The rest of `/dash/` returns 404. Files: `scripts/nginx/chat.7pi.in.conf` and `scripts/nginx/sevenpi-dash-proxy.conf`.
5. **Push notifications (FCM, data-only).** Phones register at `POST /api/chat/devices` (chat) and
   `POST /dash/api/mobile/devices` (web). Pushes go out for chat messages, new Inbox mail (when the user's new-mail
   notifications are on), dashboard notifications, task assignment and timesheet decisions. Push stays off until
   a Firebase service-account file is configured.

### Rollout order
1. Deploy the **web API and the React site together**, because the site now sends the session on every call.
   Anyone whose browser signed in before My Emails existed is sent to the sign-in page once.
2. Deploy the **chat service** and publish the **desktop dashboard** update (it accepts hashed passwords).
3. On 10.10.1.156: copy `sevenpi-dash-proxy.conf` to `/etc/nginx/snippets/`, update the site file, run `sudo nginx -t`,
   then reload. On 10.10.1.153: allow TCP 5000 from 10.10.1.156 in Windows Firewall.
4. Firebase: create the project and the Android app and download a service-account JSON. Then set
   `Push:ServiceAccountFile` in the web `appsettings.json` and reinstall the chat service with `-FcmServiceAccountFile`.
5. Turn on hashing only after every desktop PC has the update **and** you've confirmed the old Node service on
   10.10.1.75:3001 doesn't read `emp_password`. Then set `"Passwords": { "StoreHashed": true }` in the web
   `appsettings.json`. Each password is hashed at that person's next sign-in or password change.

### Settings (web `appsettings.json`, all optional)
| Setting | Default | Meaning |
|---|---|---|
| `Access:AdminTeamPositions` | `["B1"]` | May act for anyone and approve any team |
| `Access:LeadRanks` | `["1"]` | Ranks that lead their team |
| `Access:AssignerTeamPositions` | `[]` (anyone signed in) | Who may assign shipment work |
| `Passwords:StoreHashed` | `false` | Store new/changed passwords hashed and upgrade at sign-in |
| `Push:ServiceAccountFile` | empty (push off) | Firebase service-account JSON |
| `Network:TrustedProxies` | `["10.10.1.156"]` | Proxies allowed to report the visitor's address |

### Still open
- Some endpoints now need a session but still take a user name from the request to decide *which* data they touch:
  shipment checklist assignments (`ProjectStatusController`), training note/quiz submit, Monday meeting submit, and
  project-management team members. The app doesn't use them; fix them before publishing them.
- Interview admin, presenter and results pages now need a signed-in browser.
- Database passwords are hard-coded in `WorkLogController.cs` (move them to configuration).
- Swagger (`/swagger`) stays on because a deploy script uses it as a health check. It isn't published on chat.7pi.in.

## 3. App features

### Phase 1: Chat (MVP, works against today's ChatService)
- One login screen → signs in to both backends; tokens kept in Android Keystore; optional biometric unlock
- Conversation list: unread counts, last message, search; 1:1 and group chats; groups from AD Messenger groups
- Live over SignalR: typing, delivered/read ticks, edit, presence (online/away/offline), buzz
- Attachments: camera, gallery, files; image preview/download; emoji, links
- Push notifications; offline cache (Room) with a send queue that retries

### Phase 2: Email (My Emails, same as the web screenshot)
- **Folder drawer:** Inbox, Drafts, Sent Items, Junk Email, Deleted Items, user folders (e.g. `3297`) with unread counts;
  **Project Emails** section with project folders and counts; Archive view. (Admin "Mailboxes" stays on the web.)
- **List:** sender, subject, time, preview, unread dot, attachment clip, search, filter, group conversations (`/thread`),
  multi-select, pull-to-refresh, paging
- **Reader:** HTML body with remote images off until tapped (`showImages`), attachments open/preview, calendar invite
  Accept/Decline
- **Actions:** mark read/unread, move, delete, archive/restore, **file to project**, **create to-do from email**;
  compose / reply / reply-all / forward with signature, address autocomplete (`contacts`), drafts
- First-time mailbox setup / forced password change (`account`, `account/connect`, `change-password`)
- New-mail push (the server already detects new mail in `MyEmailsNewMailWorker`)

### Phase 3: My work (all staff)
- **Today:** my allotted shipments for today and overdue ones, my to-dos, progress-report reminders, notifications
- **My tasks:** project, shipment, type/element/stage, role, due date, status; filter today / week / overdue
- Task detail: hours budget, who else is assigned, linked project emails
- Log hours against a shipment (work log `add`) and see my approval status; mark shipment complete
- "Discuss" button: opens a chat for that shipment

### Phase 4: Allotment and review (leads / managers, server role-checked)
- **Shipment calendar / board** by date and team, with status colours and counts
- **Assign work:** pick a shipment → Modeler / Editor / Checker → users (`api/tasks/assign`); the assignee gets a push
- **Review queue:** team approval items → approve or reject with a comment (`approval/decision`)
- Team status: who's online/working, today's hours
- Project overview and team per project (read-only on the phone)

### Keep desktop / web only
Hour timers tied to the office PC, Snip & Sketch, shipment closure uploads, project commercial / invoices,
mailbox admin, email rules, interviews, office admin, full reports.

## 4. Decisions needed
1. **Who may assign work** (`Access:AssignerTeamPositions`). Today anyone signed in can.
2. **When to turn on hashed passwords** (rollout step 5).

## 5. Tech
- **Android:** Kotlin + Jetpack Compose, Retrofit/OkHttp, Microsoft SignalR Java client (both hubs), Room, WorkManager, FCM,
  WebView with JavaScript off for the email body
- **Servers:** both, behind `https://chat.7pi.in:8443` (chat at `/`, web API at `/dash/`)
- Distribution: Play Console internal track or managed Google Play
