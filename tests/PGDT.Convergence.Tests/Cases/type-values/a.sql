CREATE TYPE e AS ENUM ('a', 'b');
CREATE DOMAIN d AS text;
CREATE DOMAIN i AS int;
CREATE DOMAIN i2 AS i;
CREATE DOMAIN ia AS int[];
CREATE DOMAIN de AS e;
CREATE DOMAIN v AS varchar(5);
CREATE DOMAIN day AS date;
CREATE TYPE c AS (x int, y text);
CREATE TYPE r AS RANGE (SUBTYPE = date);
CREATE DOMAIN dr AS r;

-- PostgreSQL shows how it goes to a domain, through the type under it.
CREATE TABLE defaults (
    a d DEFAULT 'a'::d,
    b i DEFAULT '1'::i,
    c i DEFAULT 1::i,
    d i2 DEFAULT '1'::i2,
    e i2 DEFAULT '1'::i::i2,
    f v DEFAULT 'a'::v,
    g ia DEFAULT '{1}'::ia,
    h de DEFAULT 'a'::de,
    i e[] DEFAULT ARRAY['a']::e[],
    j i[] DEFAULT ARRAY[1, 2]::i[],
    k c DEFAULT (1, 'a'),
    l c DEFAULT ROW(1, 'a')::c,
    m dr DEFAULT '[2020-01-01,2020-01-02)'::dr,
    n day DEFAULT CURRENT_DATE,
    o day DEFAULT '2020-01-01'::day,
    p int[] DEFAULT ARRAY['1', '2']::int[],
    q bigint[] DEFAULT ARRAY[1, 2]::bigint[],
    r varchar(3)[] DEFAULT ARRAY['a', 'b'],
    s int[] DEFAULT ARRAY[ARRAY[1, 2], ARRAY[3, 4]]::int[]
);

CREATE TABLE checks (
    x i,
    z i[],
    za ia,
    es e[],
    ts text[],
    da d,
    ro dr,
    y e,
    CHECK (1 = ANY (z)),
    CHECK (1 = ANY (za)),
    CHECK (x = ANY (z)),
    CHECK (x = ANY ('{1,2}'::int[])),
    CHECK (x = ANY ('{1,2}')),
    CHECK (x <> ALL (ARRAY[1, 2])),
    CHECK ('a' = ANY (es)),
    CHECK ('a' = ANY (ts)),
    CHECK (y = ANY (es)),
    CHECK (da = 'x'::d),
    CHECK (da IN ('x', 'y')),
    CHECK (ro @> CURRENT_DATE),
    CHECK (ro @> '2020-01-01'::date),
    CHECK (array_append(es, 'a') IS NOT NULL),
    CHECK (array_append(z, 1) IS NOT NULL),
    CHECK (r_multirange(r('2020-01-01', '2020-01-02'), r('2021-01-01', NULL)) IS NOT NULL)
);
