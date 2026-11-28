-- =====================================================================
-- Sotokoi Village Water Tap Management & Collection System
-- Database schema (PostgreSQL 15+)
--
-- Structure:  Kabilo -> Compound -> Household -> Tap -> Meter
-- IDs are generated automatically and never change once issued:
--   Compound  BD-014          (Kabilo code + 3-digit number)
--   Household BD-014-02       (compound no. + 2-digit number)
--   Tap       BD-014-02-T1    (household no. + tap number)
-- Monthly:    Reading -> Bill -> Payment -> (Disconnection -> Reconnection)
--
-- Values the committee member TYPES are stored in tables.
-- Values the app CALCULATES (units, amount, balance, payment status,
-- consecutive unpaid months) come from generated columns and views,
-- so they can never disagree with the underlying records.
-- =====================================================================

-- ---------------------------------------------------------------------
-- 1. Users (committee members)
-- ---------------------------------------------------------------------
CREATE TABLE users (
    user_id       SERIAL PRIMARY KEY,
    full_name     VARCHAR(100) NOT NULL,
    phone         VARCHAR(20)  NOT NULL UNIQUE,
    role          VARCHAR(10)  NOT NULL CHECK (role IN ('admin', 'member', 'viewer')),
    password_hash VARCHAR(100),                          -- BCrypt hash, never the password itself
    can_disconnect BOOLEAN     NOT NULL DEFAULT FALSE,   -- may record disconnections/reconnections
    must_change_password BOOLEAN NOT NULL DEFAULT TRUE,  -- forced change after first login
    active        BOOLEAN      NOT NULL DEFAULT TRUE,
    created_at    TIMESTAMPTZ  NOT NULL DEFAULT now()
);

-- ---------------------------------------------------------------------
-- 2. Village register
-- ---------------------------------------------------------------------
CREATE TABLE kabilos (
    kabilo_id     SERIAL PRIMARY KEY,
    code          VARCHAR(3)   NOT NULL UNIQUE,
    name          VARCHAR(50)  NOT NULL UNIQUE,
    last_compound_seq INT      NOT NULL DEFAULT 0      -- counter for compound numbers
);

INSERT INTO kabilos (code, name) VALUES
    ('BD', 'Baduma'),
    ('CT', 'Central'),
    ('FR', 'Forest');

-- Which Kabilos a committee member works in (no rows = all Kabilos)
CREATE TABLE user_kabilos (
    user_id       INT NOT NULL REFERENCES users(user_id),
    kabilo_id     INT NOT NULL REFERENCES kabilos(kabilo_id),
    PRIMARY KEY (user_id, kabilo_id)
);

CREATE TABLE compounds (
    compound_id   SERIAL PRIMARY KEY,
    compound_no   VARCHAR(10)  NOT NULL UNIQUE,          -- e.g. BD-014, generated
    compound_name VARCHAR(100) NOT NULL,                 -- e.g. Samateh Kunda
    kabilo_id     INT          NOT NULL REFERENCES kabilos(kabilo_id),
    landmark      VARCHAR(200),
    last_household_seq INT     NOT NULL DEFAULT 0,     -- counter for household numbers
    created_at    TIMESTAMPTZ  NOT NULL DEFAULT now(),
    created_by    INT          REFERENCES users(user_id)
);

CREATE TABLE households (
    household_id  SERIAL PRIMARY KEY,
    household_no  VARCHAR(14)  NOT NULL UNIQUE,          -- e.g. BD-014-02, generated
    compound_id   INT          NOT NULL REFERENCES compounds(compound_id),
    head_name     VARCHAR(100) NOT NULL,                 -- "Household Name" on the form
    phone         VARCHAR(20),
    whatsapp      VARCHAR(20),
    email         VARCHAR(150),
    active        BOOLEAN      NOT NULL DEFAULT TRUE,
    last_tap_seq  INT          NOT NULL DEFAULT 0,       -- counter for tap numbers
    created_at    TIMESTAMPTZ  NOT NULL DEFAULT now(),
    created_by    INT          REFERENCES users(user_id)
);

