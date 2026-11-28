-- Run once on an existing database (safe to run again). Adds Member IDs, login lock and password reset.
-- ---------------------------------------------------------------------
-- Security: member IDs, login lock, forgotten passwords
-- ---------------------------------------------------------------------
ALTER TABLE users ADD COLUMN IF NOT EXISTS email          VARCHAR(120);
ALTER TABLE users ADD COLUMN IF NOT EXISTS member_code    VARCHAR(12);          -- the Member ID, e.g. M-7K3Q9X
ALTER TABLE users ADD COLUMN IF NOT EXISTS failed_logins  INT NOT NULL DEFAULT 0;
ALTER TABLE users ADD COLUMN IF NOT EXISTS locked_until   TIMESTAMPTZ;          -- login blocked until then

-- Makes a random Member ID that no member has ever had. Letters and digits that are easy to read aloud
-- (no 0, O, 1, I or L). Random, so it cannot be guessed from the order members joined.
CREATE OR REPLACE FUNCTION new_member_code() RETURNS TEXT AS $$
DECLARE
    alphabet CONSTANT TEXT := 'ABCDEFGHJKMNPQRSTUVWXYZ23456789';
    bytes BYTEA;
    code  TEXT;
    i     INT;
BEGIN
    LOOP
        bytes := decode(replace(gen_random_uuid()::text, '-', ''), 'hex');
        code := 'M-';
        FOR i IN 0..5 LOOP
            code := code || substr(alphabet, 1 + (get_byte(bytes, i) % length(alphabet)), 1);
        END LOOP;
        EXIT WHEN NOT EXISTS (SELECT 1 FROM users WHERE member_code = code);
    END LOOP;
    RETURN code;
END;
$$ LANGUAGE plpgsql;

CREATE OR REPLACE FUNCTION assign_member_code() RETURNS trigger AS $$
BEGIN
    IF NEW.member_code IS NULL OR NEW.member_code = '' THEN
        NEW.member_code := new_member_code();
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS trg_assign_member_code ON users;
CREATE TRIGGER trg_assign_member_code BEFORE INSERT ON users
    FOR EACH ROW EXECUTE FUNCTION assign_member_code();

-- Members created before this change get an ID now
UPDATE users SET member_code = new_member_code() WHERE member_code IS NULL;
ALTER TABLE users ALTER COLUMN member_code SET NOT NULL;
CREATE UNIQUE INDEX IF NOT EXISTS users_member_code_key ON users (member_code);

-- A Member ID can never be changed, and users are never deleted, so an ID is never given to anyone else
CREATE OR REPLACE FUNCTION lock_member_code() RETURNS trigger AS $$
BEGIN
    IF OLD.member_code IS NOT NULL AND NEW.member_code IS DISTINCT FROM OLD.member_code THEN
        RAISE EXCEPTION 'Member IDs cannot be changed';
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS trg_lock_member_code ON users;
CREATE TRIGGER trg_lock_member_code BEFORE UPDATE OF member_code ON users
    FOR EACH ROW EXECUTE FUNCTION lock_member_code();

-- "Forgot password" requests: the administrator sees the pending ones; an emailed link is stored only as a hash
CREATE TABLE IF NOT EXISTS password_resets (
    reset_id      SERIAL PRIMARY KEY,
    user_id       INT NOT NULL REFERENCES users(user_id),
    requested_at  TIMESTAMPTZ NOT NULL DEFAULT now(),
    token_hash    CHAR(64),                          -- SHA-256 of the emailed token (NULL when no email was sent)
    expires_at    TIMESTAMPTZ,
    used_at       TIMESTAMPTZ,                       -- member used the emailed link
    handled_at    TIMESTAMPTZ,                       -- request closed (link used, or administrator reset the password)
    handled_by    INT REFERENCES users(user_id)      -- the administrator, when one did it
);
CREATE INDEX IF NOT EXISTS idx_password_resets_token ON password_resets (token_hash);
CREATE INDEX IF NOT EXISTS idx_password_resets_open  ON password_resets (user_id) WHERE handled_at IS NULL;

