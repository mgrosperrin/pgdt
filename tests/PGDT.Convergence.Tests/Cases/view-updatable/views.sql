CREATE VIEW app.a AS SELECT id, name, status FROM app.people WHERE status = 'active';
CREATE VIEW app.b AS SELECT id FROM app.people FOR UPDATE;
CREATE VIEW app.c AS SELECT DISTINCT ON (status) status, id FROM app.people ORDER BY status, hired DESC NULLS LAST;
CREATE VIEW app.d AS VALUES (1, 'a'), (2, NULL);
CREATE VIEW app.e AS SELECT;
CREATE VIEW app.f AS SELECT FROM app.people;
