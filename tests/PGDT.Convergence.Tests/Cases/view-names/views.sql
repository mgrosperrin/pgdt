CREATE VIEW app.a AS SELECT id, name AS label FROM app.people;
CREATE VIEW app.b (number, "Label") AS SELECT id, name FROM app.people;
CREATE VIEW app.c (first) AS SELECT id, name, status FROM app.people;
CREATE VIEW app."The view" AS SELECT id AS "The id", 1 AS "select" FROM app.people;
