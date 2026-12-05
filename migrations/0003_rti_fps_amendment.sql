-- ---------------------------------------------------------------------------
-- SNOV-296: Amend an accepted FPS by further submission.
--
-- An accepted submission is terminal and never mutated (see 0002 guard). The
-- correction is a new FPS row that points back at the one it amends. The link
-- lives on the NEW row only; the original is untouched. The reverse direction
-- is recorded as an insert-only event on the original's audit trail.
-- Script is idempotent: safe to re-run.
-- ---------------------------------------------------------------------------

ALTER TABLE rti.rti_submissions
    ADD COLUMN IF NOT EXISTS amends_submission_id uuid NULL
        REFERENCES rti.rti_submissions (id),
    ADD COLUMN IF NOT EXISTS amendment_reason varchar(500) NULL;

ALTER TABLE rti.rti_submissions
    DROP CONSTRAINT IF EXISTS ck_rti_submissions_amendment;
ALTER TABLE rti.rti_submissions
    ADD CONSTRAINT ck_rti_submissions_amendment
    CHECK (amends_submission_id IS NULL
           OR (submission_type = 'Fps' AND amends_submission_id <> id));

CREATE INDEX IF NOT EXISTS ix_rti_submissions_amends
    ON rti.rti_submissions (amends_submission_id)
    WHERE amends_submission_id IS NOT NULL;

-- One accepted ORIGINAL FPS per pay run. An accepted amendment is a further FPS
-- for the same pay run, so it must sit outside this constraint.
DROP INDEX IF EXISTS rti.ix_rti_submissions_unique_accepted_fps;
CREATE UNIQUE INDEX ix_rti_submissions_unique_accepted_fps
    ON rti.rti_submissions (tenant_id, pay_run_id)
    WHERE status = 'Accepted' AND submission_type = 'Fps' AND amends_submission_id IS NULL;
