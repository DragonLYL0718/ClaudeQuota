<p align="center">
  <img src="docs/icon.png" width="128" alt="Quota Rings icon">
</p>

<h1 align="center">Quota Rings</h1>

<p align="center">A desktop widget for macOS and Windows that shows the usage limits of your Claude and ChatGPT accounts as rings. Chinese name: 额度环.</p>

<table align="center">
  <tr>
    <th>macOS</th>
    <th>Windows</th>
  </tr>
  <tr>
    <td><img src="docs/macos/widget-large.png" width="344" alt="macOS large widget with four accounts"></td>
    <td><img src="docs/windows/widget-large.png" width="344" alt="Windows large widget with four accounts"></td>
  </tr>
</table>

## Platforms

The two versions are separate native apps with the same features and look. Each folder has its own README with requirements, build steps and details.

| Platform | Folder | Built with | Widgets | Build |
| --- | --- | --- | --- | --- |
| macOS 14+ | [`macos/`](macos/README.md) | SwiftUI, WidgetKit, WebKit | Desktop widgets from **Edit Widgets**, menu bar app | `cd macos && ./build.sh` |
| Windows 10 (2004)+ / 11 | [`windows/`](windows/README.md) | .NET 9, WPF, WebView2 | Floating widgets that dock to screen edges as a ball and can be merged, notification area icon | `cd windows; .\build.ps1 -Install` |

## Features

- **Claude and ChatGPT.** Claude accounts show the 5-hour and weekly limits from claude.ai. ChatGPT accounts show the Codex 5-hour and weekly limits from chatgpt.com.
- **One account or many** (up to eight), each logged in in its own isolated web profile so the logins never mix.
- **Small, medium and large layouts** for every account count, with pages when there are more accounts than fit.
- **Dual rings.** The outer ring is the 5-hour window and the inner ring the week.
- **Pace hint** that warns when you would run out before a window resets.
- **Per-model limits and extra usage** (large size, Claude), when your plan has them.
- **Readable at a glance.** Blue below 70%, orange from 70%, red and bold from 90%.
- **Refresh from the widget**, with failed updates keeping the last good numbers.
- **Chinese or English**, light and dark.

## Repository layout

| Path | Contents |
| --- | --- |
| `macos/` | macOS app, widget extension, tests and tools (XcodeGen project) |
| `windows/` | Windows app, platform-independent core library and tests (.NET solution) |
| `docs/` | App icon and README screenshots for each platform |
| `.github/workflows/ci.yml` | CI that builds and tests both platforms |

## Caveats

- The numbers come from claude.ai's and chatgpt.com's internal web APIs, which are not public and may change without notice.
- Logins are stored only on your computer. The apps talk to nothing except claude.ai and chatgpt.com.
- This is an independent project, not affiliated with or endorsed by Anthropic or OpenAI.

## Credits

The Windows version was contributed by [InkOfPluto](https://github.com/InkOfPluto).
