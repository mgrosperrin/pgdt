CREATE TABLE very_long_name_of_a_table_that_takes_all_the_room_there_is_1 (id serial, very_long_name_of_a_table_that_takes_all_the_room_there_is_2 serial);
CREATE TABLE "Capital Letters" ("Id" serial, "a.b" integer DEFAULT nextval('"Capital Letters_Id_seq"'), "€" text DEFAULT '€');
CREATE TABLE "table" ("column" integer, "default" integer GENERATED ALWAYS AS ("column" + 1) STORED, "user" text DEFAULT 'user');
CREATE TABLE taken_id_seq (); CREATE TABLE late (id int);
