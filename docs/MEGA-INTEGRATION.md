# Petrichor Mega Integration

Status: **implemented and build-verified; live OAuth/device acceptance not yet executed**.

Petrichor uses the public Mega protocol directly from its UWP host. It does not reference server source, does not upload NetEase credentials, signed media URLs, private sources, full text or AI data, and does not change the minimum Windows 10 Mobile version.

## Configuration

The Settings page stores only non-secret configuration in `LocalSettings`:

- `megaEnabled`
- `megaApiBase` — explicit HTTPS API base; HTTP is allowed only with the local-development toggle
- `megaAppId`
- `megaAllowHttp`

OAuth access/refresh tokens and pending PKCE values are stored in `PasswordVault`. The exact redirect URI is:

```text
petrichor://auth/callback
```

Required OAuth scopes:

```text
profile.read activity.write content.share offline_access
```

## Required app definitions

Register these definitions on the Mega app version before enabling integration:

```json
{
  "activity_types": ["petrichor.playback.started"],
  "content_types": [
    {
      "content_type_id": "petrichor.track",
      "display_name": "Petrichor Track",
      "payload_schema": {
        "type": "object",
        "properties": {
          "track_id": { "type": "string" },
          "title": { "type": "string" },
          "artist": { "type": "string" },
          "album": { "type": "string" },
          "duration_ms": { "type": "integer" },
          "artwork_url": { "type": "string", "format": "https-url" }
        },
        "required": ["track_id", "title", "artist", "album", "duration_ms"],
        "additionalProperties": false
      }
    },
    {
      "content_type_id": "petrichor.album",
      "display_name": "Petrichor Album",
      "payload_schema": {
        "type": "object",
        "properties": {
          "album_id": { "type": "string" },
          "title": { "type": "string" },
          "artist": { "type": "string" },
          "artwork_url": { "type": "string", "format": "https-url" }
        },
        "required": ["album_id", "title"],
        "additionalProperties": false
      }
    },
    {
      "content_type_id": "petrichor.playlist",
      "display_name": "Petrichor Playlist",
      "payload_schema": {
        "type": "object",
        "properties": {
          "playlist_id": { "type": "string" },
          "title": { "type": "string" },
          "creator": { "type": "string" },
          "track_count": { "type": "integer" },
          "artwork_url": { "type": "string", "format": "https-url" }
        },
        "required": ["playlist_id", "title"],
        "additionalProperties": false
      }
    }
  ],
  "card_types": [
    {
      "card_type_id": "petrichor.track",
      "display_name": "Track",
      "content_type_id": "petrichor.track",
      "schema": {},
      "template": {
        "template_id": "petrichor.track.default",
        "version": "1.0.0",
        "nodes": [
          { "type": "text", "field": "title", "style": "title" },
          { "type": "text", "field": "artist", "style": "subtitle" },
          { "type": "text", "field": "album", "style": "caption" }
        ]
      }
    },
    {
      "card_type_id": "petrichor.album",
      "display_name": "Album",
      "content_type_id": "petrichor.album",
      "schema": {},
      "template": {
        "template_id": "petrichor.album.default",
        "version": "1.0.0",
        "nodes": [
          { "type": "text", "field": "title", "style": "title" },
          { "type": "text", "field": "artist", "style": "subtitle" }
        ]
      }
    },
    {
      "card_type_id": "petrichor.playlist",
      "display_name": "Playlist",
      "content_type_id": "petrichor.playlist",
      "schema": {},
      "template": {
        "template_id": "petrichor.playlist.default",
        "version": "1.0.0",
        "nodes": [
          { "type": "text", "field": "title", "style": "title" },
          { "type": "text", "field": "creator", "style": "subtitle" }
        ]
      }
    }
  ]
}
```

## Lifecycle mapping

- `PlaybackService.PlayAsync` / track change → register track content and start `petrichor.playback.started`.
- Pause → update live activity state to `paused`.
- Resume → update state to `playing`.
- Next/previous/end/dispose → end the previous live activity before starting another.
- A 30-second heartbeat runs only while playing.
- System media controls and background playback use the same `PlaybackService`, so they follow the same mapping.
- Failures are logged locally and never interrupt local playback.

## Share and deep link

- Track, album and playlist pages can create a Mega content record and structured share.
- The system share sheet receives the title and a stable `petrichor://track/{id}`, `petrichor://album/{id}` or `petrichor://playlist/{id}` deep link.
- `App.OnActivated` resolves those links back into the real player, album or playlist page.

## Verification

- `dotnet run --project tests/Petrichor.Core.Tests`: **40/40 checks PASS**, including Mega payload privacy and deep-link checks.
- Debug x86 app build with `AppxPackage=false`: **PASS**.
- Release ARM app build with .NET Native toolchain and `AppxPackage=false`: **PASS**.
- Live Mega OAuth, real server activity/share calls and physical Windows 10 Mobile background playback remain **NOT VERIFIED** until an approved test account and device are available.
