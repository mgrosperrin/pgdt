-- Deployment script of PGDT 1.0.0
-- Source: Shop 1.0.0, PostgreSQL 18
-- Target: db, PostgreSQL 18
-- Steps: 12
-- Run it with: psql -v ON_ERROR_STOP=1 -f <this file>

-- pgdt: Prepare the session
SET client_encoding = 'UTF8';
SET standard_conforming_strings = on;

-- pgdt: step 1/12: Drop the index app.t.changed
BEGIN;
DROP INDEX "app"."changed";

-- pgdt: step 2/12: Drop the index app.t.dropped
DROP INDEX "app"."dropped";

-- pgdt: step 3/12: Create the table app.new_table
CREATE TABLE "app"."new_table" (
    "a" integer
);

-- pgdt: step 4/12: Create the index app.new_table.of_new_table
CREATE INDEX "of_new_table" ON "app"."new_table" ("a");

-- pgdt: step 5/12: Create the constraint app.t.booked
ALTER TABLE "app"."t" ADD CONSTRAINT "booked" EXCLUDE USING "gist" ("r" WITH &&) WHERE (a > 0);

-- pgdt: step 6/12: Change the storage parameters of app.t.key
ALTER INDEX "app"."key" SET ("fillfactor" = 70);

-- pgdt: step 7/12: Create the index app.t."Added"
CREATE UNIQUE INDEX "Added" ON "app"."t" ("a" DESC, (pg_catalog.lower(b)) COLLATE "pg_catalog"."C" "pg_catalog"."text_pattern_ops" NULLS FIRST) INCLUDE ("c") NULLS NOT DISTINCT WITH ("fillfactor" = 80) TABLESPACE "fast" WHERE b IS NOT NULL;

-- pgdt: step 8/12: Create the index app.t.changed
CREATE INDEX "changed" ON "app"."t" ("a", "b");

-- pgdt: step 9/12: Change the comment of the index app.t.changed
COMMENT ON INDEX "app"."changed" IS 'x';

-- pgdt: step 10/12: Rename the index app.t.old_name to app.t.new_name
ALTER INDEX "app"."old_name" RENAME TO "new_name";

-- pgdt: step 11/12: Change the storage parameters of app.t.stored
ALTER INDEX "app"."stored" SET ("fastupdate" = 'false');

-- pgdt: step 12/12: Change the storage parameters of app.t.stored
ALTER INDEX "app"."stored" RESET ("gin_pending_list_limit");
COMMIT;
