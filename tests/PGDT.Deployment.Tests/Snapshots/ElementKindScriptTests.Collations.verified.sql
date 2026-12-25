-- Deployment script of PGDT 1.0.0
-- Source: Shop 1.0.0, PostgreSQL 18
-- Target: db, PostgreSQL 18
-- Steps: 17
-- Run it with: psql -v ON_ERROR_STOP=1 -f <this file>

-- pgdt: Prepare the session
SET client_encoding = 'UTF8';
SET standard_conforming_strings = on;

-- pgdt: step 1/17: Rename app.old_name (collation) to app.new_name
BEGIN;
ALTER COLLATION "app"."old_name" RENAME TO "new_name";

-- pgdt: step 2/17: Drop app.dropped (collation)
DROP COLLATION "app"."dropped";

-- pgdt: step 3/17: Create app.added (collation)
CREATE COLLATION "app"."added" (LC_COLLATE = 'C', LC_CTYPE = 'POSIX');

-- pgdt: step 4/17: Set the comment of app.added (collation)
COMMENT ON COLLATION "app"."added" IS 'x';

-- pgdt: step 5/17: Rename the old version of app.changed (collation) to app.changed_pgdt, until nothing uses it
-- PostgreSQL cannot change this in place
ALTER COLLATION "app"."changed" RENAME TO "changed_pgdt";

-- pgdt: step 6/17: Create app.changed (collation)
CREATE COLLATION "app"."changed" (PROVIDER = icu, LOCALE = 'de-u-ks-level2', DETERMINISTIC = false, RULES = '&a < b');

-- pgdt: step 7/17: Set the comment of app.changed (collation)
COMMENT ON COLLATION "app"."changed" IS 'y';

-- pgdt: step 8/17: Set the comment of app.new_name (collation)
COMMENT ON COLLATION "app"."new_name" IS 'z';

-- pgdt: step 9/17: Change the type of the attribute app.pair.a
ALTER TYPE "app"."pair" ALTER ATTRIBUTE "a" TYPE text COLLATE "app"."changed";

-- pgdt: step 10/17: Rename the old version of the type app.word to app.word_pgdt, until nothing uses it
-- It needs the collation app.changed, which is dropped or changed.
ALTER DOMAIN "app"."word" RENAME TO "word_pgdt";

-- pgdt: step 11/17: Create the type app.word
-- It needs the collation app.changed, which is dropped or changed.
CREATE DOMAIN "app"."word" AS text COLLATE "app"."changed";

-- pgdt: step 12/17: Remove the default value of the column app.t.a
ALTER TABLE "app"."t" ALTER COLUMN "a" DROP DEFAULT;

-- pgdt: step 13/17: Change the collation of the column app.t.a
ALTER TABLE "app"."t" ALTER COLUMN "a" TYPE text COLLATE "app"."changed";

-- pgdt: step 14/17: Change the default value of the column app.t.a
ALTER TABLE "app"."t" ALTER COLUMN "a" SET DEFAULT 'x';

-- pgdt: step 15/17: Convert the column app.t.b to the new version of the type app.word
-- The type app.word is replaced by a new version
ALTER TABLE "app"."t" ALTER COLUMN "b" TYPE app.word USING "b"::text::app.word;

-- pgdt: step 16/17: Drop the type app.word
-- It needs the collation app.changed, which is dropped or changed.
DROP DOMAIN "app"."word_pgdt";

-- pgdt: step 17/17: Drop app.changed (collation)
DROP COLLATION "app"."changed_pgdt";
COMMIT;
