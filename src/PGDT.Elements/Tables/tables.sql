-- Foreign tables are another kind.
SELECT 'pg_catalog.pg_class'::pg_catalog.regclass::pg_catalog.oid, c.oid, n.nspname, c.relname,
       pg_catalog.obj_description(c.oid, 'pg_class'),
       pg_catalog.array_remove(ARRAY[
           CASE WHEN c.reloftype <> 0 THEN 'OF' END,
           CASE WHEN c.relrowsecurity OR c.relforcerowsecurity THEN 'ROW LEVEL SECURITY' END], NULL),
       COALESCE(c.reloptions, '{}') || COALESCE((SELECT pg_catalog.array_agg('toast.' || o) FROM pg_catalog.unnest(t.reloptions) o), '{}'),
       CASE WHEN m.amname <> 'heap' THEN m.amname END,
       CASE WHEN c.reltablespace <> 0 THEN s.spcname WHEN ds.spcname <> 'pg_default' THEN ds.spcname END,
       c.relpersistence = 'u' AND c.relkind = 'r', c.relreplident::pg_catalog.text,
       pg_catalog.pg_get_partkeydef(c.oid), CASE WHEN c.relispartition THEN pg_catalog.pg_get_expr(c.relpartbound, c.oid) END,
       ARRAY(
           SELECT pn.nspname::pg_catalog.text FROM pg_catalog.pg_inherits i
           JOIN pg_catalog.pg_class p ON p.oid = i.inhparent JOIN pg_catalog.pg_namespace pn ON pn.oid = p.relnamespace
           WHERE i.inhrelid = c.oid ORDER BY i.inhseqno),
       ARRAY(
           SELECT p.relname::pg_catalog.text FROM pg_catalog.pg_inherits i
           JOIN pg_catalog.pg_class p ON p.oid = i.inhparent
           WHERE i.inhrelid = c.oid ORDER BY i.inhseqno),

       -- What PostgreSQL made from the constraints and the indexes of other tables, with the names of these.
       ARRAY(
           SELECT k.conname::pg_catalog.text FROM pg_catalog.pg_constraint k
           LEFT JOIN pg_catalog.pg_constraint o ON o.oid = k.conparentid
           WHERE k.conrelid = c.oid AND k.contype IN ('p', 'u', 'x', 'c', 'f')
               AND (k.conparentid <> 0 AND o.conrelid <> k.conrelid OR k.conparentid = 0 AND k.coninhcount > 0)
           ORDER BY k.conname),
       ARRAY(
           SELECT COALESCE(o.conname, k.conname)::pg_catalog.text FROM pg_catalog.pg_constraint k
           LEFT JOIN pg_catalog.pg_constraint o ON o.oid = k.conparentid
           WHERE k.conrelid = c.oid AND k.contype IN ('p', 'u', 'x', 'c', 'f')
               AND (k.conparentid <> 0 AND o.conrelid <> k.conrelid OR k.conparentid = 0 AND k.coninhcount > 0)
           ORDER BY k.conname),
       ARRAY(
           SELECT x.relname::pg_catalog.text FROM pg_catalog.pg_index i
           JOIN pg_catalog.pg_class x ON x.oid = i.indexrelid JOIN pg_catalog.pg_inherits h ON h.inhrelid = x.oid
           WHERE i.indrelid = c.oid AND NOT EXISTS (SELECT FROM pg_catalog.pg_constraint k WHERE k.conindid = x.oid AND k.contype IN ('p', 'u', 'x'))
           ORDER BY x.relname),
       ARRAY(
           SELECT o.relname::pg_catalog.text FROM pg_catalog.pg_index i
           JOIN pg_catalog.pg_class x ON x.oid = i.indexrelid JOIN pg_catalog.pg_inherits h ON h.inhrelid = x.oid JOIN pg_catalog.pg_class o ON o.oid = h.inhparent
           WHERE i.indrelid = c.oid AND NOT EXISTS (SELECT FROM pg_catalog.pg_constraint k WHERE k.conindid = x.oid AND k.contype IN ('p', 'u', 'x'))
           ORDER BY x.relname),
       ARRAY(
           SELECT k.conname::pg_catalog.text FROM pg_catalog.pg_constraint k
           WHERE k.conrelid = c.oid AND k.contype = 'c' AND k.coninhcount > 0 AND k.conislocal ORDER BY k.conname)
FROM pg_catalog.pg_class c
JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
JOIN pg_catalog.pg_database d ON d.datname = pg_catalog.current_database()
JOIN pg_catalog.pg_tablespace ds ON ds.oid = d.dattablespace
LEFT JOIN pg_catalog.pg_am m ON m.oid = c.relam
LEFT JOIN pg_catalog.pg_tablespace s ON s.oid = c.reltablespace
LEFT JOIN pg_catalog.pg_class t ON t.oid = c.reltoastrelid
WHERE c.relkind IN ('r', 'p') AND c.relnamespace = ANY ($1)
