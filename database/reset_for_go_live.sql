-- =====================================================================
-- Sotokoi Water: erase ALL test records and start clean.
--
-- KEEPS : the three Kabilos, the settings (price, fees, rules) and the letterhead.
-- ERASES: every user, compound, household, tap, meter, reading, bill, payment,
--         disconnection, message, deleted-record and audit entry.
-- RESETS: compound numbering (the next compound is BD-001, CT-001, FR-001) and the
--         next receipt number.
--
-- THIS CANNOT BE UNDONE. Only for the practice database on your own computer,
-- never for the live system after the community has started using it.
--
-- How to run (PowerShell, one line; change 552 to the real next paper receipt number):
--   psql -U postgres -d sotokoi -v confirm=YES -v next_receipt=552 -f database\reset_for_go_live.sql
-- =====================================================================

\if :{?db}
\else
  \set db sotokoi
\endif
\if :{?next_receipt}
\else
  \set next_receipt 552
\endif

-- Safety 1: you must say YES on the command line
\if :{?confirm}
\else
  \echo 'STOPPED. Nothing was erased. Add  -v confirm=YES  to the command to really erase everything.'
  \quit
\endif
SELECT (:'confirm' = 'YES') AS confirmed \gset
\if :confirmed
\else
  \echo 'STOPPED. Nothing was erased. The word must be exactly YES (capital letters).'
  \quit
\endif

-- Safety 2: only the practice database called "sotokoi" (protects the live cloud database)
SELECT (current_database() = :'db') AS right_database \gset
\if :right_database
\else
  \echo 'STOPPED. This is not the practice database. Nothing was erased.'
  \quit
\endif

BEGIN;

TRUNCATE user_kabilos, tap_transfers, meters, billing_periods, meter_readings, reading_skips,
         bills, payments, payment_allocations, disconnections, reconnections, status_history,
         messages, audit_log, deleted_records, password_resets, taps, households, compounds
         RESTART IDENTITY;

UPDATE settings   SET changed_by = NULL;
UPDATE letterhead SET changed_by = NULL;
UPDATE kabilos    SET last_compound_seq = 0;
UPDATE settings   SET value = :'next_receipt', changed_at = now() WHERE key = 'next_receipt_no';
DELETE FROM users;
ALTER SEQUENCE users_user_id_seq RESTART WITH 1;

COMMIT;

\echo ''
\echo 'Done. Everything is empty. What is left:'
SELECT (SELECT count(*) FROM users)     AS users,
       (SELECT count(*) FROM taps)      AS taps,
       (SELECT count(*) FROM payments)  AS payments,
       (SELECT count(*) FROM kabilos)   AS kabilos,
       (SELECT value FROM settings WHERE key = 'next_receipt_no') AS next_receipt_no;
\echo 'Next: open the app and use First-time setup to create the real administrator.'
