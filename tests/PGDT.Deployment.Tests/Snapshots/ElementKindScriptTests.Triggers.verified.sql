-- Deployment script of PGDT 1.0.0
-- Source: Shop 1.0.0, PostgreSQL 18
-- Target: db, PostgreSQL 18
-- Steps: 11
-- Run it with: psql -v ON_ERROR_STOP=1 -f <this file>

-- pgdt: Prepare the session
SET client_encoding = 'UTF8';
SET standard_conforming_strings = on;

-- pgdt: step 1/11: Rename the trigger public.t.old_name to public.t.new_name
BEGIN;
ALTER TRIGGER "old_name" ON "public"."t" RENAME TO "new_name";

-- pgdt: step 2/11: Drop the trigger public.t.checked
DROP TRIGGER "checked" ON "public"."t";

-- pgdt: step 3/11: Drop the trigger public.t.dropped
DROP TRIGGER "dropped" ON "public"."t";

-- pgdt: step 4/11: Create the trigger public.t."Added"
CREATE TRIGGER "Added"
BEFORE INSERT OR DELETE OR UPDATE OF "a", "b" ON "public"."t"
FOR EACH ROW
WHEN (pg_catalog.pg_trigger_depth() = 0)
EXECUTE FUNCTION "public"."f"('it''s', '1');

-- pgdt: step 5/11: Change when PostgreSQL runs the trigger public.t."Added"
ALTER TABLE "public"."t" ENABLE ALWAYS TRIGGER "Added";

-- pgdt: step 6/11: Change the comment of the trigger public.t."Added"
COMMENT ON TRIGGER "Added" ON "public"."t" IS 'x';

-- pgdt: step 7/11: Replace the trigger public.t.changed
CREATE OR REPLACE TRIGGER "changed"
AFTER UPDATE ON "public"."t"
REFERENCING OLD TABLE AS "o" NEW TABLE AS "n"
FOR EACH STATEMENT
EXECUTE FUNCTION "public"."f"();

-- pgdt: step 8/11: Change when PostgreSQL runs the trigger public.t.changed
ALTER TABLE "public"."t" DISABLE TRIGGER "changed";

-- pgdt: step 9/11: Change when PostgreSQL runs the trigger public.t.state
ALTER TABLE "public"."t" ENABLE TRIGGER "state";

-- pgdt: step 10/11: Create the trigger public.v.instead
CREATE TRIGGER "instead"
INSTEAD OF INSERT ON "public"."v"
FOR EACH ROW
EXECUTE FUNCTION "public"."f"();

-- pgdt: step 11/11: Create the trigger public.t.checked
CREATE CONSTRAINT TRIGGER "checked"
AFTER INSERT ON "public"."t"
FROM "public"."t"
DEFERRABLE INITIALLY DEFERRED
FOR EACH ROW
EXECUTE FUNCTION "public"."f"();
COMMIT;
