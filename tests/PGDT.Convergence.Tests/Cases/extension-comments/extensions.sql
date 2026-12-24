-- pg_dump writes the comment that the extension already has.
CREATE EXTENSION citext;
COMMENT ON EXTENSION citext IS 'data type for case-insensitive character strings';
CREATE EXTENSION pg_trgm;
COMMENT ON EXTENSION pg_trgm IS 'Used by the search page';
