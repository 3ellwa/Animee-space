-- Shared database. Recent history is opt-in per viewing profile.
CREATE TABLE IF NOT EXISTS viewed(site TEXT,uid INTEGER,slot INTEGER,title_id TEXT,seen INTEGER,PRIMARY KEY(site,uid,slot,title_id)) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS catalogue_issues(site TEXT,title_id TEXT,kind TEXT,n INTEGER,updated INTEGER,resolved INTEGER DEFAULT 0,PRIMARY KEY(site,title_id,kind)) WITHOUT ROWID;
CREATE INDEX IF NOT EXISTS issue_status ON catalogue_issues(site,resolved,updated);
CREATE TRIGGER IF NOT EXISTS clear_viewed BEFORE DELETE ON users BEGIN
DELETE FROM viewed WHERE uid=OLD.id;
END;
