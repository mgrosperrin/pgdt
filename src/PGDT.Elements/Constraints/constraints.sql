-- PostgreSQL 18 has a constraint for each column that refuses NULL: it is a property of the column.
SELECT 'pg_catalog.pg_constraint'::pg_catalog.regclass::pg_catalog.oid, c.oid,
       'pg_catalog.pg_class'::pg_catalog.regclass::pg_catalog.oid, c.conrelid, c.conname, c.contype::pg_catalog.text,
       ARRAY(
           SELECT a.attname::pg_catalog.text
           FROM pg_catalog.unnest(c.conkey) WITH ORDINALITY AS k (number, place)
           JOIN pg_catalog.pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = k.number ORDER BY k.place),
       pg_catalog.pg_get_expr(c.conbin, c.conrelid), c.connoinherit, c.condeferrable, c.condeferred, c.convalidated,
       COALESCE(i.indnullsnotdistinct, false), rn.nspname, r.relname,
       ARRAY(
           SELECT a.attname::pg_catalog.text
           FROM pg_catalog.unnest(c.confkey) WITH ORDINALITY AS k (number, place)
           JOIN pg_catalog.pg_attribute a ON a.attrelid = c.confrelid AND a.attnum = k.number ORDER BY k.place),
       c.confmatchtype::pg_catalog.text, c.confupdtype::pg_catalog.text, c.confdeltype::pg_catalog.text,
       ARRAY(
           SELECT a.attname::pg_catalog.text
           FROM pg_catalog.unnest(c.confdelsetcols) WITH ORDINALITY AS k (number, place)
           JOIN pg_catalog.pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = k.number ORDER BY k.place),
       pg_catalog.obj_description(c.oid, 'pg_constraint'),
       pg_catalog.array_remove(ARRAY[
           CASE WHEN pg_catalog.obj_description(c.conindid, 'pg_class') IS NOT NULL AND c.contype <> 'f' THEN 'COMMENT ON INDEX' END], NULL),

       -- These two came with PostgreSQL 18.
       COALESCE(pg_catalog.to_jsonb(c) ->> 'conenforced', 'true') = 'true',
       COALESCE(pg_catalog.to_jsonb(c) ->> 'conperiod', 'false') = 'true',
       ARRAY(
           SELECT a.attname::pg_catalog.text
           FROM pg_catalog.unnest(i.indkey) WITH ORDINALITY AS k (number, place)
           JOIN pg_catalog.pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = k.number WHERE k.place > i.indnkeyatts ORDER BY k.place),
       CASE WHEN c.contype = 'x' THEN pg_catalog.pg_get_constraintdef(c.oid) ELSE '' END,
       CASE WHEN x.reltablespace <> 0 THEN s.spcname WHEN ds.spcname <> 'pg_default' THEN ds.spcname END,
       COALESCE(x.reloptions, '{}'),

       -- What PGDT does not read, or not as something of this database.
       c.contype = 'f' AND (r.relkind NOT IN ('r', 'p') OR EXISTS (
           SELECT FROM pg_catalog.pg_depend e
           WHERE e.classid = 'pg_catalog.pg_class'::pg_catalog.regclass AND e.objid = r.oid AND e.deptype = 'e')),
       COALESCE(i.indisreplident, false)
FROM pg_catalog.pg_constraint c
JOIN pg_catalog.pg_class t ON t.oid = c.conrelid
LEFT JOIN pg_catalog.pg_class r ON r.oid = c.confrelid
LEFT JOIN pg_catalog.pg_namespace rn ON rn.oid = r.relnamespace
LEFT JOIN pg_catalog.pg_index i ON i.indexrelid = c.conindid AND c.contype IN ('p', 'u', 'x')
LEFT JOIN pg_catalog.pg_class x ON x.oid = i.indexrelid
LEFT JOIN pg_catalog.pg_tablespace s ON s.oid = x.reltablespace
JOIN pg_catalog.pg_database d ON d.datname = pg_catalog.current_database()
JOIN pg_catalog.pg_tablespace ds ON ds.oid = d.dattablespace
WHERE c.contype IN ('p', 'u', 'x', 'c', 'f') AND t.relkind IN ('r', 'p') AND t.relnamespace = ANY ($1)
    -- Not those that come from another table.
    AND c.conparentid = 0 AND c.coninhcount = 0
