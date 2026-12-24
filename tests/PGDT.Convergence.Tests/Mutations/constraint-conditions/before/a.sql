CREATE TABLE t (
    n numeric CONSTRAINT number CHECK (n > 0), r real CONSTRAINT digits CHECK (r < 100), b bigint CONSTRAINT large CHECK (b < 100), z timestamptz CONSTRAINT moment CHECK (z > '2020-01-01'),
    d date CONSTRAINT day CHECK (d > '2020-01-01'), i interval CONSTRAINT duration CHECK (i > '1 day'), m money CONSTRAINT price CHECK (m > '1.00'),
    c text CONSTRAINT collated CHECK (c COLLATE "C" > 'a'), v varchar(5) CONSTRAINT cased CHECK (CASE v WHEN 'a' THEN true ELSE false END), s text CONSTRAINT one CHECK (s IN ('a')),
    wider varchar(10) CONSTRAINT wider CHECK (wider IN ('x', 'y')), other int CONSTRAINT other CHECK (other <> 0));
