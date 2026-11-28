-- Run once on an existing database (safe to run again). Lets the administrator suspend a member.
ALTER TABLE users ADD COLUMN IF NOT EXISTS suspended_at     TIMESTAMPTZ;
ALTER TABLE users ADD COLUMN IF NOT EXISTS suspended_by     INT REFERENCES users(user_id);
ALTER TABLE users ADD COLUMN IF NOT EXISTS suspended_reason TEXT;
ALTER TABLE users DROP CONSTRAINT IF EXISTS suspended_needs_reason;
ALTER TABLE users ADD CONSTRAINT suspended_needs_reason
    CHECK (suspended_at IS NULL OR length(btrim(coalesce(suspended_reason, ''))) >= 10);
