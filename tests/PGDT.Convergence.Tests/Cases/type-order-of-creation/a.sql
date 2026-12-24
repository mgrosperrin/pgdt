CREATE TABLE a (x z_last, y z_domain, w z_row);
CREATE TYPE a_first AS (x z_last, y z_domain[]);
CREATE DOMAIN z_domain AS z_last CHECK (VALUE <> 'b');
CREATE TYPE z_last AS ENUM ('a', 'b');
CREATE TYPE z_row AS (r z_table);
CREATE TABLE z_table (a int);
