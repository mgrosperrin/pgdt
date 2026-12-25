CREATE VIEW app.a AS SELECT id, name AS label FROM app.people;
COMMENT ON VIEW app.a IS 'A view';
COMMENT ON COLUMN app.a.label IS 'What people read';
CREATE MATERIALIZED VIEW app.m AS SELECT id FROM app.people;
COMMENT ON MATERIALIZED VIEW app.m IS 'It''s stored';
COMMENT ON COLUMN app.m.id IS 'The number';
