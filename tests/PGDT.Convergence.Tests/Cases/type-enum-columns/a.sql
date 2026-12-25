CREATE TYPE mood AS ENUM ('sad', 'ok', 'happy');
CREATE TABLE person (id int, now mood DEFAULT 'ok', before mood[] DEFAULT '{sad,ok}', other _mood, must mood NOT NULL DEFAULT 'sad'::mood,
    CHECK (now <> 'sad'), CHECK (now IN ('ok', 'happy')), CHECK (now = ANY (before)), CHECK (now > 'sad' OR must IS NULL), CHECK (now BETWEEN 'ok' AND 'happy'),
    label text GENERATED ALWAYS AS (CASE now WHEN 'sad' THEN ':(' WHEN 'ok' THEN ':|' ELSE ':)' END) STORED);
CREATE INDEX person_now ON person (now) WHERE now <> 'ok';
CREATE INDEX person_before ON person USING gin (before);
CREATE INDEX person_must ON person USING hash (must);
CREATE INDEX person_coalesce ON person ((coalesce(now, 'ok')));
