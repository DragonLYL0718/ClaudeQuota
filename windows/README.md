<p align="center">
  <img src="../docs/icon.png" width="128" alt="Quota Rings icon">
</p>

<h1 align="center">Quota Rings</h1>

<p align="center">A Windows desktop widget that shows the usage limits of your Claude and ChatGPT accounts as rings. Chinese name: 额度环.</p>

<p align="center">
  <img src="../docs/windows/widget-large.png" width="364" alt="Large widget with four accounts">
</p>
<p align="center">
  <img src="../docs/windows/widget-medium.png" width="364" alt="Medium widget with two accounts in dark mode">
  <img src="../docs/windows/widget-small.png" width="170" alt="Small widget with one account">
</p>
<p align="center">
  <img src="../docs/windows/ball-half-light.png" width="28" alt="Light ball docked at the right screen edge as a half circle">
  &nbsp;&nbsp;&nbsp;&nbsp;
  <img src="../docs/windows/ball-half-dark.png" width="28" alt="Dark ball docked at the right screen edge as a half circle">
</p>
<p align="center"><sub>Docked at a screen edge as a ball, light and dark</sub></p>

## Features

- **Claude and ChatGPT.** Claude accounts show the 5-hour and weekly limits from claude.ai. ChatGPT accounts show the Codex 5-hour and weekly limits from chatgpt.com. ChatGPT's chat message caps are not available from any endpoint, so they are not shown.
- **One account or many** (up to eight). Each account logs in in its own isolated WebView2 profile, so the logins never mix. Drag accounts in Settings to change their order.
- **Floating desktop widgets.** Small, medium and large widgets are borderless windows you can drag anywhere and keep on top. Open as many as you like, each with its own size, zoom (80–200%) and accounts. Their positions are remembered.
- **Floating ball that snaps to any edge.** Drop a widget right against, or past, any screen edge (left, right, top or bottom) and it tucks half out of sight as a ball with one round-capped ring per account, each in the account's own colour, its arc the account's tightest limit. Move the mouse over the half circle to open the widget beside it; it closes as soon as the mouse leaves. Dragging the half circle turns it into a whole ball: drop it away from the edges and it opens into a window there, or near an edge to tuck it in again. Elsewhere the widget drags as a normal window. Edges shared with another monitor don't snap. Right-click → **Snapping** switches to aligning the window with nearby edges, or turns snapping off.
- **Layouts for every count.** Each size lays itself out for the number of accounts it shows: one account gets a large ring with details, two sit side by side, and more become a grid (small), a row (medium) or a list (large). A page holds up to 4 accounts on small and medium and 6 on large.
- **Choose accounts per widget.** Right-click a widget → **Accounts** to show all accounts or a single AI. A single-AI widget's ball is that account's own: the outer ring is its 5-hour limit and the inner, lighter ring its week. With several accounts the ball has one ring per account, each its tightest limit.
- **Merge widgets.** Drag a widget, or a ball, onto another one: it turns see-through and the other shows a blue outline; drop it and the two merge into one showing both widgets' accounts, with a jelly wobble and a splash of droplets in the accounts' colours.
- **Pages.** When there are more accounts than fit, the widget splits them into even pages; click the widget to turn the page. A page dot turns orange or red when an account on that page is at 70% or 90%.
- **Refresh from the widget.** Every size has a title row with the update time and a **↻ Refresh** button. Click it to fetch new numbers right away: it turns blue and reads **Refreshing** until they arrive. Failed updates keep the last good numbers with a warning. The title reflects the oldest successful update among the displayed accounts, and data older than 20 minutes is marked as stale.
- **Dual rings.** The outer ring is the shorter window (5 hours) and the inner ring the longer one (the week). Accounts with only one window get a single ring.
- **Pace hint.** Projects the average rate so far in each window and warns when you would run out before it resets. Already exhausted limits take priority; failed, stale or missing data does not produce a forecast.
- **Per-model limits and extra usage** (large size, Claude), when your plan has them.
- **Readable at a glance.** Blue below 70%, orange from 70%, red and bold from 90%, with an icon at 90%. Widgets follow the Windows light or dark app mode.
- **Notification area icon.** Hover it for every account's numbers, click it to bring the widgets to the front, right-click for refresh, new widgets, settings and quit.
- **Chinese or English.** Pick the language in Settings, or follow the Windows display language.

## Requirements

- Windows 10 (version 2004) or Windows 11
- The Microsoft Edge WebView2 Runtime, which Windows 11 and current Windows 10 already include
- The .NET 9 SDK, to build

## Build and install

```powershell
.\build.ps1 -Install
```

