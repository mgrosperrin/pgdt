CREATE TABLE t_virtual18 (a int, b int GENERATED ALWAYS AS (a * 2) VIRTUAL, c int GENERATED ALWAYS AS (a * 3));
CREATE TABLE t_not_null18 (a int, CONSTRAINT a_nn NOT NULL a NO INHERIT);
CREATE TABLE t_not_enforced18 (a int CHECK (a > 0) NOT ENFORCED, b int, CONSTRAINT fk FOREIGN KEY (b) REFERENCES t2 (id) NOT ENFORCED);
CREATE TABLE t_temporal18 (id int, during daterange, PRIMARY KEY (id, during WITHOUT OVERLAPS));
CREATE TABLE t_temporal_fk18 (id int, during daterange, FOREIGN KEY (id, PERIOD during) REFERENCES t_temporal18 (id, PERIOD during));
DELETE FROM t RETURNING WITH (OLD AS o, NEW AS n) o.a, n.a;
ALTER TABLE t ALTER CONSTRAINT fk NOT ENFORCED;
ALTER TABLE t ALTER CONSTRAINT a_nn INHERIT;
