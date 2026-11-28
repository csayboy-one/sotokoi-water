-- Run once (safe to run again). Lets the administrator connect the committee Gmail from inside the app.
CREATE TABLE IF NOT EXISTS email_settings (
    email_id     INT PRIMARY KEY CHECK (email_id = 1),
    from_address VARCHAR(160) NOT NULL,
    password_enc TEXT         NOT NULL,     -- the Gmail app password, encrypted; never shown again
    app_url      VARCHAR(200) NOT NULL DEFAULT '',
    updated_at   TIMESTAMPTZ  NOT NULL DEFAULT now(),
    updated_by   INT REFERENCES users(user_id)
);
