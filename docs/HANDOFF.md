# Handoff: animee + cinemee + mangee (December 21, 2026)

Use animee, cinemee, mangee and my under endermost.space for public links. Keep animee.space active during migration. Cookies on the new hosts remain host-only. Apply 0011_domain_transfers.sql to DB only. Legacy signed-in visits use a one-minute handoff. Keep /settings?backup=1 available for local exports. The Endermost Account Worker also uses the /move/ handlers via its service binding. Migrate that dependency before retiring the legacy issuer. Keep account and privacy links in the product launcher and footers. Product signatures use Branding/svg/credit-white.svg and horizontal-white.svg. Keep third-party catalogue credits intact. MySpace and the three catalogues serve separate sitemaps.

MySpace for Windows uses public app-vX.Y.Z releases with MySpaceApp-win-Setup.exe and Velopack metadata. Keep these marked as prereleases to protect the Electron latest.yml feed. Source is maintained separately. After checking each release, refresh the installer fallback and edge cache key in functions/_lib/myspace.js and the static release link on my.endermost.space. No migration or API shape change.

Animee applies rating and genre exclusions locally because both Tenrai SFW modes hide R+. Test with MAL 42310. No database changes.

Web release 0010 adds viewed, catalogue_issues and the account cleanup trigger to shared USERS_DB only. Recent title sync is opt-in per browser and profile. Queue, row visibility and spoiler mode stay local. The Arabic interface covers core labels only. Use Operations on the affected site to triage reports. Latest release timing uses the scheduled Worker's first observation. Traffic alerts compare completed days with the same weekday one week earlier (at least 20 prior visitors, drop over 40%). Run npm test and e2e/dashboard.mjs, explore.mjs, cinemee-people.mjs, site-regressions.cjs, discovery.mjs, reset-sqlite.mjs plus the local Worker smoke suite. Physical TV and multi-device checks remain manual.

Web release 0009 uses the shared USERS_DB only. Additional viewing profiles are slots 1–4 and use negative library keys -(8 × user ID + slot) in each site DB. Slot 0 keeps the positive account ID. Public identity, notifications and main-profile sharing remain account-wide. Public parties are opt-in with a two-minute directory lease, controlled by the host. Kicking also locks the room. Editorial sets the device audience, franchise ID sequences and optional homepage experiment name. Use a fresh name for each experiment. Weekly reports are generated on Mondays in Cairo. Run node e2e/explore.mjs and node e2e/dashboard.mjs for mobile, permissions, isolation and analytics.

Animee and Cinemee use migration 0008 on the shared users DB. Public profiles are voluntary and scoped by site. /stats?community=1 opens Community. Mutual follows can add to one another’s public watchlists. Reports hide posts pending review in /admin Operations. Account deletion triggers cleanup. /stats?year=now is local to the browser and cleared with progress. Native players support metadata ranges, recent-frame previews and buffering retries. Third-party controls depend on provider support. Trending requires three viewer-days or five for Egypt. Reliability uses the last six ten-minute buckets with ten attempts minimum. Daily summaries run after Cairo midnight and stay in the activity log unless ADMIN_ALERT_WEBHOOK is configured. Usage estimates cover D1 analytics ingestion only. The world map is bundled from Natural Earth via world-atlas (license in public/js/world.js).

Admin reporting uses migration 0007 on the shared animee-space database only. The site selector filters analytics. Operations and Editorial always affect the current hostname. Configuration can take 30 seconds to propagate. Maintenance requires an end within 24 hours. Anonymous browser estimates rotate every 30 days. Visits and peaks expire after 91 days, aggregate content after 182 days, search after 30 days (minimum three events to display). No historical backfill. Legacy popularity is separate. No account IDs in reporting. Scheduled checks sample peak activity and log failures at 30% of 15+ attempts. ADMIN_ALERT_WEBHOOK is optional and sends aggregate alerts only when configured. Run node e2e/dashboard.mjs for SQLite and responsive admin fixtures.

Everything needed to pick this project up cold. For what changed when, see `docs/CHANGELOG.md`.

## Cinemee movie layout

