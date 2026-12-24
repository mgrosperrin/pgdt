CREATE TABLE t (
    n name, q "char", j jsonb, b bit(3), i interval, d jsonb DEFAULT '{"b":1,"a":2}', e name DEFAULT 'a', f jsonb[] DEFAULT '{}',
    CONSTRAINT t_jsonb CHECK (j <> '{"b":1,"a":2}'),
    CONSTRAINT t_number CHECK (NOT j @> '{"a":1.0e1}'),
    CONSTRAINT t_char CHECK (q <> 'abc'),
    CONSTRAINT t_char_cast CHECK (q <> 'abc'::"char"),
    CONSTRAINT t_name CHECK (n <> 'abcdefghijklmnopqrstuvwxyzabcdefghijklmnopqrstuvwxyzabcdefghijklmnopqrstuvwxyz'),
    CONSTRAINT t_names CHECK (n NOT IN ('abcdefghijklmnopqrstuvwxyzabcdefghijklmnopqrstuvwxyzabcdefghijklmnopqrstuvwxyz', 'b')),
    CONSTRAINT t_bit CHECK (b <> '101'),
    CONSTRAINT t_interval CHECK (i <> '1 hour' AND i < '2 days'));
