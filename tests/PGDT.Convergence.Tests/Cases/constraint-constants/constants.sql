CREATE TABLE constants (
    a int CHECK (a IN (1)), b int, c numeric CHECK (c > 0.01), d real CHECK (d < 99.5), e bigint CHECK (e < 3000000000), f timestamptz CHECK (f > '2000-01-01'), g timestamp CHECK (g > '2020-01-01 10:00'),
    h date CHECK (h > '2020-1-1'), i interval CHECK (i < '1 month 2 hours'), j money CHECK (j > '1.00'), k text CHECK (k IN ('a')), l time CHECK (l > '9:30'), m bit(3) CHECK (m <> B'000'), n varbit DEFAULT B'1',
    o varchar(4), p uuid CHECK (p <> 'A0EEBC99-9C0B-4EF8-BB6D-6BB9BD380A11'), q text COLLATE "C" CHECK (q COLLATE "POSIX" > 'a'), r varchar(5) CHECK (CASE r WHEN 'a' THEN true ELSE false END),
    s boolean CHECK (s = 't'), t boolean DEFAULT 'yes', u int[] CHECK (u <> '{1, 2}'),
    CHECK (a IN (b, 3)), CHECK (k IN (o, q)), CHECK (o IN (k, 'a')), CHECK (a NOT IN (b, 3, 4)), CHECK ((a, b) IN ((1, 2), (3, 4))), CHECK ((a, b) <> (1, 2)));
CREATE EXTENSION citext;
CREATE TABLE ignoring_case (
    a citext CHECK (a = 'a'), b citext CHECK (b IN ('x', 'y')), c citext CHECK (c NOT IN ('x', 'y')), d citext CHECK (d IN ('x')), e citext CHECK (e LIKE 'a%'), f citext CHECK (f NOT ILIKE '%b'),
    g citext CHECK (g BETWEEN 'a' AND 'c'), h citext CHECK (h NOT BETWEEN 'a' AND 'c'), i citext CHECK ('a' <> i), j text CHECK (j::citext = 'a'),
    l citext CHECK (l ~ '^a' AND l <> ''), n citext CHECK (n = ANY (ARRAY['a', 'b']::citext[])));
