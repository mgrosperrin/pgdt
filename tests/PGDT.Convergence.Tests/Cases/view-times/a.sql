CREATE TABLE t (ts timestamp, tz timestamptz, h time, hz timetz, x text, n int);
CREATE VIEW a AS SELECT 1 AS a FROM t WHERE ts > localtimestamp - '1d'::interval AND tz > now() - '2h 3m 4s'::interval AND ts < localtimestamp + '1y 2w'::interval;
CREATE VIEW b AS SELECT 1 AS a FROM t WHERE hz > current_time(2) AND current_time(2) > '01:00:00+00';
CREATE VIEW c AS SELECT 1 AS a FROM t WHERE h > localtime(1) AND localtime > '01:00' AND ts < localtimestamp(3) AND tz >= current_timestamp(0) - interval '2 days';