CREATE TABLE taps (
    tap_id          VARCHAR(16)   PRIMARY KEY,           -- e.g. BD-014-02-T1, generated, painted on the tap
    household_id    INT           NOT NULL REFERENCES households(household_id),
    connection_date DATE          NOT NULL,
    status          VARCHAR(25)   NOT NULL DEFAULT 'connected'
                    CHECK (status IN ('connected', 'disconnected', 'reconnection_fee_paid')),
    status_since    TIMESTAMPTZ   NOT NULL DEFAULT now(),
    opening_balance NUMERIC(10,2) NOT NULL DEFAULT 0,   -- debt carried over from the paper book
    opening_balance_paid NUMERIC(10,2) NOT NULL DEFAULT 0 -- paid off first, before any bill
      CHECK (opening_balance_paid <= opening_balance),
    note            TEXT,
    created_at      TIMESTAMPTZ   NOT NULL DEFAULT now(),
    created_by      INT           REFERENCES users(user_id),
    CHECK (tap_id ~ '^[A-Z]{2,3}-[0-9]{3}-[0-9]{2}-T[0-9]{1,2}$')
);
-- Payment due / Overdue / Due for disconnection are calculated in v_tap_register,
-- not stored, so they are always current.

-- ---------------------------------------------------------------------
-- 2a. Automatic numbering
-- Leave compound_no / household_no / tap_id empty on INSERT and the
-- database fills them in. When importing the paper register, an existing
-- number can be supplied instead; the counter then skips past it. Counters live on the parent row, which is
-- locked while a number is issued, so two members registering at the
-- same moment can never get the same number, and numbers are never reused.
-- A number, once issued, is never recalculated: if a tap is transferred
-- to another household it keeps its original ID (see tap_transfers).
-- ---------------------------------------------------------------------
CREATE FUNCTION assign_compound_no() RETURNS TRIGGER AS $$
DECLARE k_code VARCHAR(3); seq INT;
BEGIN
    IF NEW.compound_no IS NULL THEN
        UPDATE kabilos SET last_compound_seq = last_compound_seq + 1
         WHERE kabilo_id = NEW.kabilo_id
         RETURNING code, last_compound_seq INTO k_code, seq;
        IF k_code IS NULL THEN RAISE EXCEPTION 'Unknown Kabilo %', NEW.kabilo_id; END IF;
        IF seq > 999 THEN RAISE EXCEPTION 'Kabilo % has used all 999 compound numbers', k_code; END IF;
        NEW.compound_no := k_code || '-' || lpad(seq::TEXT, 3, '0');
    ELSE
        -- a number typed in from the paper register: keep it, and move the counter past it
        UPDATE kabilos SET last_compound_seq = GREATEST(last_compound_seq, split_part(NEW.compound_no, '-', 2)::INT)
         WHERE kabilo_id = NEW.kabilo_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_assign_compound_no BEFORE INSERT ON compounds
FOR EACH ROW EXECUTE FUNCTION assign_compound_no();

CREATE FUNCTION assign_household_no() RETURNS TRIGGER AS $$
DECLARE c_no VARCHAR(10); seq INT;
BEGIN
    IF NEW.household_no IS NULL THEN
        UPDATE compounds SET last_household_seq = last_household_seq + 1
         WHERE compound_id = NEW.compound_id
         RETURNING compound_no, last_household_seq INTO c_no, seq;
        IF c_no IS NULL THEN RAISE EXCEPTION 'Unknown compound %', NEW.compound_id; END IF;
        IF seq > 99 THEN RAISE EXCEPTION 'Compound % has used all 99 household numbers', c_no; END IF;
        NEW.household_no := c_no || '-' || lpad(seq::TEXT, 2, '0');
    ELSE
        UPDATE compounds SET last_household_seq = GREATEST(last_household_seq, split_part(NEW.household_no, '-', 3)::INT)
         WHERE compound_id = NEW.compound_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_assign_household_no BEFORE INSERT ON households
FOR EACH ROW EXECUTE FUNCTION assign_household_no();

CREATE FUNCTION assign_tap_id() RETURNS TRIGGER AS $$
DECLARE h_no VARCHAR(14); seq INT;
BEGIN
    IF NEW.tap_id IS NULL THEN
        UPDATE households SET last_tap_seq = last_tap_seq + 1
         WHERE household_id = NEW.household_id
         RETURNING household_no, last_tap_seq INTO h_no, seq;
        IF h_no IS NULL THEN RAISE EXCEPTION 'Unknown household %', NEW.household_id; END IF;
        NEW.tap_id := h_no || '-T' || seq;
    ELSE
        UPDATE households SET last_tap_seq = GREATEST(last_tap_seq, split_part(NEW.tap_id, '-T', 2)::INT)
         WHERE household_id = NEW.household_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_assign_tap_id BEFORE INSERT ON taps
