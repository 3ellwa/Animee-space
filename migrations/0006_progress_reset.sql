-- Apply to each site before deploying the Worker. Zero denotes pre-reset progress.
ALTER TABLE library ADD COLUMN r INTEGER NOT NULL DEFAULT 0;
