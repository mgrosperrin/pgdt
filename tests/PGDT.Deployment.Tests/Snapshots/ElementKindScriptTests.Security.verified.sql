-- Deployment script of PGDT 1.0.0
-- Source: Shop 1.0.0, PostgreSQL 18
-- Target: db, PostgreSQL 18
-- Steps: 30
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
  FROM pg_catalog.unnest(ARRAY['app owner', 'bob', 'old', 'reader', 'writer']::pg_catalog.text[]) AS r (name)
  WHERE NOT EXISTS (SELECT FROM pg_catalog.pg_roles p WHERE p.rolname = r.name);
  IF missing IS NOT NULL THEN
    RAISE EXCEPTION USING MESSAGE = 'pgdt: these roles do not exist, and PGDT never creates a role: ' || missing;
  END IF;
END
$pgdt$;

-- pgdt: step 1/30: Rename app.t.old_name to app.t.new_name
ALTER POLICY "old_name" ON "app"."t" RENAME TO "new_name";

-- pgdt: step 2/30: Drop app.t.again
DROP POLICY "again" ON "app"."t";

-- pgdt: step 3/30: Drop app.t.dropped
DROP POLICY "dropped" ON "app"."t";

-- pgdt: step 4/30: Take EXECUTE on functions(bob) from public
ALTER DEFAULT PRIVILEGES FOR ROLE "bob" REVOKE EXECUTE ON FUNCTIONS FROM PUBLIC;

-- pgdt: step 5/30: Create the schema added
CREATE SCHEMA "added" AUTHORIZATION "app owner";

-- pgdt: step 6/30: Make bob the owner of app
ALTER SCHEMA "app" OWNER TO "bob";

-- pgdt: step 7/30: Give USAGE on app to public
GRANT USAGE ON SCHEMA "app" TO PUBLIC;

-- pgdt: step 8/30: Give USAGE on app to reader
GRANT USAGE ON SCHEMA "app" TO "reader";

-- pgdt: step 9/30: Give SELECT on app.tables(bob) to reader
ALTER DEFAULT PRIVILEGES FOR ROLE "bob" IN SCHEMA "app" GRANT SELECT ON TABLES TO "reader";

-- pgdt: step 10/30: Make bob the owner of app.d
ALTER DOMAIN "app"."d" OWNER TO "bob";

-- pgdt: step 11/30: Take USAGE on app.d from public
REVOKE USAGE ON DOMAIN "app"."d" FROM PUBLIC;

-- pgdt: step 12/30: Make bob the owner of app.mood
ALTER TYPE "app"."mood" OWNER TO "bob";

-- pgdt: step 13/30: Make bob the owner of app.f(integer)
ALTER FUNCTION "app"."f"(integer) OWNER TO "bob";

-- pgdt: step 14/30: Take EXECUTE on app.f(integer) from public
REVOKE EXECUTE ON FUNCTION "app"."f"(integer) FROM PUBLIC;

-- pgdt: step 15/30: Make bob the owner of app.mv
ALTER MATERIALIZED VIEW "app"."mv" OWNER TO "bob";

-- pgdt: step 16/30: Make bob the owner of app.p()
ALTER PROCEDURE "app"."p"() OWNER TO "bob";

-- pgdt: step 17/30: Make bob the owner of app.s
ALTER SEQUENCE "app"."s" OWNER TO "bob";

-- pgdt: step 18/30: Make app owner the owner of app.t
ALTER TABLE "app"."t" OWNER TO "app owner";

-- pgdt: step 19/30: Take DELETE on app.t from old
REVOKE DELETE ON TABLE "app"."t" FROM "old";

-- pgdt: step 20/30: Give SELECT, INSERT, UPDATE, DELETE, TRUNCATE, REFERENCES, TRIGGER, MAINTAIN on app.t to writer
GRANT SELECT, INSERT, UPDATE, DELETE, TRUNCATE, REFERENCES, TRIGGER, MAINTAIN ON TABLE "app"."t" TO "writer";

-- pgdt: step 21/30: Give SELECT on app.t to reader, with the right to give it to others
GRANT SELECT ON TABLE "app"."t" TO "reader" WITH GRANT OPTION;

-- pgdt: step 22/30: FORCE row level security for app.t
ALTER TABLE "app"."t" FORCE ROW LEVEL SECURITY;

-- pgdt: step 23/30: Change app.t.changed
ALTER POLICY "changed" ON "app"."t"
TO "bob"
USING (id > 1);

-- pgdt: step 24/30: Make bob the owner of app.v
ALTER VIEW "app"."v" OWNER TO "bob";

-- pgdt: step 25/30: Give SELECT on app.v to reader
GRANT SELECT ON TABLE "app"."v" TO "reader";

-- pgdt: step 26/30: Give SELECT, UPDATE on app.t."Name" to bob
GRANT SELECT ("Name"), UPDATE ("Name") ON TABLE "app"."t" TO "bob";

-- pgdt: step 27/30: Give SELECT on app.t.id to bob
GRANT SELECT ("id") ON TABLE "app"."t" TO "bob";

-- pgdt: step 28/30: Create app.t."Added"
CREATE POLICY "Added" ON "app"."t"
AS RESTRICTIVE
FOR UPDATE
TO "bob", "reader"
USING ("Name" = 'it''s')
WITH CHECK (id > 0);

-- pgdt: step 29/30: Set the comment of app.t."Added"
COMMENT ON POLICY "Added" ON "app"."t" IS 'x';

-- pgdt: step 30/30: Create app.t.again
CREATE POLICY "again" ON "app"."t"
FOR DELETE
TO PUBLIC
USING (true);
COMMIT;