FOR EACH ROW EXECUTE FUNCTION assign_tap_id();

-- IDs cannot be edited after they are issued
CREATE FUNCTION lock_issued_ids() RETURNS TRIGGER AS $$
BEGIN
    IF TG_TABLE_NAME = 'compounds' THEN
        IF NEW.compound_no <> OLD.compound_no THEN RAISE EXCEPTION 'Compound numbers cannot be changed'; END IF;
    ELSIF TG_TABLE_NAME = 'households' THEN
        IF NEW.household_no <> OLD.household_no THEN RAISE EXCEPTION 'Household numbers cannot be changed'; END IF;
    ELSIF TG_TABLE_NAME = 'taps' THEN
        IF NEW.tap_id <> OLD.tap_id THEN RAISE EXCEPTION 'Tap IDs cannot be changed'; END IF;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_lock_compound_no  BEFORE UPDATE ON compounds  FOR EACH ROW EXECUTE FUNCTION lock_issued_ids();
CREATE TRIGGER trg_lock_household_no BEFORE UPDATE ON households FOR EACH ROW EXECUTE FUNCTION lock_issued_ids();
CREATE TRIGGER trg_lock_tap_id       BEFORE UPDATE ON taps       FOR EACH ROW EXECUTE FUNCTION lock_issued_ids();

CREATE TABLE tap_transfers (
    transfer_id       SERIAL PRIMARY KEY,
    tap_id            VARCHAR(16) NOT NULL REFERENCES taps(tap_id),
    from_household_id INT         NOT NULL REFERENCES households(household_id),
    to_household_id   INT         NOT NULL REFERENCES households(household_id),
    transfer_date     DATE        NOT NULL,
    reason            VARCHAR(200),
    recorded_by       INT         REFERENCES users(user_id)
);

CREATE TABLE meters (
    meter_id        SERIAL PRIMARY KEY,
    tap_id          VARCHAR(16)  NOT NULL REFERENCES taps(tap_id),
    serial_no       VARCHAR(50),
    installed_on    DATE         NOT NULL,
    start_reading   INT          NOT NULL DEFAULT 0 CHECK (start_reading >= 0),
    removed_on      DATE,
    final_reading   INT,
    removal_reason  VARCHAR(200)
);
-- Only one active meter per tap
CREATE UNIQUE INDEX one_active_meter_per_tap ON meters(tap_id) WHERE removed_on IS NULL;

-- ---------------------------------------------------------------------
-- 3. Settings (rate and fees can change without rebuilding the app)
-- ---------------------------------------------------------------------
CREATE TABLE settings (
    key             VARCHAR(50)  PRIMARY KEY,
    value           VARCHAR(50)  NOT NULL,
    changed_at      TIMESTAMPTZ  NOT NULL DEFAULT now(),
    changed_by      INT          REFERENCES users(user_id)
);

INSERT INTO settings (key, value) VALUES
    ('water_rate_per_unit',       '10'),
    ('reconnection_fee',          '200'),
    ('unpaid_months_to_disconnect','3'),
    ('days_until_overdue',        '14'),
    ('next_receipt_no',           '552');   -- set to the number after the last paper receipt

-- The letterhead printed at the top of bills, receipts and reports.
-- One row only; the administrator edits it in the app (Administration > Receipt letterhead).
CREATE TABLE IF NOT EXISTS letterhead (
    letterhead_id INT PRIMARY KEY CHECK (letterhead_id = 1),
    name          VARCHAR(120) NOT NULL,
    village       VARCHAR(120) NOT NULL DEFAULT '',
    region        VARCHAR(120) NOT NULL DEFAULT '',
    phones        VARCHAR(120) NOT NULL DEFAULT '',
    email         VARCHAR(120) NOT NULL DEFAULT '',
    changed_at    TIMESTAMPTZ  NOT NULL DEFAULT now(),
    changed_by    INT REFERENCES users(user_id)
);
INSERT INTO letterhead (letterhead_id, name, village, region, phones, email) VALUES
    (1, 'Water Resources and Environment Committee', 'Sotokoi Village, Kombo East District',
        'West Coast Region, The Gambia', '(+220) 7840096 / 2428059 / 7340230', 'ebrimasjmanneh@gmail.com')
ON CONFLICT (letterhead_id) DO NOTHING;

