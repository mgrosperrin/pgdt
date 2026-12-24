CREATE TABLE app.events (id bigint, at timestamptz NOT NULL, kind text) PARTITION BY RANGE (at, lower(kind) COLLATE "C" text_ops);
CREATE TABLE app.events_2026 PARTITION OF app.events FOR VALUES FROM ('2026-01-01', MINVALUE) TO ('2027-01-01', MAXVALUE);
CREATE TABLE app.events_default PARTITION OF app.events (PRIMARY KEY (id), kind NOT NULL DEFAULT 'x') DEFAULT;
CREATE TABLE app.by_list (kind text) PARTITION BY LIST (kind);
CREATE TABLE app.by_list_a PARTITION OF app.by_list FOR VALUES IN ('a', 'b', NULL) PARTITION BY HASH (kind);
CREATE TABLE app.by_hash_0 PARTITION OF app.by_list_a FOR VALUES WITH (MODULUS 4, REMAINDER 0) WITH (fillfactor = 50);
ALTER TABLE app.events ATTACH PARTITION app.events_2027 FOR VALUES FROM ('2027-01-01') TO ('2028-01-01');
ALTER TABLE app.events DETACH PARTITION app.events_2026 CONCURRENTLY;
ALTER INDEX app.events_ix ATTACH PARTITION app.events_2026_ix;
