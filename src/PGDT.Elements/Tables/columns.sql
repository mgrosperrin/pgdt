-- PostgreSQL itself writes pg_attver, and pg_dump hides it too.
-- The sequence of an identity column has no name in a project: the column has its options.
SELECT 'pg_catalog.pg_class'::pg_catalog.regclass::pg_catalog.oid, c.oid, a.attnum::pg_catalog.int4, a.attname,
       pg_catalog.format_type(a.atttypid, a.atttypmod), cn.nspname, co.collname, a.attnotnull,
       pg_catalog.pg_get_expr(d.adbin, d.adrelid), a.attgenerated::pg_catalog.text, a.attidentity::pg_catalog.text,
       pg_catalog.col_description(c.oid, a.attnum), s.seqincrement, s.seqmin,
       s.seqmax, s.seqstart, s.seqcache, s.seqcycle, t.typtype = 'd',
       CASE WHEN a.attstorage <> t.typstorage THEN a.attstorage::pg_catalog.text END, a.attcompression::pg_catalog.text,
       CASE WHEN a.attstattarget >= 0 THEN a.attstattarget::pg_catalog.int4 END, (
           SELECT pg_catalog.string_agg(u.item, ', ' ORDER BY u.n) FROM pg_catalog.unnest(a.attoptions) WITH ORDINALITY AS u (item, n)
           WHERE NOT pg_catalog.starts_with(u.item, 'pg_attver=')),
       a.attislocal, o.inhparent
FROM pg_catalog.pg_class c
JOIN pg_catalog.pg_attribute a ON a.attrelid = c.oid
JOIN pg_catalog.pg_type t ON t.oid = a.atttypid
LEFT JOIN pg_catalog.pg_attrdef d ON d.adrelid = c.oid AND d.adnum = a.attnum
LEFT JOIN pg_catalog.pg_collation co ON co.oid = a.attcollation AND a.attcollation <> t.typcollation
LEFT JOIN pg_catalog.pg_namespace cn ON cn.oid = co.collnamespace
LEFT JOIN pg_catalog.pg_depend p ON a.attidentity <> '' AND p.classid = 'pg_catalog.pg_class'::pg_catalog.regclass
    AND p.refclassid = 'pg_catalog.pg_class'::pg_catalog.regclass AND p.refobjid = c.oid AND p.refobjsubid = a.attnum AND p.deptype = 'i'
LEFT JOIN pg_catalog.pg_sequence s ON s.seqrelid = p.objid
-- The first table that it comes from.
LEFT JOIN LATERAL (
    SELECT i.inhparent
    FROM pg_catalog.pg_inherits i
    JOIN pg_catalog.pg_attribute p ON p.attrelid = i.inhparent AND p.attname = a.attname AND p.attnum > 0 AND NOT p.attisdropped
    WHERE a.attinhcount > 0 AND i.inhrelid = c.oid
    ORDER BY i.inhseqno LIMIT 1) o ON true
WHERE c.relkind IN ('r', 'p', 'v', 'm') AND c.relnamespace = ANY ($1) AND a.attnum > 0 AND NOT a.attisdropped
