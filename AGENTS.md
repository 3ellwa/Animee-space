# Website release workflow

Read docs/HANDOFF.md and the latest docs/CHANGELOG.md entries before work. Check git status and compare local main to origin/main. Keep unrelated changes and unpublished app commits out of website releases. Preserve line endings. Never stage local audit notes, credentials or .dev.vars.

- Check existing behavior before proposing work. Preserve shared sign-in, site-specific libraries, branding and catalogue boundaries.
- For user-visible changes, prepend a dated entry to each affected site in public/js/views/hub.js. Use concise visitor language, keep earlier entries and group same-day edits. Check NEWS_VERSION, opening, dismissal and reload.
- Update docs/CHANGELOG.md and keep docs/HANDOFF.md accurate. Bump API_VERSION when changing response shapes. Rebuild tracked worker-assets.js with npm run build.
- Run npm test and relevant browser checks. Follow docs/CHECKLIST.md. Check shared changes across all affected hosts. Check watch-page changes with ?tv=1 at 1920×1080 using arrows, Enter and Escape. Verify real playback in Brave when available and authorized. Preserve ad-free first ordering and public server names. Respect browser access decisions. Record untested cases.
- Review the staged diff. Verify required database migrations per site before shipping. For completed website work, commit and push the scoped release to GitHub main unless the owner directs otherwise. Cloudflare Workers Builds deploys automatically. Avoid duplicate manual deployment.
- Verify GitHub checks, the active Cloudflare deployment and exact production URLs without cache-busting. Report the commit, live checks and any remaining limitations.
