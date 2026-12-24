CREATE TYPE point_of_sale AS (name text, floor int);
CREATE TABLE t (p point_of_sale, l point_of_sale[], d point_of_sale DEFAULT ROW('x', 1), e point_of_sale DEFAULT '(y,2)',
    CHECK ((p).floor > 0), CHECK (p IS NOT NULL), CHECK ((p).name <> 'x' AND (p).floor < 9), CHECK (((l[1]).floor) > 0));
CREATE INDEX i ON t (((p).name));
CREATE INDEX j ON t (p);
CREATE INDEX k ON t (lower((p).name), ((p).floor + 1));
