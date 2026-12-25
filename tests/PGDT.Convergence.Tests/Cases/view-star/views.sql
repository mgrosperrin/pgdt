CREATE VIEW app.a AS SELECT * FROM app.people;
CREATE VIEW app.b AS SELECT p.*, a.days FROM app.people p LEFT JOIN app.absences a ON a.person = p.id;
CREATE VIEW app.c AS SELECT * FROM app.b;
CREATE VIEW app.d AS TABLE app.absences;
