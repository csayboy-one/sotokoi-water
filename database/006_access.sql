-- Run once on an existing database (safe to run again).
-- Two privileges the administrator can give to a committee member or viewer:
--   can_view_reports          : may open the community reports page (view only, only for their own Kabilos)
--   can_download_collections  : may download a read-only copy (CSV) of their own collections
ALTER TABLE users ADD COLUMN IF NOT EXISTS can_view_reports         BOOLEAN NOT NULL DEFAULT FALSE;
ALTER TABLE users ADD COLUMN IF NOT EXISTS can_download_collections BOOLEAN NOT NULL DEFAULT FALSE;
