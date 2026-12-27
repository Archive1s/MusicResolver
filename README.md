# Music Resolver

A native Windows app (C# / WPF, .NET 10). Paste a Spotify song, album or playlist link; it finds the upload on
YouTube with the same name and length, downloads the audio, and writes the Spotify title, artists, album, track
number, year and cover into the file.

**Made by Claude Opus 5.6 on Extra.**

![An album opened in Music Resolver, with its songs matched to YouTube uploads](docs/songs.png)

## What it can do

- Open a Spotify song, album or playlist from its link, with no Spotify login or API key
- Match each song on YouTube by title, artist and length, and flag the ones it isn't sure about
- Let you pick a different upload for any song
- Save as M4A, MP3 or Opus, one song at a time or all at once
- Fill in the title, artists, album, track number, year and cover art
- Remember recent links, so you can open them again in one click
- Work through a proxy, and slow itself down when YouTube asks it to

| Paste a link | Pick another match |
| --- | --- |
| ![The start screen, with a box for a Spotify link](docs/home.png) | ![A list of alternative YouTube uploads for one song](docs/picker.png) |

## Using it

Build the app first (see [Building](#building)), then run `dist\MusicResolver.exe`. The exe works on its own, with
nothing else to install. The first start unpacks its tools (about 380 MB) into `%LOCALAPPDATA%\MusicResolver\tools`.

- **Matching** needs the same title, a length within 3 seconds and a matching artist. Anything less certain is marked
  "Check match" and left out of *Download all* until you pick an upload. Click any match to see the alternatives.
- **Formats:** M4A and Opus keep YouTube's original audio without re-encoding when it is offered. MP3 is converted.
- **Files** go to `Downloads\MusicResolver\<playlist>` as `Song – Artist One, Artist Two`.
- A link can also be dropped on the window or passed on the command line.

## Chrome profiles

The profile menu shows each Chrome profile's name and picture. The chosen profile is used to open matches.

## Signing in to YouTube

Songs download signed out. Age-restricted ones need an account, and the app then offers **Sign in to YouTube**. That opens
a separate Chrome window kept just for this app: sign in there and close it, and the waiting songs are retried. Current
Chrome versions don't let other programs read an existing profile's sign-in, which is why it needs its own.

The app never sees the password. It keeps the YouTube cookies encrypted for this Windows account, and **Sign out** in the
profile menu deletes them together with that Chrome profile. An exported `cookies.txt` works too; treat it like a password.

## Proxies

The globe button holds a list of HTTP, HTTPS, SOCKS4 or SOCKS5 proxies (`host:port`, `host:port:user:password` or `socks5://user:pass@host:port`).
The one you pick is used for Spotify, YouTube and downloads. A whole list can be
pasted at once. Saved proxies are encrypted for your Windows account.

## Limits

- Spotify's public pages list at most 100 songs per playlist, and private playlists can't be read.
- YouTube temporarily refuses connections that send too many requests. The app spaces out its searches, remembers
  matches for 30 days, and pauses and resumes by itself when told to slow down.
- If downloads stop working, use **Update yt-dlp** in the profile menu.

## Building

You need Windows, the [.NET 10 SDK](https://dotnet.microsoft.com/download), FFmpeg and Deno:

```powershell
winget install Gyan.FFmpeg
winget install DenoLand.Deno
```

Then open a new window and run `build_windows.bat`. `get-tools.ps1` fetches the official yt-dlp and copies FFmpeg and
Deno (needed by yt-dlp for YouTube) from your PC into `tools\`; they are embedded in the exe.

| Folder | Contents |
| --- | --- |
| `Core` | Spotify reader, YouTube search, matching, downloads, tags |
| `UI` | Window, theme, view models |

All of the app's own code is C#. yt-dlp is a separate open-source program that is itself written in Python; its
official exe is self-contained, so Python is not needed. FFmpeg is GPL-licensed, Deno is MIT and TagLib# is LGPL; keep
that in mind if you share the exe. Only download music you have the right to.

The screenshots show *Music to Delight* by Kevin MacLeod.
