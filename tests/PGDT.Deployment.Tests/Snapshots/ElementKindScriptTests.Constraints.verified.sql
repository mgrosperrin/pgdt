-- Deployment script of PGDT 1.0.0
-- Source: Shop 1.0.0, PostgreSQL 18
-- Target: db, PostgreSQL 18
-- Steps: 19
-- Run it with: psql -v ON_ERROR_STOP=1 -f <this file>

-- pgdt: Prepare the session
SET client_encoding = 'UTF8';
SET standard_conforming_strings = on;

-- pgdt: Stop if step 7 would destroy data
BEGIN;
LOCK TABLE "app"."right_side" IN ACCESS EXCLUSIVE MODE;
DO $pgdt$
BEGIN
  IF EXISTS (SELECT FROM "app"."right_side") THEN
    RAISE EXCEPTION USING MESSAGE = 'pgdt: step 7 would destroy data. The rows of the table app.right_side are lost.',
      HINT = 'Save the data, or set the option blockOnPossibleDataLoss to false.';
  END IF;
END
$pgdt$;

-- pgdt: Stop if step 8 would destroy data
LOCK TABLE "app"."left_side" IN ACCESS EXCLUSIVE MODE;
DO $pgdt$
BEGIN
  IF EXISTS (SELECT FROM "app"."left_side") THEN
    RAISE EXCEPTION USING MESSAGE = 'pgdt: step 8 would destroy data. The rows of the table app.left_side are lost.',
      HINT = 'Save the data, or set the option blockOnPossibleDataLoss to false.';
  END IF;
END
$pgdt$;

-- pgdt: step 1/19: Drop the constraint app.t.reference
ALTER TABLE "app"."t" DROP CONSTRAINT "reference";

-- pgdt: step 2/19: Drop the constraint app.right_side.right_side_other_fkey
ALTER TABLE "app"."right_side" DROP CONSTRAINT "right_side_other_fkey";

-- pgdt: step 3/19: Drop the constraint app.t.changed
ALTER TABLE "app"."t" DROP CONSTRAINT "changed";

-- pgdt: step 4/19: Drop the constraint app.t.dropped
ALTER TABLE "app"."t" DROP CONSTRAINT "dropped";

-- pgdt: step 5/19: Drop the constraint app.t.t_key
ALTER TABLE "app"."t" DROP CONSTRAINT "t_key";

-- pgdt: step 6/19: Drop the constraint app.t.timing
ALTER TABLE "app"."t" DROP CONSTRAINT "timing";

-- pgdt: step 7/19: Drop the table app.right_side
DROP TABLE "app"."right_side";

-- pgdt: step 8/19: Drop the table app.left_side
DROP TABLE "app"."left_side";

-- pgdt: step 9/19: Create the table app.employee
CREATE TABLE "app"."employee" (
    "id" integer NOT NULL,
    "code" character varying(9),
    "team" integer,
    CONSTRAINT "employee_pkey" PRIMARY KEY ("id"),
    CONSTRAINT "employee_code" UNIQUE ("code"),
    CONSTRAINT "positive" CHECK (id > 0)
);

-- pgdt: step 10/19: Change the comment of the constraint app.employee.positive
COMMENT ON CONSTRAINT "positive" ON "app"."employee" IS 'y';

-- pgdt: step 11/19: Accept NULL in the column app.t.b
ALTER TABLE "app"."t" ALTER COLUMN "b" DROP NOT NULL;

-- pgdt: step 12/19: Create the constraint app.t.changed
ALTER TABLE "app"."t" ADD CONSTRAINT "changed" CHECK (b > 1);

-- pgdt: step 13/19: Create the constraint app.t.t_key
ALTER TABLE "app"."t" ADD CONSTRAINT "t_key" PRIMARY KEY ("a");

-- pgdt: step 14/19: Create the constraint app.t.timing
ALTER TABLE "app"."t" ADD CONSTRAINT "timing" UNIQUE ("b") DEFERRABLE INITIALLY DEFERRED;

-- pgdt: step 15/19: Create the table app.team
CREATE TABLE "app"."team" (
    "id" integer NOT NULL,
    "leader" integer,
    CONSTRAINT "team_pkey" PRIMARY KEY ("id")
);

-- pgdt: step 16/19: Create the constraint app.employee.employee_team
ALTER TABLE "app"."employee" ADD CONSTRAINT "employee_team" FOREIGN KEY ("team") REFERENCES "app"."team" ("id");

-- pgdt: step 17/19: Create the constraint app.t.reference
ALTER TABLE "app"."t" ADD CONSTRAINT "reference" FOREIGN KEY ("c") REFERENCES "app"."t" ("a") ON DELETE CASCADE;

-- pgdt: step 18/19: Create the constraint app.team.team_leader
ALTER TABLE "app"."team" ADD CONSTRAINT "team_leader" FOREIGN KEY ("leader") REFERENCES "app"."employee" ("id") ON DELETE SET NULL DEFERRABLE;

-- pgdt: step 19/19: Change the comment of the constraint app.team.team_leader
COMMENT ON CONSTRAINT "team_leader" ON "app"."team" IS 'x';
COMMIT;
