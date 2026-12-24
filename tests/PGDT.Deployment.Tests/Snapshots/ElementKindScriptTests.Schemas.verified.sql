-- Deployment script of PGDT 1.0.0
-- Source: Shop 1.0.0, PostgreSQL 18
-- Target: db, PostgreSQL 18
-- Steps: 4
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
  FROM pg_catalog.unnest(ARRAY['app owner']::pg_catalog.text[]) AS r (name)
  WHERE NOT EXISTS (SELECT FROM pg_catalog.pg_roles p WHERE p.rolname = r.name);
  IF missing IS NOT NULL THEN
    RAISE EXCEPTION USING MESSAGE = 'pgdt: these roles do not exist, and PGDT never creates a role: ' || missing;
  END IF;
END
$pgdt$;

-- pgdt: step 1/4: Drop the schema old
DROP SCHEMA "old";

-- pgdt: step 2/4: Create the schema "Odd ""one"" name"
CREATE SCHEMA "Odd ""one"" name" AUTHORIZATION "app owner";

-- pgdt: step 3/4: Set the comment of the schema app
COMMENT ON SCHEMA "app" IS 'It''s
new';

-- pgdt: step 4/4: Rename the schema previous to renamed
ALTER SCHEMA "previous" RENAME TO "renamed";
COMMIT;
