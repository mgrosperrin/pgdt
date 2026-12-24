CREATE TABLE numbers (
    a int CHECK (a > 0), b numeric(10, 2) CHECK (b >= 0 AND b <= 100.5), c smallint CHECK (c BETWEEN 1 AND 5), d bigint CHECK (d <> 0), e real CHECK (e > 0.5), f float8 CHECK (f < 1e10),
    CONSTRAINT ordered CHECK (a < b), CHECK (a > 0 OR b IS NULL), CHECK (a + c <= 10 * d) NO INHERIT, CHECK (NOT (a = 3)), CHECK (a % 2 = 0), CHECK (-a < 5), CHECK (true));
CREATE TABLE texts (
    a text CHECK (a <> ''), b varchar(20) CHECK (b IN ('new', 'paid', 'sent')), c varchar(5) CHECK (c = 'x'), d text CHECK (length(d) <= 100), e text CHECK (e ~ '^[a-z]+$'),
    f text CHECK (f LIKE 'a%'), g text CHECK (g NOT IN ('a', 'b')), h char(2) CHECK (h = 'FR'), i text CHECK (i = lower(i)), j text CHECK (j ILIKE '%x' OR j IS NULL),
    k text CHECK (coalesce(k, '') <> 'x'), l varchar(10) CHECK (l NOT LIKE '%@%'), m varchar(9) CHECK (upper(m) = m), n text CHECK (n IS DISTINCT FROM 'z'),
    o varchar(12) CHECK (o <> '' AND char_length(o) > 2), p varchar(3) CHECK (p || 'a' <> 'ba'), q text CHECK (n = ANY (ARRAY['a', 'b'])));
CREATE TABLE dates (
    a date CHECK (a > '2000-01-01'), b timestamptz CHECK (b >= '2000-01-01 00:00:00+00'), c date, d date, e interval CHECK (e > '1 day'), f time CHECK (f < '18:00:00'),
    CONSTRAINT period CHECK (c <= d), CHECK (d - c < 366), CHECK (extract(year FROM c) = 2024), CHECK (c + interval '1 day' > b));
CREATE TABLE others (
    a boolean CHECK (a), b boolean CHECK (NOT b), c jsonb CHECK (jsonb_typeof(c) = 'object'), d jsonb CHECK (c ? 'x'), e int[] CHECK (cardinality(e) > 0), f text[] CHECK (f <@ ARRAY['a', 'b']),
    g uuid CHECK (g <> '00000000-0000-0000-0000-000000000000'), h inet CHECK (h << '10.0.0.0/8'), i int CHECK (CASE WHEN a THEN i > 0 ELSE i IS NULL END), j jsonb CHECK (j ->> 'k' = 'v'),
    CONSTRAINT one_of CHECK (num_nonnulls(c, d) = 1), CONSTRAINT a_row CHECK (others IS NOT NULL), CHECK (i IS NULL = a));
