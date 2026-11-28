-- Run once on an existing database (safe to run again).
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
