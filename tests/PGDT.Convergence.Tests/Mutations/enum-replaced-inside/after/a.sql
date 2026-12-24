CREATE TYPE e AS ENUM ('b', 'a');
CREATE TYPE c AS (x int, y e, z e[]);
CREATE DOMAIN d AS e DEFAULT 'a' CHECK (VALUE <> 'b');
CREATE TYPE r AS RANGE (SUBTYPE = e);
CREATE TABLE t (c c, d d, r r, cs c[], m r_multirange, e e DEFAULT 'a', CHECK ((c).y <> 'b'));
CREATE INDEX i ON t (d, r);
