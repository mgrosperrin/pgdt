CREATE TYPE level AS ENUM ('low', 'high');
CREATE DOMAIN known_level AS level NOT NULL DEFAULT 'low' CHECK (VALUE <> 'high');
CREATE TYPE measure AS (value numeric, level known_level);
CREATE DOMAIN good_measure AS measure CHECK ((VALUE).value > 0);
CREATE TYPE levels AS RANGE (SUBTYPE = level);
CREATE DOMAIN some_levels AS levels CHECK (NOT isempty(VALUE));
CREATE TABLE t (a known_level, b measure, c good_measure, d levels, e some_levels, f level[], CHECK (a::level = 'low'), CHECK ((b).level::level = 'low'), CHECK (d @> 'low'::level));