-- ---------------------------------------------------------------------
-- 4. Monthly readings and bills
-- ---------------------------------------------------------------------
CREATE TABLE billing_periods (
    period          CHAR(7)       PRIMARY KEY CHECK (period ~ '^[0-9]{4}-[0-9]{2}$'),  -- 2026-09
    rate_per_unit   NUMERIC(8,2)  NOT NULL,              -- copied from settings when the month opens
    bill_due_date   DATE          NOT NULL,
    opened_at       TIMESTAMPTZ   NOT NULL DEFAULT now(),
    closed_at       TIMESTAMPTZ
);

CREATE TABLE meter_readings (
    reading_id       SERIAL PRIMARY KEY,
    tap_id           VARCHAR(16) NOT NULL REFERENCES taps(tap_id),
    meter_id         INT         NOT NULL REFERENCES meters(meter_id),
    period           CHAR(7)     NOT NULL REFERENCES billing_periods(period),
    previous_reading INT         NOT NULL,               -- filled in by the app (carry-forward)
    current_reading  INT         NOT NULL,               -- the only number the member types
    units            INT GENERATED ALWAYS AS (current_reading - previous_reading) STORED,
    read_at          TIMESTAMPTZ NOT NULL DEFAULT now(),
    read_by          INT         NOT NULL REFERENCES users(user_id),
    note             TEXT,
    UNIQUE (tap_id, period),
    CHECK (current_reading >= previous_reading)          -- lower reading needs an admin correction
);

-- Meters that could not be read this month (locked compound, broken meter)
CREATE TABLE reading_skips (
    tap_id          VARCHAR(16)  NOT NULL REFERENCES taps(tap_id),
    period          CHAR(7)      NOT NULL REFERENCES billing_periods(period),
    reason          VARCHAR(200) NOT NULL,
    recorded_by     INT          NOT NULL REFERENCES users(user_id),
    recorded_at     TIMESTAMPTZ  NOT NULL DEFAULT now(),
    PRIMARY KEY (tap_id, period)
);

CREATE TABLE bills (
    bill_id         SERIAL PRIMARY KEY,
    tap_id          VARCHAR(16)   NOT NULL REFERENCES taps(tap_id),
    period          CHAR(7)       NOT NULL REFERENCES billing_periods(period),
    reading_id      INT           NOT NULL UNIQUE REFERENCES meter_readings(reading_id),
    units           INT           NOT NULL,
    rate            NUMERIC(8,2)  NOT NULL,
    amount          NUMERIC(10,2) GENERATED ALWAYS AS (units * rate) STORED,
    due_date        DATE          NOT NULL,
    created_at      TIMESTAMPTZ   NOT NULL DEFAULT now(),
    UNIQUE (tap_id, period)
);

-- Confirming a reading creates the bill automatically
CREATE FUNCTION create_bill_from_reading() RETURNS TRIGGER AS $$
BEGIN
    INSERT INTO bills (tap_id, period, reading_id, units, rate, due_date)
    SELECT NEW.tap_id, NEW.period, NEW.reading_id, NEW.units, bp.rate_per_unit, bp.bill_due_date
    FROM billing_periods bp
    WHERE bp.period = NEW.period;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_reading_creates_bill
AFTER INSERT ON meter_readings
FOR EACH ROW EXECUTE FUNCTION create_bill_from_reading();

-- ---------------------------------------------------------------------
-- 5. Payments
-- ---------------------------------------------------------------------
CREATE TABLE payments (
    payment_id      SERIAL PRIMARY KEY,
    receipt_no      INT           NOT NULL UNIQUE,
    tap_id          VARCHAR(16)   NOT NULL REFERENCES taps(tap_id),
    payment_type    VARCHAR(20)   NOT NULL
                    CHECK (payment_type IN ('water_bill', 'reconnection_fee', 'connection_fee', 'other')),
    amount          NUMERIC(10,2) NOT NULL CHECK (amount > 0),
    paid_on         DATE          NOT NULL DEFAULT CURRENT_DATE,
    method          VARCHAR(15)   NOT NULL
                    CHECK (method IN ('cash', 'mobile_money', 'bank', 'cheque')),
    reference       VARCHAR(100),
    received_by     INT           NOT NULL REFERENCES users(user_id),
    recorded_at     TIMESTAMPTZ   NOT NULL DEFAULT now(),
    applied_to_opening NUMERIC(10,2) NOT NULL DEFAULT 0, -- part that paid off the paper-book debt
    reverses_payment_id INT       REFERENCES payments(payment_id),  -- set on a reversal entry
    note            TEXT
);

