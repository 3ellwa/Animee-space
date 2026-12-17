-- Shared USERS_DB. Site libraries use deterministic negative keys for extra viewers.
CREATE TABLE IF NOT EXISTS viewers(site TEXT,uid INTEGER,slot INTEGER,name TEXT,avatar TEXT,accent TEXT,prefs INTEGER DEFAULT 1,options TEXT DEFAULT '{}',PRIMARY KEY(site,uid,slot));
CREATE TABLE IF NOT EXISTS title_votes(site TEXT,title_id TEXT,uid INTEGER,created INTEGER,PRIMARY KEY(site,title_id,uid));
CREATE TABLE IF NOT EXISTS open_rooms(site TEXT,code TEXT,title_id TEXT,episode INTEGER,n INTEGER,expires INTEGER,PRIMARY KEY(site,code));
CREATE TRIGGER IF NOT EXISTS viewer_cleanup BEFORE DELETE ON users BEGIN
DELETE FROM viewers WHERE uid=OLD.id;
DELETE FROM title_votes WHERE uid=OLD.id;
END;
