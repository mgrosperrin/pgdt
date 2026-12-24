-- The sequence of an identity column has no name in a project: the column has its options.
SELECT 'pg_catalog.pg_class'::pg_catalog.regclass::pg_catalog.oid, c.oid, a.attnum::pg_catalog.int4, a.attname,
       pg_catalog.format_type(a.atttypid, a.atttypmod), cn.nspname, co.collname, a.attnotnull,
       pg_catalog.pg_get_expr(d.adbin, d.adrelid), a.attgenerated::pg_catalog.text, a.attidentity::pg_catalog.text,
       pg_catalog.col_description(c.oid, a.attnum), pg_catalog.format_type(s.seqtypid, NULL), s.seqincrement, s.seqmin,
       s.seqmax, s.seqstart, s.seqcache, s.seqcycle
FROM pg_catalog.pg_class c
JOIN pg_catalog.pg_attribute a ON a.attrelid = c.oid
JOIN pg_catalog.pg_type t ON t.oid = a.atttypid
LEFT JOIN pg_catalog.pg_attrdef d ON d.adrelid = c.oid AND d.adnum = a.attnum
LEFT JOIN pg_catalog.pg_collation co ON co.oid = a.attcollation AND a.attcollation <> t.typcollation
LEFT JOIN pg_catalog.pg_namespace cn ON cn.oid = co.collnamespace
LEFT JOIN pg_catalog.pg_depend p ON a.attidentity <> '' AND p.classid = 'pg_catalog.pg_class'::pg_catalog.regclass
    AND p.refclassid = 'pg_catalog.pg_class'::pg_catalog.regclass AND p.refobjid = c.oid AND p.refobjsubid = a.attnum AND p.deptype = 'i'
LEFT JOIN pg_catalog.pg_sequence s ON s.seqrelid = p.objid
WHERE c.relkind = 'r' AND NOT c.relispartition AND c.relnamespace = ANY ($1) AND a.attnum > 0 AND NOT a.attisdropped
