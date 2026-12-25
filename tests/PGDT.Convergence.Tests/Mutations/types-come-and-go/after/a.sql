CREATE TYPE new AS ENUM ('a');
CREATE DOMAIN new_too AS new CHECK (VALUE = 'a');
CREATE TYPE new_three AS (a new_too);
CREATE TYPE new_four AS RANGE (SUBTYPE = new);
CREATE TABLE t (a new, b new_too, c new_three, d new_four, e int, f new DEFAULT 'a');
CREATE TABLE new_table (a new);
