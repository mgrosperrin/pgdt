CREATE VIEW app.a AS SELECT id, name, name = 'x' AS same FROM app.t;
CREATE VIEW app.b AS SELECT id FROM app.t WHERE name IN ('a', 'b');
CREATE VIEW app.c AS SELECT id, title % 'word' AS near FROM app.t;
CREATE VIEW app.d AS SELECT id, similarity(title, 'x') AS score FROM app.t ORDER BY title <-> 'x';
