CREATE TYPE gone AS ENUM ('a');
CREATE DOMAIN gone_too AS gone CHECK (VALUE = 'a');
CREATE TYPE gone_three AS (a gone_too);
CREATE TYPE gone_four AS RANGE (SUBTYPE = gone);
CREATE TABLE t (a gone, b gone_too, c gone_three, d gone_four, e int, f text);
CREATE TABLE gone_table (a gone);
