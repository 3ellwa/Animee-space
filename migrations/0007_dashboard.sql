-- The reporting store uses the shared users database. No viewer identifier in content metrics.
CREATE TABLE IF NOT EXISTS visits (
 site TEXT, day TEXT, browser_key TEXT, session_key TEXT, first_seen INTEGER, last_seen INTEGER,
 country TEXT, device TEXT, browser TEXT, source TEXT, is_returning INTEGER, cohort TEXT,
 views INTEGER DEFAULT 0, started INTEGER DEFAULT 0, engaged INTEGER DEFAULT 0,
 activity TEXT, member INTEGER, detail INTEGER DEFAULT 0, opened INTEGER DEFAULT 0, finished INTEGER DEFAULT 0,
 PRIMARY KEY(site,day,session_key)
) WITHOUT ROWID;
CREATE INDEX IF NOT EXISTS visits_live ON visits(last_seen);
CREATE INDEX IF NOT EXISTS visits_dates ON visits(day,site);
CREATE TABLE IF NOT EXISTS rollups (
 site TEXT, day TEXT, kind TEXT, item TEXT, label TEXT, segment TEXT, n INTEGER, total INTEGER,
 PRIMARY KEY(site,day,kind,item,segment)
) WITHOUT ROWID;
CREATE INDEX IF NOT EXISTS rollups_dates ON rollups(day,kind);
CREATE TABLE IF NOT EXISTS editorial (site TEXT PRIMARY KEY, settings TEXT, updated INTEGER);
CREATE TABLE IF NOT EXISTS ops_log (site TEXT, at INTEGER, action TEXT, details TEXT);
CREATE TABLE IF NOT EXISTS peaks (site TEXT, day TEXT, n INTEGER, PRIMARY KEY(site,day));
