-- Shared database. Scope every public record to its originating catalogue.
CREATE TABLE IF NOT EXISTS profiles (site TEXT,uid INTEGER,slug TEXT UNIQUE,banner TEXT,PRIMARY KEY(site,uid));
CREATE TABLE IF NOT EXISTS connections (owner TEXT,target TEXT,PRIMARY KEY(owner,target));
CREATE TABLE IF NOT EXISTS community_posts (id TEXT PRIMARY KEY,site TEXT,author TEXT,board TEXT,title_id TEXT,episode INTEGER,kind TEXT,body TEXT,spoiler INTEGER,created INTEGER,flagged INTEGER DEFAULT 0);
CREATE INDEX IF NOT EXISTS community_feed ON community_posts(site,title_id,episode,created);
CREATE INDEX IF NOT EXISTS community_author ON community_posts(author,created);
CREATE INDEX IF NOT EXISTS community_board ON community_posts(board,created);
CREATE UNIQUE INDEX IF NOT EXISTS one_pick ON community_posts(board,title_id) WHERE kind='pick';
CREATE UNIQUE INDEX IF NOT EXISTS one_review ON community_posts(author,title_id) WHERE kind='review';
CREATE TABLE IF NOT EXISTS provider_health(site TEXT,provider TEXT,score REAL,checked INTEGER,PRIMARY KEY(site,provider));
CREATE TABLE IF NOT EXISTS usage_daily(site TEXT,day TEXT,requests INTEGER,reads INTEGER,writes INTEGER,PRIMARY KEY(site,day));

CREATE TRIGGER IF NOT EXISTS community_cleanup BEFORE DELETE ON users
BEGIN
 DELETE FROM community_posts WHERE author IN (SELECT slug FROM profiles WHERE uid=OLD.id) OR board IN (SELECT slug FROM profiles WHERE uid=OLD.id);
 DELETE FROM connections WHERE owner IN (SELECT slug FROM profiles WHERE uid=OLD.id) OR target IN (SELECT slug FROM profiles WHERE uid=OLD.id);
 DELETE FROM profiles WHERE uid=OLD.id;
END;
