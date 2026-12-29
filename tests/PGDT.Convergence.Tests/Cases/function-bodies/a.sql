CREATE FUNCTION app.b1(k int) RETURNS text LANGUAGE sql STABLE AS $$
    -- The name
    SELECT b
    FROM app.t
    WHERE a = k;
$$;
CREATE FUNCTION app.b2() RETURNS text LANGUAGE sql AS 'SELECT ''it''''s $$ $body$ '' || E''\\n''';
CREATE FUNCTION app.b3() RETURNS SETOF app.t LANGUAGE sql AS $f$ SELECT * FROM app.t $f$;
CREATE FUNCTION app.b4(k int, l text) RETURNS void LANGUAGE sql AS $$
    INSERT INTO app.t (a, b) VALUES (k, l) ON CONFLICT (a) DO UPDATE SET b = excluded.b;
    DELETE FROM p WHERE a = k;
$$;
CREATE FUNCTION other.b5() RETURNS bigint LANGUAGE sql AS 'SELECT count(*) FROM p';
CREATE FUNCTION app.b6() RETURNS void LANGUAGE sql AS '';
CREATE FUNCTION app.b7() RETURNS text LANGUAGE plpgsql AS E'BEGIN\r\n  RETURN \'\\\\\';\r\nEND';
