# Phoenix Quest Helper

Windows tray app for Discord Phoenix desktop play-time quests (`PLAY_ON_DESKTOP`). Runs a background game process and checks progress reported by Discord. Time is not accelerated.

## Use

1. Download and extract `PhoenixQuestHelper-windows-x64.zip` from Releases.
2. Keep Discord Phoenix open and signed in.
3. Run `PhoenixQuestHelper.exe` and accept a play-time quest in Phoenix. Already accepted quests start automatically.
4. Leave both apps running, then claim the reward in Phoenix.

Hover over the tray icon for status. Check Windows' hidden icons if needed.

Public game activity is hidden while a quest runs and restored afterward, including **Stop** and **Exit**. This temporarily disables account-wide activity sharing; Phoenix may still show the detected game locally.

## Requirements and limits

- Windows 10/11 x64, .NET Framework 4.8+, and internet access.
- Only desktop play-time quests; no videos, streams, activities, or console quests.
- Game detection depends on Phoenix and the game. If progress stalls for three minutes, the attempt stops.

Uses the active Phoenix account's Windows credential for account/quest reads and the activity-sharing setting. Tokens are not logged or saved. Interrupted privacy restoration is retried on the next start for the same account. Executable names come from Discord's detectable-games catalog; the app starts its own placeholder. Local files: `%LOCALAPPDATA%\PhoenixQuestHelper`.

## Build

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Test
```

Outputs the EXE, ZIP and SHA-256 checksum in `dist`. No package downloads required. Tagged `v*` pushes build a GitHub Release.

MIT License. Inspired by [Clarence212's quest script](https://gist.github.com/Clarence212/984f75abf06f360b356daf45c0496327).