-- A payment can be reversed only once
CREATE UNIQUE INDEX one_reversal_per_payment ON payments(reverses_payment_id)
    WHERE reverses_payment_id IS NOT NULL;

-- Which bills each water payment cleared (the app allocates oldest bill first)
CREATE TABLE payment_allocations (
    payment_id      INT           NOT NULL REFERENCES payments(payment_id),
    bill_id         INT           NOT NULL REFERENCES bills(bill_id),
    amount          NUMERIC(10,2) NOT NULL CHECK (amount <> 0),  -- negative on a reversal
    PRIMARY KEY (payment_id, bill_id)
);

-- ---------------------------------------------------------------------
-- 6. Disconnection and reconnection
-- ---------------------------------------------------------------------
CREATE TABLE disconnections (
    disconnection_id SERIAL PRIMARY KEY,
    tap_id           VARCHAR(16)   NOT NULL REFERENCES taps(tap_id),
    disconnected_on  DATE          NOT NULL,
    reason           VARCHAR(200)  NOT NULL DEFAULT '3 consecutive unpaid months',
    outstanding      NUMERIC(10,2) NOT NULL,
    recorded_by      INT           NOT NULL REFERENCES users(user_id),
    recorded_at      TIMESTAMPTZ   NOT NULL DEFAULT now()
);

CREATE TABLE reconnections (
    reconnection_id  SERIAL PRIMARY KEY,
    disconnection_id INT  NOT NULL UNIQUE REFERENCES disconnections(disconnection_id),
    fee_payment_id   INT  NOT NULL UNIQUE REFERENCES payments(payment_id),  -- the D200 must exist first
    reconnected_on   DATE NOT NULL,
    reading_at_reconnection INT,
    recorded_by      INT  NOT NULL REFERENCES users(user_id),
    recorded_at      TIMESTAMPTZ NOT NULL DEFAULT now()
);

-- ---------------------------------------------------------------------
-- 7. Messages sent and audit trail
-- ---------------------------------------------------------------------
-- Every change of a tap's stored status, automatic or by a member
CREATE TABLE status_history (
    history_id      SERIAL PRIMARY KEY,
    tap_id          VARCHAR(16)  NOT NULL REFERENCES taps(tap_id),
    from_status     VARCHAR(25)  NOT NULL,
    to_status       VARCHAR(25)  NOT NULL,
    changed_at      TIMESTAMPTZ  NOT NULL DEFAULT now(),
    changed_by      INT          REFERENCES users(user_id),
    reason          VARCHAR(200)
);

CREATE TABLE messages (
    message_id      SERIAL PRIMARY KEY,
    tap_id          VARCHAR(16)  NOT NULL REFERENCES taps(tap_id),
    channel         VARCHAR(10)  NOT NULL CHECK (channel IN ('whatsapp', 'sms', 'email')),
    message_type    VARCHAR(30)  NOT NULL,               -- bill, receipt, reminder, disconnection_notice
    bill_id         INT          REFERENCES bills(bill_id),
    payment_id      INT          REFERENCES payments(payment_id),
    sent_at         TIMESTAMPTZ  NOT NULL DEFAULT now(),
    sent_by         INT          REFERENCES users(user_id)
);

CREATE TABLE audit_log (
    log_id          BIGSERIAL PRIMARY KEY,
    user_id         INT          REFERENCES users(user_id),
    action          VARCHAR(20)  NOT NULL,               -- insert, update, reverse, correct
    table_name      VARCHAR(50)  NOT NULL,
    record_id       VARCHAR(50)  NOT NULL,
    before_value    JSONB,
    after_value     JSONB,
    at              TIMESTAMPTZ  NOT NULL DEFAULT now()
);

