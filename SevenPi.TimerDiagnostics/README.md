# 7Pi Timer Diagnostics

Standalone .NET Framework 4.8 WinForms probe for active-work timer issues.

## Run on an affected machine

1. Copy the complete `bin\Release\net48` folder to the machine.
2. Run `SevenPi.TimerDiagnostics.exe` as the same Windows user who runs 7Pi Dashboard. Do not run it as administrator unless the dashboard also runs as administrator.
3. Leave it open for at least 10 minutes and work normally.
4. If practical, lock and unlock Windows once and repeat the test through the usual remote-access path.
5. Click **Write snapshot**, then **Open log folder**.
6. Return the newest `timer-diagnostics-*.log` file.

The log is stored at `%LOCALAPPDATA%\SevenPi\TimerDiagnostics`.

## What it compares

- Independent monotonic stopwatch and WinForms UI heartbeat.
- Raw `GetLastInputInfo` tick.
- Correct wrap-safe idle time versus the legacy dashboard calculation.
- `GUID_CONSOLE_DISPLAY_STATE` versus `GUID_SESSION_DISPLAY_STATUS` events.
- Windows session ID, remote-session flag, lock/unlock events, monitor layout, and power source.
