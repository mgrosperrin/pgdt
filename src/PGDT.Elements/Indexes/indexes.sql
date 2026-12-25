-- The index of a constraint is a part of the constraint. PostgreSQL makes those of
-- partitions from those of their table. An index that nobody finished to build has everything but its rows.
SELECT 'pg_catalog.pg_class'::pg_catalog.regclass::pg_catalog.oid, c.oid,
       'pg_catalog.pg_class'::pg_catalog.regclass::pg_catalog.oid, i.indrelid, c.relname,
       pg_catalog.pg_get_indexdef(c.oid),
       CASE WHEN c.reltablespace <> 0 THEN s.spcname WHEN ds.spcname <> 'pg_default' THEN ds.spcname END,
       pg_catalog.obj_description(c.oid, 'pg_class'),
       i.indisvalid AND i.indisready AND i.indislive, i.indisreplident
FROM pg_catalog.pg_index i
JOIN pg_catalog.pg_class c ON c.oid = i.indexrelid
JOIN pg_catalog.pg_class t ON t.oid = i.indrelid
JOIN pg_catalog.pg_database d ON d.datname = pg_catalog.current_database()
JOIN pg_catalog.pg_tablespace ds ON ds.oid = d.dattablespace
LEFT JOIN pg_catalog.pg_tablespace s ON s.oid = c.reltablespace
WHERE t.relkind IN ('r', 'p', 'm') AND t.relnamespace = ANY ($1)
    AND NOT EXISTS (SELECT FROM pg_catalog.pg_inherits h WHERE h.inhrelid = i.indexrelid)
    AND NOT EXISTS (SELECT FROM pg_catalog.pg_constraint k WHERE k.conindid = i.indexrelid AND k.contype IN ('p', 'u', 'x'))
