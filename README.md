# Tracker

**Live: https://tracker.daxil.workers.dev**

Personal daily trackers in one app, starting with **Water** (protein, sleep and more later).
Built with **Blazor WebAssembly (standalone, .NET 10)**. Frontend only, with no backend, accounts or paid services.
All data stays in the browser's `localStorage`.

## Run locally

Requires the .NET 10 SDK.

```powershell
dotnet run --project src/Tracker --launch-profile http
```

Then open http://localhost:5044.

`dotnet watch --project src/Tracker` gives hot reload while editing.

## Deploy (Cloudflare Workers, free)

Live at **https://tracker.daxil.workers.dev** (a static-assets Worker).
Every push to `main` deploys automatically.

Cloudflare Workers project settings (Workers & Pages → Create → Import a repository):

| Setting | Value |
| --- | --- |
| Project name | `tracker` (must match `name` in [wrangler.jsonc](wrangler.jsonc)) |
| Build command | `bash build.sh` |
| Deploy command | `npx wrangler deploy` |

[build.sh](build.sh) installs the .NET SDK pinned in [global.json](global.json) and runs
`dotnet publish` into `output/`. [wrangler.jsonc](wrangler.jsonc) uploads `output/wwwroot`
as static assets, with single-page-app fallback so routes like `/settings` load `index.html`.
No secrets are needed.

Each build stamps the Git commit into the app and into `version.json`. Open tabs check that file
(every 2 minutes on a Web Worker timer, and whenever the tab is switched) and reload by themselves while
hidden, or show a "New version available" banner while in front
after a new deploy. Locally there's no `version.json`, so the banner never shows.

Run the tests with `dotnet test tests/Tracker.Tests`.

To check a production build locally:

```powershell
dotnet publish src/Tracker/Tracker.csproj -c Release -o output
```

## Feedback form (EmailJS)

The Feedback page sends messages with EmailJS's REST API, straight from the browser.
Set three IDs in [src/Tracker/wwwroot/appsettings.json](src/Tracker/wwwroot/appsettings.json):

```json
{ "Feedback": { "EmailJs": { "ServiceId": "service_…", "TemplateId": "template_…", "PublicKey": "…" } } }
```

These are public by design. The destination email address is set only in the EmailJS template.
If any ID is empty, the page shows "not connected yet" and disables sending.

Template variables: `{{feedback_type}}`, `{{message}}`, `{{from_name}}`, `{{reply_to}}`, `{{sent_at}}`, `{{app_url}}`.

## Features (Water)

- Animated SVG bottle that fills toward your daily goal, with partial-bottle counts
- Quick add (full bottle, half bottle, glass), custom amounts, undo, per-entry delete
- Last-7-days strip, today's log, automatic new day at midnight
- Settings: your name, bottle size, daily goal (in bottles or ml/L), units
- Suggested daily goal from sex, age, weight, exercise, heat, creatine, pregnancy/breastfeeding
  (~30 ml/kg plus add-ons, with minimums from EFSA reference intakes; shows its working; not medical advice)
- Your data: download a backup file, restore one (merges, skips duplicates), delete all data
- Feedback page: suggestions and bug reports emailed to the owner through EmailJS (no backend)
- Reminders during office hours: interval, snooze, pause for today, stop at goal,
  Chrome notifications plus an in-app banner (only while the app is open in a tab)
- Light and dark themes, responsive from phone to desktop

## Project structure

```
Tracker/
├─ Tracker.slnx
└─ src/Tracker/
   ├─ Program.cs                 DI setup (no HttpClient, no server)
   ├─ Models/                    UserPreferences, WaterEntry, DailyRecord, HydrationProgress, ReminderState
   ├─ Serialization/             Source-generated System.Text.Json context (trim-safe)
   ├─ Services/
   │  ├─ LocalStorageService     Typed localStorage wrapper (JS interop)
   │  ├─ PreferencesService      Name, goal, bottle size, unit, theme, reminder settings
   │  ├─ WaterTrackingService    Daily records, add/undo/remove, day rollover
   │  ├─ ReminderService         Reminder scheduling + notifications
   │  ├─ ThemeService            Light/dark switching
   │  └─ VolumeFormat            ml/L formatting and parsing
   ├─ Layout/                    MainLayout (loads state), NavRail
   ├─ Pages/                     Dashboard (Water), Settings
   ├─ Components/                WaterBottle, WaterTracker, ProgressStats, TodayLog, WeekStrip,
   │                             GoalSettings, ReminderSettings, ReminderBanner, Icon
   └─ wwwroot/
      ├─ index.html              Pre-paint theme script, <base href>
      ├─ css/app.css             Design tokens (light-dark()), shared UI
      └─ js/tracker.js           The only JS: localStorage, theme attribute, notifications
```

## Storage

| Key | Contents |
| --- | --- |
| `tracker.preferences.v1` | `UserPreferences` JSON (shared across trackers) |
| `tracker.water.history.v1` | `{ version, days: { "yyyy-MM-dd": { goalMl, entries[] } } }` |
| `tracker.water.reminders.v1` | Reminder runtime state (last reminder, snooze, pause) |

Each day snapshots its goal, so changing the goal later doesn't rewrite history.
Unreadable data is copied to `<key>.corrupt` instead of being silently overwritten.

## Notes

- The daily goal is a personal target, not medical advice.
- Data is per browser and per device. Clearing site data removes it.
- Reminders can't fire when the browser is closed or the computer is asleep.
