# Diagnostics

Every problem that PGDT reports has a code. The first digit tells what it is about.

| Codes | About |
|---|---|
| `PGDT0xxx` | The tool itself and files |
| `PGDT1xxx` | SQL syntax and statements that PGDT does not accept |
| `PGDT2xxx` | Names, references and meaning |
| `PGDT3xxx` | The project, its references and its package |
| `PGDT4xxx` | Deployment and data loss |
| `PGDT5xxx` | Comparison |

## Codes

| Code | Severity | Meaning |
|---|---|---|
| [PGDT0001](PGDT0001.md) | error | A file cannot be read |
| [PGDT0002](PGDT0002.md) | error | A file is not in UTF-8 |
| [PGDT0003](PGDT0003.md) | error | The build manifest cannot be used |
| [PGDT0004](PGDT0004.md) | error | The command line is wrong |
| [PGDT0005](PGDT0005.md) | error | An error inside PGDT |
| [PGDT0006](PGDT0006.md) | error | The result cannot be written |
| [PGDT0007](PGDT0007.md) | error | The .NET runtime is missing |
| [PGDT0008](PGDT0008.md) | error | A value in the project file is wrong |
| [PGDT0009](PGDT0009.md) | error | The connection string cannot be read |
| [PGDT0010](PGDT0010.md) | error | No connection to the database |
| [PGDT0011](PGDT0011.md) | error | A version of PostgreSQL that is not supported |
| [PGDT0012](PGDT0012.md) | error | The database cannot be read |
| [PGDT0013](PGDT0013.md) | error | A schema that does not exist |
| [PGDT0014](PGDT0014.md) | warning | Objects that the result does not have |
| [PGDT0015](PGDT0015.md) | error | The service of PostgreSQL cannot be used |
| [PGDT0016](PGDT0016.md) | error | A side of the comparison cannot be used |
| [PGDT0017](PGDT0017.md) | error | A publish profile that cannot be used |
| [PGDT0018](PGDT0018.md) | warning | A table that the result does not describe completely |
| [PGDT0019](PGDT0019.md) | warning | An index of the database is not valid |
| [PGDT0020](PGDT0020.md) | error | A file is not a refactorlog |
| [PGDT0021](PGDT0021.md) | warning | A refactorlog has an unknown operation |
| [PGDT0022](PGDT0022.md) | warning | A refactorlog renames something that PGDT cannot rename |
| [PGDT0023](PGDT0023.md) | error | A project cannot be used |
| [PGDT0024](PGDT0024.md) | error | New names are in a file that the project does not have |
| [PGDT0025](PGDT0025.md) | error | A reference gives no database package |
| [PGDT0026](PGDT0026.md) | error | No token of Microsoft Entra ID |
| [PGDT0027](PGDT0027.md) | error | A token needs an encrypted connection |
| [PGDT0028](PGDT0028.md) | error | A selection file cannot be used |
| [PGDT0029](PGDT0029.md) | error | The database does not have the extension |
| [PGDT0030](PGDT0030.md) | error | The editor cannot read the project |
| [PGDT0031](PGDT0031.md) | error | The folder of the new project is not empty |
| [PGDT0032](PGDT0032.md) | warning | The imported project does not say the same as the database |
| [PGDT0033](PGDT0033.md) | error | The project would have errors with these changes |
| [PGDT0034](PGDT0034.md) | warning | An element still differs after the change |
| [PGDT0035](PGDT0035.md) | warning | The project does not have a new file |
| [PGDT1001](PGDT1001.md) | error | A syntax error |
| [PGDT1002](PGDT1002.md) | error | A NUL character in a script |
| [PGDT1003](PGDT1003.md) | error | A statement is nested too deeply |
| [PGDT1004](PGDT1004.md) | error | A psql command |
| [PGDT1005](PGDT1005.md) | error | A statement defines nothing |
| [PGDT1006](PGDT1006.md) | error | A DO block |
| [PGDT1007](PGDT1007.md) | error | A table made from a query |
| [PGDT1008](PGDT1008.md) | error | A temporary object |
| [PGDT1009](PGDT1009.md) | error | An object of the server |
| [PGDT1010](PGDT1010.md) | error | Transaction control |
| [PGDT1011](PGDT1011.md) | error | The search path is changed in a script |
| [PGDT1012](PGDT1012.md) | warning | A setting is ignored |
| [PGDT1013](PGDT1013.md) | error | A DROP statement |
| [PGDT1014](PGDT1014.md) | error | A rename or a change of schema |
| [PGDT1015](PGDT1015.md) | error | A change that belongs in CREATE |
| [PGDT1016](PGDT1016.md) | error | A statement is not supported yet |
| [PGDT1017](PGDT1017.md) | error | Objects inside CREATE SCHEMA |
| [PGDT1018](PGDT1018.md) | error | A role that depends on the session |
| [PGDT1019](PGDT1019.md) | error | An option is written twice |
| [PGDT1020](PGDT1020.md) | error | A value of a sequence is wrong |
| [PGDT1021](PGDT1021.md) | error | A clause is not supported yet |
| [PGDT1022](PGDT1022.md) | error | Two clauses of a column exclude each other |
| [PGDT1023](PGDT1023.md) | error | An identity column has a wrong type |
| [PGDT1024](PGDT1024.md) | error | A comment on a column without its table |
| [PGDT1025](PGDT1025.md) | error | A column is there twice |
| [PGDT1026](PGDT1026.md) | error | A clause needs a newer PostgreSQL |
| [PGDT1027](PGDT1027.md) | error | Two constraints of a table have the same name |
| [PGDT1028](PGDT1028.md) | error | A table has two primary keys |
| [PGDT1029](PGDT1029.md) | error | A column is twice in a key |
| [PGDT1030](PGDT1030.md) | error | A clause is at a place where it means nothing |
| [PGDT1031](PGDT1031.md) | error | Two keys have the same columns |
| [PGDT1032](PGDT1032.md) | error | `ON DELETE` changes a column that is not in the foreign key |
| [PGDT1033](PGDT1033.md) | information | PostgreSQL names some constraints |
| [PGDT1034](PGDT1034.md) | error | An index method cannot do something |
| [PGDT1035](PGDT1035.md) | error | An index method does not have a storage parameter |
| [PGDT1036](PGDT1036.md) | information | PostgreSQL names an index |
| [PGDT1037](PGDT1037.md) | error | `INCLUDE` has more than the name of a column |
| [PGDT1038](PGDT1038.md) | error | A base type is not supported |
| [PGDT1039](PGDT1039.md) | error | An enumeration has a value twice |
| [PGDT1040](PGDT1040.md) | error | A value of an enumeration is too long |
| [PGDT1041](PGDT1041.md) | error | A type has an attribute twice |
| [PGDT1042](PGDT1042.md) | error | A domain has a clause that it cannot have |
| [PGDT1043](PGDT1043.md) | error | A range type cannot be created |
| [PGDT1044](PGDT1044.md) | error | A statement is about what comes with something else |
| [PGDT1045](PGDT1045.md) | error | A view has an option or a value that does not exist |
| [PGDT1046](PGDT1046.md) | error | A clause that a partitioned table cannot have |
| [PGDT1047](PGDT1047.md) | error | A clause that a partition cannot have |
| [PGDT1048](PGDT1048.md) | error | A function or a procedure has a clause that it cannot have |
| [PGDT1049](PGDT1049.md) | error | A function or a procedure needs another clause |
| [PGDT1050](PGDT1050.md) | error | Two arguments of a function have the same name |
| [PGDT1051](PGDT1051.md) | error | An argument needs a default value |
| [PGDT1052](PGDT1052.md) | error | `SET ... FROM CURRENT` depends on who deploys |
| [PGDT1053](PGDT1053.md) | error | A clause of a function has a wrong value |
| [PGDT1054](PGDT1054.md) | error | The syntax of a body is wrong |
| [PGDT1055](PGDT1055.md) | error | Two clauses of a trigger that do not go together |
| [PGDT1056](PGDT1056.md) | error | A privilege that this object does not have |
| [PGDT1057](PGDT1057.md) | error | The right to give a privilege, for every role |
| [PGDT1058](PGDT1058.md) | error | Default privileges without a role |
| [PGDT1059](PGDT1059.md) | error | Default privileges in a schema, for what is not in a schema |
| [PGDT1060](PGDT1060.md) | error | Default privileges that take nothing |
| [PGDT1061](PGDT1061.md) | error | A condition that the command of a policy does not have |
| [PGDT1062](PGDT1062.md) | error | An object cannot be created with these options |
| [PGDT2001](PGDT2001.md) | error | A name is too long |
| [PGDT2002](PGDT2002.md) | error | An object is defined twice |
| [PGDT2003](PGDT2003.md) | error | A statement is about an object that is not in the project |
| [PGDT2004](PGDT2004.md) | error | Two statements disagree |
| [PGDT2005](PGDT2005.md) | error | A schema does not exist |
| [PGDT2006](PGDT2006.md) | error | Objects need each other |
| [PGDT2007](PGDT2007.md) | error | A reserved schema name |
| [PGDT2008](PGDT2008.md) | error | An object cannot contain another |
| [PGDT2009](PGDT2009.md) | error | A sequence cannot belong to a column |
| [PGDT2010](PGDT2010.md) | error | A type does not exist |
| [PGDT2011](PGDT2011.md) | error | No function accepts a call |
| [PGDT2012](PGDT2012.md) | error | A column does not exist |
| [PGDT2013](PGDT2013.md) | error | A collation does not exist |
| [PGDT2014](PGDT2014.md) | error | A table or a sequence in an expression does not exist |
| [PGDT2015](PGDT2015.md) | error | A default value uses a column |
| [PGDT2016](PGDT2016.md) | error | A generated column uses another one |
| [PGDT2017](PGDT2017.md) | error | A type has no collation |
| [PGDT2018](PGDT2018.md) | error | Something is not a table |
| [PGDT2019](PGDT2019.md) | error | No key matches a foreign key |
| [PGDT2020](PGDT2020.md) | error | A foreign key has the wrong number of columns |
| [PGDT2021](PGDT2021.md) | error | A table is a copy of itself |
| [PGDT2022](PGDT2022.md) | error | A foreign key links two types that PostgreSQL cannot compare |
| [PGDT2023](PGDT2023.md) | error | A foreign key would change a generated column |
| [PGDT2024](PGDT2024.md) | error | An expression contains a query |
| [PGDT2025](PGDT2025.md) | error | An index or a generated column uses something that can change |
| [PGDT2026](PGDT2026.md) | error | An index method does not exist |
| [PGDT2027](PGDT2027.md) | error | An operator class does not exist |
| [PGDT2028](PGDT2028.md) | error | An index method does not know how to compare a type |
| [PGDT2029](PGDT2029.md) | error | An operator class is for another type |
| [PGDT2030](PGDT2030.md) | error | A comparison cannot name the operator that it needs |
| [PGDT2031](PGDT2031.md) | error | An aggregate is where there is only one row |
| [PGDT2032](PGDT2032.md) | error | No value can have a type |
| [PGDT2033](PGDT2033.md) | error | The check of a domain uses a column |
| [PGDT2034](PGDT2034.md) | error | An enumeration does not have a value |
| [PGDT2035](PGDT2035.md) | error | A column is in several tables of the query |
| [PGDT2036](PGDT2036.md) | error | A query uses a column that does not exist |
| [PGDT2037](PGDT2037.md) | error | Two tables of a query have the same name |
| [PGDT2038](PGDT2038.md) | error | Parts of a query do not have the same number of columns |
| [PGDT2039](PGDT2039.md) | error | There are more names than columns |
| [PGDT2040](PGDT2040.md) | error | Two columns of a view have the same name |
| [PGDT2041](PGDT2041.md) | error | An aggregate function is where rows are chosen |
| [PGDT2042](PGDT2042.md) | error | ORDER BY or GROUP BY uses a column that the query does not have |
| [PGDT2043](PGDT2043.md) | error | SELECT * without a table |
| [PGDT2044](PGDT2044.md) | error | A view changes data |
| [PGDT2045](PGDT2045.md) | error | A query uses a table that is not after FROM |
| [PGDT2046](PGDT2046.md) | error | A function does not say which columns it gives |
| [PGDT2047](PGDT2047.md) | error | A column of a view is a row without a type |
| [PGDT2048](PGDT2048.md) | error | A table does not have the index of its replica identity |
| [PGDT2049](PGDT2049.md) | error | An index cannot be a replica identity |
| [PGDT2050](PGDT2050.md) | error | A bound does not go with the partition key |
| [PGDT2051](PGDT2051.md) | error | Two partitions have the same rows |
| [PGDT2052](PGDT2052.md) | error | A key does not have the columns of the partition key |
| [PGDT2053](PGDT2053.md) | error | A partition of a table that is not partitioned |
| [PGDT2054](PGDT2054.md) | error | A table cannot inherit from a partitioned table |
| [PGDT2055](PGDT2055.md) | error | The same column is not the same in two tables |
| [PGDT2056](PGDT2056.md) | warning | An index that a partition already has |
| [PGDT2057](PGDT2057.md) | error | Two checks with the same name are different |
| [PGDT2058](PGDT2058.md) | error | A foreign key to a table that can lose its rows |
| [PGDT2059](PGDT2059.md) | error | `RETURNS` and the `OUT` arguments do not agree |
| [PGDT2060](PGDT2060.md) | error | A function is in an unknown language |
| [PGDT2061](PGDT2061.md) | error | An `INSERT` has too many or too few values |
| [PGDT2062](PGDT2062.md) | error | A function has no argument with this number |
| [PGDT2063](PGDT2063.md) | error | A statement gives two values to a column |
| [PGDT2064](PGDT2064.md) | error | A function cannot use a type for an argument or a result |
| [PGDT2065](PGDT2065.md) | error | The last statement of a function does not give its result |
| [PGDT2066](PGDT2066.md) | error | A table inherits from another one twice |
| [PGDT2067](PGDT2067.md) | error | A trigger calls a function that is not for triggers |
| [PGDT2068](PGDT2068.md) | error | A trigger that this table or view cannot have |
| [PGDT2069](PGDT2069.md) | error | A partition already gets this trigger from its table |
| [PGDT2070](PGDT2070.md) | error | The condition of a trigger uses a value that does not exist |
| [PGDT2071](PGDT2071.md) | warning | A name is both a column and a variable |
| [PGDT2072](PGDT2072.md) | error | A role that the project does not declare |
| [PGDT2073](PGDT2073.md) | error | An owner for the sequence of a column |
| [PGDT2074](PGDT2074.md) | warning | A policy that does nothing |
| [PGDT2075](PGDT2075.md) | warning | A policy that reads its own table |
| [PGDT2076](PGDT2076.md) | error | An event trigger calls a function that is not for event triggers |
| [PGDT3001](PGDT3001.md) | error | An extension is not referenced |
| [PGDT3002](PGDT3002.md) | warning | Another version of an extension |
| [PGDT3003](PGDT3003.md) | error | An extension needs another |
| [PGDT3004](PGDT3004.md) | error | An extension in the wrong schema |
| [PGDT3005](PGDT3005.md) | error | A file is not a catalog pack |
| [PGDT3006](PGDT3006.md) | error | A catalog pack for another version of PostgreSQL |
| [PGDT3007](PGDT3007.md) | error | No built-in catalog pack |
| [PGDT3008](PGDT3008.md) | error | An object is already in a referenced package |
| [PGDT3009](PGDT3009.md) | error | Two referenced packages have the same object |
| [PGDT3010](PGDT3010.md) | error | A change to an object of another package |
| [PGDT3011](PGDT3011.md) | error | A referenced package cannot be used |
| [PGDT3012](PGDT3012.md) | error | A merged package needs an object that is not there |
| [PGDT3013](PGDT3013.md) | error | Two packages have the same name |
| [PGDT3014](PGDT3014.md) | error | A referenced package is for a newer PostgreSQL |
| [PGDT3015](PGDT3015.md) | warning | A referenced package needs an unknown extension |
| [PGDT3016](PGDT3016.md) | warning | A catalog pack is for another version of an extension |
| [PGDT3017](PGDT3017.md) | error | Something cannot be renamed |
| [PGDT3018](PGDT3018.md) | info | A text has the old name of something |
| [PGDT3019](PGDT3019.md) | error | An object is in a schema of a referenced package |
| [PGDT4001](PGDT4001.md) | warning | A step can destroy data |
| [PGDT4002](PGDT4002.md) | error | Data would be destroyed |
| [PGDT4003](PGDT4003.md) | error | An object that stays needs one that goes |
| [PGDT4004](PGDT4004.md) | error | No order is possible |
| [PGDT4005](PGDT4005.md) | error | The name is taken |
| [PGDT4006](PGDT4006.md) | error | A property cannot be verified |
| [PGDT4007](PGDT4007.md) | warning | The target is older than the source |
| [PGDT4008](PGDT4008.md) | error | A variable has no value |
| [PGDT4009](PGDT4009.md) | error | A role does not exist |
| [PGDT4010](PGDT4010.md) | error | A step failed |
| [PGDT4011](PGDT4011.md) | warning | A step was not tried |
| [PGDT4012](PGDT4012.md) | error | A script starts or ends a transaction |
| [PGDT4013](PGDT4013.md) | error | A script is not in UTF-8 |
| [PGDT4014](PGDT4014.md) | error | Values of an enumeration go or move |
| [PGDT4015](PGDT4015.md) | warning | The trial of a deployment stopped before the end |
| [PGDT4016](PGDT4016.md) | error | The target does not have what a referenced package provides |
| [PGDT4017](PGDT4017.md) | warning | The target has another version of an object of a referenced package |
| [PGDT4018](PGDT4018.md) | error | Objects of other projects would be dropped |
| [PGDT4019](PGDT4019.md) | error | A change concerns the other projects of the database |
| [PGDT5001](PGDT5001.md) | warning | A property may be the same on both sides, or not |
| [PGDT5002](PGDT5002.md) | error | An expression gives values to the wrong places |
| [PGDT5003](PGDT5003.md) | warning | A rename is ignored |
| [PGDT5004](PGDT5004.md) | error | The new name is taken by something else |
| [PGDT5005](PGDT5005.md) | error | A deployment stopped in the middle of a rename |
| [PGDT5006](PGDT5006.md) | error | A difference cannot be selected |
| [PGDT5007](PGDT5007.md) | info | A difference is added to the selection |
| [PGDT5008](PGDT5008.md) | warning | A difference is left out of the selection |
