# Meeting hold

Keeps a visible game window from opening over the owner's screen during a meeting. It is a pre-launch hold hook for
`probes/visible-check/Invoke-VisibleCheck.ps1`.

`Test-MeetingHold.ps1` asks Claude Code headless (`claude -p`) whether a meeting is in progress or starts within 15
minutes (`-WindowMinutes`), using only the list-events tools of the claude.ai Google Calendar and Notion Calendar
connectors.

| Exit | Meaning | Launch |
|---|---|---|
| 0 | clear, or a Hidden run (no window, calendar not asked) | goes on |
| 3 | meeting now or soon | refused |
| 4 | could not check: no claude, no calendar tool, a tool error, a timeout (50 s), unreadable answer | refused |

It prints one line, such as `{"busy":true,"until":"2027-01-05T14:30:00+01:00","reason":"meeting until 14:30"}`. No event
titles or names are printed or written, and the headless session is not saved. The calendar contents do go to Claude, as in
any Claude session that reads the calendar.

## Turn it on

Needs `claude` on PATH, signed in to a claude.ai account with a calendar connector connected.

```powershell
pwsh scripts/prelaunch-hold/Test-MeetingHold.ps1             # try it: one verdict line
pwsh scripts/prelaunch-hold/Test-MeetingHold.ps1 -Install    # copies it to ~\.if-prelaunch-hold.ps1
```

`-Install` does not replace a different hold script unless `-Force` is given. Run it again after the script changes.
To turn the hold off, delete `~\.if-prelaunch-hold.ps1`. For one launch, pass `-PrelaunchHold ''` to the driver.

The hold applies to every visible launch, including an OwnerPlay session you start yourself. To also be warned about a
meeting that comes up during a run, add `-HoldPollMinutes 10` to the driver.

## Tests

`tests/scripts/Test-MeetingHold.ps1` uses a fake claude (`-ClaudePath`, or `IF_MEETING_HOLD_CLAUDE`): no calendar, no
network, no game.
