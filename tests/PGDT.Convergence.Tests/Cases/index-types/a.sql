CREATE TABLE t (
    a smallint, b bigint, c real, d float8, e numeric, f boolean, g char, h varchar, i bytea, j date, k time, l timetz, m timestamp, n interval,
    o inet, p cidr, q macaddr, r uuid, s money, u bit(3), v varbit, w oid, x regclass, y int4multirange, z "char");
CREATE INDEX t_1 ON t (a, b, c, d, e, f, g, h, i, j);
CREATE INDEX t_2 ON t (k, l, m, n, o, p, q, r, s, u);
CREATE INDEX t_3 ON t (v, w, x, y, z);
CREATE INDEX t_4 ON t USING hash (p);
CREATE INDEX t_5 ON t USING brin (p, h);
CREATE INDEX t_6 ON t (p inet_ops, h text_ops, x oid_ops);