-- ---------------------------------------------------------------------
-- Deleting with a reason (the administrator only)
-- Compounds, households and taps are never physically removed: they are
-- hidden (deleted_at) and listed here with who, when and why, and can be restored.
-- ---------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS deleted_records (
    deleted_id   SERIAL PRIMARY KEY,
    record_type  VARCHAR(12)  NOT NULL
                 CHECK (record_type IN ('compound', 'household', 'tap', 'reading', 'payment', 'user')),
    record_ref   VARCHAR(50)  NOT NULL,              -- BD-014, BD-014-02, BD-014-02-T1, reading id, receipt no, user id
    label        VARCHAR(250) NOT NULL,              -- readable description shown in the list
    reason       VARCHAR(500) NOT NULL CHECK (length(btrim(reason)) >= 10),   -- no reason, no deletion
    detail       JSONB,                              -- counts, amount owed, or the saved reading
    restorable   BOOLEAN      NOT NULL DEFAULT TRUE, -- payments are cancelled by reversal and cannot be restored
    deleted_by   INT          NOT NULL REFERENCES users(user_id),
    deleted_at   TIMESTAMPTZ  NOT NULL DEFAULT now(),
    restored_at  TIMESTAMPTZ,
    restored_by  INT          REFERENCES users(user_id)
);
CREATE INDEX IF NOT EXISTS idx_deleted_records_type ON deleted_records (record_type, deleted_at DESC);

ALTER TABLE compounds  ADD COLUMN IF NOT EXISTS deleted_at TIMESTAMPTZ,
                       ADD COLUMN IF NOT EXISTS deleted_record_id INT REFERENCES deleted_records(deleted_id);
ALTER TABLE households ADD COLUMN IF NOT EXISTS deleted_at TIMESTAMPTZ,
                       ADD COLUMN IF NOT EXISTS deleted_record_id INT REFERENCES deleted_records(deleted_id);
ALTER TABLE taps       ADD COLUMN IF NOT EXISTS deleted_at TIMESTAMPTZ,
                       ADD COLUMN IF NOT EXISTS deleted_record_id INT REFERENCES deleted_records(deleted_id);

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

-- ---------------------------------------------------------------------
-- 8. Calculated views
-- ---------------------------------------------------------------------

-- Balance and payment status of every bill
CREATE VIEW v_bill_balance AS
SELECT b.bill_id, b.tap_id, b.period, b.units, b.rate, b.amount, b.due_date,
       COALESCE(SUM(pa.amount), 0)            AS amount_paid,
       b.amount - COALESCE(SUM(pa.amount), 0) AS balance,
       CASE
           WHEN b.amount - COALESCE(SUM(pa.amount), 0) <= 0 THEN 'paid'
           WHEN b.due_date < CURRENT_DATE                   THEN 'overdue'
           WHEN COALESCE(SUM(pa.amount), 0) > 0             THEN 'partly_paid'
           ELSE 'unpaid'
       END AS payment_status
FROM bills b
LEFT JOIN payment_allocations pa ON pa.bill_id = b.bill_id
GROUP BY b.bill_id;

-- Consecutive unpaid months, counted back from the latest overdue bill.
-- After a reconnection the count restarts: older debt stays owed (and shows in
-- the balance) but only bills after the reconnection month count towards the
-- next disconnection.
CREATE VIEW v_consecutive_unpaid AS
WITH last_reconnect AS (
    SELECT d.tap_id, max(rc.reconnected_on) AS reconnected_on
    FROM reconnections rc
    JOIN disconnections d ON d.disconnection_id = rc.disconnection_id
    GROUP BY d.tap_id
),
ranked AS (
    SELECT b.tap_id, b.period, b.balance > 0 AS owing,
           ROW_NUMBER() OVER (PARTITION BY b.tap_id ORDER BY b.period DESC) AS rn
    FROM v_bill_balance b
    LEFT JOIN last_reconnect lr ON lr.tap_id = b.tap_id
    WHERE b.due_date < CURRENT_DATE
      AND (lr.reconnected_on IS NULL OR b.period > to_char(lr.reconnected_on, 'YYYY-MM'))
)
SELECT tap_id,
       COALESCE(MIN(rn) FILTER (WHERE NOT owing), MAX(rn) + 1) - 1 AS consecutive_unpaid_months
FROM ranked
GROUP BY tap_id;

-- Next month's previous reading (carry-forward).
-- Normally the last confirmed reading; after a reconnection, the reading taken
-- at reconnection; for a brand-new meter, its start reading.
CREATE VIEW v_next_previous_reading AS
SELECT m.tap_id, m.meter_id,
       COALESCE(
           (SELECT rc.reading_at_reconnection
              FROM reconnections rc
              JOIN disconnections d ON d.disconnection_id = rc.disconnection_id
             WHERE d.tap_id = m.tap_id
               AND rc.reading_at_reconnection IS NOT NULL
               AND rc.recorded_at > COALESCE((SELECT max(r.read_at) FROM meter_readings r
                                               WHERE r.meter_id = m.meter_id),
                                              m.installed_on::timestamptz)
             ORDER BY rc.recorded_at DESC LIMIT 1),
           (SELECT r.current_reading FROM meter_readings r
             WHERE r.meter_id = m.meter_id ORDER BY r.period DESC LIMIT 1),
           m.start_reading) AS previous_reading
