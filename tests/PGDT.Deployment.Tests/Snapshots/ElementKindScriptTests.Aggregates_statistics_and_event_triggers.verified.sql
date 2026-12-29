-- Deployment script of PGDT 1.0.0
-- Source: Shop 1.0.0, PostgreSQL 18
-- Target: db, PostgreSQL 18
-- Steps: 22
-- Run it with: psql -v ON_ERROR_STOP=1 -f <this file>

-- pgdt: Prepare the session
SET client_encoding = 'UTF8';
SET standard_conforming_strings = on;

-- pgdt: Check that the roles exist
BEGIN;
DO $pgdt$
DECLARE
  missing text;
BEGIN
  SELECT pg_catalog.string_agg(r.name, ', ' ORDER BY r.name COLLATE pg_catalog."C") INTO missing
  FROM pg_catalog.unnest(ARRAY['bob', 'reader']::pg_catalog.text[]) AS r (name)
  WHERE NOT EXISTS (SELECT FROM pg_catalog.pg_roles p WHERE p.rolname = r.name);
  IF missing IS NOT NULL THEN
    RAISE EXCEPTION USING MESSAGE = 'pgdt: these roles do not exist, and PGDT never creates a role: ' || missing;
  END IF;
END
$pgdt$;

-- pgdt: step 1/22: Rename app.old_name() (aggregate) to app.new_name()
ALTER AGGREGATE "app"."old_name"(*) RENAME TO "new_name";

-- pgdt: step 2/22: Drop dropped (event trigger)
DROP EVENT TRIGGER "dropped";

-- pgdt: step 3/22: Drop the view app.v
DROP VIEW "app"."v";

-- pgdt: step 4/22: Drop app.stats_dropped (extended statistics)
DROP STATISTICS "app"."stats_dropped";

-- pgdt: step 5/22: Drop app.replaced(integer) (aggregate)
DROP AGGREGATE "app"."replaced"(integer);

-- pgdt: step 6/22: Drop app.dropped(integer) (aggregate)
DROP AGGREGATE "app"."dropped"(integer);

-- pgdt: step 7/22: Create app.added("any") (aggregate)
CREATE AGGREGATE "app"."added"(VARIADIC "any" ORDER BY VARIADIC "any") (
    SFUNC = "pg_catalog"."ordered_set_transition_multi",
    STYPE = internal,
    FINALFUNC = "pg_catalog"."rank_final",
    FINALFUNC_EXTRA,
    HYPOTHETICAL
);

-- pgdt: step 8/22: Create app.replaced(integer) (aggregate)
CREATE AGGREGATE "app"."replaced"(integer) (
    SFUNC = "pg_catalog"."int8pl",
    STYPE = bigint
);

-- pgdt: step 9/22: Set the comment of app.replaced(integer) (aggregate)
COMMENT ON AGGREGATE "app"."replaced"(integer) IS 'x';

-- pgdt: step 10/22: Give EXECUTE on app.replaced(integer) to reader
GRANT EXECUTE ON FUNCTION "app"."replaced"(integer) TO "reader";

-- pgdt: step 11/22: Change app.changed(integer) (aggregate)
CREATE OR REPLACE AGGREGATE "app"."changed"("a" integer) (
    SFUNC = "app"."add",
    STYPE = integer,
    SSPACE = 8,
    COMBINEFUNC = "app"."add",
    INITCOND = '0',
    MSFUNC = "app"."add",
    MINVFUNC = "pg_catalog"."int4mi",
    MSTYPE = integer,
    SORTOP = <,
    PARALLEL = SAFE
);

-- pgdt: step 12/22: Create app.stats_added (extended statistics)
CREATE STATISTICS "app"."stats_added" (mcv) ON "a", (pg_catalog.lower(c)) FROM "app"."t";

-- pgdt: step 13/22: Create app.stats_added (extended statistics)
ALTER STATISTICS "app"."stats_added" SET STATISTICS 50;

-- pgdt: step 14/22: Create the view app.v
CREATE VIEW "app"."v" ("a", "b") AS
SELECT app.replaced(a) AS a, app.changed(b) AS b FROM app.t;

-- pgdt: step 15/22: Create added (event trigger)
CREATE EVENT TRIGGER "added" ON "ddl_command_end"
WHEN TAG IN ('CREATE TABLE')
EXECUTE FUNCTION "app"."watch"();

-- pgdt: step 16/22: Create added (event trigger)
ALTER EVENT TRIGGER "added" ENABLE ALWAYS;

-- pgdt: step 17/22: Make bob the owner of added
ALTER EVENT TRIGGER "added" OWNER TO "bob";

-- pgdt: step 18/22: Change changed (event trigger)
ALTER EVENT TRIGGER "changed" DISABLE;

-- pgdt: step 19/22: Set the comment of changed (event trigger)
COMMENT ON EVENT TRIGGER "changed" IS 'x';

-- pgdt: step 20/22: Set the comment of app.stats_added (extended statistics)
COMMENT ON STATISTICS "app"."stats_added" IS 'x';

-- pgdt: step 21/22: Change app.stats_changed (extended statistics)
ALTER STATISTICS "app"."stats_changed" SET STATISTICS -1;

-- pgdt: step 22/22: Make bob the owner of app.stats_changed
ALTER STATISTICS "app"."stats_changed" OWNER TO "bob";
COMMIT;
