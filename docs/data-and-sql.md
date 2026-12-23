# Data and SQL

[← DevToolsHub](../README.md) · [Using the app](using-the-app.md)

EF Core, SQL Server and the SQL between them. EF Core migrations was the EfMigrationsUI app.

- [EF Core migrations](#ef-core-migrations)
- [SQL connection strings](#sql-connection-strings)
- [SQL formatter](#sql-formatter)
- [SQL table to C#](#sql-table-to-c)

## EF Core migrations

Finds every `DbContext` in your repositories and lists its migrations from the source files, without a build. Checks which are applied, adds, removes, applies or reverts migrations, shows their code and makes SQL scripts, with `dotnet ef` underneath. The startup project, environment, connection, framework and **Build first** open from the button next to the name of the `DbContext`, which says the two that matter most; **Check** on it means that the startup project may lack `Microsoft.EntityFrameworkCore.Design`, and **Add the package** adds it, in the version of EF Core the project uses. A connection string typed here is only kept in memory. Was the EfMigrationsUI app.

![EF Core migrations](images/ef-migrations.png)

The **Risks** tab says what a migration does to a database that already has data, and the list shows the worst of it until the migration is applied:

| | |
|---|---|
| **Deletes data** | Drops a table or a column, ends a temporal table's history, deletes rows |
| **Changes data** | Rounds, cuts or overwrites values: fewer decimals, a date without its time, NULLs that get the default |
| **May fail** | A shorter column, a new required column, unique index or foreign key that the rows may not meet |
| **Blocks a table** | SQL Server goes through every row, or builds an index, while nobody can use or write to the table |
| **Can't tell** | SQL put together while it runs, procedures, your own extension methods: read those |

The question before an update names the risks of the migrations that will run, once you have checked the database, and a generated script says what it does too. It reads the C# of the migrations, and the SQL inside `migrationBuilder.Sql`, without a build. It doesn't know how many rows a table has. A table created by the same update is empty, so nothing is said about it. The checks of types and locks are for SQL Server; for other databases it only reports what deletes or overwrites data, and what it can't tell.

## SQL connection strings

Paste a SQL Server connection string (straight from `appsettings.json` with its quotes is fine) to see each part under its usual name, and the usual mistakes: a port after `:` instead of `,`, no `Encrypt` with Microsoft.Data.SqlClient 4+, `TrustServerCertificate`, Windows login under IIS (the app pool identity), a password in the file, unknown keywords. Copies it clean for `appsettings.json`, an environment variable, an Azure DevOps variable or `web.config`. **Test connection** opens it with Microsoft.Data.SqlClient (no pooling, your timeout) and shows the server, version, edition, database, login, transport and whether it is encrypted, or the error with what usually causes it (login failed, certificate not trusted, instance not found, nothing listening...). Nothing connects until you press it.

![A SQL Server connection test that failed, with the likely cause](images/sql-connection-test.png)

## SQL formatter

Formats T-SQL: one clause per line, the select list and `AND`/`OR` on their own lines, subqueries indented. Paste a whole EF Core log entry (`Executed DbCommand ... [Parameters=[...]]`) or an `exec sp_executesql` from Profiler and the parameter values go into the query, ready to run in SSMS; or keep them as `DECLARE` lines. Says when the log hides the values (`EnableSensitiveDataLogging`).

A piece of log with many queries, or several `sp_executesql` calls, shows them as a list with their time and how long each took: pick one to see it formatted, each with its own values, or **Copy all**. It also says when the same query ran many times.

![An EF Core log entry turned into a query ready for SSMS](images/sql-formatter.png)

## SQL table to C#

Paste `CREATE TABLE` scripts (SSMS: Script Table as → CREATE To) to get EF Core entity classes: types mapped from SQL Server (PostgreSQL, MySQL and SQLite too), nullable where the column is, `[Key]`, `[PrimaryKey]` for composite keys, `[Column]` where the name or type differs, `[MaxLength]`, `[Unicode(false)]`, `[Timestamp]`, singular class names, and a `DbContext` with its `DbSet`s if you want.

![EF Core classes from a CREATE TABLE script](images/sql-to-csharp.png)
