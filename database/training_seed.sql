-- Sample data for the PRACTICE copy only. Never run this on the real database.
CREATE EXTENSION IF NOT EXISTS pgcrypto;

-- Practice logins (password for all three: Practice2026)
INSERT INTO users (full_name, phone, role, password_hash, must_change_password, can_disconnect, can_view_reports, can_download_collections, email)
VALUES
 ('Practice Admin',    '7770001', 'admin',  crypt('Practice2026', gen_salt('bf', 10)), FALSE, TRUE,  TRUE,  TRUE,  'practice-admin@example.com'),
 ('Practice Member 1', '7770002', 'member', crypt('Practice2026', gen_salt('bf', 10)), FALSE, FALSE, FALSE, FALSE, NULL),
 ('Practice Member 2', '7770003', 'member', crypt('Practice2026', gen_salt('bf', 10)), FALSE, TRUE,  TRUE,  TRUE,  NULL);

-- Member 1 works in Baduma only; Member 2 in Central only
INSERT INTO user_kabilos (user_id, kabilo_id)
SELECT u.user_id, k.kabilo_id FROM users u JOIN kabilos k ON k.name = 'Baduma'  WHERE u.phone = '7770002';
INSERT INTO user_kabilos (user_id, kabilo_id)
SELECT u.user_id, k.kabilo_id FROM users u JOIN kabilos k ON k.name = 'Central' WHERE u.phone = '7770003';

-- Practice village: 4 compounds, 9 households, each with one tap and meter
DO $$
DECLARE
  adm INT := (SELECT user_id FROM users WHERE phone = '7770001');
  c INT; h INT; t TEXT; n INT := 0;
  rec RECORD;
BEGIN
  FOR rec IN
    SELECT * FROM (VALUES
      ('Baduma',  'Practice Kunda A', 'Demba Practice',    120, 0),
      ('Baduma',  'Practice Kunda A', 'Fatou Practice',     85, 50),
      ('Baduma',  'Practice Kunda A', 'Lamin Practice',     40, 0),
      ('Baduma',  'Practice Kunda B', 'Awa Practice',      200, 120),
      ('Baduma',  'Practice Kunda B', 'Modou Practice',     15, 0),
      ('Central', 'Practice Kunda C', 'Isatou Practice',   310, 0),
      ('Central', 'Practice Kunda C', 'Bakary Practice',    95, 200),
      ('Central', 'Practice Kunda D', 'Sainabou Practice',  60, 0),
      ('Central', 'Practice Kunda D', 'Ousman Practice',   150, 30)
    ) AS v(kabilo, compound, head, start_reading, owing)
  LOOP
    n := n + 1;
    SELECT compound_id INTO c FROM compounds WHERE compound_name = rec.compound;
    IF c IS NULL THEN
      INSERT INTO compounds (compound_name, kabilo_id, created_by)
      SELECT rec.compound, kabilo_id, adm FROM kabilos WHERE name = rec.kabilo RETURNING compound_id INTO c;
    END IF;
    INSERT INTO households (compound_id, head_name, phone, created_by)
    VALUES (c, rec.head, '777' || lpad((100 + n)::text, 4, '0'), adm) RETURNING household_id INTO h;
    INSERT INTO taps (household_id, connection_date, opening_balance, created_by)
    VALUES (h, DATE '2025-01-15', rec.owing, adm) RETURNING tap_id INTO t;
    INSERT INTO meters (tap_id, serial_no, installed_on, start_reading)
    VALUES (t, 'P-' || lpad(n::text, 3, '0'), DATE '2025-01-15', rec.start_reading);
  END LOOP;
END $$;

-- Open the current month so readings and payments can be practised straight away
INSERT INTO billing_periods (period, rate_per_unit, bill_due_date)
VALUES (to_char(CURRENT_DATE, 'YYYY-MM'),
        (SELECT value::numeric FROM settings WHERE key = 'water_rate_per_unit'),
        (date_trunc('month', CURRENT_DATE) + interval '1 month' + interval '14 days')::date)
ON CONFLICT DO NOTHING;
