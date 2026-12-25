CREATE MATERIALIZED VIEW app.a AS SELECT status, count(*) AS people, max(hired) AS last, string_agg(name, ', ' ORDER BY name) AS names FROM app.people GROUP BY status;
CREATE UNIQUE INDEX a_status ON app.a (status);
CREATE INDEX ON app.a (people DESC NULLS LAST, last) WHERE people > 1;
CREATE INDEX a_names ON app.a (lower(names)) INCLUDE (people);
CREATE INDEX a_gin ON app.a USING gin (to_tsvector('simple', names));
COMMENT ON INDEX app.a_gin IS 'Search';
