CREATE TYPE address AS (street text, "Number" int, zip varchar(5) COLLATE "C", tags text[], price numeric(5, 2));
COMMENT ON TYPE address IS 'Where';
COMMENT ON COLUMN address."Number" IS 'In the street';
CREATE TYPE person AS (name text, home address, others address[]);
CREATE TYPE nothing AS ();