Keep the movie grid track at minmax(0, 1fr). The six-film fixture in e2e/cinemee-people.mjs checks that collection cards cannot stretch the player.

## Discovery (December 17)

Search categories use /search?scope=character, voice, studio, person, collection, creator or saved. The site determines which are available. Profile links preserve provider IDs. The Worker routes /api/directory/{kind}/{id} to the current catalogue. TMDB people retain the /person/tmdb route. Long anime credits have a local title/role filter.
Search → Saved is browser-local, scoped to the current account or guest. Credit checks are manual and compare the returned catalogue page with the previous snapshot. No notification service or D1 change. Test via node e2e/discovery.mjs. The separate Mangee reader redesign is skipped.

## December 17 release

See AGENTS.md for release checks. Migration 0006_progress_reset.sql is applied on all three production databases. The library r column tracks watched resets. Legacy browser records remain available as guest data. Use Settings backup and restore for an explicit transfer.
Cinemee profiles use /person/tmdb/{id}/{slug} and public/js/views/people.js. The title URL with ?credits=cast or ?credits=crew opens full credits. Test with node e2e/cinemee-people.mjs, node e2e/site-regressions.cjs and node e2e/reset-sqlite.mjs (recent Node with node:sqlite).

## What this is

**One Cloudflare Worker, one repo, three sites, one account:**

| Site | Address | Catalogue | Brand colour | Database |
|---|---|---|---|---|
| **animee** (anime) | https://animee.space | Tenrai (Jikan-style, MAL ids) | Lime `#C6FF3D` | D1 `animee-space` (binding `DB`) |
| **cinemee** (movies + TV) | https://cinemee.animee.space | TMDB | Red `#FF3D52` | D1 `cinemee` (binding `CINEMEE_DB`) |
| **mangee** (manga) | https://mangee.animee.space | MangaDex | Neon yellow `#FFE81F` | D1 `mangee` (binding `MANGEE_DB`) |

**Accounts are shared:** they live in animee's database (`USERS_DB` in `siteEnv`), and the login cookie (`am_session`) is set for `animee.space`, so one sign-in works on all three. Each site keeps its own lists, progress, reports, requests and pop-ups in its own database under that account id. (Locally each `*.localhost` address needs its own sign-in.)

**mangee and MangaDex's rules:** credit MangaDex and the scanlation groups (footer + every chapter), honour groups' removal requests, no ads, all API calls and images through our Worker (User-Agent set, no Via header), MangaDex@Home image loads reported to api.mangadex.network. ~5 requests/s per IP, so everything is cached. Licensed series often have no English chapters.

The **address decides the site** (`functions/_lib/site.js`: `siteOf()` / `siteEnv()`). cinemee swaps in its own
database, so accounts, lists, reports, requests and pop-up subscriptions never mix. Both sites run the same
front-end code; `public/js/site.js` exposes `IS_CINEMEE` / `BRAND` and the wording, options and features
switch on that.

- Repo: GitHub `Endermost/Animee-space`, branch `main`.
- **Deploy = push to `main`.** Cloudflare Workers Builds builds and deploys in about a minute. Don't use
  `wrangler deploy` by hand.
- Both custom domains are attached to the Worker `animee-space` (Cloudflare → Workers → animee-space →
  Domains & Routes). `cinemee.animee.space` was added through the API on Nov 21.

## Layout