The script runs the unit tests, publishes a self-contained single-file `QuotaRings.exe` to `build\publish`, then installs it to `%LOCALAPPDATA%\Programs\QuotaRings`, adds a **Quota Rings** Start menu shortcut and starts it. It stages the new copy before replacing the old one and puts the old one back if the replacement fails.

Use `.\build.ps1` alone to test and publish without installing, `-SkipTests` to skip the tests, and `-FrameworkDependent` for a much smaller exe that needs the .NET 9 Desktop Runtime. Run `dotnet test` for the unit tests only; they use temporary folders and never touch saved accounts. CI runs `build.ps1` on Windows and uploads the exe.

Run `QuotaRings.exe --render-previews <folder>` to render every size and account count, in both languages and themes, from sample data without reading saved accounts.

## Use

1. Open **Quota Rings**. Its settings window opens the first time, and a medium widget appears at the top right of the screen. Later, double-click the notification area icon, or open the app again, to get back to Settings.
2. Click **Add Account** and choose Claude or ChatGPT. Name the account, then click **Log In…** and sign in in the window that opens. It closes by itself once you are logged in.
3. Drag the widget where you want it. Right-click it to change its size, accounts, zoom or always-on-top, or use **New Small / Medium / Large** in Settings for more widgets.
4. Turn on **Open at login** so the numbers keep updating after a restart. The app then starts in the background with its widgets.

### Logging in with email

claude.ai emails a sign-in link, and your mail app opens it in the default browser rather than in the login window. Either:

- right-click the link in the email, copy it, paste it into the bar at the top of the login window and click **Open Link** (links wrapped by Gmail or Outlook redirects work too); or
- open the link in the browser, which then shows a verification code, and type that code into the login window.

### sessionKey fallback

If the built-in login page doesn't work for a Claude account, click **⋯** next to it and choose **Paste sessionKey…**, using the `sessionKey` cookie copied from a browser where you are logged in to claude.ai (Developer Tools → Application → Cookies).

## How it works

- The app keeps one WebView2 profile per account and reads the numbers from inside a hidden page on the service's own origin, so requests look like the logged-in website. For Claude it asks claude.ai for `/api/organizations/{org}/usage`, the same request the claude.ai settings page makes. For ChatGPT it takes the web session's access token and asks chatgpt.com for `/backend-api/wham/usage`, the endpoint the Codex CLI uses. Requests run as `fetch` calls inside the page through the DevTools protocol's `Runtime.evaluate`, which waits for the promise.
- It refreshes every 2–15 minutes, a few seconds after the PC wakes and when you click a widget's refresh button. Hidden pages are reused between refreshes, with at most three accounts fetching concurrently. Individual requests and complete refresh rounds have deadlines that do not wait for an unresponsive page; requests made during a refresh are merged, and results from an old login are discarded.
- Each service is one file in `src/QuotaRings.Core/Services/` behind a small `IServiceClient` interface, so adding another service doesn't touch the rest of the app. The core library has no Windows dependencies and is what the tests exercise.
- Settings live in `%APPDATA%\QuotaRings\settings.json` and the latest numbers in `snapshot.json` next to it, so widgets show the last numbers immediately at startup. Login profiles live in `%LOCALAPPDATA%\QuotaRings\WebView2`. Set `QUOTARINGS_HOME` to keep everything in one other folder instead.
- Settings are written atomically with a last-good backup. If the file can't be read, the original bytes are kept in a `settings.recovery-*.json` copy, readable accounts are recovered record by record, and Settings shows a recovery notice. Removing an account cancels its requests and deletes its login profile, retrying at the next start if the profile was busy.
- Settings → **Show seconds** controls countdowns and update times on all widgets. It defaults to on; widgets then redraw every second, otherwise every 30 seconds.
- **Open at login** adds the app to `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`. Only one copy runs at a time; opening it again shows the running copy's settings window.

## Project layout

| Path | Contents |
| --- | --- |
| `src/QuotaRings.Core/` | Platform-independent core: models, service clients and parsing, formatting, pace forecast, settings storage and the refresh model |
| `src/QuotaRings/` | WPF app: tray icon, settings and login windows, desktop widgets and their layouts |
| `src/QuotaRings/Web/` | WebView2 environment, per-account profiles and the hidden pages requests run from |
| `src/QuotaRings/Widget/` | Widget window, layouts per size and account count, and the preview renderer |
| `tests/QuotaRings.Tests/` | Unit tests for parsing, formatting, the forecast, settings recovery and the refresh model |
| `build.ps1` | Test, publish and install script |

## Caveats

- The numbers come from claude.ai's and chatgpt.com's internal web APIs, which are not public and may change without notice.
- Logins are stored only on this PC. The app talks to nothing except claude.ai and chatgpt.com (and the sign-in pages they send you to).
- This is an independent project, not affiliated with or endorsed by Anthropic or OpenAI.
