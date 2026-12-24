CREATE SCHEMA a; CREATE SCHEMA b;
CREATE TABLE a.t (id serial, other integer);
CREATE TABLE b.t (id serial);
CREATE TABLE t (id serial, x b.t, one a.t, many a.t[]);
COMMENT ON TABLE a.t IS 'In a'; COMMENT ON TABLE b.t IS 'In b';