```
worker.js                       entry: picks the site, serves assets/pages, cron for pop-ups
worker-assets.js                GENERATED by `npm run build` from public/ (commit it)
functions/api/[[path]].js       the API router (catalogue chosen per site: tenrai or tmdb)
functions/_lib/
  site.js                       site detection, cinemee shell branding, TMDB credit
  seo.js / seo-cinemee.js       titles, previews, JSON-LD, robots, sitemap (per site)
  account.js, auth.js           accounts, sync, rate limits, delete account
  push.js                       Web Push (VAPID, payload-less pushes, 10-min cron)
  requests.js                   Requests + hidden /admin API (ADMIN_KEY)
  reports.js                    "didn't play" counters
  ranking.js                    servers that keep failing are tried last (from reports)
  notice.js                     the site notice banner (set on /admin)
  errors.js                     5xx / page-crash counts per day for /admin
  crosssite.js                  "Continue on the other site" (CORS to the sibling origin only)
  party.js                      watch party rooms (Durable Object PartyRoom, WebSockets)
  fuzzy.js                      typo-tolerant title matching
  share.js                      read-only shared lists at /u/<name>
  popular.js                    anonymous per-day play counts, "Popular on … this week"
  subs.js                       your own subtitle files for Atlas (served with CORS *)
  calendar.js                   private .ics feed (anime: weekly JST slot; cinemee: next episode via TVmaze)
  providers/
    tenrai.js                   anime catalogue
    tmdb.js                     movie/TV catalogue + cinemee player addresses
    tvmaze.js                   exact TV air times (next episode, day schedules), no key
    omdb.js                     IMDb / RT / Metacritic scores (OMDB_KEY)
    registry.js                 server lists, fallback order, neutral names, deadlines/breaker
    megaplay.js, animeparadise.js, vidnest.js, tryembed.js, anilist.js
public/
  js/app.js                     router, shared helpers, home, search, title pages, start-up
  js/views/                     the other views: watch, lists (My list/stats/shared), hub (My anime,
                                requests, what's new), account, admin, discover (schedule/A-Z/pick), settings
  js/player.js                  player: embeds, MegaPlay handshake/commands, progress, Up next
  js/store.js, inbox.js, push.js, anilist.js, site.js, api.js, fx.js
  sites/cinemee/                cinemee's own icons, favicon, manifest, og.png (served first on cinemee)
docs/                           CHANGELOG, PROVIDER, BRAND, HIANIME-NOTES, AUDIT-2026-11, this file
tests/                          server tests: `npm test`
e2e/                            browser smoke tests for both sites: `npm run test:browser` (needs `npm run dev`
                                running; uses the installed Chrome/Edge through playwright-core)
docs/CHECKLIST.md               the 15-minute hands-on check on a phone, in Brave and with a friend
```

## Servers (what visitors see → real source)

Names are deliberately neutral; ids stay real in settings, reports, logs and /admin
(`BUILTIN_PROVIDERS` / `CINEMEE_PROVIDERS` in `providers/registry.js`).

