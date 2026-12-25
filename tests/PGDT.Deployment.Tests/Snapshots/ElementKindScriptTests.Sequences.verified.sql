-- Deployment script of PGDT 1.0.0
-- Source: Shop 1.0.0, PostgreSQL 18
-- Target: db, PostgreSQL 18
-- Steps: 7
-- Run it with: psql -v ON_ERROR_STOP=1 -f <this file>

-- pgdt: Prepare the session
SET client_encoding = 'UTF8';
SET standard_conforming_strings = on;

-- pgdt: step 1/7: Rename the sequence app.previous to app.renamed
BEGIN;
ALTER SEQUENCE "app"."previous" RENAME TO "renamed";

-- pgdt: step 2/7: Drop the sequence app.dropped
DROP SEQUENCE "app"."dropped";

-- pgdt: step 3/7: Create the sequence app.added
CREATE SEQUENCE "app"."added" AS smallint INCREMENT BY -1 CYCLE;

-- pgdt: step 4/7: Change the options of the sequence app.changed
ALTER SEQUENCE "app"."changed" AS bigint INCREMENT BY 1 MINVALUE 1 MAXVALUE 50 START WITH 1 CACHE 1 NO CYCLE;

-- pgdt: step 5/7: Change the comment of the sequence app.changed
COMMENT ON SEQUENCE "app"."changed" IS 'x';

-- pgdt: step 6/7: Change the options of the sequence app.elsewhere
ALTER SEQUENCE "app"."elsewhere" AS bigint INCREMENT BY 1 MINVALUE 1000 MAXVALUE 9223372036854775807 START WITH 1000 CACHE 1 NO CYCLE RESTART;

-- pgdt: step 7/7: Attach the sequence app.owned to the column app.t.id
ALTER SEQUENCE "app"."owned" OWNED BY "app"."t"."id";
COMMIT;
