-- The locale of ICU has another column from version 17 on, and the rules exist from version 16 on.
SELECT 'pg_catalog.pg_collation'::pg_catalog.regclass::pg_catalog.oid, c.oid, n.nspname, c.collname,
       CASE c.collprovider WHEN 'i' THEN 'icu' WHEN 'b' THEN 'builtin' ELSE 'libc' END,
       COALESCE(o.options ->> 'colllocale', o.options ->> 'colliculocale', c.collcollate), c.collctype,
       c.collisdeterministic, o.options ->> 'collicurules', pg_catalog.obj_description(c.oid, 'pg_collation')
FROM pg_catalog.pg_collation c
JOIN pg_catalog.pg_namespace n ON n.oid = c.collnamespace
CROSS JOIN LATERAL (SELECT pg_catalog.to_jsonb(c) AS options) o
-- Two encodings can each have a collation with one name.
WHERE c.collnamespace = ANY ($1) AND c.collencoding IN (-1, pg_catalog.pg_char_to_encoding(pg_catalog.getdatabaseencoding()))
