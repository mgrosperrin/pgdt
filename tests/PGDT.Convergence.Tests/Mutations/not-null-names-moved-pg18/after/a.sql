CREATE TABLE swapped (a int CONSTRAINT y NOT NULL, b int CONSTRAINT z NOT NULL, d int CONSTRAINT x NOT NULL);
CREATE TABLE moved (a int CONSTRAINT nn NOT NULL, b int);
CREATE TABLE numbered (a int CONSTRAINT zz NOT NULL, CONSTRAINT numbered_a_not_null CHECK (a > 0));
CREATE TABLE taken (a int NOT NULL, b int NOT NULL, c int, CONSTRAINT nn UNIQUE (c), CONSTRAINT taken_a_not_null CHECK (c > 0));
CREATE TABLE given (a int CONSTRAINT nn NOT NULL);
CREATE TABLE tttttttttttttttttttttttttttttttttttttttttttttttttttttttttttt (xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxa int CONSTRAINT y NOT NULL, xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxb int CONSTRAINT x NOT NULL);
