CREATE TABLE IF NOT EXISTS domain_transfers (state TEXT PRIMARY KEY, binding TEXT NOT NULL, target TEXT NOT NULL, destination TEXT NOT NULL, expires INTEGER NOT NULL, ticket TEXT UNIQUE, uid INTEGER, version INTEGER);
CREATE INDEX IF NOT EXISTS domain_transfer_expiry ON domain_transfers(expires);

