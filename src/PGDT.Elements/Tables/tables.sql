-- Partitions, partitioned tables and foreign tables are other kinds.
SELECT 'pg_catalog.pg_class'::pg_catalog.regclass::pg_catalog.oid, c.oid, n.nspname, c.relname,
       pg_catalog.obj_description(c.oid, 'pg_class'),
       pg_catalog.array_remove(ARRAY[
           CASE WHEN c.relpersistence = 'u' THEN 'UNLOGGED' END,
           CASE WHEN c.reloftype <> 0 THEN 'OF' END,
           CASE WHEN EXISTS (SELECT FROM pg_catalog.pg_inherits i WHERE i.inhrelid = c.oid) THEN 'INHERITS' END,
           CASE WHEN c.relrowsecurity OR c.relforcerowsecurity THEN 'ROW LEVEL SECURITY' END,
           CASE WHEN c.relam <> (SELECT m.oid FROM pg_catalog.pg_am m WHERE m.amname = 'heap') THEN 'USING' END,
           CASE WHEN c.reloptions IS NOT NULL THEN 'WITH' END,
           CASE WHEN c.reltablespace <> 0 THEN 'TABLESPACE' END], NULL)
FROM pg_catalog.pg_class c
JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
WHERE c.relkind = 'r' AND NOT c.relispartition AND c.relnamespace = ANY ($1)
