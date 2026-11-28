-- Run once (safe to run again). Keeps a history of every phone-number change, with the reason.
CREATE TABLE IF NOT EXISTS user_phone_changes (
    change_id  SERIAL PRIMARY KEY,
    user_id    INT NOT NULL REFERENCES users(user_id),
    old_phone  TEXT NOT NULL,
    new_phone  TEXT NOT NULL,
    reason     TEXT NOT NULL,
    changed_by INT NOT NULL REFERENCES users(user_id),
    changed_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