FROM meters m
WHERE m.removed_on IS NULL;

-- One row per tap: everything on the committee's registration form
CREATE VIEW v_tap_register AS
SELECT
    c.compound_name, c.compound_no,
    h.head_name        AS household_name,
    h.household_no,
    k.name             AS kabilo,
    h.phone, h.whatsapp,
    t.tap_id           AS tap_number,
    CASE
        WHEN t.status <> 'connected' THEN t.status
        WHEN COALESCE(cu.consecutive_unpaid_months, 0) >=
             (SELECT value::INT FROM settings WHERE key = 'unpaid_months_to_disconnect')
                                                THEN 'due_for_disconnection'
        WHEN lb.payment_status = 'overdue'      THEN 'overdue'
        WHEN lb.balance > 0
          OR t.opening_balance > t.opening_balance_paid THEN 'payment_due'
        ELSE 'connected'
    END                AS connection_status,
    t.connection_date,
    lr.previous_reading   AS previous_unit,
    lr.current_reading    AS current_unit,
    lr.units              AS unit_consumed,
    lb.amount             AS amount_payable,
    lb.amount_paid,
    t.opening_balance - t.opening_balance_paid
      + COALESCE((SELECT SUM(balance) FROM v_bill_balance x WHERE x.tap_id = t.tap_id), 0)
                          AS total_balance,
    lb.payment_status,
    lp.paid_on            AS last_payment_date,
    lp.method             AS last_payment_method,
    COALESCE(cu.consecutive_unpaid_months, 0) AS consecutive_unpaid_months,
    ld.disconnected_on    AS last_disconnection_date,
    lrc.reconnected_on    AS last_reconnection_date,
    t.note
FROM taps t
JOIN households h ON h.household_id = t.household_id
JOIN compounds  c ON c.compound_id  = h.compound_id
JOIN kabilos    k ON k.kabilo_id    = c.kabilo_id
LEFT JOIN LATERAL (SELECT * FROM meter_readings r WHERE r.tap_id = t.tap_id
                   ORDER BY r.period DESC LIMIT 1) lr ON TRUE
LEFT JOIN LATERAL (SELECT * FROM v_bill_balance b WHERE b.tap_id = t.tap_id
                   ORDER BY b.period DESC LIMIT 1) lb ON TRUE
LEFT JOIN LATERAL (SELECT * FROM payments p WHERE p.tap_id = t.tap_id AND p.payment_type = 'water_bill'
                   ORDER BY p.paid_on DESC, p.payment_id DESC LIMIT 1) lp ON TRUE
LEFT JOIN LATERAL (SELECT * FROM disconnections d WHERE d.tap_id = t.tap_id
                   ORDER BY d.disconnected_on DESC LIMIT 1) ld ON TRUE
LEFT JOIN LATERAL (SELECT rc.* FROM reconnections rc
                   JOIN disconnections d2 ON d2.disconnection_id = rc.disconnection_id
                   WHERE d2.tap_id = t.tap_id
                   ORDER BY rc.reconnected_on DESC LIMIT 1) lrc ON TRUE
LEFT JOIN v_consecutive_unpaid cu ON cu.tap_id = t.tap_id
WHERE t.deleted_at IS NULL;      -- deleted taps (and everything under a deleted household or compound) are hidden

-- The Due for Disconnection page
CREATE VIEW v_due_for_disconnection AS
SELECT kabilo, compound_no, compound_name, household_name, tap_number,
       consecutive_unpaid_months, total_balance AS outstanding
FROM v_tap_register
WHERE connection_status = 'due_for_disconnection'
ORDER BY kabilo, compound_no;

-- Useful indexes for search
CREATE INDEX idx_compounds_kabilo  ON compounds(kabilo_id);
CREATE INDEX idx_households_comp   ON households(compound_id);
CREATE INDEX idx_households_phone  ON households(phone);
CREATE INDEX idx_taps_household    ON taps(household_id);
CREATE INDEX idx_bills_tap_period  ON bills(tap_id, period);
CREATE INDEX idx_payments_tap      ON payments(tap_id);
