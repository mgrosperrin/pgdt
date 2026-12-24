CREATE TABLE t (
    n numeric CONSTRAINT number CHECK (n >= 0.01), r real CONSTRAINT digits CHECK (r <= 99.5), b bigint CONSTRAINT large CHECK (b <= 3000000000), z timestamptz CONSTRAINT moment CHECK (z > '2025-01-01'),
    d date CONSTRAINT day CHECK (d > '2025-01-01'), i interval CONSTRAINT duration CHECK (i > '2 days'), m money CONSTRAINT price CHECK (m > '2.00'),
    c text CONSTRAINT collated CHECK (c COLLATE "POSIX" > 'a'), v varchar(5) CONSTRAINT cased CHECK (CASE v WHEN 'b' THEN true ELSE false END), s text CONSTRAINT one CHECK (s IN ('b')),
    wider text CONSTRAINT wider CHECK (wider IN ('x', 'y')), other text CONSTRAINT other CHECK (other <> ''));
