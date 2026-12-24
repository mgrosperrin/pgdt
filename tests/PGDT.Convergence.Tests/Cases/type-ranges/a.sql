CREATE TYPE floatrange AS RANGE (SUBTYPE = float8, SUBTYPE_DIFF = float8mi);
CREATE TYPE textrange AS RANGE (SUBTYPE = text, COLLATION = "C");
CREATE TYPE pattern AS RANGE (SUBTYPE = text, SUBTYPE_OPCLASS = text_pattern_ops);
CREATE TYPE usual AS RANGE (SUBTYPE = text, SUBTYPE_OPCLASS = text_ops);
CREATE TYPE hours AS RANGE (SUBTYPE = time, MULTIRANGE_TYPE_NAME = all_hours);
CREATE TYPE range_of_range AS RANGE (SUBTYPE = floatrange);
CREATE TYPE lengths AS RANGE (SUBTYPE = varchar);
CREATE TYPE a_very_long_name_for_a_type_of_values_between_two_bounds_xyz AS RANGE (SUBTYPE = int);
COMMENT ON TYPE floatrange IS 'Between two numbers';