**Rule (user's, Nov 24):** ad-free servers go first, and on both sites the first is always named **3ellwa** and
the second **JoJo** (names are swapped with whichever server held them). With no server picked by hand, the
first in the list plays (`preferred` defaults to '' in the API and `provider` to '' in `store.js`; browsers that
only had the old 'megaplay' default were reset once via `serverOrderV2`). A server you clicked, or the one that
last played a show, still wins for that show.

**animee** (tried in this order):
1. **3ellwa** = aniembed.se (sub/dub, AniList id; `t`, `lang`; postMessage `{source:'aniembed', version:1, name, data}`, progress every 5 s; commands `{type:'command', name, data}`). Sandboxed, no ads. Was JoJo until Nov 28 (user swapped them), Ram before that.
2. **JoJo** = AnimeParadise (sub only, direct HLS in our own `<video>`, no ads; remembers speed/volume per show). Was 3ellwa until Nov 28, Kaze before that.
3. **Kaze** = MegaPlay (sub/dub). Resumes and auto-skips via MegaPlay commands; fullscreen handshake. Was 3ellwa. The auto-skip setting names it.
4. **Rem** = animeembed.com (sub/dub, MAL id; `start`, `autoSkip`, lime `accent`; postMessage `{channel:'animeembed', version:1, event, data}`, commands play/pause/seek; operator may show ads; refuses sandboxing).
5. **Ram** = VidNest (sub/dub, AniList id looked up in the browser). Was JoJo.
6. **Hoshi** = TryEmbed (sub/dub, AniList id; blocks automated browsers, fine for real visitors).

Rem and JoJo (aniembed.se) are checked before the fallback uses them (Rem: 404 for unknown shows; aniembed: "Couldn't load the player" for missing episodes), and in the browser a player from either that never says "ready" within 25 s counts as failed. Don't name anything Sora/Yuki: aniembed.se has internal servers with those names.

**cinemee**:
1. **3ellwa** = vidnext.pro (red theme, `startAt`, progress messages, seek; Arabic subtitles). Sandboxed, no ads. Was Orion.
2. **JoJo** = VidCore (same player as VidLink). Sandboxed, no ads; its big centre button is the ad layer, so play from its control bar. Was Lyra.
3. **Altair** = Vipserver (`vipserver.liiivideo.com`), found through sites that host it, tried in order: an EgyBest copy
   (`iegybest.cimawbas.tv`), then MyCima copies `cima.my-cima.net` and `vid.mycima.cc` (older titles the first lacks);
   `EGYBEST_URL` (comma-separated) replaces the list. A site that challenges or times out is skipped for 30 min. `functions/_lib/providers/egybest.js`: Vipserver is a file host with no
   catalogue, so the Worker searches the site (`POST /ajax-search.php`, queryString = English, original and Arabic
   TMDB names), matches the film by name + year or the episode by "الموسم <Arabic ordinal> الحلقة <n>" (one-season
   shows have no season word), uses the show list on any episode page when the search doesn't list it, then takes the
   Vipserver frame from `play.php`. Players cached 6 h, misses 1 h. Sandboxed, no ads, Arabic subtitles burned in; the
   frame must send no referrer (`NO_REFERRER_HOSTS`) or it says "Video embed restricted". The site lacks many older
   titles (404, next server). The last ad-free server by the user's choice (Nov 28). If the site starts answering with a
   Cloudflare challenge (`cf-mitigated`), every lookup fails as an outage: find another copy that answers plain fetch;
   don't try to get past the challenge. The MyCima copies challenged Node's fetch from home but let the local Worker (workerd) through (Nov 28);
   e.cimalight.co is the same software but shows no server list.
4. **Sirius** = VidFast (`vidfast.vc`, the final host of vidfast.pro; `theme=FF3D52`, `startAt`, `PLAYER_EVENT`; ~40 subtitle languages incl. Arabic). Added Nov 24.
5. **Rigel** = VidLink (`vidlink.pro`, movies/TV only; `primaryColor=FF3D52` without `#`, `startAt`, `PLAYER_EVENT`; Arabic subtitles). Added Nov 24.
6. **Nova** = VidNest (Arabic subtitles; shows a fake "please confirm" ad dialog).
7. **Atlas** = EmbedMaster (`embedmaster.link`, dark skin; accepts `sub_url[]` subtitle files). Most ads: one per click.
8. **Vega** = vidsrc.to (subtitles in many languages incl. Arabic, in its own menu).

**Ad blocking** (`SANDBOXED_HOSTS` in `public/js/player.js`): players that still play inside
`sandbox="allow-scripts allow-same-origin allow-presentation allow-forms allow-orientation-lock"` get it, so the
browser silently blocks their ad tabs, pop-ups and redirects: vidnext.pro, vidcore.org and aniembed.se (tested
Nov 24), vipserver.liiivideo.com (Nov 28). Every other host detects the sandbox and refuses to play ("Please disable sandbox" / "Sandbox detected"):
VidFast, VidLink, VidNest, EmbedMaster, vidsrc.to, TryEmbed, MegaPlay, animeembed.com. Don't try to hide the
sandbox from them; retest a host before adding it.
The desktop app blocks ads everywhere (Ghostery). cimanow.cc was looked at and dropped: its servers sit behind an
ad-shortener token and an encrypted page.

**Tried and dropped:** VidLink for anime (its anime player says "couldn't find this episode" for everything,
Nov 21; movies work) · CodeSpecters/NexStream (domain-locked API key that expires every 30 days) ·
AniNeko (dead in October).

## Smart TVs (TV mode)

`public/js/tv.js` (started from `initTv()` in app.js before the first render) + the `html.tv` block at the end of
style.css. On by UA (`detectTv`), by Settings → Display → TV mode (this browser only), or `?tv=1` / `?tv=0`.
Arrows = spatial navigation (`pickNext`: things in line first, then nearest row, then best aligned; left/right
never change rows). Keys (`keyKind`): Back = 461 LG / 10009 Samsung / GoBack / Escape; ⏯ 179/10252 toggles;
LG Play 415, Pause 19, Stop 413 are explicit; ⏩ 417 / ⏪ 412 = ±30 s; channel 427/428 = next/prev episode.
The watch page registers `setMedia({ playPause, setPaused, seekBy, next, prev, playerBox })`; in TV mode the
player box is focusable and the embed iframe has `tabIndex = -1`, so keys always reach us.
`Player.togglePlay()` / `setPaused()` work for our own `<video>`, Rem, aniembed.se and vidnext (`{action:'play'|'pause'}`).
Test on a PC: `http://localhost:8787/?tv=1` with the window at 1920×1080, keyboard only.
**Video on TVs** (user's LG, Nov 24: sound but no picture): TV browsers draw video on a hardware layer that
breaks under page `zoom`, rounded clipping (`border-radius` + `overflow: hidden`), big shadows, blur filters and
fixed effect layers. In TV mode the watch page (`html.watching`) has none of those, OK/Play also goes full
screen (`enterFullscreen({ quiet: true })`), and focus is pulled back whenever an embedded player grabs it.
Settings → Display shows "This browser: LG webOS · Chrome NN" (`browserLabel`) for debugging a TV. The home spotlight must not pause on focus or hover in TV mode (focus starts on its "Watch now"; LG's pointer never fires mouseleave): `bindSpotlight` keeps turning there, carries focus to the next slide's same button and restarts its 7 s on each key.
**Old TV browsers:** LG webOS 22 is Chrome 87, Samsung Tizen 6.5 Chrome 85. The player box used only
`aspect-ratio` for its height (Chrome 88+), so there it was 0 px tall: sound, no picture (the user's LG, Nov 24).
An `@supports not (aspect-ratio …)` block now gives it the 56.25% padding box; keep it if the player CSS
changes. `public/js/compat.js` (imported first by app.js) fills `crypto.randomUUID` (watch party), `AbortSignal.timeout`,
`Array#at`, `Object.hasOwn`. Don't use `inset` in CSS (Chrome 87+): on older TVs the picture fell below the player box; write top/right/bottom/left. Check new code against Chrome 85 (caniuse) or add to compat.js.
**Limit:** the JavaScript uses `?.`/`??` (Chrome 80+), so TVs older than ~2021 (webOS 6 / Tizen 6.0 and earlier)
won't run it at all. Android TV / Fire TV browsers are current.

## MegaPlay tricks (learned from hianime.ms, see docs/HIANIME-NOTES.md)

Commands are sent as **JSON strings** to `https://megaplay.buzz`:
- `{"event":"seek","time":N}` — resume / Start over / arrow keys.
- `{"cmd":"SKP_DATA","auto":true|false}` — its own intro/outro skip.
- Fullscreen handshake: it asks `getFullscreenState`; answering `{megaFullscreenState:bool}` makes its
  fullscreen button send `toggleFullscreen`, so our whole player box goes fullscreen (Up next stays
  visible). **Not answered on touch screens** (it would break rotate-to-landscape).
- It sometimes reports `error` and then recovers: we wait 5 s for playback before switching servers.

Progress messages understood by `player.js`: MegaPlay `time`/`watching-log`/`complete`; TryEmbed and
VidLink-style `PLAYER_EVENT`; vidnext/VidNest `source:'vidnest-player'`; EmbedMaster
`source:'embedmaster_player'`; VidCore `vidcore:*`. Origin and frame window are always checked.

## Secrets and keys (Cloudflare → Worker → Settings → Variables and Secrets)

| Secret | What | How to (re)set |
|---|---|---|
| `SESSION_SECRET` | signs login cookies | `npx.cmd wrangler secret put SESSION_SECRET` |
| `TMDB_TOKEN` | TMDB "API Read Access Token" for cinemee | `npx.cmd wrangler secret put TMDB_TOKEN` |
| `VAPID_PUBLIC_KEY`, `VAPID_PRIVATE_KEY` | Web Push | `node scripts/setup-push.mjs` (`--force` replaces; devices must re-enable) |
| `ADMIN_KEY` | /admin page | `node scripts/set-admin-key.mjs` (rotated Nov 21) |
| `OMDB_KEY` | optional: IMDb / RT / Metacritic scores on cinemee | free key from omdbapi.com, then `npx.cmd wrangler secret put OMDB_KEY` |

On Windows PowerShell use `npx.cmd` (the `npx.ps1` wrapper is blocked by the execution policy).
Local development reads the same names from `.dev.vars` (git-ignored).

## Durable Objects

- `PARTY` → class `PartyRoom` (exported from worker.js), migration tag `v1` (`new_sqlite_classes`). One room per site + party code. Routed in worker.js before the API wrapper (a WebSocket upgrade can't be re-wrapped).

## Data (D1)

Same schema in both databases (`migrations/0001-0004`): `users`, `library` (one row per show, ids are plain
numbers), `reports`, `requests`, `push_subs`, `push_follows`, `push_shows`. Tables 0002–0004 also create
themselves on first use. `library.s` packs: list status (bits 0–2), favourite 8, sub/dub chosen 16, dub 32,
following 64, your rating 1–10 in bits 7–10. `users.prefs`: playback bits 1/2/4/8, list sharing 16 (all) / 32 (favourites).
Tables created on first use: `errors`, `plays`, `subs`, `notice`, `requests`, `reports`, push tables.

- cinemee ids: TMDB id × 10 + 1 (movie) / + 2 (TV). TV episodes are numbered straight through the aired
  seasons; each keeps `season`/`episode` for the player.
- Apply migrations: `npx.cmd wrangler d1 migrations apply <animee-space|cinemee> --remote`.

## Local development

```
npm install
npm run build          # regenerate worker-assets.js after any change in public/
npm test
npx wrangler dev --port 8787 --test-scheduled
```
- animee: http://localhost:8787 · cinemee: **http://cinemee.localhost:8787** (Chrome/Brave resolve `*.localhost`).
- Run the pop-up cron locally: `curl "http://localhost:8787/__scheduled"`.
- Real playback testing works best in a normal browser (Brave): several players block automated browsers.

## Gotchas (each one bit us once)

- **The two sites talk to each other** only through `/api/me/continue` (CORS, exact sibling origin, credentials). Login cookies are host-only, so accounts stay separate. The CSP allows `http://localhost:8787` and `http://cinemee.localhost:8787` for local development.

- **Commit `worker-assets.js`** after `npm run build`; the deploy serves it as committed.
- **Bump `API_VERSION`** in `public/js/api.js` when API answers change shape: browsers keep API answers 10 min.
- **Page cache:** rendered pages are cached at the edge for an hour, keyed by path + shell hash + **site**.
  A cached page goes to browsers as `no-cache`. (cinemee once showed animee's green page from a copy cached
  before it existed; purge by URL via the Cloudflare API if needed.)
- **Local redirects go to production:** `/anime/123` (no slug) redirects to `https://animee.space/...`. Test
  canonical addresses locally (`/anime/52991/frieren-beyond-journey-s-end`).
- **Service worker offline page:** opening a page while `wrangler dev` is still starting shows "you're offline";
  just reload.
- **Views import from app.js and app.js imports the views** (a module cycle). It works because view
  files only declare things at the top level; never run code there that uses something from app.js.
- **Line endings:** the repo stores CRLF. Editing scripts should keep the file's existing line endings.
- **AniList refuses Cloudflare's servers:** AniList lookups (VidNest/TryEmbed ids, AniList import, links) run
  in the browser (`public/js/anilist.js`).
- **hianime.ms** opts out of AI crawling (robots.txt); the study in docs/HIANIME-NOTES.md was reference-only.

## Ideas not built yet (from docs/HIANIME-NOTES.md and conversations)

- Arabic subtitles we supply ourselves (SubDL / OpenSubtitles → VTT → Atlas's `sub_url[]`). Low priority: Orion, Nova and Vega already have them.
- Arabic subtitle search for Atlas (see above), if ever needed.
- vidsrc options (default subtitle language, resume) once its docs can be read.
- Light theme / accent colours were declined (dark only).

## Accounts used in tests

Local throwaway accounts (`synctest…`, `cinetest…`, `deltest…`) live only in the local `.wrangler` databases.
Nothing test-related was created in production.
