-- Deployment script of PGDT 1.0.0
-- Source: Shop 1.0.0, PostgreSQL 18
-- Target: db, PostgreSQL 18
-- Steps: 6
-- Run it with: psql -v ON_ERROR_STOP=1 -f <this file>

-- pgdt: Prepare the session
SET client_encoding = 'UTF8';
SET standard_conforming_strings = on;

-- pgdt: Stop if step 1 would destroy data
BEGIN;
DO $pgdt$
BEGIN
  IF EXISTS (SELECT FROM pg_catalog.pg_depend d
    JOIN pg_catalog.pg_extension e ON e.oid = d.refobjid
    JOIN pg_catalog.pg_class c ON c.oid = d.objid AND c.relkind IN ('r', 'p', 'm')
    WHERE d.refclassid = 'pg_catalog.pg_extension'::pg_catalog.regclass AND d.classid = 'pg_catalog.pg_class'::pg_catalog.regclass
        AND d.deptype = 'e' AND e.extname = 'pg_trgm') THEN
    RAISE EXCEPTION USING MESSAGE = 'pgdt: step 1 would destroy data. The tables of the extension pg_trgm go with it.',
      HINT = 'Save the data, or set the option blockOnPossibleDataLoss to false.';
  END IF;
END
$pgdt$;

-- pgdt: step 1/6: Drop the extension pg_trgm
DROP EXTENSION "pg_trgm";

-- pgdt: step 2/6: Create the extension earthdistance
CREATE EXTENSION "earthdistance" WITH SCHEMA "public" CASCADE;

-- pgdt: step 3/6: Update the extension hstore to version 1.8
ALTER EXTENSION "hstore" UPDATE TO '1.8';

-- pgdt: step 4/6: Set the comment of the extension hstore
COMMENT ON EXTENSION "hstore" IS 'Pairs';

-- pgdt: step 5/6: Create the schema two
CREATE SCHEMA "two";

-- pgdt: step 6/6: Move the extension citext to the schema two
ALTER EXTENSION "citext" SET SCHEMA "two";
COMMIT;
