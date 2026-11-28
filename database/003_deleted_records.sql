-- Run once on an existing database (safe to run again).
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

-- Hide deleted taps from the register view
CREATE OR REPLACE VIEW v_tap_register AS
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
WHERE t.deleted_at IS NULL;
