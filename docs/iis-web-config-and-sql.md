# IIS, web.config and SQL

[← DevToolsHub](../README.md) · [Using the app](using-the-app.md)

For apps that run on IIS and SQL Server: connection strings, `web.config` transforms, the DLLs you deploy, machine keys and the SQL that EF Core logs.

- [SQL connection strings](#sql-connection-strings)
- [web.config transforms](#webconfig-transforms)
- [.NET assembly info](#net-assembly-info)
- [IIS machine key](#iis-machine-key)
- [SQL formatter](#sql-formatter)

## SQL connection strings

Paste a SQL Server connection string (straight from `appsettings.json` with its quotes is fine) to see each part under its usual name, and the usual mistakes: a port after `:` instead of `,`, no `Encrypt` with Microsoft.Data.SqlClient 4+, `TrustServerCertificate`, Windows login under IIS (the app pool identity), a password in the file, unknown keywords. Copies it clean for `appsettings.json`, an environment variable, an Azure DevOps variable or `web.config`. **Test connection** opens it with Microsoft.Data.SqlClient (no pooling, your timeout) and shows the server, version, edition, database, login, transport and whether it is encrypted, or the error with what usually causes it (login failed, certificate not trusted, instance not found, nothing listening...). Nothing connects until you press it.

![A SQL Server connection test that failed, with the likely cause](images/sql-connection-test.png)

## web.config transforms

Applies `Web.Release.config` (XDT: `Replace`, `Insert`, `InsertIfMissing`, `InsertBefore/After`, `Remove`, `RemoveAll`, `SetAttributes`, `RemoveAttributes`, with `Match`, `Condition` and `XPath`) to a `web.config` and shows the lines that change and what each transform did, before you deploy to IIS. Saves the result.

![web.config transform preview](images/web-config-transform.png)

## .NET assembly info

Open or drop a DLL or EXE (from the IIS site folder, say) to see its assembly, file and product versions, target framework, Debug or Release, platform, strong name and references. The file is only read, never loaded.

## IIS machine key

A `<machineKey>` for `web.config` with random keys, the same on every server of a web farm.

## SQL formatter

Formats T-SQL: one clause per line, the select list and `AND`/`OR` on their own lines, subqueries indented. Paste a whole EF Core log entry (`Executed DbCommand ... [Parameters=[...]]`) or an `exec sp_executesql` from Profiler and the parameter values go into the query, ready to run in SSMS; or keep them as `DECLARE` lines. Says when the log hides the values (`EnableSensitiveDataLogging`).

![An EF Core log entry turned into a query ready for SSMS](images/sql-formatter.png)
